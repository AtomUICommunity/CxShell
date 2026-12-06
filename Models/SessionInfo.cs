using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace CxShell.Models;

public enum AuthMethod
{
    Password,
    PrivateKey
}

public enum SessionProtocol
{
    SSH,
    TELNET,
    RLOGIN,
    SFTP,
    SERIAL,
    FTP,
    RDP,
    VNC,
    Local
}

/// <summary>
/// A locally detected interactive shell. It is runtime-only and is attached
/// to a temporary <see cref="SessionInfo"/> when a local terminal tab opens.
/// </summary>
public sealed class LocalTerminalProfile
{
    public LocalTerminalProfile(
        string id,
        string name,
        string executablePath,
        IReadOnlyList<string>? arguments = null,
        bool supportsPosixShellFeatures = true,
        string? workingDirectory = null)
    {
        Id = id;
        Name = name;
        ExecutablePath = executablePath;
        Arguments = arguments?.ToArray() ?? [];
        SupportsPosixShellFeatures = supportsPosixShellFeatures;
        WorkingDirectory = workingDirectory;
    }

    public string Id { get; }
    public string Name { get; }
    public string ExecutablePath { get; }
    public IReadOnlyList<string> Arguments { get; }
    public bool SupportsPosixShellFeatures { get; }
    public string? WorkingDirectory { get; }

    public string CommandLine => string.Join(
        " ",
        new[] { ExecutablePath }.Concat(Arguments).Select(QuoteCommandLineArgument));

    public SessionInfo CreateSession()
    {
        return new SessionInfo
        {
            Name = Name,
            Host = "local",
            Port = 0,
            Protocol = SessionProtocol.Local,
            AutoReconnect = false,
            SendSessionKeepAlive = false,
            SendIdleString = false,
            RunLoginScriptFile = false,
            SshAutoOpenSftpPanel = false,
            SshAutoOpenMonitorPanel = false,
            TerminalType = "xterm-256color",
            TerminalEncoding = "utf-8",
            LocalTerminalProfile = this
        };
    }

    private static string QuoteCommandLineArgument(string value)
    {
        if (value.Length == 0)
            return "\"\"";

        if (!value.Any(char.IsWhiteSpace) && !value.Contains('"'))
            return value;

        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                builder.Append('\\', backslashes * 2 + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            builder.Append('\\', backslashes);
            backslashes = 0;
            builder.Append(character);
        }

        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }
}

public enum SshTunnelRuleType
{
    Local,
    Remote,
    Dynamic
}

public enum ProxyProtocol
{
    None,
    Http,
    Socks4,
    Socks4A,
    Socks5,
    SshPassthrough,
    JumpHost
}

public enum LoginScriptExecutionMode
{
    SendText,
    Python,
    Bash,
    PowerShell
}

public enum LoginScriptExecutionTarget
{
    Remote,
    Local
}

