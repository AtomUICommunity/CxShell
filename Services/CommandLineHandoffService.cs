using System;
using System.Threading.Tasks;

namespace CxShell.Services;

public static class CommandLineHandoffService
{
    private static readonly object ChannelGate = new();
    private static SingleInstanceChannel? _activeChannel;

    /// <summary>
    /// Attempts to claim single-instance ownership for the current data
    /// directory. When another instance already owns the same data directory,
    /// forwards the launch arguments (or an activation ping when empty) to that
    /// instance and returns <see langword="false"/> so this process can exit.
    /// A failed forward is reported to the user instead of exiting silently,
    /// because a launch with no window at all looks exactly like a crash.
    /// </summary>
    public static bool TryAcquireSingleInstanceOrForward(string[] args, out IDisposable? instanceLifetime)
    {
        instanceLifetime = null;
        if (ShouldBypassSingleInstance(args))
            return true;

        var channel = new SingleInstanceChannel();
        if (channel.IsFirstInstance)
        {
            lock (ChannelGate)
                _activeChannel = channel;

            instanceLifetime = new ChannelRegistration(channel);
            return true;
        }

        var forwarded = channel.SendToFirstInstance(args);
        var pipeName = channel.PipeName;
        var lockFilePath = channel.LockFilePath;
        channel.Dispose();

        if (!forwarded)
        {
            StartupReporter.Log(
                $"Could not hand the launch to the running instance; pipe='{pipeName}' lock='{lockFilePath}'.");
            StartupReporter.ShowError(
                LocalizationService.Shared.Text("Startup.InstanceUnreachableTitle"),
                LocalizationService.Shared.Text("Startup.InstanceUnreachableMessage"));
        }

        return false;
    }

    public static void AttachHandler(Func<string[], Task> handler)
    {
        SingleInstanceChannel? channel;
        lock (ChannelGate)
            channel = _activeChannel;

        channel?.AttachHandler(handler);
    }

    internal static bool ShouldBypassSingleInstance(string[] args)
    {
        if (args.Length == 0)
            return false;

        if (ContainsArgument(args, "--rdp-smoke"))
            return true;

        var options = CommandLineLaunchOptions.Parse(args);
        return options.NewWindow;
    }

    private static bool ContainsArgument(string[] args, string expected)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, expected, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal sealed record HandoffPayload(string[] Args);

    private sealed class ChannelRegistration(SingleInstanceChannel channel) : IDisposable
    {
        public void Dispose()
        {
            lock (ChannelGate)
            {
                if (ReferenceEquals(_activeChannel, channel))
                    _activeChannel = null;
            }

            channel.Dispose();
        }
    }
}
