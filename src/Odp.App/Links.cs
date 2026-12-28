using System.Diagnostics;
using Odp.Core;

namespace Odp.App;

/// <summary>The only things this app opens outside itself.</summary>
static class Links
{
    public const string NightLight = "ms-settings:nightlight", Display = "ms-settings:display",
        Graphics = "ms-settings:display-advancedgraphics", Taskbar = "ms-settings:taskbar";

    static readonly string AmdSoftware = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"AMD\CNext\CNext\RadeonSoftware.exe");

    /// <summary>AMD does not document this path as stable, so it is checked each time.</summary>
    public static bool HasAmdSoftware => File.Exists(AmdSoftware);
    public static bool OpenAmdSoftware() => Start(AmdSoftware);
    public static bool Settings(string link) => Start(link);

    static bool Start(string target)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Log.Error("open link", e);
            return false;
        }
    }
}