public class ProxySettings : INotifyPropertyChanged
{
    private string _nextProxyDisplay = string.Empty;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<ProxyProtocol>))]
    public ProxyProtocol Protocol { get; set; } = ProxyProtocol.None;

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<AuthMethod>))]
    public AuthMethod AuthMethod { get; set; } = AuthMethod.Password;

    public string PrivateKeyPath { get; set; } = string.Empty;
    public string PrivateKeyPassphrase { get; set; } = string.Empty;
    public bool UseAgent { get; set; }
    public bool UseSessionFile { get; set; }
    public string SessionFilePath { get; set; } = string.Empty;
    public Guid? NextProxyId { get; set; }

    [JsonIgnore]
    public string RuntimePrivateKeyPassphrase { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsEnabled => Protocol != ProxyProtocol.None && !string.IsNullOrWhiteSpace(Host) && Port is >= 1 and <= 65535;

    [JsonIgnore]
    public string DisplayName => IsEnabled
        ? string.IsNullOrWhiteSpace(Name) ? $"{TypeDisplay} {Host}:{Port}" : Name
        : "<无>";

    [JsonIgnore]
    public string TypeDisplay => Protocol switch
    {
        _ => GetTypeDisplay(Protocol)
    };

    [JsonIgnore]
    public string PortDisplay => Port > 0 ? Port.ToString() : string.Empty;

    [JsonIgnore]
    public string NextProxyDisplay
    {
        get => _nextProxyDisplay;
        set
        {
            if (_nextProxyDisplay == value)
                return;

            _nextProxyDisplay = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NextProxyDisplay)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string GetTypeDisplay(ProxyProtocol protocol)
    {
        return protocol switch
        {
            ProxyProtocol.Http => "HTTP 1.1",
            ProxyProtocol.Socks4 => "SOCKS4",
            ProxyProtocol.Socks4A => "SOCKS4A",
            ProxyProtocol.Socks5 => "SOCKS5",
            ProxyProtocol.SshPassthrough => "SSH_PASSTHROUGH",
            ProxyProtocol.JumpHost => "JUMPHOST",
            _ => string.Empty
        };
    }
}

public class SshTunnelRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonConverter(typeof(JsonStringEnumConverter<SshTunnelRuleType>))]
    public SshTunnelRuleType Type { get; set; } = SshTunnelRuleType.Local;

    public string SourceHost { get; set; } = "localhost";
    public int ListenPort { get; set; }
    public bool AcceptLocalConnectionsOnly { get; set; } = true;
    public string DestinationHost { get; set; } = "localhost";
    public int DestinationPort { get; set; }
    public string Description { get; set; } = string.Empty;

    [JsonIgnore]
    public string TypeDisplay => Type switch
    {
        SshTunnelRuleType.Remote => "远程（传入）",
        SshTunnelRuleType.Dynamic => "Dynamic (SOCKS4/5)",
        _ => "本地（拨出）"
    };

    [JsonIgnore]
    public string ListenPortDisplay => ListenPort > 0 ? ListenPort.ToString() : string.Empty;

    [JsonIgnore]
    public string TargetDisplay => Type == SshTunnelRuleType.Dynamic
        ? "SOCKS4/5"
        : $"{DestinationHost}:{DestinationPort}";
}

public class LoginScriptRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Expect { get; set; } = string.Empty;
    public string Send { get; set; } = string.Empty;
    public bool HideText { get; set; }
    public bool IsRegex { get; set; }
    public bool KeepWatching { get; set; }
    public int SortOrder { get; set; }

    [JsonIgnore]
    public string SendDisplay => HideText
        ? new string('*', Send.Length)
        : Send;

    [JsonIgnore]
    public string MatchModeDisplay => IsRegex ? "Regex" : "Text";

    [JsonIgnore]
    public string TriggerModeDisplay => KeepWatching ? "Persistent" : "Once";
}

public class HighlightRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool IsEnabled { get; set; } = true;
    public string Keyword { get; set; } = string.Empty;
    public bool IsCaseSensitive { get; set; }
    public bool IsRegex { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ForegroundColor { get; set; } = "#000000";
    public string BackgroundColor { get; set; } = "#FFFF40";
    public bool UseTerminalColor { get; set; }
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    public int SortOrder { get; set; }

    [JsonIgnore]
    public string Preview => "Highlight";
}

public class HighlightSet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public ObservableCollection<HighlightRule> Rules { get; set; } = new();

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Highlight Set" : Name;
}

