using System;
using System.Collections.ObjectModel;
using AtomUI.Desktop.Controls;
using CxShell.Models;
using CxShell.Services;
using CxShell.Services.Agent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CxShell.ViewModels;

public sealed partial class KnownSshHostKeyItemViewModel : ObservableObject
{
    private readonly Func<KnownSshHostKeyItemViewModel, Task> _remove;

    public KnownSshHostKeyItemViewModel(
        KnownSshHostKey hostKey,
        Func<KnownSshHostKeyItemViewModel, Task> remove)
    {
        HostKey = hostKey;
        _remove = remove;
    }

    public KnownSshHostKey HostKey { get; }
    public string EndpointText => $"{HostKey.Host}:{HostKey.Port}";
    public string KeyTypeText => HostKey.KeyType;
    public string FingerprintText => HostKey.Fingerprint;
    public string LastSeenText => string.Format(
        LocalizationService.Shared.Text("ApplicationSettings.SshLastSeen"),
        HostKey.LastSeenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    public string RemoveText => LocalizationService.Shared.Text("ApplicationSettings.SshRemoveKnownHost");

    [RelayCommand]
    private async Task Remove()
    {
        await _remove(this);
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(LastSeenText));
        OnPropertyChanged(nameof(RemoveText));
    }
}

public sealed partial class KnownRdpCertificateItemViewModel : ObservableObject
{
    private readonly Func<KnownRdpCertificateItemViewModel, Task> _remove;

    public KnownRdpCertificateItemViewModel(
        KnownRdpCertificate certificate,
        Func<KnownRdpCertificateItemViewModel, Task> remove)
    {
        Certificate = certificate;
        _remove = remove;
    }

    public KnownRdpCertificate Certificate { get; }
    public string EndpointText => $"{Certificate.Host}:{Certificate.Port}";
    public string CommonNameText => string.IsNullOrWhiteSpace(Certificate.CommonName)
        ? LocalizationService.Shared.Text("ApplicationSettings.RdpCertificateNoCommonName")
        : Certificate.CommonName;
    public string FingerprintText => RdpCertificatePromptViewModel.FormatFingerprint(Certificate.Fingerprint);
    public string LastSeenText => string.Format(
        LocalizationService.Shared.Text("ApplicationSettings.SshLastSeen"),
        Certificate.LastSeenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    public string RemoveText => LocalizationService.Shared.Text("ApplicationSettings.RdpRemoveCertificate");

    [RelayCommand]
    private async Task Remove()
    {
        await _remove(this);
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(CommonNameText));
        OnPropertyChanged(nameof(LastSeenText));
        OnPropertyChanged(nameof(RemoveText));
    }
}

public partial class ApplicationSettingsViewModel : ObservableObject
{
    private readonly ApplicationSettings _settings;
    private readonly Action<ApplicationSettings> _saveSettings;
    private readonly Action<string> _applyLanguage;
    private readonly Action<string> _applyTheme;
    private readonly LocalizationService _localization = LocalizationService.Shared;
    private readonly SshHostKeyTrustService _hostKeyTrust = SshHostKeyTrustService.Shared;
    private readonly RdpCertificateTrustService _certificateTrust = RdpCertificateTrustService.Shared;

    public Func<KnownSshHostKey, Task<bool>>? ConfirmRemoveKnownHostAsync { get; set; }
    public Func<KnownRdpCertificate, Task<bool>>? ConfirmRemoveRdpCertificateAsync { get; set; }

    [ObservableProperty] private bool _showSessionManagerOnStartup;
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _showTabBar;
    [ObservableProperty] private bool _showSftpPanel;
    [ObservableProperty] private bool _showMonitorPanel;
    [ObservableProperty] private bool _showAgentPanel;
    [ObservableProperty] private bool _showStatusBar;
    [ObservableProperty] private bool _showSessionQuickActions = true;
    [ObservableProperty] private bool _enableCommandSuggestions;
    [ObservableProperty] private string _themeMode;
    [ObservableProperty] private bool _autoCheckForUpdates;
    [ObservableProperty] private bool _includePrereleaseUpdates;
    [ObservableProperty] private bool _confirmSshHostKeyOnFirstConnection;
    [ObservableProperty] private bool _blockChangedSshHostKeys;
    [ObservableProperty] private bool _confirmRdpCertificateOnFirstConnection;
    [ObservableProperty] private bool _blockChangedRdpCertificates;
    [ObservableProperty] private bool _allowExternalLaunch;
    [ObservableProperty] private bool _confirmExternalLaunch;
    [ObservableProperty] private bool _registerExternalUrlProtocols;
    [ObservableProperty] private bool _recordTerminalSessions;
    [ObservableProperty] private int _recordingRetentionDays;
    [ObservableProperty] private string _uiLanguage;
    [ObservableProperty] private bool _agentEnabled;
    [ObservableProperty] private ISelectOption? _agentPermissionModeOption;
    [ObservableProperty] private bool _agentAllowCommandExecution;
    [ObservableProperty] private bool _agentRequireApprovalForDangerousCommands;
    [ObservableProperty] private bool _agentRequireApprovalForChangeCommands;
    [ObservableProperty] private bool _agentReadOnlyMode;
    [ObservableProperty] private string _agentAllowedCommandPrefixes;
    [ObservableProperty] private string _agentBlockedCommandPrefixes;
    [ObservableProperty] private string _agentProviderName;
    [ObservableProperty] private ISelectOption? _agentProviderTypeOption;
    [ObservableProperty] private string _agentBaseUrl;
    [ObservableProperty] private string _agentModel;
    [ObservableProperty] private ISelectOption? _agentModelOption;
    [ObservableProperty] private bool _isAgentModelPickerOpen;
    [ObservableProperty] private string _agentApiKey;
    [ObservableProperty] private int _agentRequestTimeoutSeconds;
    [ObservableProperty] private bool _agentWebEnabled;
    [ObservableProperty] private string _agentSearxngBaseUrl;
    [ObservableProperty] private bool _agentAllowPrivateNetwork;
    [ObservableProperty] private string _agentAllowedPrivateHosts;
    [ObservableProperty] private int _agentWebMaxResults;
    [ObservableProperty] private int _agentWebMaxFetchCharacters;
    [ObservableProperty] private bool _globalProxyEnabled;
    [ObservableProperty] private ISelectOption? _globalProxyTypeOption;
    [ObservableProperty] private string _globalProxyHost;
    [ObservableProperty] private int _globalProxyPort;
    [ObservableProperty] private string _globalProxyUsername;
    [ObservableProperty] private string _globalProxyPassword;
    [ObservableProperty] private string _backgroundImagePath = string.Empty;
    [ObservableProperty] private ISelectOption? _backgroundImagePositionOption;
    [ObservableProperty] private int _backgroundImageOpacity = 100;
    [ObservableProperty] private string _agentStatusText = string.Empty;
    [ObservableProperty] private bool _agentIsReady;
    [ObservableProperty] private string _agentModelCatalogStatus = string.Empty;

