using Microsoft.Win32;

namespace Lantern;

/// <summary>
/// Start with Windows, only when switched on in the settings: the ordinary entry for this Windows user, which is also
/// listed under Startup apps in the Task Manager. Setup removes it when Lantern is uninstalled.
/// </summary>
internal static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string Hidden = "--tray";

    public static (bool On, bool Hidden) Read(string name = "Lantern")
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        var value = key?.GetValue(name) as string;
        return (value is not null, value?.EndsWith(Hidden, StringComparison.Ordinal) == true);
    }

    public static void Write(bool on, bool hidden, string name = "Lantern")
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        if (on) key.SetValue(name, $"\"{Environment.ProcessPath}\"" + (hidden ? " " + Hidden : ""));
        else key.DeleteValue(name, throwOnMissingValue: false);
    }
}
