namespace Odp.Core;

public enum OutputKind { External, Internal, Virtual }

/// <summary>What Windows reports about one active display, before any decision.</summary>
/// <param name="Source">Displays that show the same picture share a source.</param>
/// <param name="PhysicalMonitors">How many monitors answer behind this Windows display.</param>
/// <param name="Native">The size at which the screen is sharpest.</param>
/// <param name="Confirmed">A second Windows function described the same display.</param>
public sealed record RawDisplay(string DevicePath, string EdidId, string? EdidName, string GdiName, string Source, OutputKind Output,
    string Connection, string GraphicsCard, bool IsMain, int PhysicalMonitors, bool Confirmed, (int Width, int Height)? Native = null, int? Year = null);

/// <summary>Decides which display is controlled, and whether writing to it is safe. Reads nothing itself.</summary>
public static class DisplayMatcher
{
    public static IReadOnlyList<DisplayMatch> Classify(IReadOnlyList<RawDisplay> displays, bool remoteSession) =>
        [.. displays.OrderBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase).Select(d =>
        {
            var access =
                remoteSession ? WriteAccess.RemoteSession :
                d.Output == OutputKind.Virtual ? WriteAccess.Virtual :
                d.Output == OutputKind.Internal ? WriteAccess.Internal :
                !d.Confirmed || d.PhysicalMonitors != 1 || displays.Count(o => o.Source == d.Source) > 1 ? WriteAccess.Ambiguous :
                WriteAccess.Allowed;
            return new DisplayMatch(new(d.DevicePath, d.EdidId, d.EdidName), d.GdiName, d.IsMain, access,
                ModelProfile.Find(d.EdidId, d.EdidName), d.Connection, d.GraphicsCard, d.Native, d.Year);
        })];

    /// <summary>Windows' main display if it is a real monitor, otherwise one with a model file, otherwise the first.</summary>
    public static DisplayMatch? Choose(IReadOnlyList<DisplayMatch> all)
    {
        var real = all.Where(d => d.Access is not (WriteAccess.Virtual or WriteAccess.Internal)).ToList();
        return real.FirstOrDefault(d => d.IsMain) ?? real.FirstOrDefault(d => d.Model is not null) ?? real.FirstOrDefault();
    }
}
