using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MinhaIlha.Services;

public enum AlertKind { None, Cpu, Ram }

/// <summary>
/// Mede CPU e RAM do computador a cada 2 segundos (duas leituras simples do Windows, custo quase zero).
/// Quando o uso passa do limite por um tempo, dispara UM aviso. Um novo aviso do mesmo tipo
/// só pode acontecer depois que o uso baixar de novo, para não ficar avisando sem parar.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    // CPU 90% por 10 s. RAM 95% por 30 s (seu notebook costuma ficar perto de 90% de RAM).
    public const double CpuLimit = 90, RamLimit = 95;
    public static readonly TimeSpan CpuHold = TimeSpan.FromSeconds(10), RamHold = TimeSpan.FromSeconds(30);
    private const double RearmMargin = 3; // precisa baixar 3 pontos abaixo do limite para poder avisar de novo

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ulong _lastIdle, _lastTotal;
    private DateTime? _cpuHighSince, _ramHighSince;
    private bool _cpuArmed = true, _ramArmed = true;

    public double Cpu { get; private set; }
    public double Ram { get; private set; }

    public event Action? Updated;
    /// <summary>Uso passou do limite: tipo e valor no momento.</summary>
    public event Action<AlertKind, double>? AlertRaised;

    public SystemMonitor()
    {
        _timer.Tick += (_, _) => Sample();
        Sample();
        _timer.Start();
    }

    private void Sample()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var idleTicks = idle.Value;
            var total = kernel.Value + user.Value; // o tempo "kernel" já inclui o tempo ocioso
            if (_lastTotal != 0 && total > _lastTotal)
                Cpu = Math.Clamp(100.0 * (1 - (double)(idleTicks - _lastIdle) / (total - _lastTotal)), 0, 100);
            _lastIdle = idleTicks;
            _lastTotal = total;
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory)) Ram = memory.MemoryLoad;

        Check(AlertKind.Cpu, Cpu, CpuLimit, CpuHold, ref _cpuHighSince, ref _cpuArmed);
        Check(AlertKind.Ram, Ram, RamLimit, RamHold, ref _ramHighSince, ref _ramArmed);
        Updated?.Invoke();
    }

    private void Check(AlertKind kind, double value, double limit, TimeSpan hold, ref DateTime? highSince, ref bool armed)
    {
        var now = DateTime.Now;
        if (value < limit - RearmMargin) armed = true;
        highSince = value >= limit ? highSince ?? now : null;
        if (!armed || highSince is not { } since || now - since < hold) return;
        armed = false;
        AlertRaised?.Invoke(kind, value);
    }

    public void Dispose() => _timer.Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
