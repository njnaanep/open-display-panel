namespace Odp.Core;

/// <summary>What the app remembers about one display between starts. Never holds serial numbers.</summary>
public sealed class DisplayMemory
{
    public string? Capabilities { get; set; }
    /// <summary>Set while the capability text is being read. If it is still set at startup, Windows crashed in that call.</summary>
    public bool ReadingCapabilities { get; set; }
    public int? OwnBrightness { get; set; }
    public int? CustomBase { get; set; }
    /// <summary>A change was cut off by silence. Until it is settled, a brightness read is not taken as the user's own.</summary>
    public bool Interrupted { get; set; }
    public bool SamplesAdded { get; set; }
}