    private readonly AgentModelCatalogClient _agentModelCatalogClient;

    public ObservableCollection<KnownSshHostKeyItemViewModel> KnownHosts { get; } = new();
    public ObservableCollection<KnownRdpCertificateItemViewModel> KnownRdpCertificates { get; } = new();
    public ObservableCollection<ISelectOption> AgentPermissionModeOptions { get; } = new();
    public ObservableCollection<ISelectOption> AgentProviderTypeOptions { get; } = new();
    public ObservableCollection<ISelectOption> AgentModelOptions { get; } = new();
    public ObservableCollection<ISelectOption> GlobalProxyTypeOptions { get; } = new();
    public ObservableCollection<ISelectOption> BackgroundImagePositionOptions { get; } = new();

    public string TitleText => Text("ApplicationSettings.Title");
    public string GeneralText => Text("ApplicationSettings.General");
    public string StartupText => Text("ApplicationSettings.Startup");
    public string WindowText => Text("ApplicationSettings.Window");
    public string MinimizeToTrayOnCloseText => Text("ApplicationSettings.MinimizeToTrayOnClose");
    public bool IsMinimizeToTraySupported => OperatingSystem.IsWindows();
    public string AppearanceText => Text("ApplicationSettings.Appearance");
    public string ThemeText => Text("ApplicationSettings.Theme");
    public string DarkThemeText => Text("ApplicationSettings.DarkTheme");
    public string LightThemeText => Text("ApplicationSettings.LightTheme");
    public string UpdatesText => Text("ApplicationSettings.Updates");
    public string LanguageText => Text("ApplicationSettings.Language");
    public string SshSecurityText => Text("ApplicationSettings.SshSecurity");
    public string ExternalLaunchText => Text("ApplicationSettings.ExternalLaunch");
    public string AllowExternalLaunchText => Text("ApplicationSettings.AllowExternalLaunch");
    public string ConfirmExternalLaunchText => Text("ApplicationSettings.ConfirmExternalLaunch");
    public string RegisterExternalUrlProtocolsText => Text("ApplicationSettings.RegisterExternalUrlProtocols");
    public string ClearTrustedExternalLaunchTargetsText => Text("ApplicationSettings.ClearTrustedExternalLaunchTargets");
    public string ExternalLaunchTrustCountText => string.Format(
        Text("ApplicationSettings.ExternalLaunchTrustCount"),
        _settings.TrustedExternalLaunchTargets?.Count ?? 0);
    public string ConfirmSshHostKeyOnFirstConnectionText => Text("ApplicationSettings.ConfirmSshHostKeyOnFirstConnection");
    public string BlockChangedSshHostKeysText => Text("ApplicationSettings.BlockChangedSshHostKeys");
    public string KnownHostsText => Text("ApplicationSettings.KnownHosts");
    public string NoKnownHostsText => Text("ApplicationSettings.NoKnownHosts");
    public string RdpSecurityText => Text("ApplicationSettings.RdpSecurity");
    public string ConfirmRdpCertificateOnFirstConnectionText => Text("ApplicationSettings.ConfirmRdpCertificateOnFirstConnection");
    public string BlockChangedRdpCertificatesText => Text("ApplicationSettings.BlockChangedRdpCertificates");
    public string KnownRdpCertificatesText => Text("ApplicationSettings.KnownRdpCertificates");
    public string NoKnownRdpCertificatesText => Text("ApplicationSettings.NoKnownRdpCertificates");
    public string BuildRemoveRdpCertificateConfirmMessage(KnownRdpCertificate certificate) => string.Format(
        Text("ApplicationSettings.RdpRemoveCertificateConfirmMessage"),
        $"{certificate.Host}:{certificate.Port}");
    public string RemoveKnownHostConfirmTitleText => Text("ApplicationSettings.SshRemoveKnownHostConfirmTitle");
    public string RemoveRdpCertificateConfirmTitleText => Text("ApplicationSettings.RdpRemoveCertificateConfirmTitle");
    public string BuildRemoveKnownHostConfirmMessage(KnownSshHostKey hostKey) => string.Format(
        Text("ApplicationSettings.SshRemoveKnownHostConfirmMessage"),
        $"{hostKey.Host}:{hostKey.Port}");
    public string RecordingText => Text("ApplicationSettings.Recording");
    public string RecordTerminalSessionsText => Text("ApplicationSettings.RecordTerminalSessions");
    public string RecordingDescriptionText => Text("ApplicationSettings.RecordingDescription");
    public string RecordingRetentionText => Text("ApplicationSettings.RecordingRetention");
    public string RecordingDaysText => Text("ApplicationSettings.Days");
    public string ShowSessionManagerOnStartupText => Text("ApplicationSettings.ShowSessionManagerOnStartup");
    public string ShowTabBarText => Text("ApplicationSettings.ShowTabBar");
    public string ShowSftpPanelText => Text("ApplicationSettings.ShowSftpPanel");
    public string ShowMonitorPanelText => Text("ApplicationSettings.ShowMonitorPanel");
    public string ShowAgentPanelText => Text("ApplicationSettings.ShowAgentPanel");
    public string ShowStatusBarText => Text("ApplicationSettings.ShowStatusBar");
    public string ShowSessionQuickActionsText => Text("ApplicationSettings.ShowSessionQuickActions");
    public string EnableCommandSuggestionsText => Text("ApplicationSettings.EnableCommandSuggestions");
    public string AutoCheckForUpdatesText => Text("ApplicationSettings.AutoCheckForUpdates");
    public string IncludePrereleaseUpdatesText => Text("ApplicationSettings.IncludePrereleaseUpdates");
    public string NetworkText => Text("ApplicationSettings.Network");
    public string AgentText => Text("ApplicationSettings.Agent");
    public string AgentDescriptionText => Text("ApplicationSettings.AgentDescription");
    public string AgentEnabledText => Text("ApplicationSettings.AgentEnabled");
    public string AgentPermissionModeText => Text("ApplicationSettings.AgentPermissionMode");
    public string AgentPermissionModeDescriptionText => AgentPermissionPolicy.NormalizePermissionMode(
        AgentPermissionModeOption?.Content?.ToString()) switch
    {
        AgentPermissionPolicy.AskBeforeEachCommandMode => Text("ApplicationSettings.AgentPermissionModeAskDescription"),
        AgentPermissionPolicy.FullAccessMode => Text("ApplicationSettings.AgentPermissionModeFullDescription"),
        _ => Text("ApplicationSettings.AgentPermissionModeRiskDescription")
    };
    public string AgentAllowCommandExecutionText => Text("ApplicationSettings.AgentAllowCommandExecution");
    public string AgentRequireApprovalForDangerousCommandsText => Text("ApplicationSettings.AgentRequireApprovalForDangerousCommands");
    public string AgentRequireApprovalForChangeCommandsText => Text("ApplicationSettings.AgentRequireApprovalForChangeCommands");
    public string AgentReadOnlyModeText => Text("ApplicationSettings.AgentReadOnlyMode");
    public string AgentAllowedCommandPrefixesText => Text("ApplicationSettings.AgentAllowedCommandPrefixes");
    public string AgentBlockedCommandPrefixesText => Text("ApplicationSettings.AgentBlockedCommandPrefixes");
    public string AgentCommandPolicyDescriptionText => Text("ApplicationSettings.AgentCommandPolicyDescription");
    public string AgentProviderText => Text("ApplicationSettings.AgentProvider");
    public string AgentProviderTypeText => EnsureAgentProvider().Type switch
    {
        AgentProviderType.AnthropicMessages => Text("ApplicationSettings.AgentProviderTypeAnthropic"),
        AgentProviderType.OpenAiResponses => Text("ApplicationSettings.AgentProviderTypeResponses"),
        _ => Text("ApplicationSettings.AgentProviderTypeChat")
    };
    public string AgentProviderNameText => Text("ApplicationSettings.AgentProviderName");
    public string AgentBaseUrlText => Text("ApplicationSettings.AgentBaseUrl");
    public string AgentModelText => Text("ApplicationSettings.AgentModel");
    public string AgentPlanKeyText => Text("ApplicationSettings.AgentPlanKey");
    public string AgentPlanKeyDescriptionText => Text("ApplicationSettings.AgentPlanKeyDescription");
    public string AgentRequestTimeoutText => Text("ApplicationSettings.AgentRequestTimeout");
    public string AgentRefreshModelsText => Text("ApplicationSettings.AgentRefreshModels");
    public string AgentModelCatalogStatusText => AgentModelCatalogStatus;
    public string AgentModelCatalogSummaryText => string.Format(
        Text("ApplicationSettings.AgentModelCatalogSummary"),
        AgentModelOptions.Count);
    public string AgentWebText => Text("ApplicationSettings.AgentWeb");
    public string AgentWebEnabledText => Text("ApplicationSettings.AgentWebEnabled");
    public string AgentSearxngBaseUrlText => Text("ApplicationSettings.AgentSearxngBaseUrl");
    public string AgentAllowPrivateNetworkText => Text("ApplicationSettings.AgentAllowPrivateNetwork");
    public string AgentAllowedPrivateHostsText => Text("ApplicationSettings.AgentAllowedPrivateHosts");
    public string AgentWebMaxResultsText => Text("ApplicationSettings.AgentWebMaxResults");
    public string AgentWebMaxFetchCharactersText => Text("ApplicationSettings.AgentWebMaxFetchCharacters");
    public string GlobalProxyText => Text("ApplicationSettings.GlobalProxy");
    public string GlobalProxyEnabledText => Text("ApplicationSettings.GlobalProxyEnabled");
    public string GlobalProxyTypeText => Text("ApplicationSettings.GlobalProxyType");
    public string GlobalProxyHostText => Text("ApplicationSettings.GlobalProxyHost");
    public string GlobalProxyPortText => Text("ApplicationSettings.GlobalProxyPort");
    public string GlobalProxyUsernameText => Text("ApplicationSettings.GlobalProxyUsername");
    public string GlobalProxyPasswordText => Text("ApplicationSettings.GlobalProxyPassword");
    public string BackgroundImageText => Text("ApplicationSettings.BackgroundImage");
    public string BackgroundImageDescriptionText => Text("ApplicationSettings.BackgroundImageDescription");
    public string BackgroundImageFileText => Text("ApplicationSettings.BackgroundImageFile");
    public string BackgroundImagePositionText => Text("ApplicationSettings.BackgroundImagePosition");
    public string BackgroundImageOpacityText => Text("ApplicationSettings.BackgroundImageOpacity");
    public string AgentSecondsText => Text("ApplicationSettings.Seconds");
    public string AgentReadyText => Text("ApplicationSettings.AgentReady");
    public string ChineseText => Text("Language.Chinese");
    public string EnglishText => Text("Language.English");
    public string CloseText => Text("ApplicationSettings.Close");
    public bool HasKnownHosts => KnownHosts.Count > 0;
    public bool HasKnownRdpCertificates => KnownRdpCertificates.Count > 0;

