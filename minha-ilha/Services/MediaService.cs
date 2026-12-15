using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace MinhaIlha.Services;

public sealed record MediaState
{
    public bool HasSession { get; init; }
    public bool IsPlaying { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string App { get; init; } = "";
    public ImageSource? Art { get; init; }
    public TimeSpan Duration { get; init; }
    public TimeSpan Position { get; init; }
    public DateTimeOffset PositionAt { get; init; }
}

/// <summary>
/// Lê a música/vídeo tocando pelo mesmo recurso do Windows que mostra o controle de mídia
/// ao apertar as teclas de volume. Funciona com Spotify, YouTube no navegador, VLC etc.
/// O Windows avisa quando algo muda, então não há verificação constante.
/// </summary>
public sealed class MediaService
{
    private readonly Dispatcher _dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _metadataGeneration;

    public MediaState Current { get; private set; } = new();
    public event Action? Changed;

    public MediaService(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => OnUi(Attach);
            _manager.SessionsChanged += (_, _) => OnUi(Attach);
            Attach();
        }
        catch (Exception ex) { Log.Error("Conectar ao controle de mídia do Windows", ex); }
    }

    /// <summary>Posição estimada agora (os apps só informam a posição de vez em quando).</summary>
    public TimeSpan EstimatedPosition
    {
        get
        {
            var s = Current;
            var pos = s.Position;
            if (s.IsPlaying && s.PositionAt != default)
            {
                var elapsed = DateTimeOffset.Now - s.PositionAt;
                if (elapsed > TimeSpan.Zero) pos += elapsed;
            }
            if (s.Duration > TimeSpan.Zero && pos > s.Duration) pos = s.Duration;
            return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
        }
    }

    public Task PlayPauseAsync() => Run(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task NextAsync() => Run(s => s.TrySkipNextAsync().AsTask());
    public Task PreviousAsync() => Run(s => s.TrySkipPreviousAsync().AsTask());

    private async Task Run(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        var session = _session;
        if (session is null) return;
        try { await action(session); }
        catch (Exception ex) { Log.Error("Comando de mídia", ex); }
    }

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);

    private void Attach()
    {
        var next = _manager?.GetCurrentSession();
        if (ReferenceEquals(next, _session) && next is not null) return;

        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelineChanged;
        }

        _session = next;
        if (_session is null)
        {
            Current = new MediaState();
            Changed?.Invoke();
            return;
        }

        _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        _session.TimelinePropertiesChanged += OnTimelineChanged;

        Current = new MediaState { HasSession = true, App = FriendlyAppName(_session.SourceAppUserModelId) };
        RefreshPlayback();
        _ = RefreshMetadataAsync();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e)
        => OnUi(() => { if (ReferenceEquals(s, _session)) _ = RefreshMetadataAsync(); });

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e)
        => OnUi(() => { if (ReferenceEquals(s, _session)) RefreshPlayback(); });

    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e)
        => OnUi(() => { if (ReferenceEquals(s, _session)) RefreshPlayback(); });

    private void RefreshPlayback()
    {
        var session = _session;
        if (session is null) return;
        try
        {
            var info = session.GetPlaybackInfo();
            var t = session.GetTimelineProperties();
            var playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var duration = t.EndTime > t.StartTime ? t.EndTime - t.StartTime : TimeSpan.Zero;
            var position = t.Position - t.StartTime;
            var at = t.LastUpdatedTime;
            // Se a informação de tempo for muito antiga (alguns apps não atualizam), usa "agora".
            if (at == default || DateTimeOffset.Now - at > TimeSpan.FromHours(1)) at = DateTimeOffset.Now;

            Current = Current with
            {
                IsPlaying = playing,
                Duration = duration,
                Position = position,
                PositionAt = at,
            };
            Changed?.Invoke();
        }
        catch (Exception ex) { Log.Error("Ler estado da mídia", ex); }
    }

    private async Task RefreshMetadataAsync()
    {
        var session = _session;
        if (session is null) return;
        var generation = ++_metadataGeneration;
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            ImageSource? art = null;
            if (props.Thumbnail is not null)
            {
                try
                {
                    using var winStream = await props.Thumbnail.OpenReadAsync();
                    if (winStream.Size <= 8 * 1024 * 1024)
                    {
                        using var stream = winStream.AsStreamForRead();
                        using var memory = new MemoryStream();
                        await stream.CopyToAsync(memory);
                        memory.Position = 0;
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.DecodePixelWidth = 112; // a capa aparece com 56 px: não precisa guardar maior
                        image.StreamSource = memory;
                        image.EndInit();
                        image.Freeze();
                        art = image;
                    }
                }
                catch (Exception ex) { Log.Error("Ler capa", ex); }
            }

            if (generation != _metadataGeneration || !ReferenceEquals(session, _session)) return;
            Current = Current with
            {
                Title = string.IsNullOrWhiteSpace(props.Title) ? "Sem título" : props.Title,
                Artist = props.Artist ?? "",
                Art = art,
            };
            Changed?.Invoke();
        }
        catch (Exception ex) { Log.Error("Ler música", ex); }
    }

    private static string FriendlyAppName(string id)
    {
        var lower = id.ToLowerInvariant();
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge")) return "Edge";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("zunemusic") || lower.Contains("media")) return "Media Player";
        var name = id.Split('!')[0];
        name = Path.GetFileNameWithoutExtension(name);
        return name.Length > 0 ? name : "Mídia";
    }
}
