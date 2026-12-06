using System.Collections.Concurrent;
using System.Text.Json;
using CxShell.Models;

namespace CxShell.Services;

public interface IRdpCertificatePrompt
{
    Task<RdpCertificateDecision> DecideAsync(RdpCertificatePromptRequest request);
}

/// <summary>
/// Trust store for RDP server certificates. Mirrors <see cref="SshHostKeyTrustService"/>
/// so both protocols answer the same question the same way: is this endpoint's
/// fingerprint the one we already accepted, a new one, or a changed one?
/// </summary>
public sealed class RdpCertificateTrustService
{
    internal sealed class KnownCertificatesFile
    {
        public int Version { get; set; } = 1;
        public List<KnownRdpCertificate> Certificates { get; set; } = [];
    }

    private static readonly TimeSpan LastSeenWriteInterval = TimeSpan.FromHours(1);
    private readonly object _storageLock = new();
    private readonly SqliteAppDataStore _store;
    private readonly IRdpCertificatePrompt _prompt;
    private readonly ConcurrentDictionary<string, byte> _temporaryTrust = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _endpointLocks = new(StringComparer.OrdinalIgnoreCase);
    private ApplicationSettings _settings = new();

    // Lazy on purpose: a static field initializer here opens the SQLite store, so
    // any unrelated static access (for example the last-seen write interval) could
    // fail with a TypeInitializationException when the app data directory is not
    // writable, and that failure would be cached for the whole process.
    private static readonly Lazy<RdpCertificateTrustService> SharedInstance = new(() => new(
        Path.Combine(SessionStorageService.GetStorageDirectory(), "rdp_certificates.json"),
        new RdpCertificatePromptService()));

    public static RdpCertificateTrustService Shared => SharedInstance.Value;

    public RdpCertificateTrustService(string storagePath, IRdpCertificatePrompt prompt)
    {
        var fullPath = Path.GetFullPath(storagePath ?? throw new ArgumentNullException(nameof(storagePath)));
        _store = new SqliteAppDataStore(Path.GetDirectoryName(fullPath));
        _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
    }

    public void Configure(ApplicationSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public IReadOnlyList<KnownRdpCertificate> GetKnownCertificates()
    {
        lock (_storageLock)
        {
            return LoadFile().Certificates
                .OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Port)
                .Select(Clone)
                .ToArray();
        }
    }

