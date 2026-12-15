using System;
using System.Windows.Threading;

namespace MinhaIlha.Services;

/// <summary>
/// Descobre quando um jogo, filme ou qualquer janela ocupa o monitor principal inteiro.
/// Não fica checando o tempo todo: o Windows avisa quando a janela da frente muda
/// ou muda de tamanho, e só aí a conta é feita.
/// </summary>
internal sealed class FullscreenWatcher : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectLocationChange = 0x800B;
    private const int ObjIdWindow = 0;

    private readonly Dispatcher _dispatcher;
    private readonly IntPtr _ownWindow;
    private readonly NativeMethods.WinEventProc _callback; // mantido vivo enquanto o gancho existir
    private readonly IntPtr _foregroundHook, _locationHook;
    private bool _queued, _disposed;

    public bool IsFullscreen { get; private set; }
    public event Action? Changed;

    public FullscreenWatcher(Dispatcher dispatcher, IntPtr ownWindow)
    {
        _dispatcher = dispatcher;
        _ownWindow = ownWindow;
        _callback = OnWinEvent;
        _foregroundHook = NativeMethods.SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _callback, 0, 0, 0);
        _locationHook = NativeMethods.SetWinEventHook(EventObjectLocationChange, EventObjectLocationChange, IntPtr.Zero, _callback, 0, 0, 0);
        Check();
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed) return;
        if (eventType == EventObjectLocationChange)
        {
            // Ignora o cursor, controles internos e janelas que não estão na frente.
            if (idObject != ObjIdWindow || idChild != 0 || hwnd == _ownWindow) return;
            if (hwnd != NativeMethods.GetForegroundWindow()) return;
        }
        if (_queued) return;
        _queued = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _queued = false;
            if (!_disposed) Check();
        }));
    }

    private void Check()
    {
        var now = ForegroundCoversPrimaryMonitor() || NativeMethods.ShellSaysFullscreen();
        if (now == IsFullscreen) return;
        IsFullscreen = now;
        Changed?.Invoke();
    }

    private bool ForegroundCoversPrimaryMonitor()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == _ownWindow) return false;
        if (hwnd == NativeMethods.GetShellWindow() || hwnd == NativeMethods.GetDesktopWindow()) return false;
        var cls = NativeMethods.ClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false; // área de trabalho e barra de tarefas

        if (!NativeMethods.GetWindowRect(hwnd, out var r)) return false;
        var monitor = NativeMethods.MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new NativeMethods.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return false;
        if ((info.Flags & 1) == 0) return false; // só importa o monitor principal, onde a ilha fica

        var m = info.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_foregroundHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_foregroundHook);
        if (_locationHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_locationHook);
    }
}
