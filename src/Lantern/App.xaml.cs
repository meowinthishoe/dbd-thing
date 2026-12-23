using System.IO;
using System.Windows;

namespace Lantern;

public partial class App : Application
{
    private Mutex? _single;
    private EventWaitHandle? _show;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Drawn by the processor: a few still pictures need no graphics card, whose driver would take memory in this
        // program and time from the game.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        if (e.Args is ["--selftest", var folder])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await SelfTest.Run(folder) ? 0 : 1);
            return;
        }
        var hidden = e.Args.Contains(Autostart.Hidden);
        _single = new Mutex(true, @"Local\Lantern.Running", out var first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Lantern.Show");
        if (!first)
        {
            if (!hidden) _show.Set();                           // the running one opens its window
            Shutdown();
            return;
        }
        var window = new MainWindow(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lantern"));
        MainWindow = window;
        // one failed click must not end the program in the middle of a match; what went wrong is noted in errors.txt
        DispatcherUnhandledException += (_, x) => { window.Engine.Trace(x.Exception); x.Handled = true; };
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.Reveal), null, Timeout.Infinite, executeOnlyOnce: false);
        if (hidden) window.StartHidden(); else window.Show();
        window.AfterStart();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        (MainWindow as MainWindow)?.LetClose();                 // Windows shuts down: do not hide instead
        base.OnSessionEnding(e);
    }
}