    public bool IsDarkThemeSelected
    {
        get => string.Equals(ThemeMode, ApplicationSettings.DarkThemeMode, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value)
                ThemeMode = ApplicationSettings.DarkThemeMode;
        }
    }

    public bool IsLightThemeSelected
    {
        get => string.Equals(ThemeMode, ApplicationSettings.LightThemeMode, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value)
                ThemeMode = ApplicationSettings.LightThemeMode;
        }
    }

    public bool IsChineseSelected
    {
        get => string.Equals(UiLanguage, LocalizationService.Chinese, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value)
                UiLanguage = LocalizationService.Chinese;
        }
    }

    public bool IsEnglishSelected
    {
        get => string.Equals(UiLanguage, LocalizationService.English, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value)
                UiLanguage = LocalizationService.English;
        }
    }

    public ApplicationSettingsViewModel(
        ApplicationSettings settings,
        Action<ApplicationSettings> saveSettings,
        Action<string> applyLanguage,
        Action<string> applyTheme)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _saveSettings = saveSettings ?? throw new ArgumentNullException(nameof(saveSettings));
        _applyLanguage = applyLanguage ?? throw new ArgumentNullException(nameof(applyLanguage));
        _applyTheme = applyTheme ?? throw new ArgumentNullException(nameof(applyTheme));
        _agentModelCatalogClient = new AgentModelCatalogClient(
            globalProxyProvider: () => GetGlobalProxyIfEnabled());

        _showSessionManagerOnStartup = settings.ShowSessionManagerOnStartup;
        _minimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
        _showTabBar = settings.ShowTabBar;
        _showSftpPanel = settings.ShowSftpPanel;
        _showMonitorPanel = settings.ShowMonitorPanel;
        _showAgentPanel = settings.ShowAgentPanel;
        _showStatusBar = settings.ShowStatusBar;
        _showSessionQuickActions = settings.ShowSessionQuickActions;
        _enableCommandSuggestions = settings.EnableCommandSuggestions;
        _themeMode = NormalizeThemeMode(settings.ThemeMode);
        _autoCheckForUpdates = settings.AutoCheckForUpdates;
        _includePrereleaseUpdates = settings.IncludePrereleaseUpdates;
        _confirmSshHostKeyOnFirstConnection = settings.ConfirmSshHostKeyOnFirstConnection;
        _blockChangedSshHostKeys = settings.BlockChangedSshHostKeys;
        _confirmRdpCertificateOnFirstConnection = settings.ConfirmRdpCertificateOnFirstConnection;
        _blockChangedRdpCertificates = settings.BlockChangedRdpCertificates;
        _allowExternalLaunch = settings.AllowExternalLaunch;
        _confirmExternalLaunch = settings.ConfirmExternalLaunch;
        _registerExternalUrlProtocols = settings.RegisterExternalUrlProtocols;
        _recordTerminalSessions = settings.RecordTerminalSessions;
        _recordingRetentionDays = settings.RecordingRetentionDays;
        _uiLanguage = NormalizeLanguage(settings.UiLanguage);
        _backgroundImagePath = settings.BackgroundImagePath ?? string.Empty;
        _backgroundImageOpacity = Math.Clamp(settings.BackgroundImageOpacity, 0, 100);
        RebuildBackgroundImagePositionOptions(settings.BackgroundImagePosition);
        var agentProvider = EnsureAgentProvider();
        _agentEnabled = agentProvider.Enabled;
        var permissionMode = AgentPermissionPolicy.NormalizePermissionMode(settings.AgentPermissionMode);
        if (string.IsNullOrEmpty(permissionMode))
            permissionMode = AgentPermissionPolicy.RiskBasedApprovalMode;
        settings.AgentPermissionMode = permissionMode;
        RebuildAgentPermissionModeOptions(permissionMode);
        _agentAllowCommandExecution = settings.AgentAllowCommandExecution;
        _agentRequireApprovalForDangerousCommands = settings.AgentRequireApprovalForDangerousCommands;
        _agentRequireApprovalForChangeCommands = settings.AgentRequireApprovalForChangeCommands;
        _agentReadOnlyMode = settings.AgentReadOnlyMode;
        _agentAllowedCommandPrefixes = settings.AgentAllowedCommandPrefixes ?? string.Empty;
        _agentBlockedCommandPrefixes = settings.AgentBlockedCommandPrefixes ?? string.Empty;
        _agentProviderName = agentProvider.Name ?? string.Empty;
        RebuildAgentProviderTypeOptions(agentProvider.Type);
        _agentProviderTypeOption = AgentProviderTypeOptions.FirstOrDefault(option =>
            option.Content is AgentProviderType type && type == agentProvider.Type);
        _agentBaseUrl = agentProvider.BaseUrl ?? string.Empty;
        _agentModel = AgentProviderConfiguration.GetEffectiveModelId(agentProvider);
        _agentApiKey = AgentProviderConfiguration.GetApiKey(agentProvider);
        _agentRequestTimeoutSeconds = agentProvider.RequestTimeoutSeconds;
        RebuildAgentModelOptions();
        _agentModelOption = AgentModelOptions.FirstOrDefault(option =>
            string.Equals(option.Content?.ToString(), _agentModel, StringComparison.OrdinalIgnoreCase));
        var web = settings.AgentWeb ??= new AgentWebSettings();
        web.Normalize();
        _agentWebEnabled = web.Enabled;
        _agentSearxngBaseUrl = web.SearxngBaseUrl;
        _agentAllowPrivateNetwork = web.AllowPrivateNetwork;
        _agentAllowedPrivateHosts = web.AllowedPrivateHosts;
        _agentWebMaxResults = web.MaxResults;
        _agentWebMaxFetchCharacters = web.MaxFetchCharacters;
        var globalProxy = settings.GlobalProxy ??= new ProxySettings();
        _globalProxyEnabled = globalProxy.Protocol != ProxyProtocol.None;
        _globalProxyHost = globalProxy.Host ?? string.Empty;
        _globalProxyPort = globalProxy.Port;
        _globalProxyUsername = globalProxy.Username ?? string.Empty;
        _globalProxyPassword = PasswordEncryptionService.DecryptEncrypted(globalProxy.Password);
        RebuildGlobalProxyTypeOptions(globalProxy.Protocol);
        _hostKeyTrust.Configure(settings);
        _certificateTrust.Configure(settings);
        ReloadKnownHosts();
        ReloadKnownRdpCertificates();
        RefreshAgentProviderStatus();
        _localization.LanguageChanged += OnLanguageChanged;
    }

    public void Dispose()
    {
        _localization.LanguageChanged -= OnLanguageChanged;
    }

    partial void OnShowSessionManagerOnStartupChanged(bool value)
    {
        _settings.ShowSessionManagerOnStartup = value;
        Persist();
    }

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        _settings.MinimizeToTrayOnClose = value;
        Persist();
    }

    partial void OnShowTabBarChanged(bool value)
    {
        _settings.ShowTabBar = value;
        Persist();
    }

    partial void OnShowSftpPanelChanged(bool value)
    {
        _settings.ShowSftpPanel = value;
        Persist();
    }

    partial void OnShowMonitorPanelChanged(bool value)
    {
        _settings.ShowMonitorPanel = value;
        Persist();
    }

    partial void OnShowAgentPanelChanged(bool value)
    {
        _settings.ShowAgentPanel = value;
        Persist();
    }

    partial void OnShowStatusBarChanged(bool value)
    {
        _settings.ShowStatusBar = value;
        Persist();
    }

    partial void OnShowSessionQuickActionsChanged(bool value)
    {
        _settings.ShowSessionQuickActions = value;
        Persist();
    }

    partial void OnEnableCommandSuggestionsChanged(bool value)
    {
        _settings.EnableCommandSuggestions = value;
        Persist();
    }

    partial void OnThemeModeChanged(string value)
    {
        var normalized = NormalizeThemeMode(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            ThemeMode = normalized;
            return;
        }

        _settings.ThemeMode = normalized;
        Persist();
        _applyTheme(normalized);
        OnPropertyChanged(nameof(IsDarkThemeSelected));
        OnPropertyChanged(nameof(IsLightThemeSelected));
    }

    partial void OnAutoCheckForUpdatesChanged(bool value)
    {
        _settings.AutoCheckForUpdates = value;
        Persist();
    }

    partial void OnIncludePrereleaseUpdatesChanged(bool value)
    {
        _settings.IncludePrereleaseUpdates = value;
        Persist();
    }

    partial void OnConfirmSshHostKeyOnFirstConnectionChanged(bool value)
    {
        _settings.ConfirmSshHostKeyOnFirstConnection = value;
        Persist();
    }

    partial void OnBlockChangedSshHostKeysChanged(bool value)
    {
        _settings.BlockChangedSshHostKeys = value;
        Persist();
    }

    partial void OnConfirmRdpCertificateOnFirstConnectionChanged(bool value)
    {
        _settings.ConfirmRdpCertificateOnFirstConnection = value;
        Persist();
    }

    partial void OnBlockChangedRdpCertificatesChanged(bool value)
    {
        _settings.BlockChangedRdpCertificates = value;
        Persist();
    }

    partial void OnRecordTerminalSessionsChanged(bool value)
    {
        _settings.RecordTerminalSessions = value;
        Persist();
    }

    partial void OnRecordingRetentionDaysChanged(int value)
    {
        var normalized = Math.Clamp(value, 1, 3650);
        if (value != normalized)
        {
            RecordingRetentionDays = normalized;
            return;
        }

        _settings.RecordingRetentionDays = normalized;
        Persist();
    }

    partial void OnUiLanguageChanged(string value)
    {
        var language = NormalizeLanguage(value);
        if (!string.Equals(value, language, StringComparison.Ordinal))
        {
            UiLanguage = language;
            return;
        }

        _settings.UiLanguage = language;
        Persist();
        _applyLanguage(language);
        OnPropertyChanged(nameof(IsChineseSelected));
        OnPropertyChanged(nameof(IsEnglishSelected));
    }

    partial void OnAgentEnabledChanged(bool value)
    {
        EnsureAgentProvider().Enabled = value;
        PersistAgentProvider();
    }

    partial void OnAgentPermissionModeOptionChanged(ISelectOption? value)
    {
        var mode = AgentPermissionPolicy.NormalizePermissionMode(value?.Content?.ToString());
        if (string.IsNullOrEmpty(mode))
            return;

        _settings.AgentPermissionMode = mode;
        switch (mode)
        {
            case AgentPermissionPolicy.AskBeforeEachCommandMode:
            case AgentPermissionPolicy.RiskBasedApprovalMode:
                _settings.AgentRequireApprovalForDangerousCommands = true;
                _settings.AgentRequireApprovalForChangeCommands = true;
                break;
            case AgentPermissionPolicy.FullAccessMode:
                _settings.AgentRequireApprovalForDangerousCommands = false;
                _settings.AgentRequireApprovalForChangeCommands = false;
                break;
        }

        Persist();
        OnPropertyChanged(nameof(AgentPermissionModeDescriptionText));
    }

    partial void OnAgentAllowCommandExecutionChanged(bool value)
    {
        _settings.AgentAllowCommandExecution = value;
        Persist();
    }

    partial void OnAgentRequireApprovalForDangerousCommandsChanged(bool value)
    {
        _settings.AgentRequireApprovalForDangerousCommands = value;
        Persist();
    }

    partial void OnAgentRequireApprovalForChangeCommandsChanged(bool value)
    {
        _settings.AgentRequireApprovalForChangeCommands = value;
        Persist();
    }

    partial void OnAgentReadOnlyModeChanged(bool value)
    {
        _settings.AgentReadOnlyMode = value;
        Persist();
    }

    partial void OnAgentAllowedCommandPrefixesChanged(string value)
    {
        _settings.AgentAllowedCommandPrefixes = value ?? string.Empty;
        Persist();
    }

    partial void OnAgentBlockedCommandPrefixesChanged(string value)
    {
        _settings.AgentBlockedCommandPrefixes = value ?? string.Empty;
        Persist();
    }

    partial void OnAgentProviderNameChanged(string value)
    {
        EnsureAgentProvider().Name = value.Trim();
        PersistAgentProvider();
    }

    partial void OnAllowExternalLaunchChanged(bool value)
    {
        _settings.AllowExternalLaunch = value;
        Persist();
    }

    partial void OnConfirmExternalLaunchChanged(bool value)
    {
        _settings.ConfirmExternalLaunch = value;
        Persist();
    }

    partial void OnRegisterExternalUrlProtocolsChanged(bool value)
    {
        _settings.RegisterExternalUrlProtocols = value;
        Persist();
        UrlProtocolRegistrationService.Apply(value);
    }

    [RelayCommand]
    private void ClearTrustedExternalLaunchTargets()
    {
        _settings.TrustedExternalLaunchTargets.Clear();
        Persist();
        OnPropertyChanged(nameof(ExternalLaunchTrustCountText));
    }

    partial void OnAgentProviderTypeOptionChanged(ISelectOption? value)
    {
        if (value?.Content is not AgentProviderType providerType)
            return;

        var provider = EnsureAgentProvider();
        if (provider.Type == providerType)
            return;

        provider.Type = providerType;
        PersistAgentProvider();
        OnPropertyChanged(nameof(AgentProviderTypeText));
    }

    partial void OnAgentBaseUrlChanged(string value)
    {
        EnsureAgentProvider().BaseUrl = value.Trim();
        PersistAgentProvider();
    }

    partial void OnAgentModelChanged(string value)
    {
        var provider = EnsureAgentProvider();
        provider.Model = value?.Trim() ?? string.Empty;
        var active = AgentProviderConfiguration.EnsureActiveModel(provider);
        active.ModelId = provider.Model;
        if (string.IsNullOrWhiteSpace(active.Name))
            active.Name = provider.Model;
        RebuildAgentModelOptions();
        AgentModelOption = AgentModelOptions.FirstOrDefault(option =>
            string.Equals(option.Content?.ToString(), provider.Model, StringComparison.OrdinalIgnoreCase));
        PersistAgentProvider();
    }

    partial void OnAgentModelOptionChanged(ISelectOption? value)
    {
        var model = value?.Content?.ToString();
        if (string.IsNullOrWhiteSpace(model))
            return;

        IsAgentModelPickerOpen = false;
        if (!string.Equals(model, AgentModel, StringComparison.Ordinal))
            AgentModel = model;
    }

    partial void OnAgentApiKeyChanged(string value)
    {
        AgentProviderConfiguration.SetApiKey(EnsureAgentProvider(), value);
        PersistAgentProvider();
    }

    partial void OnAgentRequestTimeoutSecondsChanged(int value)
    {
        var normalized = Math.Clamp(value, 5, 600);
        if (value != normalized)
        {
            AgentRequestTimeoutSeconds = normalized;
            return;
        }

        EnsureAgentProvider().RequestTimeoutSeconds = normalized;
        PersistAgentProvider();
    }

    partial void OnAgentWebEnabledChanged(bool value)
    {
        EnsureWebSettings().Enabled = value;
        Persist();
    }

    partial void OnAgentSearxngBaseUrlChanged(string value)
    {
        EnsureWebSettings().SearxngBaseUrl = value?.Trim() ?? string.Empty;
        Persist();
    }

    partial void OnAgentAllowPrivateNetworkChanged(bool value)
    {
        EnsureWebSettings().AllowPrivateNetwork = value;
        Persist();
    }

    partial void OnAgentAllowedPrivateHostsChanged(string value)
    {
        EnsureWebSettings().AllowedPrivateHosts = value ?? string.Empty;
        Persist();
    }

    partial void OnAgentWebMaxResultsChanged(int value)
    {
        var normalized = Math.Clamp(value, 1, 20);
        if (value != normalized)
        {
            AgentWebMaxResults = normalized;
            return;
        }

        EnsureWebSettings().MaxResults = normalized;
        Persist();
    }

    partial void OnAgentWebMaxFetchCharactersChanged(int value)
    {
        var normalized = Math.Clamp(value, 2_000, 400_000);
        if (value != normalized)
        {
            AgentWebMaxFetchCharacters = normalized;
            return;
        }

        EnsureWebSettings().MaxFetchCharacters = normalized;
        Persist();
    }

    [RelayCommand]
    private async Task RefreshAgentModels()
    {
        var provider = EnsureAgentProvider();
        AgentModelCatalogStatus = Text("ApplicationSettings.AgentModelCatalogLoading");
        OnPropertyChanged(nameof(AgentModelCatalogStatusText));
        // Keep the continuation on Avalonia's UI context because the command
        // updates bound collections and status properties below.
        var result = await _agentModelCatalogClient.FetchAsync(provider);
        if (result.Success)
        {
            AgentProviderConfiguration.ApplyModelCatalog(provider, result.Models);
            AgentModel = AgentProviderConfiguration.GetEffectiveModelId(provider);
            AgentModelCatalogStatus = string.Format(Text("ApplicationSettings.AgentModelCatalogLoaded"), result.Models.Count);
        }
        else
        {
            AgentModelCatalogStatus = result.Error ?? Text("ApplicationSettings.AgentModelCatalogFailed");
        }

        RebuildAgentModelOptions();
        OnPropertyChanged(nameof(AgentModelCatalogSummaryText));
        OnPropertyChanged(nameof(AgentModelCatalogStatusText));
        PersistAgentProvider();
    }

    [RelayCommand]
    private void ToggleAgentModelPicker()
    {
        IsAgentModelPickerOpen = !IsAgentModelPickerOpen;
    }

    private void PersistAgentProvider()
    {
        RefreshAgentProviderStatus();
        Persist();
    }

    partial void OnGlobalProxyEnabledChanged(bool value)
    {
        var proxy = EnsureGlobalProxy();
        if (!value)
            proxy.Protocol = ProxyProtocol.None;
        else if (proxy.Protocol == ProxyProtocol.None)
            proxy.Protocol = ProxyProtocol.Http;
        Persist();
    }

    partial void OnGlobalProxyTypeOptionChanged(ISelectOption? value)
    {
        if (value?.Content is not ProxyProtocol protocol)
            return;

        EnsureGlobalProxy().Protocol = protocol;
        GlobalProxyEnabled = protocol != ProxyProtocol.None;
        Persist();
    }

    partial void OnGlobalProxyHostChanged(string value)
    {
        EnsureGlobalProxy().Host = value?.Trim() ?? string.Empty;
        Persist();
    }

    partial void OnGlobalProxyPortChanged(int value)
    {
        var normalized = Math.Clamp(value, 0, 65535);
        if (value != normalized)
        {
            GlobalProxyPort = normalized;
            return;
        }

        EnsureGlobalProxy().Port = normalized;
        Persist();
    }

    partial void OnGlobalProxyUsernameChanged(string value)
    {
        EnsureGlobalProxy().Username = value?.Trim() ?? string.Empty;
        Persist();
    }

    partial void OnGlobalProxyPasswordChanged(string value)
    {
        EnsureGlobalProxy().Password = PasswordEncryptionService.Encrypt(value?.Trim());
        Persist();
    }

    partial void OnBackgroundImagePathChanged(string value)
    {
        _settings.BackgroundImagePath = value?.Trim() ?? string.Empty;
        Persist();
    }

    partial void OnBackgroundImagePositionOptionChanged(ISelectOption? value)
    {
        var position = value?.Content?.ToString();
        if (string.IsNullOrWhiteSpace(position))
            return;

        _settings.BackgroundImagePosition = position;
        Persist();
    }

    partial void OnBackgroundImageOpacityChanged(int value)
    {
        var normalized = Math.Clamp(value, 0, 100);
        if (value != normalized)
        {
            BackgroundImageOpacity = normalized;
            return;
        }

        _settings.BackgroundImageOpacity = normalized;
        Persist();
    }

    private void RebuildAgentProviderTypeOptions(AgentProviderType preferredType)
    {
        AgentProviderTypeOptions.Clear();
        AgentProviderTypeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentProviderTypeChat"),
            Content = AgentProviderType.OpenAiChatCompatible
        });
        AgentProviderTypeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentProviderTypeResponses"),
            Content = AgentProviderType.OpenAiResponses
        });
        AgentProviderTypeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentProviderTypeAnthropic"),
            Content = AgentProviderType.AnthropicMessages
        });
        AgentProviderTypeOption = AgentProviderTypeOptions.FirstOrDefault(option =>
            option.Content is AgentProviderType type && type == preferredType)
            ?? AgentProviderTypeOptions[0];
    }

    private void RebuildAgentPermissionModeOptions(string? preferredMode = null)
    {
        var mode = AgentPermissionPolicy.NormalizePermissionMode(
            preferredMode ?? _settings.AgentPermissionMode);
        if (string.IsNullOrEmpty(mode))
            mode = AgentPermissionPolicy.RiskBasedApprovalMode;

        AgentPermissionModeOptions.Clear();
        AgentPermissionModeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentPermissionModeAsk"),
            Content = AgentPermissionPolicy.AskBeforeEachCommandMode
        });
        AgentPermissionModeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentPermissionModeRisk"),
            Content = AgentPermissionPolicy.RiskBasedApprovalMode
        });
        AgentPermissionModeOptions.Add(new SelectOption
        {
            Header = Text("ApplicationSettings.AgentPermissionModeFull"),
            Content = AgentPermissionPolicy.FullAccessMode
        });

        AgentPermissionModeOption = AgentPermissionModeOptions.FirstOrDefault(option =>
            string.Equals(option.Content?.ToString(), mode, StringComparison.Ordinal));
        OnPropertyChanged(nameof(AgentPermissionModeDescriptionText));
    }

    private AgentProviderSettings EnsureAgentProvider()
    {
        return _settings.AgentProvider ??= new AgentProviderSettings();
    }

    private AgentWebSettings EnsureWebSettings()
    {
        return _settings.AgentWeb ??= new AgentWebSettings();
    }

    private ProxySettings EnsureGlobalProxy()
        => _settings.GlobalProxy ??= new ProxySettings();

    private ProxySettings? GetGlobalProxyIfEnabled()
    {
        var proxy = EnsureGlobalProxy();
        return GlobalProxyEnabled && proxy.IsEnabled ? proxy : null;
    }

    private void RebuildGlobalProxyTypeOptions(ProxyProtocol preferred)
    {
        GlobalProxyTypeOptions.Clear();
        foreach (var protocol in new[]
                 { ProxyProtocol.Http, ProxyProtocol.Socks4, ProxyProtocol.Socks4A, ProxyProtocol.Socks5, ProxyProtocol.None })
        {
            GlobalProxyTypeOptions.Add(new SelectOption
            {
                Header = protocol == ProxyProtocol.None ? "None" : ProxySettings.GetTypeDisplay(protocol),
                Content = protocol
            });
        }

        GlobalProxyTypeOption = GlobalProxyTypeOptions.FirstOrDefault(option =>
            option.Content is ProxyProtocol protocol && protocol == preferred)
            ?? GlobalProxyTypeOptions[0];
    }

    private void RebuildBackgroundImagePositionOptions(string? preferredPosition)
    {
        BackgroundImagePositionOptions.Clear();
        foreach (var position in new[]
                 { "Center", "Tile", "Stretch", "TopLeft", "TopRight", "BottomLeft", "BottomRight" })
        {
            BackgroundImagePositionOptions.Add(new SelectOption
            {
                Header = Text($"Option.{position}"),
                Content = position
            });
        }

        BackgroundImagePositionOption = BackgroundImagePositionOptions.FirstOrDefault(option =>
            string.Equals(option.Content?.ToString(), preferredPosition, StringComparison.OrdinalIgnoreCase))
            ?? BackgroundImagePositionOptions[0];
    }

    private void RebuildAgentModelOptions()
    {
        AgentModelOptions.Clear();
        var provider = EnsureAgentProvider();
        foreach (var model in provider.Models
                     .Where(model => model.Enabled && !string.IsNullOrWhiteSpace(model.ModelId))
                     .Select(model => model.ModelId.Trim())
                     .Concat(provider.AvailableModels ?? [])
                     .Concat([provider.Model])
                     .Where(model => !string.IsNullOrWhiteSpace(model))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Take(100))
        {
            AgentModelOptions.Add(new SelectOption { Header = model, Content = model });
        }

        OnPropertyChanged(nameof(AgentModelCatalogSummaryText));
    }

    private void RefreshAgentProviderStatus()
    {
        var validation = AgentProviderConfiguration.Validate(EnsureAgentProvider());
        AgentIsReady = validation.IsValid;
        AgentStatusText = validation.Status switch
        {
            AgentProviderValidationStatus.Valid => AgentReadyText,
            AgentProviderValidationStatus.Disabled => Text("ApplicationSettings.AgentStatusDisabled"),
            AgentProviderValidationStatus.MissingBaseUrl => Text("ApplicationSettings.AgentStatusMissingBaseUrl"),
            AgentProviderValidationStatus.InvalidBaseUrl => Text("ApplicationSettings.AgentStatusInvalidBaseUrl"),
            AgentProviderValidationStatus.InsecureBaseUrl => Text("ApplicationSettings.AgentStatusInsecureBaseUrl"),
            AgentProviderValidationStatus.MissingModel => Text("ApplicationSettings.AgentStatusMissingModel"),
            AgentProviderValidationStatus.MissingApiKey => Text("ApplicationSettings.AgentStatusMissingPlanKey"),
            AgentProviderValidationStatus.UnsupportedProvider => Text("ApplicationSettings.AgentStatusUnsupported"),
            _ => validation.Message
        };
    }

    private void Persist()
    {
        _saveSettings(_settings);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(TitleText));
        OnPropertyChanged(nameof(GeneralText));
        OnPropertyChanged(nameof(StartupText));
        OnPropertyChanged(nameof(WindowText));
        OnPropertyChanged(nameof(MinimizeToTrayOnCloseText));
        OnPropertyChanged(nameof(AppearanceText));
        OnPropertyChanged(nameof(ThemeText));
        OnPropertyChanged(nameof(DarkThemeText));
        OnPropertyChanged(nameof(LightThemeText));
        OnPropertyChanged(nameof(UpdatesText));
        OnPropertyChanged(nameof(LanguageText));
        OnPropertyChanged(nameof(SshSecurityText));
        OnPropertyChanged(nameof(ConfirmSshHostKeyOnFirstConnectionText));
        OnPropertyChanged(nameof(BlockChangedSshHostKeysText));
        OnPropertyChanged(nameof(RdpSecurityText));
        OnPropertyChanged(nameof(ConfirmRdpCertificateOnFirstConnectionText));
        OnPropertyChanged(nameof(BlockChangedRdpCertificatesText));
        OnPropertyChanged(nameof(ExternalLaunchText));
        OnPropertyChanged(nameof(AllowExternalLaunchText));
        OnPropertyChanged(nameof(ConfirmExternalLaunchText));
        OnPropertyChanged(nameof(RegisterExternalUrlProtocolsText));
        OnPropertyChanged(nameof(ClearTrustedExternalLaunchTargetsText));
        OnPropertyChanged(nameof(ExternalLaunchTrustCountText));
        OnPropertyChanged(nameof(KnownHostsText));
        OnPropertyChanged(nameof(NoKnownHostsText));
        OnPropertyChanged(nameof(KnownRdpCertificatesText));
        OnPropertyChanged(nameof(NoKnownRdpCertificatesText));
        OnPropertyChanged(nameof(RecordingText));
        OnPropertyChanged(nameof(RecordTerminalSessionsText));
        OnPropertyChanged(nameof(RecordingDescriptionText));
        OnPropertyChanged(nameof(RecordingRetentionText));
        OnPropertyChanged(nameof(RecordingDaysText));
        OnPropertyChanged(nameof(ShowSessionManagerOnStartupText));
        OnPropertyChanged(nameof(ShowTabBarText));
        OnPropertyChanged(nameof(ShowSftpPanelText));
        OnPropertyChanged(nameof(ShowMonitorPanelText));
        OnPropertyChanged(nameof(ShowAgentPanelText));
        OnPropertyChanged(nameof(ShowStatusBarText));
        OnPropertyChanged(nameof(ShowSessionQuickActionsText));
        OnPropertyChanged(nameof(EnableCommandSuggestionsText));
        OnPropertyChanged(nameof(AutoCheckForUpdatesText));
        OnPropertyChanged(nameof(IncludePrereleaseUpdatesText));
        OnPropertyChanged(nameof(NetworkText));
        OnPropertyChanged(nameof(AgentText));
        OnPropertyChanged(nameof(AgentDescriptionText));
        OnPropertyChanged(nameof(AgentEnabledText));
        RebuildAgentPermissionModeOptions(
            AgentPermissionPolicy.NormalizePermissionMode(_settings.AgentPermissionMode));
        OnPropertyChanged(nameof(AgentPermissionModeText));
        OnPropertyChanged(nameof(AgentPermissionModeDescriptionText));
        OnPropertyChanged(nameof(AgentAllowCommandExecutionText));
        OnPropertyChanged(nameof(AgentRequireApprovalForDangerousCommandsText));
        OnPropertyChanged(nameof(AgentRequireApprovalForChangeCommandsText));
        OnPropertyChanged(nameof(AgentReadOnlyModeText));
        OnPropertyChanged(nameof(AgentAllowedCommandPrefixesText));
        OnPropertyChanged(nameof(AgentBlockedCommandPrefixesText));
        OnPropertyChanged(nameof(AgentCommandPolicyDescriptionText));
        OnPropertyChanged(nameof(AgentProviderText));
        OnPropertyChanged(nameof(AgentProviderTypeText));
        OnPropertyChanged(nameof(AgentProviderNameText));
        OnPropertyChanged(nameof(AgentBaseUrlText));
        OnPropertyChanged(nameof(AgentModelText));
        OnPropertyChanged(nameof(AgentPlanKeyText));
        OnPropertyChanged(nameof(AgentPlanKeyDescriptionText));
        OnPropertyChanged(nameof(AgentRequestTimeoutText));
        OnPropertyChanged(nameof(AgentRefreshModelsText));
        OnPropertyChanged(nameof(AgentModelCatalogStatusText));
        OnPropertyChanged(nameof(AgentModelCatalogSummaryText));
        OnPropertyChanged(nameof(AgentWebText));
        OnPropertyChanged(nameof(AgentWebEnabledText));
        OnPropertyChanged(nameof(AgentSearxngBaseUrlText));
        OnPropertyChanged(nameof(AgentAllowPrivateNetworkText));
        OnPropertyChanged(nameof(AgentAllowedPrivateHostsText));
        OnPropertyChanged(nameof(AgentWebMaxResultsText));
        OnPropertyChanged(nameof(AgentWebMaxFetchCharactersText));
        OnPropertyChanged(nameof(AgentSecondsText));
        OnPropertyChanged(nameof(AgentReadyText));
        OnPropertyChanged(nameof(GlobalProxyText));
        OnPropertyChanged(nameof(GlobalProxyEnabledText));
        OnPropertyChanged(nameof(GlobalProxyTypeText));
        OnPropertyChanged(nameof(GlobalProxyHostText));
        OnPropertyChanged(nameof(GlobalProxyPortText));
        OnPropertyChanged(nameof(GlobalProxyUsernameText));
        OnPropertyChanged(nameof(GlobalProxyPasswordText));
        OnPropertyChanged(nameof(BackgroundImageText));
        OnPropertyChanged(nameof(BackgroundImageDescriptionText));
        OnPropertyChanged(nameof(BackgroundImageFileText));
        OnPropertyChanged(nameof(BackgroundImagePositionText));
        OnPropertyChanged(nameof(BackgroundImageOpacityText));
        RebuildBackgroundImagePositionOptions(_settings.BackgroundImagePosition);
        RebuildAgentProviderTypeOptions(EnsureAgentProvider().Type);
        RebuildGlobalProxyTypeOptions(EnsureGlobalProxy().Protocol);
        RefreshAgentProviderStatus();
        OnPropertyChanged(nameof(ChineseText));
        OnPropertyChanged(nameof(EnglishText));
        OnPropertyChanged(nameof(CloseText));
        OnPropertyChanged(nameof(IsChineseSelected));
        OnPropertyChanged(nameof(IsEnglishSelected));
        foreach (var item in KnownHosts)
            item.NotifyLocalizationChanged();
        foreach (var item in KnownRdpCertificates)
            item.NotifyLocalizationChanged();
    }

    private async Task RemoveKnownHostAsync(KnownSshHostKeyItemViewModel item)
    {
        if (ConfirmRemoveKnownHostAsync == null ||
            !await ConfirmRemoveKnownHostAsync(item.HostKey))
            return;

        _hostKeyTrust.RemoveKnownHost(
            item.HostKey.Host,
            item.HostKey.Port,
            item.HostKey.KeyType);
        ReloadKnownHosts();
    }

    private void ReloadKnownHosts()
    {
        KnownHosts.Clear();
        foreach (var host in _hostKeyTrust.GetKnownHosts())
            KnownHosts.Add(new KnownSshHostKeyItemViewModel(host, RemoveKnownHostAsync));
        OnPropertyChanged(nameof(HasKnownHosts));
    }

    private async Task RemoveKnownRdpCertificateAsync(KnownRdpCertificateItemViewModel item)
    {
        if (ConfirmRemoveRdpCertificateAsync == null ||
            !await ConfirmRemoveRdpCertificateAsync(item.Certificate))
            return;

        _certificateTrust.RemoveKnownCertificate(
            item.Certificate.Host,
            item.Certificate.Port);
        ReloadKnownRdpCertificates();
    }

    private void ReloadKnownRdpCertificates()
    {
        KnownRdpCertificates.Clear();
        foreach (var certificate in _certificateTrust.GetKnownCertificates())
            KnownRdpCertificates.Add(new KnownRdpCertificateItemViewModel(certificate, RemoveKnownRdpCertificateAsync));
        OnPropertyChanged(nameof(HasKnownRdpCertificates));
    }

    private static string NormalizeLanguage(string? language)
    {
        return string.Equals(language, LocalizationService.English, StringComparison.OrdinalIgnoreCase)
            ? LocalizationService.English
            : LocalizationService.Chinese;
    }

    private static string NormalizeThemeMode(string? themeMode)
    {
        return string.Equals(themeMode, ApplicationSettings.LightThemeMode, StringComparison.OrdinalIgnoreCase)
            ? ApplicationSettings.LightThemeMode
            : ApplicationSettings.DarkThemeMode;
    }

    private string Text(string key) => _localization.Text(key);
}
