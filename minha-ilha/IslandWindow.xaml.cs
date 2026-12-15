using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using MinhaIlha.Services;

namespace MinhaIlha;

public partial class IslandWindow : Window, IDisposable
{
    private enum Mode { Idle, Music, Player, Nothing }

    // Tamanhos de cada estado (em pixels independentes de escala)
    private static readonly Size IdleSize = new(96, 34);
    private static readonly Size MusicSize = new(84, 36);
    private static readonly Size PlayerSize = new(400, 174);
    private static readonly Size NothingSize = new(220, 52);

    private static readonly Geometry PauseGeometry = Geometry.Parse("M7,5 H11 V19 H7 Z M13,5 H17 V19 H13 Z");
    private static readonly Geometry PlayGeometry = Geometry.Parse("M8,5 V19 L19,12 Z");
    private static readonly Brush EmptyArt = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2E));

    private readonly MediaService _media;
    private readonly DispatcherTimer _openTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _closeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ScaleTransform[] _bars;
    private FullscreenWatcher? _fullscreen;
    private IntPtr _hwnd;
    private Mode? _mode;
    private bool _expanded, _pinned, _barsRunning;

    public IslandWindow()
    {
        InitializeComponent();
        _media = new MediaService(Dispatcher);
        _media.Changed += OnMediaChanged;

        _bars = new[] { Bar1, Bar2, Bar3, Bar4 }.Select(b =>
        {
            var t = new ScaleTransform(1, 0.6);
            b.RenderTransform = t;
            return t;
        }).ToArray();

        Island.SizeChanged += (_, _) => UpdateShape();
        Island.MouseEnter += (_, _) => { _closeTimer.Stop(); if (!_expanded) _openTimer.Start(); };
        Island.MouseLeave += (_, _) => { _openTimer.Stop(); if (_expanded && !_pinned) _closeTimer.Start(); };
        Island.MouseLeftButtonUp += OnIslandClick;

        _openTimer.Tick += (_, _) => { _openTimer.Stop(); _expanded = true; Render(); };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (Island.IsMouseOver || _pinned) return;
            _expanded = false;
            Render();
        };
        _progressTimer.Tick += (_, _) => UpdateProgress();

        PlayButton.Click += async (_, _) => await _media.PlayPauseAsync();
        NextButton.Click += async (_, _) => await _media.NextAsync();
        PrevButton.Click += async (_, _) => await _media.PreviousAsync();

        SourceInitialized += OnSourceInitialized;
        DpiChanged += (_, _) => PlaceAtTop();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.MakeToolWindow(_hwnd);
        PlaceAtTop();
        UpdateShape();
        Render();

        _fullscreen = new FullscreenWatcher(Dispatcher, _hwnd);
        _fullscreen.Changed += ApplyFullscreen;
        ApplyFullscreen();

        _ = _media.InitializeAsync();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PlaceAtTop);

    /// <summary>Centraliza a janela no topo do monitor principal.</summary>
    private void PlaceAtTop()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var b = screen.Bounds;
        Left = b.Left / dpi.DpiScaleX + (b.Width / dpi.DpiScaleX - Width) / 2;
        Top = b.Top / dpi.DpiScaleY;
    }

    private void ApplyFullscreen()
    {
        if (_fullscreen?.IsFullscreen == true)
        {
            // Jogo ou filme em tela cheia: a ilha some por completo.
            _expanded = _pinned = false;
            _openTimer.Stop();
            _closeTimer.Stop();
            Render();
            Hide();
        }
        else
        {
            Show();
            NativeMethods.BringToTop(_hwnd);
        }
    }

    private void OnIslandClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Botões (tocar, pular) tratam o próprio clique e não chegam aqui.
        _openTimer.Stop();
        if (!_expanded)
        {
            _expanded = _pinned = true;
            Render();
        }
        else
        {
            _pinned = !_pinned; // clique de novo: volta a fechar sozinha ao tirar o mouse
        }
    }

    private void OnMediaChanged()
    {
        var s = _media.Current;
        TitleText.Text = s.Title.Length > 0 ? s.Title : "—";
        ArtistText.Text = s.Artist.Length > 0 && s.App.Length > 0 ? $"{s.Artist} · {s.App}" : (s.Artist.Length > 0 ? s.Artist : s.App);
        ArtBox.Background = s.Art is null ? EmptyArt : new ImageBrush(s.Art) { Stretch = Stretch.UniformToFill };
        PlayIcon.Data = s.IsPlaying ? PauseGeometry : PlayGeometry;
        Render();
        UpdateProgress();
    }

    /// <summary>Decide o estado da ilha e anima até ele.</summary>
    private void Render()
    {
        var s = _media.Current;
        var target = _expanded
            ? (s.HasSession ? Mode.Player : Mode.Nothing)
            : (s.IsPlaying ? Mode.Music : Mode.Idle);

        SetBars(target == Mode.Music && s.IsPlaying && IsVisible);
        if (target == Mode.Player && s.IsPlaying) _progressTimer.Start(); else _progressTimer.Stop();
        if (target == _mode) return;
        _mode = target;

        var size = target switch
        {
            Mode.Music => MusicSize,
            Mode.Player => PlayerSize,
            Mode.Nothing => NothingSize,
            _ => IdleSize,
        };
        var glass = target == Mode.Idle;

        Animate(Island, WidthProperty, size.Width, 380, Spring());
        Animate(Island, HeightProperty, size.Height, 380, Spring());
        Animate(GlassLayer, OpacityProperty, glass ? 1 : 0, 200);
        Animate(BlackBody, OpacityProperty, glass ? 0 : 1, 200);
        Animate(CompactMusic, OpacityProperty, target == Mode.Music ? 1 : 0, 150);
        Fade(Player, target == Mode.Player);
        Fade(NothingPlaying, target == Mode.Nothing);
    }

    private static IEasingFunction Spring() => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };

    private static void Animate(UIElement element, DependencyProperty property, double to, int ms, IEasingFunction? ease = null, int delay = 0)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut },
            BeginTime = TimeSpan.FromMilliseconds(delay),
        };
        element.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Mostra com um pequeno atraso (depois que a ilha cresce) ou esconde rápido.</summary>
    private static void Fade(FrameworkElement element, bool show)
    {
        if (show)
        {
            element.Visibility = Visibility.Visible;
            Animate(element, OpacityProperty, 1, 200, delay: 150);
            return;
        }
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(100));
        anim.Completed += (_, _) => { if (element.Opacity == 0) element.Visibility = Visibility.Collapsed; };
        element.BeginAnimation(OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Arredonda os cantos conforme o tamanho atual (pílula pequena ou painel aberto).</summary>
    private void UpdateShape()
    {
        var w = Island.ActualWidth;
        var h = Island.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var r = Math.Min(h / 2, 28);
        var radius = new CornerRadius(r);
        GlassRim.CornerRadius = radius;
        GlassBody.CornerRadius = radius;
        GlassShine.CornerRadius = new CornerRadius(Math.Max(0, r - 2));
        BlackBody.CornerRadius = radius;
        ContentHost.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
    }

    /// <summary>Barrinhas de som: só se mexem enquanto a música toca e a ilha está minimizada.</summary>
    private void SetBars(bool run)
    {
        if (run == _barsRunning) return;
        _barsRunning = run;
        int[] durations = { 420, 300, 520, 360 };
        for (var i = 0; i < _bars.Length; i++)
        {
            if (run)
            {
                var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(durations[i]))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                Timeline.SetDesiredFrameRate(anim, 30); // 30 quadros por segundo bastam e gastam metade
                _bars[i].BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            }
            else
            {
                _bars[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _bars[i].ScaleY = 0.6;
            }
        }
    }

    private void UpdateProgress()
    {
        var s = _media.Current;
        if (s.Duration <= TimeSpan.Zero)
        {
            PositionText.Text = "";
            DurationText.Text = "";
            ProgressFill.Width = 0;
            return;
        }
        var pos = _media.EstimatedPosition;
        PositionText.Text = Format(pos);
        DurationText.Text = Format(s.Duration);
        var ratio = Math.Clamp(pos.TotalSeconds / s.Duration.TotalSeconds, 0, 1);
        ProgressFill.Width = Track.ActualWidth * ratio;
    }

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _openTimer.Stop();
        _closeTimer.Stop();
        _progressTimer.Stop();
        _fullscreen?.Dispose();
    }
}
