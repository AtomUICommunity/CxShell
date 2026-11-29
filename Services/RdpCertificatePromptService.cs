using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CxShell.Models;
using CxShell.ViewModels;
using CxShell.Views;

namespace CxShell.Services;

/// <summary>
/// Shows the certificate prompt on the UI thread and blocks the RDP connect
/// thread until the user decides. The connect runs on a worker thread, so
/// waiting here never stalls the dispatcher; the timeout and
/// <see cref="CancelPending"/> keep a forgotten dialog from pinning that worker.
/// </summary>
public sealed class RdpCertificatePromptService : IRdpCertificatePrompt
{
    private static readonly TimeSpan DecisionTimeout = TimeSpan.FromMinutes(2);
    private static readonly object ActiveLock = new();
    private static readonly HashSet<Window> ActiveWindows = [];

    public async Task<RdpCertificateDecision> DecideAsync(RdpCertificatePromptRequest request)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return RdpCertificateDecision.Reject;

        try
        {
            return await Dispatcher.UIThread
                .InvokeAsync(() => ShowDialogAsync(request))
                .ConfigureAwait(false);
        }
        catch
        {
            return RdpCertificateDecision.Reject;
        }
    }

    /// <summary>Closes any open certificate prompt as a rejection.</summary>
    public static void CancelPending()
    {
        Window[] windows;
        lock (ActiveLock)
        {
            windows = [.. ActiveWindows];
            ActiveWindows.Clear();
        }

        foreach (var window in windows)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (window.IsVisible)
                        window.Close(RdpCertificateDecision.Reject);
                }
                catch
                {
                    // The window is already gone; nothing to cancel.
                }
            });
        }
    }

    private static async Task<RdpCertificateDecision> ShowDialogAsync(RdpCertificatePromptRequest request)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return RdpCertificateDecision.Reject;

        var owner = desktop.Windows.FirstOrDefault(window => window.IsActive) ?? desktop.MainWindow;
        if (owner == null)
            return RdpCertificateDecision.Reject;

        var viewModel = new RdpCertificatePromptViewModel(request);
        var window = new RdpCertificatePromptWindow(viewModel);
        lock (ActiveLock)
            ActiveWindows.Add(window);

        try
        {
            var dialog = window.ShowDialog<RdpCertificateDecision>(owner);
            var completed = await Task.WhenAny(dialog, Task.Delay(DecisionTimeout)).ConfigureAwait(true);
            if (completed != dialog)
            {
                if (window.IsVisible)
                    window.Close(RdpCertificateDecision.Reject);
                return RdpCertificateDecision.Reject;
            }

            return await dialog.ConfigureAwait(true);
        }
        catch
        {
            return RdpCertificateDecision.Reject;
        }
        finally
        {
            lock (ActiveLock)
                ActiveWindows.Remove(window);
        }
    }
}
