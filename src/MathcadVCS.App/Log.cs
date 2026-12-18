using MathcadVCS.Core;

namespace MathcadVCS.App;

internal static class Log
{
    private static readonly object Gate = new();
    public static string PathName => Path.Combine(AppSettings.DataDir, "log.txt");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                var fi = new FileInfo(PathName);
                if (fi.Exists && fi.Length > 2_000_000) File.Move(PathName, PathName + ".old", overwrite: true);
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { /* logging must never take the app down */ }
    }
}
