using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace GammaDeck;

public partial class App : Application
{
    private static GammaService? _gamma;
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Elevated helper mode: write the registry value and exit, nothing else.
        if (e.Args.Contains(GammaRange.HelperArg))
        {
            Shutdown(GammaRange.WriteValue() ? 0 : 1);
            return;
        }

        // A second instance would capture an already-modified ramp as "original".
        _singleInstance = new Mutex(true, AppInstance.KernelName("SingleInstance"), out bool first);
        if (!first)
        {
            // Starting the exe again while GammaDeck sits in the tray should bring it up, not do nothing.
            if (!e.Args.Contains(AutoStart.MinimizedArg) && EventWaitHandle.TryOpenExisting(ShowEventName, out var show))
            {
                using (show)
                {
                    AllowSetForegroundWindow(-1); // this process is in the foreground; let the running one take it
                    show.Set();
                }
            }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => RestoreGamma();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreGamma();

        var config = AppConfig.Load();
        Loc.Apply(string.IsNullOrEmpty(config.Language) ? Loc.SystemDefault() : config.Language);

        _gamma = new GammaService();
        var window = new MainWindow(_gamma, config, resume: e.Args.Contains(ResumeArg));
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => window.Dispatcher.BeginInvoke(window.QuickOpen), null, Timeout.Infinite, executeOnlyOnce: false);
        if (!e.Args.Contains(AutoStart.MinimizedArg)) window.Show();
    }

    /// <summary>Passed by the installer after a silent update: put the last profile back.</summary>
    public const string ResumeArg = "--resume";

    private static readonly string ShowEventName = AppInstance.KernelName("Show");
    private EventWaitHandle? _showEvent;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    protected override void OnExit(ExitEventArgs e)
    {
        RestoreGamma();
        base.OnExit(e);
    }

    private static void RestoreGamma()
    {
        try { _gamma?.RestoreAndClose(); }
        catch (Exception) { /* best effort while shutting down */ }
        try { ColorEffect.Reset(); }
        catch (Exception) { /* best effort while shutting down */ }
        try { Ddc.RestoreBlocking(); }
        catch (Exception) { /* monitor may be gone */ }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        RestoreGamma();
        e.Handled = true;
        MessageBox.Show(e.Exception.ToString(), "GammaDeck error", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
