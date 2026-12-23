using System.ComponentModel;
using System.Diagnostics;
using MathcadVCS.Core;
using Microsoft.Win32;

namespace MathcadVCS.App.Services;

/// <summary>Finds Mathcad and opens worksheets in it, whether or not it is running. See <see cref="WorksheetOpener"/>.</summary>
internal static class MathcadLauncher
{
    private static string? _exe;
    private static readonly WorksheetOpener Opener = new(State, Start, OpenWithWindows, Thread.Sleep);

    /// <summary>mathcad.exe in the folder from the settings, or else the one Windows opens .xmcd files with; null if there is none.</summary>
    public static string? FindExe(AppSettings settings) =>
        File.Exists(settings.MathcadExePath) ? settings.MathcadExePath : RegisteredExe();

    /// <summary>Whether a worksheet can be opened in Mathcad.</summary>
    public static bool CanOpen(AppSettings settings) => FindExe(settings) is not null || State() != MathcadState.Closed;

    /// <summary>Opens the file in the background. The task ends once Mathcad has been given the file, and fails if that did not work.</summary>
    public static Task OpenAsync(string path, AppSettings settings)
    {
        _exe = FindExe(settings);
        return Task.Run(() => Opener.Open(path));
    }

    private static string? RegisteredExe()
    {
        try
        {
            using var extension = Registry.ClassesRoot.OpenSubKey(".xmcd");
            if (extension?.GetValue(null) is not string { Length: > 0 } type) return null;
            using var command = Registry.ClassesRoot.OpenSubKey($@"{type}\shell\open\command");
            // "C:\...\mathcad.exe" /dde
            var exe = (command?.GetValue(null) as string)?.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return Path.GetFileName(exe)?.Equals("mathcad.exe", StringComparison.OrdinalIgnoreCase) == true && File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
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
        if (_exe is not { } exe) throw new FileNotFoundException("Mathcad 15 was not found. Choose its folder in the settings to open worksheets in it.");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { path }, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
    }

    private static void OpenWithWindows(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
}
