using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MinhaIlha.Services;

/// <summary>
/// Ícone perto do relógio do Windows. Botão direito: "Iniciar com o Windows" e "Sair".
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "MinhaIlha";
    private readonly NotifyIcon _icon;
    private readonly Icon _image;

    public TrayIcon(Action exit)
    {
        _image = DrawIcon();
        var startup = new ToolStripMenuItem("Iniciar com o Windows") { Checked = IsStartupEnabled(), CheckOnClick = true };
        startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Minha Ilha") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripMenuItem("Sair", null, (_, _) => exit()));

        _icon = new NotifyIcon { Icon = _image, Text = "Minha Ilha", ContextMenuStrip = menu, Visible = true };
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string;
    }

    private static void SetStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && Environment.ProcessPath is { } path) key.SetValue(RunName, $"\"{path}\"");
            else key.DeleteValue(RunName, throwOnMissingValue: false);
        }
        catch (Exception ex) { Log.Error("Iniciar com o Windows", ex); }
    }

    /// <summary>Desenha o ícone (uma pílula) na hora, sem precisar de arquivo de imagem.</summary>
    private static Icon DrawIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            var r = new RectangleF(2, 9, 28, 14);
            path.AddArc(r.X, r.Y, r.Height, r.Height, 90, 180);
            path.AddArc(r.Right - r.Height, r.Y, r.Height, r.Height, 270, 180);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(28, 28, 30));
            using var pen = new Pen(Color.FromArgb(235, 235, 240), 2f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        var handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}
