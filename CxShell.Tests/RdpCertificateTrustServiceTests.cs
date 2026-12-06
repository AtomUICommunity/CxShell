using CxShell.Models;
using CxShell.Services;

namespace CxShell.Tests;

public sealed class RdpCertificateTrustServiceTests
{
    [Fact]
    public void PermanentTrust_PersistsAndSkipsFuturePrompt()
    {
        var path = CreateTempPath();
        try
        {
            var firstPrompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            Assert.True(CreateService(path, firstPrompt).IsTrusted(CreateObservation("A1B2C3")));
            Assert.Equal(1, firstPrompt.CallCount);

            var secondPrompt = new StubPrompt(RdpCertificateDecision.Reject);
            Assert.True(CreateService(path, secondPrompt).IsTrusted(CreateObservation("a1b2c3")));
            Assert.Equal(0, secondPrompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void TrustOnce_OnlyLivesForCurrentServiceInstance()
    {
        var path = CreateTempPath();
        try
        {
            var prompt = new StubPrompt(RdpCertificateDecision.TrustOnce);
            var service = CreateService(path, prompt);

            Assert.True(service.IsTrusted(CreateObservation("d4e5f6")));
            Assert.True(service.IsTrusted(CreateObservation("d4e5f6")));
            Assert.Equal(1, prompt.CallCount);

            var nextPrompt = new StubPrompt(RdpCertificateDecision.Reject);
            Assert.False(CreateService(path, nextPrompt).IsTrusted(CreateObservation("d4e5f6")));
            Assert.Equal(1, nextPrompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void ChangedFingerprint_IsBlockedWithoutPromptWhenBlockingIsEnabled()
    {
        var path = CreateTempPath();
        try
        {
            var service = CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently));
            Assert.True(service.IsTrusted(CreateObservation("original")));

            var changedPrompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            var changedService = CreateService(path, changedPrompt, blockChanged: true);
            Assert.False(changedService.IsTrusted(CreateObservation("rotated")));
            Assert.Equal(0, changedPrompt.CallCount);
            Assert.Equal("original", Assert.Single(changedService.GetKnownCertificates()).Fingerprint);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void ChangedFingerprint_PromptsByDefault()
    {
        var path = CreateTempPath();
        try
        {
            Assert.False(new ApplicationSettings().BlockChangedRdpCertificates);

            var service = CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently));
            Assert.True(service.IsTrusted(CreateObservation("original")));

            var changedPrompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            var changedService = CreateService(path, changedPrompt, blockChanged: new ApplicationSettings().BlockChangedRdpCertificates);
            Assert.True(changedService.IsTrusted(CreateObservation("rotated")));
            Assert.Equal(1, changedPrompt.CallCount);
            Assert.Equal(RdpCertificateVerification.Changed, changedPrompt.LastRequest?.Verification);
            Assert.Equal("original", changedPrompt.LastRequest?.PreviousFingerprint);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void ChangedFingerprint_ReportsBlockedByPolicy()
    {
        var path = CreateTempPath();
        try
        {
            Assert.True(CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently))
                .IsTrusted(CreateObservation("original")));

            var blockedPrompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            var service = CreateService(path, blockedPrompt, blockChanged: true);

            Assert.False(service.IsTrusted(CreateObservation("rotated"), false, out var reason));
            Assert.Equal(RdpCertificateRejectionReason.ChangedBlockedByPolicy, reason);
            Assert.Equal(0, blockedPrompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void DeclinedPrompt_ReportsDeclined()
    {
        var path = CreateTempPath();
        try
        {
            Assert.True(CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently))
                .IsTrusted(CreateObservation("original")));

            var declinedPrompt = new StubPrompt(RdpCertificateDecision.Reject);
            var service = CreateService(path, declinedPrompt, blockChanged: false);

            Assert.False(service.IsTrusted(CreateObservation("rotated"), false, out var reason));
            Assert.Equal(RdpCertificateRejectionReason.Declined, reason);
            Assert.Equal(1, declinedPrompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void TrustedCertificate_ReportsNoRejection()
    {
        var path = CreateTempPath();
        try
        {
            Assert.True(CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently))
                .IsTrusted(CreateObservation("original"), false, out var firstReason));
            Assert.Equal(RdpCertificateRejectionReason.None, firstReason);

            Assert.True(CreateService(path, new StubPrompt(RdpCertificateDecision.Reject))
                .IsTrusted(CreateObservation("original"), false, out var repeatedReason));
            Assert.Equal(RdpCertificateRejectionReason.None, repeatedReason);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void ChangedFingerprint_CanBeConfirmedWhenBlockingIsDisabled()
    {
        var path = CreateTempPath();
        try
        {
            var service = CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently));
            Assert.True(service.IsTrusted(CreateObservation("original")));

            var changedPrompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            var changedService = CreateService(path, changedPrompt, blockChanged: false);
            Assert.True(changedService.IsTrusted(CreateObservation("rotated")));
            Assert.Equal(RdpCertificateVerification.Changed, changedPrompt.LastRequest?.Verification);
            Assert.Equal("original", changedPrompt.LastRequest?.PreviousFingerprint);
            Assert.Equal("rotated", Assert.Single(changedService.GetKnownCertificates()).Fingerprint);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void FirstConnection_PromptsWhenConfirmationIsEnabled()
    {
        var path = CreateTempPath();
        try
        {
            var prompt = new StubPrompt(RdpCertificateDecision.Reject);
            Assert.False(CreateService(path, prompt).IsTrusted(CreateObservation("new")));
            Assert.Equal(1, prompt.CallCount);
            Assert.Equal(RdpCertificateVerification.Unknown, prompt.LastRequest?.Verification);
            Assert.Null(prompt.LastRequest?.PreviousFingerprint);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void FirstConnection_IsTrustedSilentlyWhenConfirmationIsDisabled()
    {
        var path = CreateTempPath();
        try
        {
            var prompt = new StubPrompt(RdpCertificateDecision.Reject);
            var service = CreateService(path, prompt, confirmFirstUse: false);
            Assert.True(service.IsTrusted(CreateObservation("silent")));
            Assert.Equal(0, prompt.CallCount);
            Assert.Equal("silent", Assert.Single(service.GetKnownCertificates()).Fingerprint);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void RemoveKnownCertificate_RequiresConfirmationOnNextConnection()
    {
        var path = CreateTempPath();
        try
        {
            var service = CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently));
            Assert.True(service.IsTrusted(CreateObservation("saved")));

            service.RemoveKnownCertificate("example.test", 3389);
            Assert.Empty(service.GetKnownCertificates());

            var prompt = new StubPrompt(RdpCertificateDecision.Reject);
            Assert.False(CreateService(path, prompt).IsTrusted(CreateObservation("saved")));
            Assert.Equal(1, prompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void FingerprintSeparatorsAndCase_DoNotTriggerAChange()
    {
        var path = CreateTempPath();
        try
        {
            var service = CreateService(path, new StubPrompt(RdpCertificateDecision.TrustPermanently));
            Assert.True(service.IsTrusted(CreateObservation("aabbccdd")));

            var prompt = new StubPrompt(RdpCertificateDecision.Reject);
            Assert.True(CreateService(path, prompt).IsTrusted(CreateObservation("SHA256:AA:BB:CC:DD")));
            Assert.Equal(0, prompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    [Fact]
    public void EmptyFingerprint_IsNeverTrusted()
    {
        var path = CreateTempPath();
        try
        {
            var prompt = new StubPrompt(RdpCertificateDecision.TrustPermanently);
            Assert.False(CreateService(path, prompt).IsTrusted(CreateObservation(string.Empty)));
            Assert.Equal(0, prompt.CallCount);
        }
        finally
        {
            DeleteTempPath(path);
        }
    }

    private static RdpCertificateTrustService CreateService(
        string path,
        StubPrompt prompt,
        bool blockChanged = false,
        bool confirmFirstUse = true)
    {
        var service = new RdpCertificateTrustService(path, prompt);
        service.Configure(new ApplicationSettings
        {
            ConfirmRdpCertificateOnFirstConnection = confirmFirstUse,
            BlockChangedRdpCertificates = blockChanged
        });
        return service;
    }

    private static RdpCertificateObservation CreateObservation(string fingerprint)
        => new("Example.Test", 3389, "example.test", "Example CA", fingerprint);

    private static string CreateTempPath()
    {
        return Path.Combine(
            Path.GetTempPath(),
            "CxShellTests",
            Guid.NewGuid().ToString("N"),
            "rdp_certificates.json");
    }

    private static void DeleteTempPath(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private sealed class StubPrompt(RdpCertificateDecision decision) : IRdpCertificatePrompt
    {
        public int CallCount { get; private set; }
        public RdpCertificatePromptRequest? LastRequest { get; private set; }

        public Task<RdpCertificateDecision> DecideAsync(RdpCertificatePromptRequest request)
        {
            CallCount++;
            LastRequest = request;
            return Task.FromResult(decision);
        }
    }
}
