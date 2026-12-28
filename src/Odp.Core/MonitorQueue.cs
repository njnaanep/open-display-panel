namespace Odp.Core;

public enum JobOutcome { Done, Superseded, TimedOut, Closed }
public readonly record struct JobResult<T>(JobOutcome Outcome, T? Value);

/// <summary>
/// Runs all work for one monitor in order, on one background thread.
/// The Windows monitor functions have no timeout, so a timer watches each call. A call that hangs is left alone:
/// its job and all waiting jobs end as <see cref="JobOutcome.TimedOut"/>, and no second thread is started.
/// </summary>
public sealed class MonitorQueue : IAsyncDisposable
{
    sealed class Job(Action<IMonitorTransport> run, Action<JobOutcome> end, string? replaceKey)
    {
        public Action<IMonitorTransport> Run { get; } = run;
        public Action<JobOutcome> End { get; } = end;
        public string? ReplaceKey { get; } = replaceKey;
    }

    /// <summary>Thrown inside a job when its result no longer matters.</summary>
    internal sealed class AbandonedException : Exception;

    readonly Lock _gate = new();
    readonly LinkedList<Job> _waiting = [];
    readonly SemaphoreSlim _signal = new(0);
    readonly IMonitorTransport _transport;
    readonly TimeProvider _clock;
    readonly Action<TimeSpan> _sleep;
    readonly ITimer _stallTimer;
    readonly ITimer _slowTimer;
    readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Job? _current;
    bool _closed, _stalled, _slow;
    long _lastCall;
    TimeSpan _pause;

