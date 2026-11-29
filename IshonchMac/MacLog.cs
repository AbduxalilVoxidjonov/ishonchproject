using System.Text;

namespace IshonchDesktop.Models;

/// <summary>macOS jurnali: ma'lumotlar papkasidagi ishonch.log (Windows dagi xatolar yig'uvchisisiz).</summary>
public static class Log
{
    static readonly object Sync = new();
    public static string FilePath => Path.Combine(Paths.AppData, "ishonch.log");

    public static void Write(string text)
    {
        lock (Sync)
        {
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 2 * 1024 * 1024) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n", Encoding.UTF8);
            }
            catch (IOException) { }
        }
    }

    public static void Error(string where, Exception e) => Write($"XATO {where}: {e}");
}
