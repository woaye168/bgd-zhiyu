using System.IO.MemoryMappedFiles;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Zhiyu;

internal sealed partial class Dashboard
{
    private readonly NotifyIcon tray = new();
    private bool exitRequested;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    internal static void RunDesktop(string root, bool isolated, string? mode)
    {
        var name = @"Local\BGD.Zhiyu.Desktop";
        if (isolated) {
            var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
            name += "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }

        // Publish signals before the mutex: an activation during startup stays pending.
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Exit");
        using var owner = MemoryMappedFile.CreateOrOpen(name + ".Owner", sizeof(int));
        using var pid = owner.CreateViewAccessor(0, sizeof(int));
        using var mutex = new Mutex(false, name, out var first);
        if (!first) {
            if (mode is not ("--background" or "--login")) {
                int id = pid.ReadInt32(0);
                if (id > 0) AllowSetForegroundWindow(id);
                activate.Set();
            }
            return;
        }
        pid.Write(0, Environment.ProcessId);
        using var window = new Dashboard(new Store(root), isolated);
        using var context = new ApplicationContext();
        // Setting MainForm before Run would force it visible, even for a background login.
        _ = window.Handle;
        window.BeginInvoke(() => {
            context.MainForm = window;
            NetworkChange.NetworkAddressChanged += window.NetworkChanged;
            if (mode != "--background") window.Show();
            window.RefreshTray();
            _ = window.RestoreSitesAsync();
        });
        var show = window.Listen(activate, window.OpenDashboard);
        var quit = window.Listen(exit, window.RequestExit);
        try { Application.Run(context); }
        finally {
            show.Unregister(null);
            quit.Unregister(null);
        }
    }

    private RegisteredWaitHandle Listen(WaitHandle signal, Action action) =>
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => {
            try { BeginInvoke(action); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
        }, null, Timeout.Infinite, false);

    private void ConfigureTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开知屿", null, (_, _) => OpenDashboard());
        menu.Items.Add("退出知屿", null, (_, _) => RequestExit());
        tray.ContextMenuStrip = menu;
        tray.Icon = Icon ?? SystemIcons.Application;
        tray.Text = Text;
        tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenDashboard(); };
        VisibleChanged += (_, _) => RefreshTray();
        Disposed += (_, _) => { tray.Dispose(); menu.Dispose(); };
    }

    private void RefreshTray() => tray.Visible = !closing && (preferences.CloseToTray || !Visible);

    private void OpenDashboard()
    {
        if (closing || IsDisposed) return;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void RequestExit()
    {
        if (closing || checkingClose || IsDisposed) return;
        exitRequested = true;
        try { Close(); }
        finally { exitRequested = false; }
    }
}
