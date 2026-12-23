using Microsoft.Win32;

namespace XrayDesktop.Windows;

// "Start with Windows" for this user only, through the Run key that Windows shows
// under Settings > Apps > Startup. The registry is the only record of the choice.
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = "XrayDesktop";

    internal static string Command(string executable) => $"\"{executable}\" {Bootstrap.BackgroundArgument}";

    internal static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    internal static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command(Executable));
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    // The app is portable: when its folder moved, the entry points at nothing and
    // must follow. An entry of another copy that still exists is left alone.
    internal static void FollowMove()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is string command && !File.Exists(Target(command))) key.SetValue(ValueName, Command(Executable));
    }

    // The program inside a command written by Command.
    internal static string Target(string command) => command.Split('"') is [_, var path, ..] ? path : command;

    private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("The app cannot find its own file.");
}
