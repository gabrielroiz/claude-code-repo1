using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using MinhaIlha.Services;

namespace MinhaIlha;

public partial class IslandWindow : Window, IDisposable
{
    private enum Mode { Idle, Music, Toast, Expanded }

    // Tamanhos de cada estado (em pixels independentes de escala)
    private static readonly Size IdleSize = new(96, 34);
    private static readonly Size MusicSize = new(84, 36);
    private static readonly Size ToastSize = new(196, 44);
    private static readonly Size ExpandedSize = new(612, 174);

    private static readonly Geometry PauseGeometry = Geometry.Parse("M7,5 H11 V19 H7 Z M13,5 H17 V19 H13 Z");
    private static readonly Geometry PlayGeometry = Geometry.Parse("M8,5 V19 L19,12 Z");
    private static readonly Brush EmptyArt = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2E));

    private readonly MediaService _media;
    private readonly ShelfService _shelf = new();
    private readonly DispatcherTimer _openTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _cleanupTimer = new() { Interval = TimeSpan.FromMinutes(10) };
    private readonly ScaleTransform[] _bars;
    private FullscreenWatcher? _fullscreen;
    private ScreenshotWatcher? _screenshots;
    private IntPtr _hwnd;
    private Mode? _mode;
    private bool _expanded, _pinned, _toast, _barsRunning, _draggingOut;
    private Point _dragStart;
    private ShelfItem? _pressedItem;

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

        _shelf.Load();
        ShelfList.ItemsSource = _shelf.Items;
        _shelf.Items.CollectionChanged += (_, _) => UpdateShelfEmpty();
        UpdateShelfEmpty();

        Island.SizeChanged += (_, _) => UpdateShape();
        Island.MouseEnter += (_, _) => { if (!_expanded) _openTimer.Start(); };
        Island.MouseLeave += (_, _) => { _openTimer.Stop(); CollapseUnlessPinned(); };
        Island.MouseLeftButtonUp += OnIslandClick;
        Island.DragEnter += OnDragOver;
        Island.DragOver += OnDragOver;
        Island.DragLeave += OnDragLeave;
        Island.Drop += OnDrop;

        _openTimer.Tick += (_, _) => { _openTimer.Stop(); _expanded = true; Render(); };
        _progressTimer.Tick += (_, _) => UpdateProgress();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast = false; Render(); };
        _cleanupTimer.Tick += (_, _) => _shelf.CleanUp();
        _cleanupTimer.Start();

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

        _screenshots = new ScreenshotWatcher(Dispatcher, _hwnd);
        _screenshots.FileCaptured += path => { if (_shelf.AddPrintFile(path)) ShowPrintToast(); };
        _screenshots.ImageCaptured += image => { if (_shelf.AddPrintImage(image)) ShowPrintToast(); };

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
            Render();
            Hide();
        }
        else
        {
            Show();
            NativeMethods.BringToTop(_hwnd);
            Render();
        }
    }

    // ---------- Abrir e fechar ----------

    private void OnIslandClick(object sender, MouseButtonEventArgs e)
    {
        // Botões e itens da estante tratam o próprio clique e não chegam aqui.
        _openTimer.Stop();
        if (!_expanded)
        {
            _expanded = _pinned = true;
            Render();
        }
        else
        {
            _pinned = !_pinned; // clique de novo: volta a fechar ao tirar o mouse
        }
    }

    /// <summary>Fecha na hora em que o mouse sai (a não ser que esteja fixada com um clique).</summary>
    private void CollapseUnlessPinned()
    {
        if (_pinned || _draggingOut || !_expanded) return;
        _expanded = false;
        Render();
    }

    /// <summary>Depois de arrastar, o WPF pode não perceber que o mouse saiu: confere a posição real.</summary>
    private void CollapseIfCursorAway()
    {
        if (!IsVisible || Island.ActualWidth <= 0) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        var topLeft = Island.PointToScreen(new Point(0, 0));
        var bottomRight = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
        var over = cursor.X >= topLeft.X && cursor.X <= bottomRight.X && cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y;
        if (!over) CollapseUnlessPinned();
    }

    // ---------- Música ----------

    private void OnMediaChanged()
    {
        var s = _media.Current;
        TitleText.Text = s.Title.Length > 0 ? s.Title : "—";
        ArtistText.Text = s.Artist.Length > 0 && s.App.Length > 0 ? $"{s.Artist} · {s.App}" : (s.Artist.Length > 0 ? s.Artist : s.App);
        ArtBox.Background = s.Art is null ? EmptyArt : new ImageBrush(s.Art) { Stretch = Stretch.UniformToFill };
        PlayIcon.Data = s.IsPlaying ? PauseGeometry : PlayGeometry;
        Player.Visibility = s.HasSession ? Visibility.Visible : Visibility.Collapsed;
        NothingPlaying.Visibility = s.HasSession ? Visibility.Collapsed : Visibility.Visible;
        Render();
        UpdateProgress();
    }

    // ---------- Estante ----------

    private void UpdateShelfEmpty()
        => ShelfEmpty.Visibility = _shelf.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPrintToast()
    {
        var count = _shelf.Items.Count;
        ToastDetail.Text = count == 1 ? "Estante · 1 item" : $"Estante · {count} itens";
        _toast = true;
        _toastTimer.Stop();
        _toastTimer.Start();
        Render();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (!files) return;
        DropOverlay.Visibility = Visibility.Visible;
        if (!_expanded) { _expanded = true; Render(); }
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // DragLeave também dispara ao passar de um elemento interno para outro: confere depois.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (Island.IsMouseOver) return;
            DropOverlay.Visibility = Visibility.Collapsed;
            CollapseIfCursorAway();
        }));
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (_draggingOut) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) _shelf.Add(paths);
        e.Handled = true;
        ScheduleCursorCheck();
    }

    private void ShelfItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ShelfItem item }) return;
        if (e.ClickCount == 2)
        {
            Open(item);
            _pressedItem = null;
        }
        else
        {
            _pressedItem = item;
            _dragStart = e.GetPosition(this);
        }
        e.Handled = true;
    }

    private void ShelfItem_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _pressedItem = null;
        e.Handled = true; // não fixa/solta a ilha ao clicar num item
    }

    private void ShelfItem_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedItem is not { } item || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _pressedItem = null;
        _draggingOut = true;
        DragDropEffects result;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
            result = DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Link);
        }
        catch (Exception ex)
        {
            Log.Error("Arrastar da estante", ex);
            result = DragDropEffects.None;
        }
        finally { _draggingOut = false; }

        // Print entregue em algum lugar: sai da estante. Arquivos seus ficam até você tirar.
        if (result != DragDropEffects.None && item.IsPrint) _shelf.Remove(item);
        ScheduleCursorCheck();
    }

    private void RemoveShelfItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ShelfItem item }) _shelf.Remove(item);
    }

    private static void Open(ShelfItem item)
    {
        try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Abrir item da estante", ex); }
    }

    private void ScheduleCursorCheck()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => { timer.Stop(); CollapseIfCursorAway(); };
        timer.Start();
    }

    // ---------- Desenho e animação ----------

    /// <summary>Decide o estado da ilha e anima até ele.</summary>
    private void Render()
    {
        var s = _media.Current;
        var target = _expanded ? Mode.Expanded
            : _toast ? Mode.Toast
            : s.IsPlaying ? Mode.Music
            : Mode.Idle;

        SetBars(target == Mode.Music && IsVisible);
        if (target == Mode.Expanded && s.IsPlaying) _progressTimer.Start(); else _progressTimer.Stop();
        if (target == _mode) return;
        _mode = target;

        var size = target switch
        {
            Mode.Music => MusicSize,
            Mode.Toast => ToastSize,
            Mode.Expanded => ExpandedSize,
            _ => IdleSize,
        };

        Animate(Island, WidthProperty, size.Width, 380, Spring());
        Animate(Island, HeightProperty, size.Height, 380, Spring());
        Animate(CompactMusic, OpacityProperty, target == Mode.Music ? 1 : 0, 150);
        Fade(Toast, target == Mode.Toast);
        Fade(Expanded, target == Mode.Expanded);
        if (target == Mode.Expanded) UpdateProgress();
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
        BlackBody.CornerRadius = new CornerRadius(r);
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
        _progressTimer.Stop();
        _toastTimer.Stop();
        _cleanupTimer.Stop();
        _fullscreen?.Dispose();
        _screenshots?.Dispose();
    }
}
