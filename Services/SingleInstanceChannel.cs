using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CxShell.Services;

/// <summary>
/// Coordinates single-instance locking and IPC forwarding scoped to a specific
/// data directory, following SourceGit's lock-file + named-pipe pattern so an
/// installed instance and one or more portable instances can run side by side.
/// </summary>
public sealed class SingleInstanceChannel : IDisposable
{
    private const int ConnectTimeoutMilliseconds = 1000;
    private const int MaximumPayloadBytes = 64 * 1024;

    private readonly string _lockFilePath;
    private readonly string _pipeName;
    private readonly FileStream? _singletonLock;
    private readonly Thread? _serverThread;
    private readonly object _handlerGate = new();
    private readonly Queue<string[]> _pendingMessages = new();
    private Func<string[], Task>? _handler;
    private volatile bool _stopping;
    private bool _disposed;

    public bool IsFirstInstance { get; }

    public string PipeName => _pipeName;

    public string LockFilePath => _lockFilePath;

    public SingleInstanceChannel(string? storageDirectory = null, bool? isPortableMode = null)
    {
        var effectiveStorageDir = string.IsNullOrWhiteSpace(storageDirectory)
            ? AppDataPaths.GetStorageDirectory()
            : Path.GetFullPath(storageDirectory);
        var effectivePortable = isPortableMode ?? AppDataPaths.IsPortableMode;

        _pipeName = BuildPipeName(effectiveStorageDir);
        var lockFile = ResolveLockFile(effectiveStorageDir, effectivePortable);
        _lockFilePath = lockFile.Path;

        // A read-only data directory must not turn into "the app refuses to
        // start": move the lock into the temporary directory, and if even that
        // fails keep running without single-instance protection.
        var lockInfo = lockFile;
        var lockDirectoryReady = TryPrepareLockDirectory(_lockFilePath);
        if (!lockDirectoryReady)
        {
            var fallbackPath = Path.Combine(
                Path.GetTempPath(),
                $"cxshell.{BuildInstanceScope(effectiveStorageDir)}.lock");
            if (TryPrepareLockDirectory(fallbackPath))
            {
                StartupReporter.Log(
                    $"Single instance lock directory '{Path.GetDirectoryName(_lockFilePath)}' is not writable; using '{fallbackPath}'.");
                _lockFilePath = fallbackPath;
                lockInfo = new LockFileInfo(fallbackPath, false);
                lockDirectoryReady = true;
            }
        }

        if (lockDirectoryReady)
        {
            _singletonLock = TryAcquireLock(lockInfo, out var lockAccessDenied);
            if (_singletonLock == null && lockAccessDenied)
            {
                // A stale handle or a stuck scanner can leave the lock file
                // itself unwritable even though its directory is fine. Reclaim
                // the path, and if that still fails fall back to the temp
                // directory: refusing to start is worse than a second instance.
                if (TryReclaimLockFile(lockInfo))
                    _singletonLock = TryAcquireLock(lockInfo, out _);

                if (_singletonLock == null)
                {
                    var fallbackPath = Path.Combine(
                        Path.GetTempPath(),
                        $"cxshell.{BuildInstanceScope(effectiveStorageDir)}.lock");
                    if (TryPrepareLockDirectory(fallbackPath))
                    {
                        StartupReporter.Log(
                            $"Single instance lock file '{lockInfo.Path}' is not writable; using '{fallbackPath}'.");
                        _lockFilePath = fallbackPath;
                        lockInfo = new LockFileInfo(fallbackPath, false);
                        _singletonLock = TryAcquireLock(lockInfo, out _);
                    }
                }
            }

            IsFirstInstance = _singletonLock != null;
        }
        else
        {
            StartupReporter.Log(
                "No writable single instance lock directory is available; starting without the lock.");
            IsFirstInstance = true;
        }

        if (IsFirstInstance)
        {
            _serverThread = new Thread(RunServerLoop)
            {
                Name = "CxShell.SingleInstanceServer",
                IsBackground = true
            };
            _serverThread.Start();
        }
    }

    public void AttachHandler(Func<string[], Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        List<string[]>? queued = null;
        lock (_handlerGate)
        {
            _handler = handler;
            if (_pendingMessages.Count > 0)
            {
                queued = new List<string[]>(_pendingMessages.Count);
                while (_pendingMessages.Count > 0)
                    queued.Add(_pendingMessages.Dequeue());
            }
        }

        if (queued == null)
            return;

        foreach (var args in queued)
            _ = DispatchToHandlerAsync(handler, args);
    }

