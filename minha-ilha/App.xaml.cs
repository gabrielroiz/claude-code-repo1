using System;
using System.Threading;
using System.Windows;
using MinhaIlha.Services;

namespace MinhaIlha;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
    private TrayIcon? _tray;
    private IslandWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Só uma ilha por vez: se já estiver aberta, esta cópia fecha.
        _singleInstance = new Mutex(true, "MinhaIlha.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Erro inesperado", args.Exception);
            args.Handled = true; // a ilha continua aberta mesmo se algo der errado
        };

        _window = new IslandWindow();
        _window.Show();
        _tray = new TrayIcon(Shutdown);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _window?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
