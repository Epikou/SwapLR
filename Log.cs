using System.IO;

namespace SwapLR;

/// <summary>Journal de diagnostic : %APPDATA%\SwapLR\swaplr.log, limité à 2 Mo (l'ancien est gardé en .old).</summary>
static class Log
{
    static readonly object gate = new();
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SwapLR", "swaplr.log");

    public static void Write(string text)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 2_000_000)
                {
                    File.Delete(FilePath + ".old");
                    File.Move(FilePath, FilePath + ".old");
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
        }
        catch (Exception) { }
    }
}
