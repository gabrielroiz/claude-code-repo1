using System;
using System.IO;

namespace MinhaIlha.Services;

/// <summary>Registra erros num arquivo de texto, para descobrir problemas quando algo falhar.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinhaIlha");
    private static string FilePath => Path.Combine(Folder, "erros.log");

    public static void Error(string what, Exception ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024) info.Delete(); // nunca cresce sem limite
                File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {what}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
            }
        }
        catch { /* registrar erro nunca pode derrubar o app */ }
    }
}