    /// <param name="sleep">How the worker waits. Tests pass one that moves a fake clock.</param>
    public MonitorQueue(IMonitorTransport transport, TimeProvider clock, Action<TimeSpan>? sleep = null)
    {
        _transport = transport;
        _clock = clock;
        _sleep = sleep ?? Thread.Sleep;
        _lastCall = clock.GetTimestamp() - clock.TimestampFrequency;
        _stallTimer = clock.CreateTimer(_ => OnStall(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _slowTimer = clock.CreateTimer(_ => SetSlow(true), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        new Thread(Work) { IsBackground = true, Name = "Monitor" }.Start();
    }

    /// <summary>True when a call hangs. False when that call has returned; the queue is closed then and must be replaced.</summary>
    public event Action<bool>? StalledChanged;
    /// <summary>True when a job has had no answer for one second.</summary>
    public event Action<bool>? SlowChanged;

    /// <summary>Other work is waiting. Long background reads stop early then.</summary>
    internal bool HasWaiting { get { lock (_gate) return _waiting.Count > 0; } }

    /// <param name="replaceKey">A waiting job with the same key is replaced, but only if it is the last one waiting.</param>
    /// <param name="dropKey">Waiting jobs with this key are dropped first.</param>
    public Task<JobResult<T>> RunAsync<T>(Func<IMonitorTransport, T> work, string? replaceKey = null, string? dropKey = null)
    {
        var done = new TaskCompletionSource<JobResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new Job(t =>
        {
            var value = work(t);
            done.TrySetResult(new(JobOutcome.Done, value));
        }, outcome => done.TrySetResult(new(outcome, default)), replaceKey);

        List<Job> dropped = [];
        lock (_gate)
        {
            if (_closed || _stalled) { job.End(_closed ? JobOutcome.Closed : JobOutcome.TimedOut); return done.Task; }
            if (dropKey is not null)
                for (var node = _waiting.First; node is not null;)
                {
                    var next = node.Next;
                    if (node.Value.ReplaceKey == dropKey) { dropped.Add(node.Value); _waiting.Remove(node); }
                    node = next;
                }
            if (replaceKey is not null && _waiting.Last?.Value.ReplaceKey == replaceKey)
            {
                dropped.Add(_waiting.Last.Value);
                _waiting.RemoveLast();
            }
            _waiting.AddLast(job);
        }
        foreach (var d in dropped) d.End(JobOutcome.Superseded);
        _signal.Release();
        return done.Task;
    }

    /// <summary>Waits on the worker thread. Ends the job if the queue was closed meanwhile.</summary>
    internal void Sleep(TimeSpan time)
    {
        _sleep(time);
        ThrowIfAbandoned();
    }

    void ThrowIfAbandoned()
    {
        lock (_gate) if (_closed || _stalled) throw new AbandonedException();
    }

    void Work()
    {
        var guarded = new Watched(this);
        while (true)
        {
            _signal.Wait();
            Job? job;
            lock (_gate)
            {
                if (_closed) break;
                if (_waiting.First is null) continue;
                job = _waiting.First.Value;
                _waiting.RemoveFirst();
                _current = job;
            }
            Restart(_slowTimer, Timing.SlowAfter);
            try { job.Run(guarded); }
            catch (AbandonedException) { }
            catch (Exception e)
            {
                Log.Error("queue job", e);
                job.End(JobOutcome.TimedOut);
            }
            bool stop;
            lock (_gate) { _current = null; stop = _closed || _stalled; }
            Restart(_slowTimer, Timeout.InfiniteTimeSpan);
            SetSlow(false);
            if (stop) { job.End(JobOutcome.Closed); break; }
        }
        bool wasStalled;
        lock (_gate) { wasStalled = _stalled; _closed = true; }
        EndWaiting(JobOutcome.Closed);
        try { _transport.Dispose(); } catch (Exception e) { Log.Error("close monitor", e); }
        _stallTimer.Dispose();
        _slowTimer.Dispose();
        _ended.TrySetResult();
        if (wasStalled) StalledChanged?.Invoke(false);
    }

    static void Restart(ITimer timer, TimeSpan due) => timer.Change(due, Timeout.InfiniteTimeSpan);

    void SetSlow(bool slow)
    {
        lock (_gate) { if (_slow == slow || (slow && _current is null)) return; _slow = slow; }
        SlowChanged?.Invoke(slow);
    }

    void OnStall()
    {
        Job? current;
        lock (_gate) { if (_stalled || _closed) return; _stalled = true; current = _current; }
        Log.Write("monitor call hangs");
        current?.End(JobOutcome.TimedOut);
        EndWaiting(JobOutcome.TimedOut);
        StalledChanged?.Invoke(true);
    }

    void EndWaiting(JobOutcome outcome)
    {
        List<Job> jobs;
        lock (_gate) { jobs = [.. _waiting]; _waiting.Clear(); }
        foreach (var j in jobs) j.End(outcome);
    }

    /// <summary>Ends waiting jobs at once and the running one at its next step. Completes when the handle is closed.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate) _closed = true;
        EndWaiting(JobOutcome.Closed);
        _signal.Release();
        bool stalled;
        lock (_gate) stalled = _stalled;
        if (!stalled) await _ended.Task.ConfigureAwait(false);
    }

    /// <summary>Adds the pause between calls, the stall timer and logging to the real transport.</summary>
    sealed class Watched(MonitorQueue queue) : IMonitorTransport
    {
        public VcpReply Read(byte code) => Call(Timing.NativeCallLimit, Timing.AfterRead, () => queue._transport.Read(code),
            r => r.Status == VcpStatus.Ok, r => $"read {code:X2} = {(r.Status == VcpStatus.Ok ? r.Current : $"error {r.Win32Error:X}")}");

        public VcpStatus Write(byte code, int value) => Call(Timing.NativeCallLimit, Timing.AfterWrite, () => queue._transport.Write(code, value),
            s => s == VcpStatus.Ok, s => $"write {code:X2} = {value} {s}");

        public string? ReadCapabilities() => Call(Timing.CapabilityLimit, Timing.AfterWrite, queue._transport.ReadCapabilities,
            s => s is not null, s => $"capabilities {s?.Length ?? 0} characters");

        T Call<T>(TimeSpan limit, TimeSpan after, Func<T> call, Func<T, bool> answered, Func<T, string> describe)
        {
            var pause = queue._pause - queue._clock.GetElapsedTime(queue._lastCall);
            if (pause > TimeSpan.Zero) queue._sleep(pause);
            queue.ThrowIfAbandoned();
            long start = queue._clock.GetTimestamp();
            Restart(queue._stallTimer, limit);
            T result;
            try { result = call(); }
            finally
            {
                Restart(queue._stallTimer, Timeout.InfiniteTimeSpan);
                queue._lastCall = queue._clock.GetTimestamp();
                queue._pause = after;
            }
            queue.ThrowIfAbandoned();
            Log.Write($"{describe(result)} ({queue._clock.GetElapsedTime(start).TotalMilliseconds:F0} ms)");
            if (answered(result))
            {
                Restart(queue._slowTimer, Timing.SlowAfter);
                queue.SetSlow(false);
            }
            return result;
        }

        public void Dispose() { }
    }
}
