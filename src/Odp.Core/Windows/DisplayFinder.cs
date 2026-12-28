using Windows.Devices.Display;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Odp.Core.Windows;

/// <summary>Collects what Windows knows about the active displays. Sends nothing to a monitor.</summary>
public static class DisplayFinder
{
    public static bool IsRemoteSession => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_REMOTESESSION) != 0;

    public static async Task<IReadOnlyList<DisplayMatch>> FindAllAsync()
    {
        var raw = await Task.Run(ReadPaths);
        for (int i = 0; i < raw.Count; i++) raw[i] = await ConfirmAsync(raw[i]);
        return DisplayMatcher.Classify(raw, IsRemoteSession);
    }

    /// <summary>Asks a second, independent Windows function about the same device path.</summary>
    static async Task<RawDisplay> ConfirmAsync(RawDisplay display)
    {
        try
        {
            var monitor = await DisplayMonitor.FromInterfaceIdAsync(display.DevicePath);
            if (monitor is null) return display;
            var edid = monitor.GetDescriptor(DisplayMonitorDescriptorKind.Edid); // only the year is taken from it
            var size = monitor.NativeResolutionInRawPixels;
            return display with
            {
                Confirmed = display.EdidName is null || monitor.DisplayName == display.EdidName,
                Native = size.Width > 0 && size.Height > 0 ? (size.Width, size.Height) : null,
                Year = edid.Length > 17 && edid[17] > 0 ? 1990 + edid[17] : null,
            };
        }
        catch (Exception e)
        {
            Log.Error("confirm display", e);
            return display;
        }
    }

    static unsafe List<RawDisplay> ReadPaths()
    {
        var result = new List<RawDisplay>();
        DISPLAYCONFIG_PATH_INFO[] paths = [];
        DISPLAYCONFIG_MODE_INFO[] modes = [];
        const QUERY_DISPLAY_CONFIG_FLAGS flags = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (PInvoke.GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount) != WIN32_ERROR.ERROR_SUCCESS) return result;
            paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            WIN32_ERROR error;
            fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
                error = PInvoke.QueryDisplayConfig(flags, &pathCount, p, &modeCount, m, null);
            Array.Resize(ref paths, (int)pathCount);
            if (error == WIN32_ERROR.ERROR_SUCCESS) break;
            if (error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER) return result;
            paths = []; // the displays changed between the two calls
        }
        var monitors = DdcTransport.All();
        foreach (var path in paths)
        {
            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            source.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), adapterId = path.sourceInfo.adapterId, id = path.sourceInfo.id };
            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            target.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
            if (PInvoke.DisplayConfigGetDeviceInfo(&source.header) != 0 || PInvoke.DisplayConfigGetDeviceInfo(&target.header) != 0) continue;
            string gdi = source.viewGdiDeviceName.ToString();
            bool hasIds = (target.flags.Anonymous.value & 0x4) != 0; // edidIdsValid
            bool hasName = (target.flags.Anonymous.value & 0x1) != 0; // friendlyNameFromEdid
            string name = target.monitorFriendlyDeviceName.ToString();
            var monitor = monitors.FirstOrDefault(m => m.GdiName == gdi);
            var (kind, connection) = Describe(target.outputTechnology);
            result.Add(new(target.monitorDevicePath.ToString(), hasIds ? EdidId(target.edidManufactureId, target.edidProductCodeId) : "",
                hasName && name.Length > 0 ? name : null, gdi, $"{path.sourceInfo.adapterId.HighPart}:{path.sourceInfo.adapterId.LowPart}:{path.sourceInfo.id}",
                kind, connection, CardName(gdi), monitor.IsMain, monitor.Handle.IsNull ? 0 : DdcTransport.PhysicalCount(monitor.Handle), false));
        }
        return result;
    }

    /// <summary>Three letters packed in five bits each, high byte first, then the product code. Example: AOC2402.</summary>
    internal static string EdidId(ushort maker, ushort product)
    {
        int m = (maker >> 8) | ((maker & 0xFF) << 8);
        return $"{(char)('@' + ((m >> 10) & 31))}{(char)('@' + ((m >> 5) & 31))}{(char)('@' + (m & 31))}{product:X4}";
    }

    static (OutputKind, string) Describe(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY output) => (int)output switch
    {
        0 => (OutputKind.External, "VGA"),
        4 => (OutputKind.External, "DVI"),
        5 => (OutputKind.External, "HDMI"),
        10 => (OutputKind.External, "DisplayPort"),
        18 => (OutputKind.External, "DisplayPort over USB"),
        6 or 11 or 13 or int.MinValue => (OutputKind.Internal, "built in"),
        15 or 16 or 17 => (OutputKind.Virtual, "virtual or wireless"),
        _ => (OutputKind.External, "other"),
    };

    static unsafe string CardName(string gdiName)
    {
        var device = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        for (uint i = 0; PInvoke.EnumDisplayDevices((string?)null, i, ref device, 0); i++)
        {
            if (device.DeviceName.ToString() == gdiName) return device.DeviceString.ToString();
            device.cb = (uint)sizeof(DISPLAY_DEVICEW);
        }
        return "";
    }

    /// <summary>Windows' text and app size for one display, in percent.</summary>
    public static int? Scale(string gdiName) =>
        PInvoke.GetDpiForMonitor(DdcTransport.FindMonitor(gdiName), MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _).Succeeded
            ? (int)Math.Round(dpi * 100 / 96.0) : null;
}
