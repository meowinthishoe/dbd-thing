using System.IO;
using System.Windows;

namespace Lantern;

public partial class App : Application
{
    private Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--selftest", var folder])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await SelfTest.Run(folder) ? 0 : 1);
            return;
        }
        _single = new Mutex(true, @"Local\Lantern.Running", out var first);
        if (!first)
        {
            MessageBox.Show("Lantern is already running.", "Lantern");
            Shutdown();
            return;
        }
        var window = new MainWindow(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lantern"));
        MainWindow = window;
        window.Show();
        window.AfterStart();
    }
}
