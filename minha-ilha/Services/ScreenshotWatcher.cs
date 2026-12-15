using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MinhaIlha.Services;

/// <summary>
/// Percebe quando você tira um print (Win+Shift+S ou PrtScn) de dois jeitos, sem ficar checando:
/// 1) a pasta de capturas de tela do Windows avisa quando um arquivo novo aparece;
/// 2) a área de transferência avisa quando a Ferramenta de Captura copia uma imagem.
/// Se o Windows salvou o arquivo, a estante usa esse arquivo. Se só copiou, a ilha salva uma cópia.
/// </summary>
internal sealed class ScreenshotWatcher : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private static readonly string[] SnippingProcesses = { "snippingtool", "screenclippinghost", "screensketch" };

    private readonly Dispatcher _dispatcher;
    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly List<FileSystemWatcher> _folders = new();
    private readonly DispatcherTimer _clipboardDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _waitForFile = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private BitmapSource? _pendingImage;
    private uint _lastSequence;
    private DateTime _lastFileAt;

    /// <summary>Arquivo de print salvo pelo Windows.</summary>
    public event Action<string>? FileCaptured;
    /// <summary>Print que só ficou na área de transferência.</summary>
    public event Action<BitmapSource>? ImageCaptured;

    public ScreenshotWatcher(Dispatcher dispatcher, IntPtr hwnd)
    {
        _dispatcher = dispatcher;
        _hwnd = hwnd;

        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
        AddClipboardFormatListener(hwnd);
        _clipboardDelay.Tick += (_, _) => { _clipboardDelay.Stop(); CheckClipboard(); };
        _waitForFile.Tick += (_, _) =>
        {
            // O Windows não salvou arquivo nenhum: usa a imagem da área de transferência.
            _waitForFile.Stop();
            if (_pendingImage is { } image) ImageCaptured?.Invoke(image);
            _pendingImage = null;
        };

        foreach (var folder in ScreenshotFolders())
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, EnableRaisingEvents = true };
                watcher.Created += (_, e) => _dispatcher.BeginInvoke(() => OnFileCreated(e.FullPath));
                _folders.Add(watcher);
            }
            catch (Exception ex) { Log.Error("Vigiar pasta de capturas", ex); }
        }
    }

    private static IEnumerable<string> ScreenshotFolders()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(pictures)) yield break;
        // O nome da pasta muda com o idioma do Windows.
        yield return Path.Combine(pictures, "Screenshots");
        yield return Path.Combine(pictures, "Capturas de tela");
        yield return Path.Combine(pictures, "Capturas de Tela");
    }

    private async void OnFileCreated(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg")) return;

        // Espera o Windows terminar de gravar o arquivo.
        for (var i = 0; i < 20; i++)
        {
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
                break;
            }
            catch (IOException) { await System.Threading.Tasks.Task.Delay(150); }
            catch { return; }
        }

        _lastFileAt = DateTime.Now;
        _pendingImage = null;      // o arquivo substitui a imagem da área de transferência
        _waitForFile.Stop();
        FileCaptured?.Invoke(path);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            _clipboardDelay.Stop();
            _clipboardDelay.Start(); // junta avisos repetidos
        }
        return IntPtr.Zero;
    }

    private void CheckClipboard()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence == _lastSequence) return;
        _lastSequence = sequence;
        if (!FromSnippingTool()) return; // imagem copiada de outro lugar não é print
        if (DateTime.Now - _lastFileAt < TimeSpan.FromSeconds(2)) return; // o arquivo já chegou

        BitmapSource? image = null;
        for (var i = 0; i < 5 && image is null; i++)
        {
            try { image = ReadClipboardImage(); }
            catch (COMException) { System.Threading.Thread.Sleep(50); } // área de transferência ocupada
        }
        if (image is null) return;

        _pendingImage = image;
        _waitForFile.Stop();
        _waitForFile.Start();
    }

    /// <summary>
    /// Lê a imagem da área de transferência já opaca. O jeito padrão do WPF (Clipboard.GetImage)
    /// costuma vir com a transparência zerada, e o PNG salvo fica invisível.
    /// </summary>
    private static BitmapSource? ReadClipboardImage()
    {
        BitmapSource? source = null;

        // 1) Formato PNG, quando a Ferramenta de Captura oferece: é a imagem original.
        var data = System.Windows.Clipboard.GetDataObject();
        if (data?.GetDataPresent("PNG") == true && data.GetData("PNG") is MemoryStream png)
        {
            try
            {
                var decoder = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                source = decoder.Frames[0];
            }
            catch (Exception ex) { Log.Error("Ler PNG da área de transferência", ex); }
        }

        // 2) Senão, a imagem comum.
        if (source is null && System.Windows.Clipboard.ContainsImage()) source = System.Windows.Clipboard.GetImage();
        if (source is null) return null;

        // Bgr32 = sem canal de transparência: o print fica sempre visível.
        var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        opaque.Freeze();
        return opaque;
    }

    private static bool FromSnippingTool()
    {
        try
        {
            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero) return false;
            GetWindowThreadProcessId(owner, out var pid);
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName.ToLowerInvariant();
            foreach (var known in SnippingProcesses)
                if (name.Contains(known)) return true;
            return false;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(_hwnd);
        _source?.RemoveHook(WndProc);
        _clipboardDelay.Stop();
        _waitForFile.Stop();
        foreach (var w in _folders) w.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