    public void RemoveKnownCertificate(string host, int port)
    {
        var normalizedHost = NormalizeHost(host);
        var normalizedPort = NormalizePort(port);
        lock (_storageLock)
        {
            var file = LoadFile();
            var removed = file.Certificates.RemoveAll(item => EndpointMatches(item, normalizedHost, normalizedPort));
            if (removed > 0)
                SaveFile(file);
        }

        var prefix = BuildEndpointKey(normalizedHost, normalizedPort) + "|";
        foreach (var key in _temporaryTrust.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            _temporaryTrust.TryRemove(key, out _);
    }

    /// <summary>
    /// Returns true when the connection may proceed. A rejected change is never
    /// prompted while blocking is enabled: the operator removes the entry from
    /// the trusted list instead, which keeps a certificate swap from being
    /// rubber-stamped in a hurry.
    /// </summary>
    public bool IsTrusted(RdpCertificateObservation observation, bool automaticallyTrustUnknown = false)
        => IsTrusted(observation, automaticallyTrustUnknown, out _);

    /// <summary>
    /// Same decision, plus the reason a rejection happened. The reason is what
    /// lets the UI say "blocked by settings" instead of showing the generic TLS
    /// error FreeRDP reports after the handshake is aborted.
    /// </summary>
    public bool IsTrusted(
        RdpCertificateObservation observation,
        bool automaticallyTrustUnknown,
        out RdpCertificateRejectionReason rejectionReason)
    {
        rejectionReason = RdpCertificateRejectionReason.None;
        var normalized = observation with
        {
            Host = NormalizeHost(observation.Host),
            Port = NormalizePort(observation.Port),
            CommonName = observation.CommonName?.Trim() ?? string.Empty,
            Issuer = observation.Issuer?.Trim() ?? string.Empty,
            Fingerprint = NormalizeFingerprint(observation.Fingerprint)
        };
        if (string.IsNullOrWhiteSpace(normalized.Host) || string.IsNullOrWhiteSpace(normalized.Fingerprint))
        {
            rejectionReason = RdpCertificateRejectionReason.InvalidObservation;
            return false;
        }

        var endpointKey = BuildEndpointKey(normalized.Host, normalized.Port);
        var semaphore = _endpointLocks.GetOrAdd(endpointKey, static _ => new SemaphoreSlim(1, 1));
        semaphore.Wait();
        try
        {
            if (_temporaryTrust.ContainsKey(BuildTrustKey(normalized)))
                return true;

            KnownRdpCertificate? existing;
            lock (_storageLock)
            {
                var file = LoadFile();
                existing = file.Certificates.FirstOrDefault(item => EndpointMatches(item, normalized.Host, normalized.Port));
                if (existing != null && string.Equals(existing.Fingerprint, normalized.Fingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    TouchLastSeen(file, existing);
                    return true;
                }
            }

            var verification = existing == null
                ? RdpCertificateVerification.Unknown
                : RdpCertificateVerification.Changed;
            if (verification == RdpCertificateVerification.Changed && _settings.BlockChangedRdpCertificates)
            {
                rejectionReason = RdpCertificateRejectionReason.ChangedBlockedByPolicy;
                return false;
            }

            if (verification == RdpCertificateVerification.Unknown &&
                (automaticallyTrustUnknown || !_settings.ConfirmRdpCertificateOnFirstConnection))
            {
                TrustPermanently(normalized);
                return true;
            }

            var decision = _prompt.DecideAsync(new RdpCertificatePromptRequest(
                    normalized,
                    verification,
                    existing?.Fingerprint))
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
            switch (decision)
            {
                case RdpCertificateDecision.TrustOnce:
                    _temporaryTrust[BuildTrustKey(normalized)] = 0;
                    return true;
                case RdpCertificateDecision.TrustPermanently:
                    TrustPermanently(normalized);
                    return true;
                default:
                    rejectionReason = RdpCertificateRejectionReason.Declined;
                    return false;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            semaphore.Release();
        }
    }

    private void TrustPermanently(RdpCertificateObservation observation)
    {
        lock (_storageLock)
        {
            var now = DateTimeOffset.UtcNow;
            var file = LoadFile();
            var existing = file.Certificates.FirstOrDefault(item =>
                EndpointMatches(item, observation.Host, observation.Port));
            if (existing == null)
            {
                file.Certificates.Add(new KnownRdpCertificate
                {
                    Host = observation.Host,
                    Port = observation.Port,
                    CommonName = observation.CommonName,
                    Issuer = observation.Issuer,
                    Fingerprint = observation.Fingerprint,
                    FirstSeenUtc = now,
                    LastSeenUtc = now
                });
            }
            else
            {
                existing.CommonName = observation.CommonName;
                existing.Issuer = observation.Issuer;
                existing.Fingerprint = observation.Fingerprint;
                existing.FirstSeenUtc = now;
                existing.LastSeenUtc = now;
            }

            SaveFile(file);
        }
    }

    private void TouchLastSeen(KnownCertificatesFile file, KnownRdpCertificate existing)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - existing.LastSeenUtc < LastSeenWriteInterval)
            return;

        existing.LastSeenUtc = now;
        SaveFile(file);
    }

    private KnownCertificatesFile LoadFile()
    {
        try
        {
            var payload = _store.Read("rdp_certificates", "trusted_certificates");
            return payload == null
                ? new KnownCertificatesFile()
                : TryDeserialize(payload) ?? new KnownCertificatesFile();
        }
        catch
        {
            return new KnownCertificatesFile();
        }
    }

    private void SaveFile(KnownCertificatesFile file)
    {
        _store.Write(
            "rdp_certificates",
            "trusted_certificates",
            JsonSerializer.Serialize(file, AppJsonOptions.Default));
    }

    private static KnownCertificatesFile? TryDeserialize(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<KnownCertificatesFile>(json, AppJsonOptions.Default);
            if (file == null)
                return null;
            file.Certificates ??= [];
            return file;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool EndpointMatches(KnownRdpCertificate item, string host, int port)
    {
        return string.Equals(NormalizeHost(item.Host), host, StringComparison.OrdinalIgnoreCase) &&
               NormalizePort(item.Port) == port;
    }

    private static string BuildEndpointKey(string host, int port) => $"{host}|{NormalizePort(port)}";

    private static string BuildTrustKey(RdpCertificateObservation observation)
        => $"{BuildEndpointKey(observation.Host, observation.Port)}|{observation.Fingerprint}";

    private static string NormalizeHost(string? host)
    {
        var value = host?.Trim() ?? string.Empty;
        if (value.Length > 1 && value[0] == '[' && value[^1] == ']')
            value = value[1..^1];
        return value.ToLowerInvariant();
    }

    private static int NormalizePort(int port) => port is >= 1 and <= 65535 ? port : 3389;

    private static string NormalizeFingerprint(string? fingerprint)
    {
        var value = fingerprint?.Trim().ToLowerInvariant() ?? string.Empty;
        const string prefix = "sha256:";
        if (value.StartsWith(prefix, StringComparison.Ordinal))
            value = value[prefix.Length..];
        return value.Replace(":", string.Empty, StringComparison.Ordinal);
    }

    private static KnownRdpCertificate Clone(KnownRdpCertificate source)
    {
        return new KnownRdpCertificate
        {
            Host = source.Host,
            Port = source.Port,
            CommonName = source.CommonName,
            Issuer = source.Issuer,
            Fingerprint = source.Fingerprint,
            FirstSeenUtc = source.FirstSeenUtc,
            LastSeenUtc = source.LastSeenUtc
        };
    }
}
