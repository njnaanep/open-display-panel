using System.Text.Json;
using System.Text.Json.Serialization;

namespace Odp.Core;

public enum LoadResult { Ok, Damaged, NewerFormat }

/// <summary>
/// One small settings file. Writes go to a temporary file that then replaces the old one in one step.
/// A damaged file is kept under another name and never overwritten.
/// </summary>
public sealed class JsonFile<T> : IDisposable where T : class, new()
{
    const int Format = 1;
    const long MaxBytes = 1_000_000;

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
    };

    sealed record Envelope(int Format, T? Data);

    readonly Lock _gate = new();
    readonly string _path;
    readonly ITimer _timer;
    bool _dirty, _readOnly;

    public T Value { get; private set; } = new();
    public LoadResult Result { get; }
    /// <summary>True once a write has failed. The app then works for this session only.</summary>
    public bool CannotSave { get; private set; }
    public event Action? SaveFailed;

    public JsonFile(string folder, string name, TimeProvider clock)
    {
        _path = Path.Combine(folder, name);
        _timer = clock.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Result = Load(clock);
    }

    LoadResult Load(TimeProvider clock)
    {
        try
        {
            if (!File.Exists(_path)) return LoadResult.Ok;
            if (new FileInfo(_path).Length > MaxBytes) throw new JsonException();
            var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(_path), Options);
            if (envelope is { Format: > Format }) { _readOnly = true; return LoadResult.NewerFormat; }
            Value = envelope?.Data ?? throw new JsonException();
            return LoadResult.Ok;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            try { File.Move(_path, $"{_path}.bad-{clock.GetLocalNow():yyyyMMdd-HHmmss}", overwrite: false); }
            catch (Exception f) when (f is IOException or UnauthorizedAccessException) { _readOnly = true; }
            return LoadResult.Damaged;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("load file", e);
            _readOnly = true;
            return LoadResult.Damaged;
        }
    }

    /// <summary>Saves within a second. Many quick changes cause one write.</summary>
    public void SaveSoon()
    {
        lock (_gate)
        {
            if (_dirty) return;
            _dirty = true;
        }
        _timer.Change(Timing.SaveDelay, Timeout.InfiniteTimeSpan);
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (!_dirty || _readOnly) return;
            _dirty = false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temporary = _path + ".tmp";
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                {
                    JsonSerializer.Serialize(stream, new Envelope(Format, Value), Options);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, _path, overwrite: true);
                CannotSave = false;
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error("save file", e);
                CannotSave = true;
            }
        }
        SaveFailed?.Invoke();
    }

    public void Dispose()
    {
        Flush();
        _timer.Dispose();
    }
}

public sealed class AppSettings
{
    public static readonly int[] Counts = [15, 30, 60];

    public bool KeepBrightness { get; set; } = true;
    public int ConfirmSeconds { get; set => field = Counts.Contains(value) ? value : 15; } = 15;
    public bool TipShown { get; set; }
}
