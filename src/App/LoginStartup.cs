using Microsoft.Win32;

namespace Zhiyu;

internal static class LoginStartup
{
    // Keep the name and command format in sync with installer/Zhiyu.iss.
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "BGD.Zhiyu";
    private static readonly string Command = $"\"{Application.ExecutablePath}\" ";

    private static string Mode(object? value)
    {
        if (value is string text) {
            if (text.Equals(Command + "--login", StringComparison.OrdinalIgnoreCase)) return "window";
            if (text.Equals(Command + "--background", StringComparison.OrdinalIgnoreCase)) return "background";
        }
        return "off";
    }

    public static string Read()
    {
        try {
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            return Mode(key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            // A policy denying access to Run must not break the rest of the dashboard.
            return "off";
        }
    }

    public static void Set(string mode)
    {
        var command = mode switch {
            "off" => null,
            "window" => Command + "--login",
            "background" => Command + "--background",
            _ => throw new ArgumentException("登录启动方式无效")
        };
        if (command?.Length > 260) throw new InvalidOperationException("安装路径过长，无法设置登录启动");
        using var key = command == null ? Registry.CurrentUser.OpenSubKey(Run, true) : Registry.CurrentUser.CreateSubKey(Run);
        if (key == null) return;
        var value = key.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value != null && Mode(value) == "off") {
            if (command == null) return;
            throw new InvalidOperationException("存在指向其他程序或安装目录的同名启动项，未覆盖该设置");
        }
        if (command == null) key.DeleteValue(Name, false);
        else key.SetValue(Name, command, RegistryValueKind.String);
    }
}
