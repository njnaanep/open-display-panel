using System.Globalization;

namespace Odp.Core;

/// <summary>
/// Plain text log, one file per day, kept for 7 days. Callers pass codes and numbers only.
/// Never log serial numbers, names, paths, profile names or exception messages, which can contain paths.
/// </summary>
public static class Log
{
    const long MaxBytes = 1_000_000;
    const int DaysKept = 7;
    static readonly Lock Gate = new();
    static string? _folder;

    /// <summary>Starts writing. Without this call nothing is logged, as in tests.</summary>
    public static void Start(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var oldest = Today(-DaysKept);
            foreach (var file in Directory.EnumerateFiles(folder, "????-??-??.txt"))
                if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(file), oldest) < 0) File.Delete(file);
            _folder = folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Stop() => _folder = null;

    static string Today(int offset = 0) => DateTime.Now.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static void Write(string line)
    {
        if (_folder is not { } folder) return;
        lock (Gate)
        {
            try
            {
                var file = new FileInfo(Path.Combine(folder, Today() + ".txt"));
                if (file.Exists && file.Length > MaxBytes) return;
                File.AppendAllText(file.FullName, $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {line}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Logs where an error happened, without its message.</summary>
    public static void Error(string where, Exception e)
    {
        var methods = new System.Diagnostics.StackTrace(e, false).GetFrames().Take(12)
            .Select(f => f.GetMethod()).Where(m => m is not null).Select(m => $"{m!.DeclaringType?.Name}.{m.Name}");
        Write($"ERROR {where}: {e.GetType().Name} 0x{e.HResult:X8} at {string.Join(" < ", methods)}");
    }
}