public class ApplicationSettings
{
    public const string DarkThemeMode = "Dark";
    public const string LightThemeMode = "Light";
    public const int CurrentSchemaVersion = 7;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string UiLanguage { get; set; } = "zh-CN";
    public string ThemeMode { get; set; } = DarkThemeMode;
    public bool ShowSessionManagerOnStartup { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    /// <summary>
    /// Set once the balloon explaining "closing only hides the window" has been
    /// shown, so the hint appears the first time a user closes the window and
    /// never again afterwards.
    /// </summary>
    public bool TrayMinimizeHintShown { get; set; }
    public bool AutoCheckForUpdates { get; set; } = true;
    public bool IncludePrereleaseUpdates { get; set; }
    public AgentProviderSettings AgentProvider { get; set; } = new();
    public AgentWebSettings AgentWeb { get; set; } = new();
    public ProxySettings GlobalProxy { get; set; } = new();
    public bool AgentAllowCommandExecution { get; set; } = true;
    public string AgentPermissionMode { get; set; } = "risk";
    public bool AgentRequireApprovalForDangerousCommands { get; set; } = true;
    public bool AgentRequireApprovalForChangeCommands { get; set; }
    public bool AgentReadOnlyMode { get; set; }
    public string AgentAllowedCommandPrefixes { get; set; } = string.Empty;
    public string AgentBlockedCommandPrefixes { get; set; } = string.Empty;
    public string BackgroundImagePath { get; set; } = string.Empty;
    public string BackgroundImagePosition { get; set; } = "Center";
    public int BackgroundImageOpacity { get; set; } = 100;
    public bool ConfirmSshHostKeyOnFirstConnection { get; set; } = true;
    public bool BlockChangedSshHostKeys { get; set; } = true;
    public bool ConfirmRdpCertificateOnFirstConnection { get; set; } = true;
    // Off by default: a rotated certificate should surface a prompt that shows the old
    // and new fingerprints, not a connection that silently fails with a spinning loader.
    public bool BlockChangedRdpCertificates { get; set; }
    public bool RecordTerminalSessions { get; set; }
    private int _recordingRetentionDays = 30;

    public int RecordingRetentionDays
    {
        get => _recordingRetentionDays;
        set => _recordingRetentionDays = Math.Clamp(value, 1, 3650);
    }
    public string BastionTokenEndpoint { get; set; } = string.Empty;
    public double SftpPanelWidth { get; set; } = 318;
    public double AgentPanelWidth { get; set; } = 360;
    public bool ShowTabBar { get; set; }
    public bool ShowSftpPanel { get; set; }
    public bool ShowMonitorPanel { get; set; }
    public bool ShowAgentPanel { get; set; }
    /// <summary>
    /// Opt in for the status bar under the session content. It starts hidden so
    /// a session gets the whole height, which matters most in windowed RDP and
    /// VNC sessions where the guest already draws its own taskbar at the
    /// bottom; the actions that used to live there are on the floating bar
    /// inside the session.
    /// </summary>
    public bool ShowStatusBar { get; set; }
    /// <summary>Shows the floating quick action bar inside RDP and VNC sessions.</summary>
    public bool ShowSessionQuickActions { get; set; } = true;
    /// <summary>
    /// Where the floating quick action bar was last dragged to, as a fraction
    /// (0-1) of the free area inside the session. Null keeps the default
    /// bottom right corner, so a fresh profile behaves the way it always did
    /// and a dragged bar keeps its relative spot when the window is resized.
    /// </summary>
    public double? QuickActionsBarX { get; set; }
    /// <summary>Vertical counterpart of <see cref="QuickActionsBarX"/>.</summary>
    public double? QuickActionsBarY { get; set; }
    /// <summary>Keeps the full screen connection bar pinned instead of auto hiding it.</summary>
    public bool FullScreenConnectionBarPinned { get; set; }
    public bool EnableCommandSuggestions { get; set; } = true;
    public bool AllowExternalLaunch { get; set; } = true;
    public bool ConfirmExternalLaunch { get; set; } = true;
    public bool RegisterExternalUrlProtocols { get; set; }
    public List<string> TrustedExternalLaunchTargets { get; set; } = new();
}

public class SessionInfo
{
    public const int DefaultVncFramebufferUpdateDelayMilliseconds = 33;
    public const int DefaultVncCompressionLevel = 3;
    public const int DefaultVncJpegQualityLevel = 60;
    public const int DefaultVncScalePercent = 100;
    public const int DefaultSshMonitorRefreshIntervalSeconds = 2;
    public const int MinSshMonitorRefreshIntervalSeconds = 1;
    public const int MaxSshMonitorRefreshIntervalSeconds = 30;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public Guid? GroupId { get; set; }
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = string.Empty;
    public ProxySettings Proxy { get; set; } = new();
    public List<ProxySettings> ProxyServers { get; set; } = new();
    public Guid? SelectedProxyId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<SessionProtocol>))]
    public SessionProtocol Protocol { get; set; } = SessionProtocol.SSH;

    /// <summary>
    /// Runtime-only shell metadata for <see cref="SessionProtocol.Local"/>.
    /// Local terminal tabs are never persisted as remote sessions.
    /// </summary>
    [JsonIgnore]
    public LocalTerminalProfile? LocalTerminalProfile { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<AuthMethod>))]
    public AuthMethod AuthMethod { get; set; } = AuthMethod.Password;

    public string Password { get; set; } = string.Empty;
    public string? PrivateKeyPath { get; set; }
    public string PrivateKeyPassphrase { get; set; } = string.Empty;

    [JsonIgnore]
    public string RuntimePrivateKeyPassphrase { get; set; } = string.Empty;

    public bool AutoReconnect { get; set; } = true;
    public int ReconnectIntervalSeconds { get; set; } = 30;
    public int ReconnectLimitMinutes { get; set; }
    public bool SendSessionKeepAlive { get; set; } = true;
    public int SessionKeepAliveIntervalSeconds { get; set; } = 60;
    public bool SendIdleString { get; set; }
    public int IdleStringIntervalSeconds { get; set; }
    public string IdleString { get; set; } = string.Empty;
    public bool TcpKeepAlive { get; set; }
    public string TerminalType { get; set; } = "xterm";
    public int TerminalColumns { get; set; } = 80;
    public int TerminalRows { get; set; } = 24;
    public bool TerminalFixedSize { get; set; }
    public bool TerminalResetSizeOnConnect { get; set; }
    public int TerminalScrollbackSize { get; set; } = 1024;
    public bool TerminalPushClearedScreenToScrollback { get; set; } = true;
    public string TerminalEncoding { get; set; } = "utf-8";
    public bool TerminalTreatAmbiguousAsWide { get; set; }
    public string TerminalSendLineEnding { get; set; } = "CR";
    public string TerminalReceiveLineEnding { get; set; } = "AUTO";
    public string TerminalKeyboardFunctionKeyMode { get; set; } = "Default";
    public string TerminalKeyboardMappingFile { get; set; } = string.Empty;
    public string TerminalDeleteKeySequence { get; set; } = "VT220";
    public string TerminalBackspaceKeySequence { get; set; } = "Backspace";
    public bool TerminalLeftAltAsMeta { get; set; }
    public bool TerminalRightAltAsMeta { get; set; }
    public bool TerminalCtrlAltAsAltGr { get; set; } = true;
    public bool TerminalVtAutoWrapMode { get; set; } = true;
    public bool TerminalVtOriginMode { get; set; }
    public bool TerminalVtReverseVideoMode { get; set; }
    public bool TerminalVtNewLineMode { get; set; }
    public bool TerminalVtInsertMode { get; set; }
    public bool TerminalVtEchoMode { get; set; }
    public string TerminalVtCursorKeyMode { get; set; } = "Normal";
    public string TerminalVtNumericKeypadMode { get; set; } = "Normal";
    public bool TerminalAdvancedUseApplicationCursorMode { get; set; } = true;
    public bool TerminalAdvancedShiftLimitsApplicationCursorMode { get; set; } = true;
    public bool TerminalAdvancedClearScreenBackground { get; set; } = true;
    public bool TerminalAdvancedScrollToBottomOnInputOutput { get; set; } = true;
    public bool TerminalAdvancedSuspendScrollToBottomOnScrollLock { get; set; }
    public bool TerminalAdvancedScrollToBottomByKey { get; set; }
    public bool TerminalAdvancedDestructiveBackspace { get; set; }
    public bool TerminalAdvancedDuplicateSessionCd { get; set; } = true;
    public string TerminalAdvancedPreinputString { get; set; } = string.Empty;
    public bool TerminalAdvancedUseRxvtHomeEnd { get; set; }
    public bool TerminalAdvancedDisableBlinkingText { get; set; }
    public bool TerminalAdvancedDisableTitleChange { get; set; }
    public bool TerminalAdvancedAllowTitleChange { get; set; }
    public bool TerminalAdvancedAllowOsc52Clipboard { get; set; }
    public bool TerminalAdvancedDisableTerminalPrint { get; set; }
    public bool TerminalAdvancedDisableAlternateScreen { get; set; }
    public bool TerminalAdvancedIgnoreResizeRequest { get; set; } = true;
    public string TerminalAdvancedAnswerback { get; set; } = "CxShell";
    public bool TerminalAdvancedUseBuiltinLineDrawing { get; set; } = true;
    public bool TerminalAdvancedUseBuiltinPowerline { get; set; } = true;
    public string AppearanceColorScheme { get; set; } = "XTerm";
    public string AppearanceForegroundColor { get; set; } = "#CCCCCC";
    public string AppearanceBoldForegroundColor { get; set; } = "#33FF33";
    public string AppearanceBackgroundColor { get; set; } = "#000000";
    public string AppearanceAnsiColors { get; set; } = "#000000;#CC0000;#4E9A06;#C4A000;#3465A4;#75507B;#06989A;#D3D7CF;#555753;#EF2929;#8AE234;#FCE94F;#729FCF;#AD7FA8;#34E2E2;#EEEEEC";
    public string AppearanceFontFamily { get; set; } = "DejaVu Sans Mono";
    public string AppearanceFontStyle { get; set; } = "Normal";
    public int AppearanceFontSize { get; set; } = 14;
    public string AppearanceCjkFontFamily { get; set; } = "DejaVu Sans Mono";
    public string AppearanceCjkFontStyle { get; set; } = "Normal";
    public int AppearanceCjkFontSize { get; set; } = 14;
    public bool AppearanceUseVariablePitchFont { get; set; }
    public string AppearanceFontQuality { get; set; } = "Default";
    public string AppearanceBoldTextMode { get; set; } = "ColorAndFont";
    public string AppearanceCursorColor { get; set; } = "#00FF00";
    public string AppearanceCursorTextColor { get; set; } = "#000000";
    public bool AppearanceUseBlinkingCursor { get; set; }
    public int AppearanceCursorBlinkSpeedMilliseconds { get; set; } = 500;
    public string AppearanceCursorShape { get; set; } = "Block";
    public int AppearanceWindowPaddingTop { get; set; } = 5;
    public int AppearanceWindowPaddingBottom { get; set; } = 5;
    public int AppearanceWindowPaddingLeft { get; set; } = 5;
    public int AppearanceWindowPaddingRight { get; set; } = 5;
    public int AppearanceLineSpacing { get; set; }
    public int AppearanceCharacterSpacing { get; set; }
    public string AppearanceTabColorMode { get; set; } = "Default";
    public string AppearanceTabCustomColor { get; set; } = "#000000";
    public string AppearanceTabIcon { get; set; } = "Default";
    public string AppearanceBackgroundImagePath { get; set; } = string.Empty;
    public string AppearanceBackgroundImagePosition { get; set; } = "Center";
    public int AppearanceBackgroundImageOpacity { get; set; } = 100;
    public string AppearanceHighlightSetId { get; set; } = "None";
    public ObservableCollection<HighlightSet> AppearanceHighlightSets { get; set; } = new();
    public string AdvancedQuickCommandSet { get; set; } = "<<所有命令>>";
    public bool AdvancedDisableQuickCommandShortcuts { get; set; }
    public int AdvancedFtpPort { get; set; } = 21;
    public int AdvancedCharacterDelayMilliseconds { get; set; }
    public bool AdvancedUseLineDelay { get; set; } = true;
    public int AdvancedLineDelayMilliseconds { get; set; }
    public bool AdvancedUsePromptDelay { get; set; }
    public string AdvancedPromptText { get; set; } = string.Empty;
    public int AdvancedPromptMaxWaitMilliseconds { get; set; }
    public bool AdvancedUseNagle { get; set; }
    public string AdvancedIpVersion { get; set; } = "Auto";
    public bool AdvancedTraceSshProtocol { get; set; }
    public bool AdvancedTraceSshTunneling { get; set; }
    public bool AdvancedTraceSshPackets { get; set; }
    public bool AdvancedTraceTelnetOptions { get; set; }
    public string AdvancedBellMode { get; set; } = "Default";
    public string AdvancedBellSoundPath { get; set; } = string.Empty;
    public bool AdvancedBellFlashInactiveWindow { get; set; }
    public int AdvancedBellIgnoreRepeatedSeconds { get; set; } = 3;
    public int AdvancedBellReactivateAfterSeconds { get; set; } = 3;
    public string AdvancedLogFilePath { get; set; } = "%n_%Y-%m-%d_%t.log";
    public bool AdvancedLogOverwriteExisting { get; set; } = true;
    public bool AdvancedLogStartOnConnect { get; set; }
    public bool AdvancedLogPromptFileOnStart { get; set; }
    public int AdvancedLogRetentionDays { get; set; }
    public bool AdvancedLogUseRtf { get; set; }
    public bool AdvancedLogIncludeTerminalCodes { get; set; }
    public string AdvancedLogEncoding { get; set; } = "Utf16Le";
    public bool AdvancedLogWriteTimestamp { get; set; }
    public string AdvancedLogTimestampFormat { get; set; } = "[%a]";
    public bool EnableLoginScriptRules { get; set; } = true;
    public List<LoginScriptRule> LoginScriptRules { get; set; } = new();
    public bool RunLoginScriptFile { get; set; }
    public string LoginScriptFilePath { get; set; } = string.Empty;
    public string LoginScriptParameters { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter<LoginScriptExecutionMode>))]
    public LoginScriptExecutionMode LoginScriptExecutionMode { get; set; } = LoginScriptExecutionMode.SendText;
    [JsonConverter(typeof(JsonStringEnumConverter<LoginScriptExecutionTarget>))]
    public LoginScriptExecutionTarget LoginScriptExecutionTarget { get; set; } = LoginScriptExecutionTarget.Remote;
    public string LoginScriptInterpreter { get; set; } = string.Empty;
    public string SshRemoteCommand { get; set; } = string.Empty;
    public string SshVersionPolicy { get; set; } = "Ssh2Only";
    public bool SshUseXagent { get; set; }
    public bool SshForwardAgent { get; set; }
    public bool SshUseCompression { get; set; }
    public bool SshNoTerminal { get; set; }
    public bool SshAcceptAndSaveHostKey { get; set; }
    public bool SshAutoOpenSftpPanel { get; set; }
    public bool SshAutoOpenMonitorPanel { get; set; }
    public bool SshEnableServerMonitoring { get; set; } = true;
    public bool SshEnableMonitorNetworkLatency { get; set; }
    private int _sshMonitorRefreshIntervalSeconds = DefaultSshMonitorRefreshIntervalSeconds;

    public int SshMonitorRefreshIntervalSeconds
    {
        get => _sshMonitorRefreshIntervalSeconds;
        set => _sshMonitorRefreshIntervalSeconds = Math.Clamp(
            value,
            MinSshMonitorRefreshIntervalSeconds,
            MaxSshMonitorRefreshIntervalSeconds);
    }
    // Kept for older config files and older app versions.
    public bool SshDoNotStartFileManager { get; set; } = true;
    public string SshCipherAlgorithms { get; set; } = string.Empty;
    public string SshMacAlgorithms { get; set; } = string.Empty;
    public string SshKeyExchangeAlgorithms { get; set; } = string.Empty;
    public List<SshTunnelRule> SshTunnelRules { get; set; } = new();
    public bool SshAutoRestoreTunnels { get; set; } = true;
    public bool SshForwardX11 { get; set; } = true;
    public bool SshX11UseBuiltinServer { get; set; }
    public bool SshX11UseXmanager { get; set; } = true;
    public string SshX11Display { get; set; } = "localhost:0.0";
    public bool TelnetUseXDisplayLocation { get; set; } = true;
    public string TelnetXDisplayLocation { get; set; } = "$PCADDR:0.0";
    public string TelnetOptionMode { get; set; } = "Passive";
    public bool TelnetForceCharacterAtATime { get; set; }
    public string TelnetUsernamePrompt { get; set; } = "ogin:";
    public string TelnetPasswordPrompt { get; set; } = "assword:";
    public string RloginPasswordPrompt { get; set; } = "assword:";
    public int RloginTerminalSpeed { get; set; } = 38400;
    public string SftpLocalStartDirectory { get; set; } = string.Empty;
    public string SftpRemoteStartDirectory { get; set; } = string.Empty;
    public bool SftpFollowTerminalDirectory { get; set; } = true;
    public bool SftpUseCustomServer { get; set; }
    public string SftpCustomServerCommand { get; set; } = string.Empty;
    public bool FileTransferAlwaysAskDownloadFolder { get; set; } = true;
    public string FileTransferDownloadDirectory { get; set; } = string.Empty;
    public string FileTransferUploadDirectory { get; set; } = string.Empty;
    public string FileTransferDuplicateAction { get; set; } = "AutoRename";
    public string FileTransferUploadProtocol { get; set; } = "Auto";
    public int FileTransferXymodemBlockSize { get; set; } = 128;
    public string FileTransferXmodemUploadCommand { get; set; } = "rx";
    public string FileTransferYmodemUploadCommand { get; set; } = "rb -E";
    public bool FileTransferZmodemAutoActivate { get; set; } = true;
    public string FileTransferZmodemUploadCommand { get; set; } = "rz -E";
    public string SerialPortName { get; set; } = "COM1";
    public int SerialBaudRate { get; set; } = 9600;
    public int SerialDataBits { get; set; } = 8;
    public string SerialParity { get; set; } = "None";
    public string SerialStopBits { get; set; } = "One";
    public string SerialFlowControl { get; set; } = "None";
    public string RdpWindowSize { get; set; } = "WorkSpace";
    public int RdpDesktopWidth { get; set; } = 1920;
    public int RdpDesktopHeight { get; set; } = 1080;
    public string RdpResizeMode { get; set; } = "SmartReconnect";
    public string RdpScreenScale { get; set; } = "Auto";
    public string RdpDpiPolicy { get; set; } = "FollowLocal";
    /// <summary>Frame presentation strategy: Auto, Coalesce, FrameMarker or Legacy.</summary>
    public string RdpFrameStrategy { get; set; } = "Auto";
    public string RdpColorQuality { get; set; } = "32";
    /// <summary>Preferred RDP security mode: Auto, Negotiate, NLA, TLS or RDP.</summary>
    public string RdpSecurityMode { get; set; } = "Auto";
    /// <summary>RDP window mode: Default (main window tab), MultiTab (standalone multi-tab RDP window), or Standalone (detached single-session window with multi-monitor support).</summary>
    public string RdpWindowMode { get; set; } = "Default";
    public bool RdpOpenInStandaloneWindow { get; set; }

    public string ResolveEffectiveRdpWindowMode()
    {
        if (string.Equals(RdpWindowMode, "MultiTab", StringComparison.OrdinalIgnoreCase))
            return "MultiTab";
        if (string.Equals(RdpWindowMode, "Standalone", StringComparison.OrdinalIgnoreCase))
            return "Standalone";
        if (string.Equals(RdpWindowMode, "Default", StringComparison.OrdinalIgnoreCase) && RdpOpenInStandaloneWindow)
            return "MultiTab";
        return RdpOpenInStandaloneWindow ? "MultiTab" : "Default";
    }
    public bool RdpApplyKeyCombinations { get; set; } = true;
    public bool RdpSyncLockKeys { get; set; } = true;
    public bool RdpEnableClipboardLock { get; set; } = true;
    public bool RdpClipboardEnabled { get; set; } = true;
    /// <summary>Send PERF_DISABLE_WALLPAPER so the server skips the desktop wallpaper.</summary>
    public bool RdpDisableWallpaper { get; set; } = true;
    /// <summary>
    /// Negotiate MS-RDPEGFX so the server sends complete logical frames. On by
    /// default now that the graphics DVC is registered by its addin name
    /// ("rdpgfx"): the first desktop frame arrives complete (~5 ms) instead of
    /// being coalesced from legacy bitmap strips (~700 ms). Servers that reject
    /// the pipeline still connect - the bridge retries once without EGFX.
    /// </summary>
    public bool RdpGraphicsPipelineEnabled { get; set; } = true;
    public bool RdpH264Enabled { get; set; }
    public bool RdpRedirectDrives { get; set; }
    public string RdpDriveName { get; set; } = "CxShell";
    public string RdpDrivePath { get; set; } = string.Empty;
    public string RdpAudioMode { get; set; } = "DoNotPlay";
    public bool RdpAudioCapture { get; set; } = true;
    public bool RdpMicrophoneEnabled { get; set; }
    public bool RdpUseSshTunnel { get; set; }
    public string RdpSshHost { get; set; } = string.Empty;
    public int RdpSshPort { get; set; } = 22;
    public string RdpSshUsername { get; set; } = string.Empty;
    public string RdpSshPassword { get; set; } = string.Empty;
    public bool RdpSshUsePrivateKey { get; set; }
    public string RdpSshPrivateKeyPath { get; set; } = string.Empty;
    public string VncDisplayMode { get; set; } = "Fit";
    public int VncScalePercent { get; set; } = DefaultVncScalePercent;
    public string VncResizeMode { get; set; } = "None";
    public bool VncReadOnlyMode { get; set; }
    public bool VncEnableKeyboardInput { get; set; } = true;
    public bool VncEnableMouseInput { get; set; } = true;
    public bool VncCaptureShortcuts { get; set; } = true;
    public string VncCursorMode { get; set; } = "Default";
    public bool VncShowToolbarButtons { get; set; } = true;
    public string VncClipboardMode { get; set; } = "ManualAndRemoteToLocal";
    public string VncEncodingProfile { get; set; } = "Compatibility";
    public int VncFramebufferUpdateDelayMilliseconds { get; set; } = DefaultVncFramebufferUpdateDelayMilliseconds;
    public int VncCompressionLevel { get; set; } = DefaultVncCompressionLevel;
    public int VncJpegQualityLevel { get; set; } = DefaultVncJpegQualityLevel;
    public string VncJpegSubsampling { get; set; } = "ChrominanceSubsampling4X";
    public bool VncUseSshTunnel { get; set; }
    public string VncSshHost { get; set; } = string.Empty;
    public int VncSshPort { get; set; } = 22;
    public string VncSshUsername { get; set; } = string.Empty;
    public string VncSshPassword { get; set; } = string.Empty;
    public bool VncSshUsePrivateKey { get; set; }
    public string VncSshPrivateKeyPath { get; set; } = string.Empty;
    public string VncSshRemoteHost { get; set; } = "127.0.0.1";
    public int VncSshRemotePort { get; set; } = 5901;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
