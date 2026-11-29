namespace CxShell.Models;

public enum RdpCertificateVerification
{
    Unknown,
    Trusted,
    Changed
}

public enum RdpCertificateDecision
{
    Reject,
    TrustOnce,
    TrustPermanently
}

public sealed class KnownRdpCertificate
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 3389;
    public string CommonName { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public DateTimeOffset FirstSeenUtc { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; }
}

public sealed record RdpCertificateObservation(
    string Host,
    int Port,
    string CommonName,
    string Issuer,
    string Fingerprint);

public sealed record RdpCertificatePromptRequest(
    RdpCertificateObservation Observation,
    RdpCertificateVerification Verification,
    string? PreviousFingerprint);
