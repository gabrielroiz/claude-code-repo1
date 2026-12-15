using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MinhaIlha.Services;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Saída de áudio (fone, caixa de som) e microfone.
/// O Windows avisa quando o dispositivo padrão ou o mudo mudam, então nada é verificado o tempo todo.
/// </summary>
public sealed class AudioService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly IMMDeviceEnumerator? _enumerator;
    private readonly DeviceNotifications? _notifications;
    private readonly MuteNotifications _muteCallback;
    private readonly VolumeNotifications _volumeCallback;
    private IAudioEndpointVolume? _micVolume;
    private IAudioEndpointVolume? _outputVolume;
    private Guid _context = Guid.NewGuid();

    public string OutputName { get; private set; } = "Sem saída de áudio";
    public string? OutputId { get; private set; }
    public bool HasMicrophone => _micVolume is not null;
    public bool MicMuted { get; private set; }
    public string MicName { get; private set; } = "";
    /// <summary>Volume geral do Windows, de 0 a 1.</summary>
    public double Volume { get; private set; }
    public bool VolumeMuted { get; private set; }

    /// <summary>Fone de ouvido/headset (pelo nome do dispositivo); senão é tratado como alto-falante.</summary>
    public bool OutputIsHeadphones
    {
        get
        {
            var n = OutputName.ToLowerInvariant();
            foreach (var word in new[] { "fone", "headphone", "headset", "earphone", "earbud", "buds", "airpods", "auricular", "auscult" })
                if (n.Contains(word)) return true;
            return false;
        }
    }

    /// <summary>A saída padrão mudou (pela ilha, pelo Windows ou ao conectar um fone).</summary>
    public event Action? OutputChanged;
    public event Action? MicChanged;
    public event Action? VolumeChanged;

    public AudioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _muteCallback = new MuteNotifications(this);
        _volumeCallback = new VolumeNotifications(this);
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _notifications = new DeviceNotifications(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
        }
        catch (Exception ex) { Log.Error("Iniciar áudio", ex); }
        RefreshOutput();
        AttachMicrophone();
    }

    // ---------- Saída ----------

    public List<AudioDevice> GetOutputs()
    {
        var list = new List<AudioDevice>();
        if (_enumerator is null) return list;
        try
        {
            if (_enumerator.EnumAudioEndpoints(EDataFlow.Render, CoreAudioNative.DeviceStateActive, out var devices) != 0) return list;
            devices.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                if (devices.Item(i, out var device) != 0) continue;
                var id = CoreAudioNative.GetId(device);
                if (id is null) continue;
                list.Add(new AudioDevice(id, CoreAudioNative.GetName(device), id == OutputId));
            }
        }
        catch (Exception ex) { Log.Error("Listar saídas de áudio", ex); }
        return list;
    }

    public void SetOutput(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            policy.SetDefaultEndpoint(id, ERole.Console);
            policy.SetDefaultEndpoint(id, ERole.Multimedia);
            policy.SetDefaultEndpoint(id, ERole.Communications);
        }
        catch (Exception ex) { Log.Error("Trocar saída de áudio", ex); }
    }

    private void RefreshOutput()
    {
        if (_enumerator is null) return;
        try
        {
            DetachOutputVolume();
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device) == 0)
            {
                OutputId = CoreAudioNative.GetId(device);
                OutputName = CoreAudioNative.GetName(device);
                _outputVolume = ActivateVolume(device);
                _outputVolume?.RegisterControlChangeNotify(_volumeCallback);
            }
            else
            {
                OutputId = null;
                OutputName = "Sem saída de áudio";
            }
        }
        catch (Exception ex) { Log.Error("Ler saída de áudio", ex); }
        ReadVolume();
    }

    // ---------- Volume geral ----------

    public void SetVolume(double value)
    {
        if (_outputVolume is null) return;
        value = Math.Clamp(value, 0, 1);
        try
        {
            _outputVolume.SetMasterVolumeLevelScalar((float)value, ref _context);
            if (VolumeMuted && value > 0) _outputVolume.SetMute(false, ref _context); // mexeu no volume: tira do mudo
        }
        catch (Exception ex) { Log.Error("Mudar volume", ex); }
        ReadVolume();
    }

    private void ReadVolume()
    {
        double volume = 0;
        var muted = false;
        try
        {
            if (_outputVolume is not null)
            {
                _outputVolume.GetMasterVolumeLevelScalar(out var level);
                _outputVolume.GetMute(out muted);
                volume = level;
            }
        }
        catch (Exception ex) { Log.Error("Ler volume", ex); }
        if (Math.Abs(volume - Volume) < 0.001 && muted == VolumeMuted) return;
        Volume = volume;
        VolumeMuted = muted;
        VolumeChanged?.Invoke();
    }

    private void DetachOutputVolume()
    {
        if (_outputVolume is null) return;
        try { _outputVolume.UnregisterControlChangeNotify(_volumeCallback); } catch { }
        Marshal.ReleaseComObject(_outputVolume);
        _outputVolume = null;
    }

    // ---------- Microfone ----------

    /// <summary>Muta ou desmuta o microfone padrão no Windows (vale para todos os programas).</summary>
    public void ToggleMic()
    {
        if (_micVolume is null || _enumerator is null) return;
        var mute = !MicMuted;
        try
        {
            _micVolume.SetMute(mute, ref _context);
            // Se o microfone de chamadas for outro, muta ele também.
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Communications, out var comm) == 0 &&
                ActivateVolume(comm) is { } commVolume)
            {
                commVolume.SetMute(mute, ref _context);
                Marshal.ReleaseComObject(commVolume);
            }
        }
        catch (Exception ex) { Log.Error("Mutar microfone", ex); }
        ReadMicMute();
    }

    private void AttachMicrophone()
    {
        if (_micVolume is not null)
        {
            try { _micVolume.UnregisterControlChangeNotify(_muteCallback); } catch { }
            Marshal.ReleaseComObject(_micVolume);
            _micVolume = null;
        }
        if (_enumerator is null) return;
        try
        {
            MicName = "";
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out var mic) == 0)
            {
                MicName = CoreAudioNative.GetName(mic);
                _micVolume = ActivateVolume(mic);
                _micVolume?.RegisterControlChangeNotify(_muteCallback);
            }
        }
        catch (Exception ex) { Log.Error("Conectar microfone", ex); }
        ReadMicMute();
    }

    private void ReadMicMute()
    {
        var muted = false;
        try { if (_micVolume is not null) _micVolume.GetMute(out muted); }
        catch (Exception ex) { Log.Error("Ler mudo do microfone", ex); }
        if (muted == MicMuted) return;
        MicMuted = muted;
        MicChanged?.Invoke();
    }

    private static IAudioEndpointVolume? ActivateVolume(IMMDevice device)
    {
        var iid = CoreAudioNative.EndpointVolumeId;
        return device.Activate(ref iid, CoreAudioNative.ClsCtxAll, IntPtr.Zero, out var instance) == 0
            ? instance as IAudioEndpointVolume
            : null;
    }

    // ---------- Avisos do Windows (chegam em outra thread: repassa para a tela) ----------

    private void OnDefaultChanged(EDataFlow flow, ERole role)
    {
        if (flow == EDataFlow.Render && role == ERole.Multimedia)
            _dispatcher.BeginInvoke(() =>
            {
                var before = OutputId;
                RefreshOutput();
                if (OutputId != before) OutputChanged?.Invoke();
            });
        else if (flow == EDataFlow.Capture && role == ERole.Console)
            _dispatcher.BeginInvoke(() => { AttachMicrophone(); MicChanged?.Invoke(); });
    }

    private sealed class DeviceNotifications : IMMNotificationClient
    {
        private readonly AudioService _owner;
        public DeviceNotifications(AudioService owner) => _owner = owner;
        public int OnDeviceStateChanged(string id, int state) => 0;
        public int OnDeviceAdded(string id) => 0;
        public int OnDeviceRemoved(string id) => 0;
        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id) { _owner.OnDefaultChanged(flow, role); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
    }

    private sealed class MuteNotifications : IAudioEndpointVolumeCallback
    {
        private readonly AudioService _owner;
        public MuteNotifications(AudioService owner) => _owner = owner;
        public int OnNotify(IntPtr data)
        {
            _owner._dispatcher.BeginInvoke(_owner.ReadMicMute);
            return 0;
        }
    }

    private sealed class VolumeNotifications : IAudioEndpointVolumeCallback
    {
        private readonly AudioService _owner;
        public VolumeNotifications(AudioService owner) => _owner = owner;
        public int OnNotify(IntPtr data)
        {
            _owner._dispatcher.BeginInvoke(_owner.ReadVolume);
            return 0;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_outputVolume is not null) _outputVolume.UnregisterControlChangeNotify(_volumeCallback);
            if (_micVolume is not null) _micVolume.UnregisterControlChangeNotify(_muteCallback);
            if (_enumerator is not null && _notifications is not null) _enumerator.UnregisterEndpointNotificationCallback(_notifications);
        }
        catch { }
    }
}
