using Windows.Win32;
using Windows.Win32.Graphics.Gdi;

namespace Odp.Core.Windows;

/// <summary>Reads and changes Windows display modes. Always names one display, so others are never touched.</summary>
public sealed unsafe class WindowsDisplay : IWindowsDisplay
{
    static DEVMODEW NewMode() => new() { dmSize = (ushort)sizeof(DEVMODEW) };

    static DisplayMode ToMode(in DEVMODEW m) => new((int)m.dmPelsWidth, (int)m.dmPelsHeight, (int)m.dmDisplayFrequency,
        (int)m.Anonymous1.Anonymous2.dmDisplayOrientation);

    static DisplayMode? Get(string gdiName, ENUM_DISPLAY_SETTINGS_MODE which)
    {
        var m = NewMode();
        return PInvoke.EnumDisplaySettingsEx(gdiName, which, ref m, 0) ? ToMode(m) : null;
    }

    public DisplayMode? GetCurrent(string gdiName) => Get(gdiName, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS);
    public DisplayMode? GetSaved(string gdiName) => Get(gdiName, ENUM_DISPLAY_SETTINGS_MODE.ENUM_REGISTRY_SETTINGS);

    public IReadOnlyList<DisplayMode> GetModes(string gdiName)
    {
        var modes = new HashSet<DisplayMode>();
        var m = NewMode();
        for (uint i = 0; PInvoke.EnumDisplaySettingsEx(gdiName, (ENUM_DISPLAY_SETTINGS_MODE)i, ref m, 0); i++)
            if (m.dmBitsPerPel == 32) modes.Add(ToMode(m));
        return [.. modes];
    }

    public ModeResult Test(string gdiName, DisplayMode mode) => Change(gdiName, mode, CDS_TYPE.CDS_TEST);
    public ModeResult ApplyTemporary(string gdiName, DisplayMode mode) => Change(gdiName, mode, 0);

    public ModeResult Save(string gdiName, DisplayMode mode)
    {
        var result = Change(gdiName, mode, CDS_TYPE.CDS_UPDATEREGISTRY);
        return result == ModeResult.Ok && GetSaved(gdiName) != mode ? ModeResult.NotSaved : result;
    }

    public ModeResult RestoreSaved(string gdiName)
    {
        fixed (char* name = gdiName) return ToResult(PInvoke.ChangeDisplaySettingsEx(name, null, default, 0, null));
    }

    static ModeResult Change(string gdiName, DisplayMode mode, CDS_TYPE flags)
    {
        var m = NewMode();
        if (!PInvoke.EnumDisplaySettingsEx(gdiName, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref m, 0)) return ModeResult.Failed;
        m.dmPelsWidth = (uint)mode.Width;
        m.dmPelsHeight = (uint)mode.Height;
        m.dmDisplayFrequency = (uint)mode.Hertz;
        m.Anonymous1.Anonymous2.dmDisplayOrientation = (DEVMODE_DISPLAY_ORIENTATION)mode.Orientation;
        m.dmFields = DEVMODE_FIELD_FLAGS.DM_PELSWIDTH | DEVMODE_FIELD_FLAGS.DM_PELSHEIGHT | DEVMODE_FIELD_FLAGS.DM_DISPLAYFREQUENCY | DEVMODE_FIELD_FLAGS.DM_DISPLAYORIENTATION;
        fixed (char* name = gdiName) return ToResult(PInvoke.ChangeDisplaySettingsEx(name, &m, default, flags, null));
    }

    static ModeResult ToResult(DISP_CHANGE result)
    {
        Log.Write($"display mode change: {(int)result}");
        return (int)result switch { 0 => ModeResult.Ok, -2 => ModeResult.NotSupported, -3 => ModeResult.NotSaved, _ => ModeResult.Failed };
    }
}
