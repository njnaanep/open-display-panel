using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Odp.Core.Windows;

/// <summary>Talks to one monitor through the Windows monitor functions (DDC/CI). Opens on the first call, on the worker thread.</summary>
public sealed unsafe class DdcTransport(string gdiName) : IMonitorTransport
{
    /// <summary>
    /// The only codes this class ever writes. Codes that could disable the monitor's menu or buttons (CA), turn it off (D6),
    /// or reset parts of it (05, 08) are not here, so a mistake elsewhere cannot send them.
    /// </summary>
    static readonly byte[] Writable = [0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x60, 0x62, 0x6C, 0x6E, 0x70, 0x87, 0xDC, 0x04];

    const uint MainDisplayFlag = 1; // MONITORINFOF_PRIMARY
    PHYSICAL_MONITOR[]? _monitors;
    bool _closed;

    /// <summary>Opens the monitor. The first handle Windows gives out is 0, so its value never tells whether it is valid.</summary>
    bool Open(out HANDLE handle)
    {
        handle = default;
        if (_monitors is null && !_closed) _monitors = OpenOnly(gdiName);
        if (_monitors is null) return false;
        handle = _monitors[0].hPhysicalMonitor;
        return true;
    }

    static PHYSICAL_MONITOR[]? OpenOnly(string gdiName)
    {
        if (FindMonitor(gdiName) is not { IsNull: false } monitor) return null;
        // More than one physical monitor behind one Windows display: the app cannot tell which would answer.
        if (!PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count != 1) return null;
        var found = new PHYSICAL_MONITOR[1];
        fixed (PHYSICAL_MONITOR* p = found)
            if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(monitor, 1, p)) return null;
        return found;
    }

    public VcpReply Read(byte code)
    {
        if (!Open(out var handle)) return new(VcpStatus.Failed, 0, 0, 0);
        uint current = 0, maximum = 0;
        return PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, code, null, &current, &maximum) != 0
            ? new(VcpStatus.Ok, (int)current, (int)maximum, 0)
            : new(VcpStatus.Failed, 0, 0, Marshal.GetLastPInvokeError());
    }

    public VcpStatus Write(byte code, int value)
    {
        if (!Writable.Contains(code) || value is < 0 or > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(code));
        return Open(out var handle) && PInvoke.SetVCPFeature(handle, code, (uint)value) != 0 ? VcpStatus.Ok : VcpStatus.Failed;
    }

    public string? ReadCapabilities()
    {
        uint length = 0;
        if (!Open(out var handle) || PInvoke.GetCapabilitiesStringLength(handle, &length) == 0 || length is 0 or > 65536) return null;
        var buffer = new byte[length];
        fixed (byte* p = buffer)
            if (PInvoke.CapabilitiesRequestAndCapabilitiesReply(handle, p, length) == 0) return null;
        return System.Text.Encoding.ASCII.GetString(buffer).TrimEnd('\0');
    }

    public void Dispose()
    {
        _closed = true;
        if (_monitors is not null) PInvoke.DestroyPhysicalMonitor(_monitors[0].hPhysicalMonitor);
        _monitors = null;
    }

    internal static HMONITOR FindMonitor(string gdiName) => All().FirstOrDefault(m => m.GdiName == gdiName).Handle;

    internal static List<(HMONITOR Handle, string GdiName, bool IsMain)> All()
    {
        var found = new List<(HMONITOR, string, bool)>();
        PInvoke.EnumDisplayMonitors(default, null, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEXW();
            info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
            if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info))
                found.Add((monitor, info.szDevice.ToString(), (info.monitorInfo.dwFlags & MainDisplayFlag) != 0));
            return true;
        }, 0);
        return found;
    }

    internal static int PhysicalCount(HMONITOR monitor) =>
        PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) ? (int)count : 0;
}
