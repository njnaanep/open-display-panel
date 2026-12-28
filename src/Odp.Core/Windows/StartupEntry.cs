using Microsoft.Win32;

namespace Odp.Core.Windows;

/// <summary>"Start with Windows". The registry is the only record, so the switch always shows the real state.</summary>
public sealed class StartupEntry(string executable, string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    const string ValueName = "OpenDisplayPanel";
    const int MaxCommand = 260; // Windows' documented limit

    string Command => $"\"{executable}\" --tray";

    /// <summary>True only if the entry starts this copy of the app.</summary>
    public bool IsOn
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(keyPath);
                return key?.GetValue(ValueName) is string s && string.Equals(s, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    public bool Set(bool on)
    {
        try
        {
            if (on && Command.Length > MaxCommand) return false;
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (on) key.SetValue(ValueName, Command); else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Error("startup entry", e); }
        return IsOn == on;
    }
}
