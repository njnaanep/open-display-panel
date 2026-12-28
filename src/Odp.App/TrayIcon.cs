using System.Runtime.InteropServices;
using Microsoft.Win32;
using Odp.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Odp.App;

/// <summary>
/// The icon beside the clock with its menu. Uses the flyout's window, which also receives the broadcasts about
/// display changes, sleep and a restarted taskbar. A message-only window would not get those.
/// </summary>
sealed unsafe class TrayIcon : IDisposable
{
    const uint Callback = PInvoke.WM_APP + 1, IconId = 1, KeySelect = PInvoke.NIN_SELECT | 1;
    const nuint OpenItem = 1, ExitItem = 2;
    const string Tip = "Quick display controls";

    readonly HWND _window;
    readonly SUBCLASSPROC _onMessage; // kept here so that it is not collected
    readonly uint _taskbarCreated;
    HICON _icon;

    public bool IsShown { get; private set; }
    public event Action? Clicked, OpenChosen, ExitChosen, DisplaysChanged, WokeUp;

    public TrayIcon(nint window)
    {
        _window = (HWND)window;
        _onMessage = OnMessage;
        _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
        PInvoke.SetWindowSubclass(_window, _onMessage, 1, 0);
        Add();
    }

    NOTIFYICONDATAW Data(NOTIFY_ICON_DATA_FLAGS flags)
    {
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _window, uID = IconId, uFlags = flags, uCallbackMessage = Callback, hIcon = _icon };
        data.szTip = Tip;
        return data;
    }

    void Add()
    {
        LoadIcon();
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP);
        IsShown = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, data);
        if (!IsShown) { Log.Write("tray icon could not be added"); return; }
        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, data);
    }

    void LoadIcon()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        bool light = key?.GetValue("SystemUsesLightTheme") is 1;
        string file = Path.Combine(AppContext.BaseDirectory, "Assets", light ? "tray-on-light.ico" : "tray-on-dark.ico");
        uint dpi = PInvoke.GetDpiForWindow(_window);
        int size = PInvoke.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi == 0 ? 96 : dpi);
        var old = _icon;
        fixed (char* name = file)
            _icon = (HICON)(nint)PInvoke.LoadImage(default, name, GDI_IMAGE_TYPE.IMAGE_ICON, size, size, IMAGE_FLAGS.LR_LOADFROMFILE).Value;
        if (!old.IsNull) PInvoke.DestroyIcon(old);
    }

    public void Focus()
    {
        if (IsShown) PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETFOCUS, Data(0));
    }

    LRESULT OnMessage(HWND window, uint message, WPARAM w, LPARAM l, nuint id, nuint data)
    {
        if (message == Callback)
        {
            switch ((uint)(l.Value & 0xFFFF))
            {
                case PInvoke.NIN_SELECT or KeySelect: Clicked?.Invoke(); break;
                case PInvoke.WM_CONTEXTMENU: ShowMenu((short)(w.Value & 0xFFFF), (short)((w.Value >> 16) & 0xFFFF)); break;
            }
            return default;
        }
        if (message == _taskbarCreated) Add();
        else if (message == PInvoke.WM_DISPLAYCHANGE) DisplaysChanged?.Invoke();
        else if (message == PInvoke.WM_POWERBROADCAST && w.Value == PInvoke.PBT_APMRESUMEAUTOMATIC) WokeUp?.Invoke();
        else if (message == PInvoke.WM_SETTINGCHANGE && l.Value != 0 && Marshal.PtrToStringUni(l.Value) == "ImmersiveColorSet" && IsShown)
        {
            LoadIcon();
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, Data(NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP));
        }
        return PInvoke.DefSubclassProc(window, message, w, l);
    }

    void ShowMenu(int x, int y)
    {
        var menu = PInvoke.CreatePopupMenu();
        try
        {
            fixed (char* open = "Open Display Panel", exit = "Exit")
            {
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, OpenItem, open);
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, ExitItem, exit);
            }
            PInvoke.SetMenuDefaultItem(menu, (uint)OpenItem, 0);
            PInvoke.SetForegroundWindow(_window); // otherwise a click elsewhere would not close the menu
            const uint flags = (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON);
            int chosen = PInvoke.TrackPopupMenuEx(menu, flags, x, y, _window, null).Value;
            if (chosen == (int)OpenItem) OpenChosen?.Invoke();
            else if (chosen == (int)ExitItem) ExitChosen?.Invoke();
            else Focus();
        }
        finally { PInvoke.DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (IsShown) PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, Data(0));
        IsShown = false;
        PInvoke.RemoveWindowSubclass(_window, _onMessage, 1);
        if (!_icon.IsNull) PInvoke.DestroyIcon(_icon);
        _icon = default;
    }
}
