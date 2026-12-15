using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MinhaIlha.Services;

public sealed class ShelfItem
{
    public required string Path { get; init; }
    public bool IsPrint { get; init; }
    /// <summary>Cópia feita pela ilha (pode ser apagada). Arquivos seus nunca são apagados.</summary>
    public bool Owned { get; init; }
    public DateTime AddedAt { get; init; } = DateTime.Now;
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));
    public ImageSource? Icon { get; set; }
}

/// <summary>
/// Estante: guarda só o CAMINHO dos arquivos (não copia nada), exceto prints que
/// vieram só da área de transferência — esses a ilha salva numa pasta própria.
/// </summary>
public sealed class ShelfService
{
    public static readonly TimeSpan PrintLifetime = TimeSpan.FromHours(12);
    private const int MaxItems = 24;
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    public static string PrintsFolder => System.IO.Path.Combine(Log.Folder, "prints");
    private static string FilePath => System.IO.Path.Combine(Log.Folder, "estante.json");

    public ObservableCollection<ShelfItem> Items { get; } = new();
    public int PrintCount => Items.Count(i => i.IsPrint);

    private sealed record Saved(string Path, bool IsPrint, bool Owned, DateTime AddedAt);

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var saved = JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(FilePath)) ?? new();
                foreach (var s in saved.Take(MaxItems))
                {
                    if (!File.Exists(s.Path) && !Directory.Exists(s.Path)) continue;
                    Items.Add(Create(s.Path, s.IsPrint, s.Owned, s.AddedAt));
                }
            }
        }
        catch (Exception ex) { Log.Error("Carregar estante", ex); }
        CleanUp();
    }

    /// <summary>Arquivos ou pastas soltos na ilha.</summary>
    public int Add(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var raw in paths)
        {
            string full;
            try { full = System.IO.Path.GetFullPath(raw); } catch { continue; }
            if (!File.Exists(full) && !Directory.Exists(full)) continue;
            if (Items.Any(i => string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase))) continue;
            Insert(Create(full, isPrint: false, owned: false, DateTime.Now));
            added++;
        }
        if (added > 0) Save();
        return added;
    }

    /// <summary>Print que o Windows já salvou numa pasta (ex.: Imagens\Capturas de tela).</summary>
    public bool AddPrintFile(string path)
    {
        if (Items.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))) return false;
        Insert(Create(path, isPrint: true, owned: false, DateTime.Now));
        Save();
        return true;
    }

    /// <summary>Print que só existe na área de transferência: a ilha salva uma cópia própria.</summary>
    public bool AddPrintImage(BitmapSource image)
    {
        try
        {
            Directory.CreateDirectory(PrintsFolder);
            var name = $"Print {DateTime.Now:HH-mm-ss}";
            var path = System.IO.Path.Combine(PrintsFolder, name + ".png");
            for (var n = 2; File.Exists(path); n++) path = System.IO.Path.Combine(PrintsFolder, $"{name} ({n}).png");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path)) encoder.Save(stream);

            Insert(Create(path, isPrint: true, owned: true, DateTime.Now));
            Save();
            return true;
        }
        catch (Exception ex) { Log.Error("Salvar print", ex); return false; }
    }

    public void Remove(ShelfItem item)
    {
        Items.Remove(item);
        Save();
        // Cópias da ilha são apagadas depois, na limpeza: assim um app que recebeu o
        // arquivo arrastado ainda tem tempo de ler o arquivo.
    }

    /// <summary>Tira da estante prints com mais de 12 h e apaga cópias antigas que ninguém usa.</summary>
    public void CleanUp()
    {
        var expired = Items.Where(i => i.IsPrint && DateTime.Now - i.AddedAt > PrintLifetime).ToList();
        foreach (var item in expired) Items.Remove(item);
        if (expired.Count > 0) Save();

        try
        {
            if (!Directory.Exists(PrintsFolder)) return;
            foreach (var file in Directory.EnumerateFiles(PrintsFolder))
            {
                if (Items.Any(i => string.Equals(i.Path, file, StringComparison.OrdinalIgnoreCase))) continue;
                if (DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromHours(1)) continue;
                File.Delete(file);
            }
        }
        catch (Exception ex) { Log.Error("Limpar prints", ex); }
    }

    private void Insert(ShelfItem item)
    {
        Items.Insert(0, item); // mais novo primeiro
        while (Items.Count > MaxItems) Items.RemoveAt(Items.Count - 1);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Folder);
            var data = Items.Select(i => new Saved(i.Path, i.IsPrint, i.Owned, i.AddedAt)).ToList();
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data));
            File.Move(temp, FilePath, true);
        }
        catch (Exception ex) { Log.Error("Salvar estante", ex); }
    }

    private static ShelfItem Create(string path, bool isPrint, bool owned, DateTime addedAt)
        => new() { Path = path, IsPrint = isPrint, Owned = owned, AddedAt = addedAt, Icon = LoadIcon(path) };

    /// <summary>Miniatura para imagens; para o resto, o mesmo ícone que o Explorador mostra.</summary>
    private static ImageSource? LoadIcon(string path)
    {
        try
        {
            if (File.Exists(path) && ImageExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad; // não deixa o arquivo preso
                image.DecodePixelWidth = 64;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                return image;
            }

            var info = new ShFileInfo();
            var result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), 0x100 /* SHGFI_ICON */);
            if (result == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DestroyIcon(info.Icon); }
        }
        catch (Exception ex) { Log.Error("Ícone da estante", ex); return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
