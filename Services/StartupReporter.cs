using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CxShell.Services;

/// <summary>
/// Diagnostics for failures that happen before the main window exists, such as
/// the single-instance hand-off or resolving the data directory. Every call is
/// best effort: a broken log path must never stop the application from starting,
/// and a missing message box must never hide the problem from the log.
/// </summary>
internal static class StartupReporter
{
    private const uint MbIconError = 0x00000010;
    private const uint MbSetForeground = 0x00010000;

    private static readonly object LogGate = new();

    public static string LogPath => Path.Combine(AppDataPaths.GetLogsDirectory(), "startup.log");

    public static void Log(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}";
        Debug.WriteLine(line);

        try
        {
            var path = LogPath;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            lock (LogGate)
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // Startup diagnostics must never break startup.
        }
    }

    /// <summary>
    /// Writes the failure to the startup log and shows it to the user. Windows
    /// gets a native message box because Avalonia has not been initialised at
    /// this point; other platforms fall back to stderr so the message still
    /// reaches whoever launched the process from a terminal.
    /// </summary>
    public static void ShowError(string title, string message)
    {
        Log($"{title}: {message}");

        try
        {
            if (OperatingSystem.IsWindows())
            {
                MessageBoxW(IntPtr.Zero, message, title, MbIconError | MbSetForeground);
                return;
            }
        }
        catch
        {
            // Fall through to stderr when the message box cannot be shown.
        }

        try
        {
            Console.Error.WriteLine($"{title}: {message}");
        }
        catch
        {
            // Nothing else can be done at this point.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