    public bool SendToFirstInstance(string[]? args)
    {
        var payload = EncodePayload(args ?? []);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.InOut,
                    PipeOptions.CurrentUserOnly);
                client.Connect(ConnectTimeoutMilliseconds);

                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true)
                {
                    AutoFlush = true
                };
                writer.WriteLine(payload);

                var acknowledgement = client.ReadByte();
                return acknowledgement == 1;
            }
            catch
            {
                if (attempt < 2)
                    Thread.Sleep(100);
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stopping = true;

        if (IsFirstInstance)
        {
            WakeServerLoop();
            try
            {
                _serverThread?.Join(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore shutdown races.
            }
        }

        _singletonLock?.Dispose();

        if (IsFirstInstance && File.Exists(_lockFilePath))
        {
            try
            {
                File.Delete(_lockFilePath);
            }
            catch
            {
                // Ignore best-effort lock file cleanup failures on shutdown.
            }
        }
    }

    internal static string BuildPipeName(string storageDirectory)
    {
        var scope = BuildInstanceScope(storageDirectory);
        return $"CxShell.Instance.v2.{scope}";
    }

    internal static string BuildInstanceScope(string storageDirectory)
    {
        var normalizedDir = NormalizeDirectoryForScope(storageDirectory);
        var identity = $"{Environment.UserDomainName}\\{Environment.UserName}|{normalizedDir}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static string NormalizeDirectoryForScope(string storageDirectory)
    {
        var fullPath = Path.GetFullPath(storageDirectory)
            .Replace('\\', '/')
            .TrimEnd('/');
        return OperatingSystem.IsWindows()
            ? fullPath.ToLowerInvariant()
            : fullPath;
    }

    private static LockFileInfo ResolveLockFile(string storageDirectory, bool isPortableMode)
    {
        if (!OperatingSystem.IsLinux() || isPortableMode)
            return new LockFileInfo(Path.Combine(storageDirectory, "process.lock"), false);

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtimeDir) || !Directory.Exists(runtimeDir))
            return new LockFileInfo(Path.Combine(storageDirectory, "process.lock"), false);

        var scope = BuildInstanceScope(storageDirectory);
        return new LockFileInfo(Path.Combine(runtimeDir, $"cxshell.{scope}.lock"), true);
    }

    /// <summary>
    /// Makes sure the lock file's directory exists and is actually writable.
    /// Creating the directory alone is not enough: the call succeeds on an
    /// existing read-only folder, so a probe file has to be written and removed.
    /// </summary>
    private static bool TryPrepareLockDirectory(string lockFilePath)
    {
        var lockDir = Path.GetDirectoryName(lockFilePath);
        if (string.IsNullOrWhiteSpace(lockDir))
            return false;

        var probePath = Path.Combine(lockDir, $".cxshell-lock-probe-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(lockDir);
            using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            File.Delete(probePath);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(probePath))
                    File.Delete(probePath);
            }
            catch
            {
                // Probe cleanup is best effort.
            }

            return false;
        }
    }

    private static FileStream? TryAcquireLock(LockFileInfo lockFile, out bool accessDenied)
    {
        accessDenied = false;
        if (OperatingSystem.IsLinux() && lockFile.NeedChangePermissions)
        {
            try
            {
                var created = new FileStream(
                    lockFile.Path,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None);
                File.SetUnixFileMode(
                    lockFile.Path,
                    File.GetUnixFileMode(lockFile.Path) | UnixFileMode.StickyBit);
                return created;
            }
            catch
            {
                try
                {
                    return new FileStream(
                        lockFile.Path,
                        FileMode.Open,
                        FileAccess.ReadWrite,
                        FileShare.None);
                }
                catch
                {
                    return null;
                }
            }
        }

        try
        {
            return new FileStream(
                lockFile.Path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            accessDenied = true;
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A lock file whose own permissions went bad cannot be opened for write even
    /// though the directory allows it; dropping the stale file lets the next
    /// acquire attempt create a fresh one.
    /// </summary>
    private static bool TryReclaimLockFile(LockFileInfo lockFile)
    {
        try
        {
            if (!File.Exists(lockFile.Path))
                return true;

            File.Delete(lockFile.Path);
            return true;
        }
        catch
        {
            // Deleting can be denied while renaming is not, which is exactly how
            // the file-system filter drivers behave when they pin a file.
            try
            {
                var stalePath = $"{lockFile.Path}.stale-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
                File.Move(lockFile.Path, stalePath);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private void RunServerLoop()
    {
        while (!_stopping)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly);
                server.WaitForConnection();

                if (_stopping)
                    break;

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var line = reader.ReadLine();
                if (_stopping)
                    break;

                var accepted = TryDecodePayload(line, out var args);
                server.WriteByte(accepted ? (byte)1 : (byte)0);
                server.Flush();

                if (accepted)
                    EnqueueOrDispatch(args);
            }
            catch
            {
                if (_stopping)
                    break;

                Thread.Sleep(200);
            }
        }
    }

    private void WakeServerLoop()
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.InOut,
                PipeOptions.CurrentUserOnly);
            client.Connect(150);
        }
        catch
        {
            // Server loop may not have entered WaitForConnection yet or has already exited.
        }
    }

    private void EnqueueOrDispatch(string[] args)
    {
        Func<string[], Task>? handler;
        lock (_handlerGate)
        {
            handler = _handler;
            if (handler == null)
            {
                _pendingMessages.Enqueue(args);
                return;
            }
        }

        _ = DispatchToHandlerAsync(handler, args);
    }

    private static async Task DispatchToHandlerAsync(Func<string[], Task> handler, string[] args)
    {
        try
        {
            await handler(args);
        }
        catch
        {
            // Keep the IPC server alive even if a dispatched message fails.
        }
    }

    private static string EncodePayload(string[] args)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new CommandLineHandoffService.HandoffPayload(args),
            AppJsonOptions.Default);
        return Convert.ToBase64String(json);
    }

    private static bool TryDecodePayload(string? payload, out string[] args)
    {
        args = [];
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > MaximumPayloadBytes)
            return false;

        try
        {
            var json = Convert.FromBase64String(payload.Trim());
            var decoded = JsonSerializer.Deserialize<CommandLineHandoffService.HandoffPayload>(
                json,
                AppJsonOptions.Default);
            if (decoded == null)
                return false;

            args = decoded.Args ?? [];
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record LockFileInfo(string Path, bool NeedChangePermissions);
}
