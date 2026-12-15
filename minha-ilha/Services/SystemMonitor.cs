using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MinhaIlha.Services;

public enum AlertKind { None, Cpu, Ram }

public sealed record ProcessUsage(string Name, double Percent);

/// <summary>
/// Mede CPU e RAM do computador a cada 2 segundos (duas leituras simples do Windows, custo quase zero).
/// Só quando o uso fica alto por um tempo é que a ilha descobre QUAIS programas estão pesando.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    // Limites combinados: CPU 90% por 10 s. RAM 95% por 30 s (seu notebook costuma ficar perto de 90% de RAM,
    // então 90% faria o alerta aparecer o tempo todo).
    private const double CpuLimit = 90, RamLimit = 95;
    private static readonly TimeSpan CpuHold = TimeSpan.FromSeconds(10), RamHold = TimeSpan.FromSeconds(30);
    private const double ClearMargin = 10; // só some quando baixar 10 pontos (evita piscar)

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ulong _lastIdle, _lastTotal;
    private DateTime? _cpuHighSince, _ramHighSince, _lowSince;
    private DateTime _silencedUntil;
    private bool _loadingTop;

    public double Cpu { get; private set; }
    public double Ram { get; private set; }
    public AlertKind Alert { get; private set; }
    public IReadOnlyList<ProcessUsage> Top { get; private set; } = Array.Empty<ProcessUsage>();

    public event Action? Updated;
    public event Action? AlertChanged;

    public SystemMonitor()
    {
        _timer.Tick += (_, _) => Sample();
        Sample();
        _timer.Start();
    }

    public void Silence(TimeSpan duration)
    {
        _silencedUntil = DateTime.Now + duration;
        SetAlert(AlertKind.None);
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

        UpdateAlert();
        Updated?.Invoke();
    }

    private void UpdateAlert()
    {
        var now = DateTime.Now;
        _cpuHighSince = Cpu >= CpuLimit ? _cpuHighSince ?? now : null;
        _ramHighSince = Ram >= RamLimit ? _ramHighSince ?? now : null;

        if (now < _silencedUntil) return;

        if (Alert == AlertKind.None)
        {
            if (_cpuHighSince is { } c && now - c >= CpuHold) SetAlert(AlertKind.Cpu);
            else if (_ramHighSince is { } r && now - r >= RamHold) SetAlert(AlertKind.Ram);
            return;
        }

        var value = Alert == AlertKind.Cpu ? Cpu : Ram;
        var limit = Alert == AlertKind.Cpu ? CpuLimit : RamLimit;
        if (value < limit - ClearMargin)
        {
            _lowSince ??= now;
            if (now - _lowSince >= TimeSpan.FromSeconds(6)) SetAlert(AlertKind.None);
        }
        else
        {
            _lowSince = null;
            RefreshTop(); // atualiza a lista enquanto o alerta está ativo
        }
    }

    private void SetAlert(AlertKind kind)
    {
        _lowSince = null;
        if (kind == Alert) return;
        Alert = kind;
        if (kind == AlertKind.None) Top = Array.Empty<ProcessUsage>();
        else RefreshTop();
        AlertChanged?.Invoke();
    }

    /// <summary>Descobre os 3 programas que mais pesam (em segundo plano, sem travar a ilha).</summary>
    private async void RefreshTop()
    {
        if (_loadingTop) return;
        _loadingTop = true;
        var kind = Alert;
        try
        {
            var top = await Task.Run(() => kind == AlertKind.Cpu ? TopByCpu() : TopByRam());
            if (Alert == kind)
            {
                Top = top;
                Updated?.Invoke();
            }
        }
        catch (Exception ex) { Log.Error("Listar programas pesados", ex); }
        finally { _loadingTop = false; }
    }

    private static List<ProcessUsage> TopByCpu()
    {
        var first = ReadCpuTimes();
        var started = Stopwatch.StartNew();
        System.Threading.Thread.Sleep(700);
        var second = ReadCpuTimes();
        var elapsed = started.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

        var usage = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, (name, time)) in second)
        {
            if (!first.TryGetValue(pid, out var before)) continue;
            var delta = (time - before.Time).TotalMilliseconds;
            if (delta <= 0) continue;
            usage[name] = usage.GetValueOrDefault(name) + delta / elapsed * 100;
        }
        return usage.OrderByDescending(p => p.Value).Take(3)
            .Select(p => new ProcessUsage(FriendlyName(p.Key), Math.Min(100, p.Value))).ToList();
    }

    private static Dictionary<int, (string Name, TimeSpan Time)> ReadCpuTimes()
    {
        var result = new Dictionary<int, (string, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.Id != 0) result[p.Id] = (p.ProcessName, p.TotalProcessorTime); }
            catch { /* processos do sistema não deixam ler: ignora */ }
            finally { p.Dispose(); }
        }
        return result;
    }

    private static List<ProcessUsage> TopByRam()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);
        var total = (double)Math.Max(1, memory.TotalPhysical);

        var usage = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { usage[p.ProcessName] = usage.GetValueOrDefault(p.ProcessName) + p.WorkingSet64; }
            catch { }
            finally { p.Dispose(); }
        }
        return usage.OrderByDescending(p => p.Value).Take(3)
            .Select(p => new ProcessUsage(FriendlyName(p.Key), p.Value / total * 100)).ToList();
    }

    /// <summary>Nome amigável (ex.: "chrome" vira "Google Chrome").</summary>
    private static string FriendlyName(string processName)
    {
        try
        {
            var p = Process.GetProcessesByName(processName).FirstOrDefault();
            var description = p?.MainModule?.FileVersionInfo.FileDescription;
            foreach (var each in Process.GetProcessesByName(processName)) each.Dispose();
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        catch { }
        return processName.Length > 0 ? char.ToUpper(processName[0]) + processName[1..] : processName;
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
