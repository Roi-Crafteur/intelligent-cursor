using System.IO;

namespace IntelligentCursor;

/// Journal de diagnostic : %LOCALAPPDATA%\IntelligentCursor\log.txt (jamais de clé API ni de texte tapé).
internal static class Log
{
    private static readonly object Gate = new();
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IntelligentCursor");
    public static string FilePath => Path.Combine(Dir, "log.txt");

    static Log()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // On repart d'un fichier propre quand il devient gros.
            var f = new FileInfo(FilePath);
            if (f.Exists && f.Length > 2_000_000) f.Delete();
        }
        catch { }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERREUR", message);
    public static void Error(string context, Exception e) => Write("ERREUR", $"{context} : {e.GetType().Name} — {e.Message}\n{e.StackTrace}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        System.Diagnostics.Debug.WriteLine(line);
        lock (Gate)
        {
            try { File.AppendAllText(FilePath, line + Environment.NewLine); } catch { }
        }
    }
}
