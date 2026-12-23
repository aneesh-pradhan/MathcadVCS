using System.ComponentModel;
using System.Diagnostics;
using MathcadVCS.Core;

namespace MathcadVCS.App.Services;

/// <summary>Opens worksheets in Mathcad, whether or not it is running. See <see cref="WorksheetOpener"/>.</summary>
internal static class MathcadLauncher
{
    private static string _exe = "";
    private static readonly WorksheetOpener Opener = new(State, Start, OpenWithWindows, Thread.Sleep);

    /// <summary>Opens the file in the background. The task ends once Mathcad has been given the file, and fails if that did not work.</summary>
    public static Task OpenAsync(string path, AppSettings settings)
    {
        _exe = Path.Combine(settings.MathcadDir, "mathcad.exe");
        return Task.Run(() => Opener.Open(path));
    }

    private static MathcadState State()
    {
        var running = Process.GetProcessesByName("mathcad");
        try
        {
            if (running.Length == 0) return MathcadState.Closed;
            return running.Any(IsReady) ? MathcadState.Ready : MathcadState.Starting;
        }
        finally { foreach (var p in running) p.Dispose(); }
    }

    /// <summary>Mathcad shows its window once it has started. One without a window for longer than that is hidden, not starting.</summary>
    private static bool IsReady(Process p)
    {
        try { return p.MainWindowTitle.Length > 0 || DateTime.Now - p.StartTime > WorksheetOpener.MaxWait; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; } // it just ended
    }

    private static void Start(string path)
    {
        if (!File.Exists(_exe))
        {
            Log.Warn($"{_exe} not found; opening {path} through Windows");
            OpenWithWindows(path);
            return;
        }
        Process.Start(new ProcessStartInfo(_exe) { UseShellExecute = false, ArgumentList = { path }, WorkingDirectory = Path.GetDirectoryName(_exe)! })?.Dispose();
    }

    private static void OpenWithWindows(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
}
