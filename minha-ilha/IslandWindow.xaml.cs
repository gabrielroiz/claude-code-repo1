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
    private enum Mode { Idle, Music, Muted, Alert, PrintToast, OutputToast, Expanded, AlertExpanded }

    // Tamanhos (em pixels independentes de escala). Os que dependem do texto são medidos na hora.
    // Minimizada: entalhe fino de 20 px colado no topo.
    private static readonly Size IdleSize = new(84, 20);
    private static readonly Size MusicSize = new(64, 20);
    private static readonly Size MusicMutedSize = new(90, 20);
    private const double PrintToastHeight = 36;
    // Aberta: 480 x 140 (antes 612 x 232). Textos continuam com 11 px ou mais.
    private static readonly Size ExpandedSize = new(480, 140);
    private static readonly Size AlertExpandedSize = new(480, 124);
    private const double CompactHeight = 20;

    private static readonly Geometry PauseGeometry = Geometry.Parse("M7,5 H11 V19 H7 Z M13,5 H17 V19 H13 Z");
    private static readonly Geometry PlayGeometry = Geometry.Parse("M8,5 V19 L19,12 Z");
    private static readonly Geometry MicGeometry = Geometry.Parse("M12,2 A3,3 0 0 1 15,5 V11 A3,3 0 0 1 9,11 V5 A3,3 0 0 1 12,2 Z M5,11 A7,7 0 0 0 19,11 M12,18 V21");
    private static readonly Geometry MicOffGeometry = Geometry.Parse("M9,9 V12 A3,3 0 0 0 14.1,14.1 M15,9.3 V5 A3,3 0 0 0 9.1,4.4 M19,11 A7,7 0 0 1 17.8,14.9 M5,11 A7,7 0 0 0 15.6,17 M12,18 V21 M3,3 L21,21");
    private static readonly Geometry PhonesGeometry = Geometry.Parse("M3,14 V12 A9,9 0 0 1 21,12 V14 M3,14 H6 V20 H4 A1,1 0 0 1 3,19 Z M21,14 H18 V20 H20 A1,1 0 0 0 21,19 Z");
    private const string SpeakerBase = "M4,9 H8 L13,5 V19 L8,15 H4 Z";
    private static readonly Geometry SpeakerHigh = Geometry.Parse(SpeakerBase + " M16.5,9.5 A3.5,3.5 0 0 1 16.5,14.5 M19,7 A7,7 0 0 1 19,17");
    private static readonly Geometry SpeakerLow = Geometry.Parse(SpeakerBase + " M16.5,9.5 A3.5,3.5 0 0 1 16.5,14.5");
    private static readonly Geometry SpeakerMuted = Geometry.Parse(SpeakerBase + " M17,9.5 L22,14.5 M22,9.5 L17,14.5");
    private static readonly Brush DarkButton = Frozen(Color.FromRgb(0x1C, 0x1C, 0x1E));
    private static readonly Brush MutedButton = Frozen(Color.FromRgb(0x3A, 0x1D, 0x1C));
    private static readonly Brush White = Brushes.White;
    private static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x69, 0x61));

    private readonly MediaService _media;
    private readonly AudioService _audio;
    private readonly SystemMonitor _monitor = new();
    private readonly ShelfService _shelf = new();
    private readonly DispatcherTimer _openTimer = new() { Interval = TimeSpan.FromMilliseconds(250) }; // colada no topo: um pouco mais de espera evita abrir sem querer
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _printToastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _outputToastTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly DispatcherTimer _cleanupTimer = new() { Interval = TimeSpan.FromMinutes(10) };
    private readonly ScaleTransform[] _bars;
    private FullscreenWatcher? _fullscreen;
    private ScreenshotWatcher? _screenshots;
    private IntPtr _hwnd;
    private Mode? _mode;
    private Size _size;
    private bool _expanded, _pinned, _printToast, _outputToast, _barsRunning, _draggingOut;
    // Alerta: aparece por 10 s e some sozinho (ou ao clicar em "Dispensar").
    private readonly DispatcherTimer _alertTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private AlertKind _alert = AlertKind.None;
    private bool _alertShowNormal; // "Ver player e estante": mostra o painel normal sem dispensar o alerta
    private Point _dragStart;
    private ShelfItem? _pressedItem;

    public IslandWindow()
    {
        InitializeComponent();
        _media = new MediaService(Dispatcher);
        _media.Changed += OnMediaChanged;
        _audio = new AudioService(Dispatcher);
        _audio.OutputChanged += OnOutputChanged;
        _audio.MicChanged += OnMicChanged;
        _audio.VolumeChanged += OnVolumeChanged;
        _monitor.Updated += OnMonitorUpdated;
        _monitor.AlertRaised += OnAlertRaised;
        _alertTimer.Tick += (_, _) =>
        {
            // Se você estiver com a ilha aberta no alerta, espera você sair antes de sumir.
            if (_expanded && Island.IsMouseOver) { _alertTimer.Interval = TimeSpan.FromSeconds(2); return; }
            ClearAlert();
        };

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
        UpdateOutputIcon();
        OnMicChanged();
        OnVolumeChanged();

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
        _printToastTimer.Tick += (_, _) => { _printToastTimer.Stop(); _printToast = false; Render(); };
        _outputToastTimer.Tick += (_, _) => { _outputToastTimer.Stop(); _outputToast = false; Render(); };
        _cleanupTimer.Tick += (_, _) => _shelf.CleanUp();
        _cleanupTimer.Start();

        PlayButton.Click += async (_, _) => await _media.PlayPauseAsync();
        NextButton.Click += async (_, _) => await _media.NextAsync();
        PrevButton.Click += async (_, _) => await _media.PreviousAsync();
        OutputButton.Click += (_, _) => ToggleDeviceList();
        MicButton.Click += (_, _) => _audio.ToggleMic();
        VolumeButton.Click += (_, _) => ToggleVolume();
        VolumeButton.MouseWheel += (_, e) => { _audio.SetVolume(_audio.Volume + e.Delta / 120.0 * 0.02); e.Handled = true; };
        VolumeTrack.MouseLeftButtonDown += (_, e) => { VolumeTrack.CaptureMouse(); SetVolumeFromMouse(e); e.Handled = true; };
        VolumeTrack.MouseMove += (_, e) => { if (VolumeTrack.IsMouseCaptured) SetVolumeFromMouse(e); };
        VolumeTrack.MouseLeftButtonUp += (_, e) => { VolumeTrack.ReleaseMouseCapture(); e.Handled = true; };
        VolumeTrack.SizeChanged += (_, _) => OnVolumeChanged();
        TaskManagerButton.Click += (_, _) => OpenTaskManager();
        DismissButton.Click += (_, _) => ClearAlert();
        ShowNormalButton.Click += (_, _) => { _alertShowNormal = true; Render(); };

        SourceInitialized += OnSourceInitialized;
        DpiChanged += (_, _) => PlaceAtTop();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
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
        _screenshots.ImageCaptured += image =>
        {
            if (_shelf.AddPrintImage(image)) ShowPrintToast();
            // A imagem do print (vários MB) já foi salva em arquivo: libera a memória agora, não "algum dia".
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        };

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
        TitleText.Text = !s.HasSession ? "Nada tocando agora" : s.Title.Length > 0 ? s.Title : "—";
        TitleText.ToolTip = s.HasSession ? s.Title : null;
        ArtistText.Text = !s.HasSession ? "" : s.Artist.Length > 0 && s.App.Length > 0 ? $"{s.Artist} · {s.App}" : (s.Artist.Length > 0 ? s.Artist : s.App);
        PlayIcon.Data = s.IsPlaying ? PauseGeometry : PlayGeometry;
        // Sem música: somem os botões de mídia e a linha do tempo; saída, microfone e volume continuam.
        MediaButtons.Visibility = s.HasSession ? Visibility.Visible : Visibility.Hidden;
        ProgressRow.Visibility = s.HasSession && VolumeRow.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Hidden;
        Render();
        UpdateProgress();
    }

    // ---------- Saída de áudio e microfone ----------

    private void OnOutputChanged()
    {
        UpdateOutputIcon();
        if (DeviceList.Visibility == Visibility.Visible) DeviceItems.ItemsSource = _audio.GetOutputs();
        OutputToastText.Text = _audio.OutputName;
        _outputToast = true;
        _outputToastTimer.Stop();
        _outputToastTimer.Start();
        Render();
    }

    private void UpdateOutputIcon()
    {
        var icon = _audio.OutputIsHeadphones ? PhonesGeometry : SpeakerHigh;
        OutputIcon.Data = icon;
        OutputToastIcon.Data = icon;
        OutputButton.ToolTip = $"Saída: {_audio.OutputName}";
    }

    private void ToggleVolume()
    {
        var open = VolumeRow.Visibility != Visibility.Visible;
        VolumeRow.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ProgressRow.Visibility = !open && _media.Current.HasSession ? Visibility.Visible : Visibility.Hidden;
        OnVolumeChanged();
    }

    private void SetVolumeFromMouse(MouseEventArgs e)
    {
        var w = VolumeTrack.ActualWidth;
        if (w <= 0) return;
        _audio.SetVolume(e.GetPosition(VolumeTrack).X / w);
    }

    private void OnVolumeChanged()
    {
        var v = _audio.VolumeMuted ? 0 : _audio.Volume;
        VolumeIcon.Data = v <= 0.001 ? SpeakerMuted : v < 0.5 ? SpeakerLow : SpeakerHigh;
        VolumeButton.ToolTip = $"Volume: {v * 100:0}% (role a rodinha para ajustar)";
        VolumeText.Text = $"{v * 100:0}%";
        var w = VolumeTrack.ActualWidth;
        if (w <= 0) return;
        VolumeFill.Width = w * v;
        VolumeKnob.Margin = new Thickness(Math.Max(0, (w - VolumeKnob.Width) * v), 0, 0, 0);
    }

    private void ToggleDeviceList()
    {
        if (DeviceList.Visibility == Visibility.Visible)
        {
            DeviceList.Visibility = Visibility.Collapsed;
            return;
        }
        DeviceItems.ItemsSource = _audio.GetOutputs();
        DeviceList.Visibility = Visibility.Visible;
    }

    private void Device_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _audio.SetOutput(id);
        DeviceList.Visibility = Visibility.Collapsed;
    }

    private void OnMicChanged()
    {
        var muted = _audio.MicMuted;
        MicIcon.Data = muted ? MicOffGeometry : MicGeometry;
        MicIcon.Stroke = muted ? Red : White;
        MicButton.Background = muted ? MutedButton : DarkButton;
        MicButton.IsEnabled = _audio.HasMicrophone;
        MicButton.ToolTip = !_audio.HasMicrophone ? "Nenhum microfone"
            : $"{_audio.MicName} · {(muted ? "mudo (clique para ligar)" : "ligado (clique para mutar)")}";
        Render();
    }

    // ---------- Alerta de uso alto ----------

    private void OnMonitorUpdated()
    {
        StatsText.Text = $"CPU {_monitor.Cpu:0}% · RAM {_monitor.Ram:0}%";
    }

    private void OnAlertRaised(AlertKind kind, double value)
    {
        var cpu = kind == AlertKind.Cpu;
        AlertCompactValue.Text = $"{(cpu ? "CPU" : "RAM")} {value:0}%";
        AlertTitle.Text = $"Uso alto de {(cpu ? "CPU" : "memória")} · {value:0}%";
        AlertOther.Text = cpu ? $"RAM {_monitor.Ram:0}%" : $"CPU {_monitor.Cpu:0}%";
        AlertDetail.Text = cpu
            ? $"Passou de {SystemMonitor.CpuLimit:0}% por mais de {SystemMonitor.CpuHold.TotalSeconds:0} segundos."
            : $"Passou de {SystemMonitor.RamLimit:0}% por mais de {SystemMonitor.RamHold.TotalSeconds:0} segundos.";
        _alert = kind;
        _alertShowNormal = false;
        _alertTimer.Interval = TimeSpan.FromSeconds(10);
        _alertTimer.Stop();
        _alertTimer.Start();
        Render();
    }

    private void ClearAlert()
    {
        _alertTimer.Stop();
        _alert = AlertKind.None;
        _alertShowNormal = false;
        Render();
    }

    private static void OpenTaskManager()
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Abrir Gerenciador de Tarefas", ex); }
    }

    // ---------- Estante ----------

    private void UpdateShelfEmpty()
        => ShelfEmpty.Visibility = _shelf.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPrintToast()
    {
        var count = _shelf.Items.Count;
        ToastDetail.Text = count == 1 ? "Estante · 1 item" : $"Estante · {count} itens";
        _printToast = true;
        _printToastTimer.Stop();
        _printToastTimer.Start();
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

    /// <summary>
    /// Decide o que a ilha mostra. Prioridade quando minimizada:
    /// aviso rápido (print / saída de áudio) &gt; alerta de uso alto &gt; música &gt; microfone mudo &gt; parada.
    /// O microfone mudo vira um ícone vermelho dentro do entalhe quando outra coisa ocupa o espaço.
    /// </summary>
    private void Render()
    {
        var s = _media.Current;
        if (!_expanded) _alertShowNormal = false;
        var alert = _alert != AlertKind.None;
        var target = _expanded ? (alert && !_alertShowNormal ? Mode.AlertExpanded : Mode.Expanded)
            : _printToast ? Mode.PrintToast
            : _outputToast ? Mode.OutputToast
            : alert ? Mode.Alert
            : s.IsPlaying ? Mode.Music
            : _audio.MicMuted ? Mode.Muted
            : Mode.Idle;

        SetBars(target == Mode.Music && IsVisible);
        if (target == Mode.Expanded && s.IsPlaying) _progressTimer.Start(); else _progressTimer.Stop();
        if (target != Mode.Expanded && (DeviceList.Visibility == Visibility.Visible || VolumeRow.Visibility == Visibility.Visible))
        {
            // Ao fechar, a ilha volta a mostrar o player normal na próxima vez.
            DeviceList.Visibility = Visibility.Collapsed;
            VolumeRow.Visibility = Visibility.Collapsed;
            ProgressRow.Visibility = s.HasSession ? Visibility.Visible : Visibility.Hidden;
        }
        // Microfone mudo junto de outra coisa: ícone vermelho dentro do próprio entalhe.
        var micInline = _audio.MicMuted ? Visibility.Visible : Visibility.Collapsed;
        MusicMicIcon.Visibility = micInline;
        AlertMicIcon.Visibility = micInline;

        var size = target switch
        {
            Mode.Music => _audio.MicMuted ? MusicMutedSize : MusicSize,
            Mode.Muted => new Size(Measure(MutedCompact), CompactHeight),
            Mode.Alert => new Size(Measure(AlertCompact), CompactHeight),
            Mode.PrintToast => new Size(Measure(Toast), PrintToastHeight),
            Mode.OutputToast => new Size(Measure(OutputToast), 40),
            Mode.Expanded => ExpandedSize,
            Mode.AlertExpanded => AlertExpandedSize,
            _ => IdleSize,
        };
        if (target == _mode && Math.Abs(size.Width - _size.Width) < 2 && Math.Abs(size.Height - _size.Height) < 2) return;
        var modeChanged = target != _mode;
        _mode = target;
        _size = size;

        Animate(Island, WidthProperty, size.Width, 380, Spring());
        Animate(Island, HeightProperty, size.Height, 380, Spring());
        if (!modeChanged) return;

        Fade(CompactMusic, target == Mode.Music);
        Fade(MutedCompact, target == Mode.Muted);
        Fade(AlertCompact, target == Mode.Alert);
        Fade(Toast, target == Mode.PrintToast);
        Fade(OutputToast, target == Mode.OutputToast);
        Fade(Expanded, target == Mode.Expanded);
        Fade(AlertPanel, target == Mode.AlertExpanded);
        if (target == Mode.Expanded) UpdateProgress();
    }

    /// <summary>Largura que um conteúdo precisa (texto incluído) para a pílula caber certinho.</summary>
    private static double Measure(FrameworkElement element)
    {
        var visibility = element.Visibility;
        element.Visibility = Visibility.Visible;
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = element.DesiredSize.Width;
        element.Visibility = visibility;
        return Math.Ceiling(width);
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
        if (element.Visibility != Visibility.Visible) return;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(100));
        anim.Completed += (_, _) => { if (element.Opacity == 0) element.Visibility = Visibility.Collapsed; };
        element.BeginAnimation(OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Desenha o entalhe no tamanho atual: topo reto colado na tela, cantos de baixo arredondados
    /// e dois "ombros" curvos que se fundem à borda de cima. Os ombros crescem junto com a ilha.
    /// </summary>
    private void UpdateShape()
    {
        var w = Island.ActualWidth;
        var h = Island.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var bottom = Math.Min(h / 2, 26);              // raio dos cantos de baixo
        var shoulder = Math.Clamp(h * 0.3, 6, 12);     // raio dos ombros (6 px minimizada, 12 px aberta)
        shoulder = Math.Min(shoulder, Math.Max(0, h - bottom));

        BlackBody.Data = NotchGeometry(w, h, bottom, shoulder);
        ContentHost.Clip = NotchGeometry(w, h, bottom, 0);
    }

    private static Geometry NotchGeometry(double w, double h, double bottom, double shoulder)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(-shoulder, 0), true, true);
            c.LineTo(new Point(w + shoulder, 0), false, false);
            if (shoulder > 0) // ombro direito: curva da borda da tela para a lateral do entalhe
                c.ArcTo(new Point(w, shoulder), new Size(shoulder, shoulder), 0, false, SweepDirection.Counterclockwise, false, false);
            c.LineTo(new Point(w, h - bottom), false, false);
            c.ArcTo(new Point(w - bottom, h), new Size(bottom, bottom), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(bottom, h), false, false);
            c.ArcTo(new Point(0, h - bottom), new Size(bottom, bottom), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(0, shoulder), false, false);
            if (shoulder > 0) // ombro esquerdo
                c.ArcTo(new Point(-shoulder, 0), new Size(shoulder, shoulder), 0, false, SweepDirection.Counterclockwise, false, false);
        }
        g.Freeze();
        return g;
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
        _printToastTimer.Stop();
        _outputToastTimer.Stop();
        _cleanupTimer.Stop();
        _fullscreen?.Dispose();
        _screenshots?.Dispose();
        _audio.Dispose();
        _monitor.Dispose();
        _alertTimer.Stop();
    }
}
