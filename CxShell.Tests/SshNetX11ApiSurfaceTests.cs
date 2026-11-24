using System.Reflection;
using Renci.SshNet;

namespace CxShell.Tests;

public sealed class SshNetX11ApiSurfaceTests
{
    [Fact]
    public void X11RequestIsNotExposedThroughSupportedSshClientApi()
    {
        Assembly assembly = typeof(SshClient).Assembly;
        Type? channelSession = assembly.GetType("Renci.SshNet.Channels.ChannelSession");
        MethodInfo? requestMethod = channelSession?.GetMethod(
            "SendX11ForwardingRequest",
            BindingFlags.Public | BindingFlags.Instance);
        bool publicClientHasX11EntryPoint = typeof(SshClient)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Any(method => method.Name.Contains("X11", StringComparison.OrdinalIgnoreCase))
            || typeof(SshClient)
                .GetEvents(BindingFlags.Public | BindingFlags.Instance)
                .Any(@event => @event.Name.Contains("X11", StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(channelSession);
        Assert.False(channelSession!.IsVisible);
        Assert.NotNull(requestMethod);
        Assert.True(requestMethod!.IsPublic);
        Assert.False(publicClientHasX11EntryPoint);
    }

    [Fact]
    public void ShellStreamAndDescriptorTargetsExistForAotAndAgentForwarding()
    {
        MethodInfo? changeWindowSize = typeof(ShellStream).GetMethod(
            nameof(ShellStream.ChangeWindowSize),
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: [typeof(uint), typeof(uint), typeof(uint), typeof(uint)],
            modifiers: null);
        Assert.NotNull(changeWindowSize);
        Assert.True(changeWindowSize!.IsPublic);

        FieldInfo? channelField = typeof(ShellStream).GetField(
            "_channel",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(channelField);

        Assembly sshNetAssembly = typeof(SshClient).Assembly;
        Type? channelType = sshNetAssembly.GetType("Renci.SshNet.Channels.Channel");
        Assert.NotNull(channelType);
        Assert.NotNull(channelType!.GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic));
        Assert.NotNull(channelType.GetProperty("RemoteChannelNumber", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        Type? sessionType = sshNetAssembly.GetType("Renci.SshNet.Session");
        Assert.NotNull(sessionType);
        foreach (string eventName in new[]
                 {
                     "ChannelOpenReceived",
                     "ChannelDataReceived",
                     "ChannelEofReceived",
                     "ChannelCloseReceived"
                 })
        {
            Assert.NotNull(sessionType!.GetEvent(eventName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        }

        MethodInfo? sendMessage = sessionType!
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method =>
                method.Name.EndsWith("SendMessage", StringComparison.Ordinal) &&
                method.GetParameters() is [{ ParameterType.Name: "Message" }]);
        Assert.NotNull(sendMessage);

        Type? messageEventArgsType = sshNetAssembly.GetType("Renci.SshNet.MessageEventArgs`1");
        Assert.NotNull(messageEventArgsType);
        Assert.NotNull(messageEventArgsType!.GetProperty("Message", BindingFlags.Instance | BindingFlags.Public));
    }
}
