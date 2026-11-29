using System.Text;
using CxShell.Models;
using CxShell.Services;

namespace CxShell.ViewModels;

public sealed class RdpCertificatePromptViewModel
{
    private readonly LocalizationService _localization = LocalizationService.Shared;

    public RdpCertificatePromptViewModel(RdpCertificatePromptRequest request)
    {
        Request = request;
    }

    public RdpCertificatePromptRequest Request { get; }
    public bool IsChanged => Request.Verification == RdpCertificateVerification.Changed;
    public bool HasPreviousFingerprint => IsChanged && !string.IsNullOrWhiteSpace(Request.PreviousFingerprint);
    public string TitleText => _localization.Text("RdpCertificate.Title");
    public string WarningText => _localization.Text(IsChanged ? "RdpCertificate.ChangedWarning" : "RdpCertificate.UnknownWarning");
    public string HostLabelText => _localization.Text("RdpCertificate.Host");
    public string CommonNameLabelText => _localization.Text("RdpCertificate.CommonName");
    public string IssuerLabelText => _localization.Text("RdpCertificate.Issuer");
    public string FingerprintLabelText => _localization.Text("RdpCertificate.Fingerprint");
    public string PreviousFingerprintLabelText => _localization.Text("RdpCertificate.PreviousFingerprint");
    public string HostText => $"{Request.Observation.Host}:{Request.Observation.Port}";
    public string CommonNameText => ValueOrPlaceholder(Request.Observation.CommonName);
    public string IssuerText => ValueOrPlaceholder(Request.Observation.Issuer);
    public string FingerprintText => FormatFingerprint(Request.Observation.Fingerprint);
    public string PreviousFingerprintText => FormatFingerprint(Request.PreviousFingerprint);
    public string CancelText => _localization.Text("RdpCertificate.Cancel");
    public string TrustOnceText => _localization.Text("RdpCertificate.TrustOnce");
    public string TrustPermanentlyText => _localization.Text("RdpCertificate.TrustPermanently");

    private string ValueOrPlaceholder(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? _localization.Text("RdpCertificate.NotReported")
            : value.Trim();

    /// <summary>Groups a bare hex digest the way certificate tooling shows it.</summary>
    internal static string FormatFingerprint(string? fingerprint)
    {
        var value = fingerprint?.Trim().Replace(":", string.Empty, StringComparison.Ordinal) ?? string.Empty;
        if (value.Length == 0)
            return string.Empty;

        var builder = new StringBuilder(value.Length + (value.Length / 2));
        for (var index = 0; index < value.Length; index++)
        {
            if (index > 0 && index % 2 == 0)
                builder.Append(':');
            builder.Append(char.ToUpperInvariant(value[index]));
        }

        return builder.ToString();
    }
}
