using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Threading;

namespace CxShell.Services;

public sealed class VirtualDragFile(
    string fileName,
    long size,
    DateTime lastModified,
    Func<Stream> openReadStream,
    CancellationToken cancellationToken = default,
    Action? started = null,
    Action<long>? progressChanged = null,
    Action? completed = null,
    Action<string>? failed = null,
    Action? cancelled = null,
    Action? cancellationRequested = null)
{
    private int _started;
    private int _terminalState;
    private long _maximumPosition;

    public string FileName { get; } = fileName;
    public long Size { get; } = size;
    public DateTime LastModified { get; } = lastModified;
    public Func<Stream> OpenReadStream { get; } = openReadStream;
    public CancellationToken CancellationToken { get; } = cancellationToken;

    internal bool IsTerminal => Volatile.Read(ref _terminalState) != 0;

    internal void NotifyStarted()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            started?.Invoke();
    }

    internal void NotifyProgress(long position)
    {
        if (IsTerminal)
            return;

        position = Math.Clamp(position, 0, Math.Max(0, Size));
        var current = Volatile.Read(ref _maximumPosition);
        while (position > current)
        {
            var observed = Interlocked.CompareExchange(ref _maximumPosition, position, current);
            if (observed == current)
            {
                progressChanged?.Invoke(position);
                break;
            }

            current = observed;
        }
    }

    internal void NotifyCompleted()
    {
        if (Interlocked.CompareExchange(ref _terminalState, 1, 0) != 0)
            return;

        if (Size > 0)
            progressChanged?.Invoke(Size);
        completed?.Invoke();
    }

    internal void NotifyFailed(Exception exception)
    {
        if (CancellationToken.IsCancellationRequested)
        {
            NotifyCancelled();
            return;
        }

        if (Interlocked.CompareExchange(ref _terminalState, 2, 0) == 0)
            failed?.Invoke(exception.Message);
    }

    internal void NotifyCancelled()
    {
        if (Interlocked.CompareExchange(ref _terminalState, 3, 0) == 0)
            cancelled?.Invoke();
    }

    internal void RequestCancellation()
    {
        cancellationRequested?.Invoke();
    }
}

public static partial class WindowsVirtualFileDragDropService
{
    private static readonly object DebugLogSync = new();
    private static readonly Guid IidIStream = new("0000000C-0000-0000-C000-000000000046");
    internal static readonly StrategyBasedComWrappers ComWrappers = new();

    public static bool IsSupported => OperatingSystem.IsWindows();
    public static string DebugLogPath => Path.Combine(AppDataPaths.GetLogsDirectory(), "sftp-drag.log");

    [SupportedOSPlatform("windows")]
    public static int DoDragDrop(VirtualDragFile file)
    {
        return DoDragDrop([file]);
    }

    [SupportedOSPlatform("windows")]
    public static int DoDragDrop(IReadOnlyList<VirtualDragFile> files)
    {
        if (!OperatingSystem.IsWindows())
            return 0;

        if (files.Count == 0)
            return DropEffectNone;

        var dataObject = new VirtualFileDataObject(files);
        dataObject.SetAsyncMode(true);
        var dropSource = new DropSource();
        DebugLog($"drag start files={files.Count}");
        try
        {
            var hr = OleDoDragDrop(dataObject, dropSource, DropEffectCopy, out var effect);
            DebugLog($"drag loop ended result=0x{hr:X8} effect={effect}");
            dataObject.NotifyDragLoopCompleted(hr, effect);
            if (hr != 0 && hr != DragDropSCancel && hr != DragDropSDrop)
                Marshal.ThrowExceptionForHR(hr);

            return effect;
        }
        catch (Exception ex)
        {
            DebugLog($"drag failed type={ex.GetType().Name} message={ex.Message}");
            dataObject.NotifyDragFailed(ex);
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static object CreateDataObjectForTest(IReadOnlyList<VirtualDragFile> files)
        => new VirtualFileDataObject(files);

    [SupportedOSPlatform("windows")]
    internal static object CreateDropSourceForTest()
        => new DropSource();

    internal const int DropEffectNone = 0;
    internal const int DropEffectCopy = 1;
    internal const int MkLButton = 0x0001;
    internal const int SOk = 0;
    internal const int SFalse = 1;
    internal const int DragDropSDrop = 0x00040100;
    internal const int DragDropSCancel = 0x00040101;
    internal const int DragDropSUseDefaultCursors = 0x00040102;
    internal const uint DvaspectContent = 1;
    internal const uint TymedHGlobal = 1;
    internal const uint TymedIStream = 4;
    internal const uint DataDirGet = 1;
    internal const int DvEFormatEtc = unchecked((int)0x80040064);

    [LibraryImport("ole32.dll")]
    private static partial int DoDragDrop(
        INativeDataObject dataObject,
        IDropSource dropSource,
        int okEffects,
        out int effect);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial ushort RegisterClipboardFormat(string format);

    private static int OleDoDragDrop(INativeDataObject dataObject, IDropSource dropSource, int okEffects, out int effect)
    {
        return DoDragDrop(dataObject, dropSource, okEffects, out effect);
    }

    [GeneratedComInterface]
    [Guid("00000121-0000-0000-C000-000000000046")]
    internal partial interface IDropSource
    {
        [PreserveSig]
        int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escapePressed, int keyState);

        [PreserveSig]
        int GiveFeedback(int effect);
    }

    [GeneratedComInterface]
    [Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4")]
    internal partial interface IAsyncOperation
    {
        [PreserveSig]
        int SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool doOperationAsync);

        [PreserveSig]
        int GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool isOperationAsync);

        [PreserveSig]
        int StartOperation(IntPtr reservedBindContext);

        [PreserveSig]
        int InOperation([MarshalAs(UnmanagedType.Bool)] out bool isInAsyncOperation);

        [PreserveSig]
        int EndOperation(int result, IntPtr reservedBindContext, int effects);
    }

    [GeneratedComInterface]
    [Guid("0000010E-0000-0000-C000-000000000046")]
    internal partial interface INativeDataObject
    {
        [PreserveSig]
        int GetData(in NativeFormatEtc format, out NativeStgMedium medium);

        [PreserveSig]
        int GetDataHere(in NativeFormatEtc format, ref NativeStgMedium medium);

        [PreserveSig]
        int QueryGetData(in NativeFormatEtc format);

        [PreserveSig]
        int GetCanonicalFormatEtc(in NativeFormatEtc formatIn, out NativeFormatEtc formatOut);

        [PreserveSig]
        int SetData(in NativeFormatEtc formatIn, in NativeStgMedium medium, [MarshalAs(UnmanagedType.Bool)] bool release);

        [PreserveSig]
        int EnumFormatEtc(uint direction, out INativeEnumFormatEtc? enumFormatEtc);

        [PreserveSig]
        int DAdvise(in NativeFormatEtc format, uint advf, IntPtr adviseSink, out uint connection);

        [PreserveSig]
        int DUnadvise(uint connection);

        [PreserveSig]
        int EnumDAdvise(out IntPtr enumAdvise);
    }

    [GeneratedComInterface]
    [Guid("00000103-0000-0000-C000-000000000046")]
    internal unsafe partial interface INativeEnumFormatEtc
    {
        [PreserveSig]
        int Next(uint celt, NativeFormatEtc* rgelt, uint* pceltFetched);

        [PreserveSig]
        int Skip(uint celt);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone(out INativeEnumFormatEtc? newEnum);
    }

    [GeneratedComInterface]
    [Guid("0C733A30-2A1C-11CE-ADE5-00AA0044773D")]
    internal unsafe partial interface INativeSequentialStream
    {
        [PreserveSig]
        int Read(byte* pv, uint cb, uint* pcbRead);

        [PreserveSig]
        int Write(byte* pv, uint cb, uint* pcbWritten);
    }

    [GeneratedComInterface]
    [Guid("0000000C-0000-0000-C000-000000000046")]
    internal unsafe partial interface INativeStream : INativeSequentialStream
    {
        [PreserveSig]
        int Seek(long dlibMove, uint dwOrigin, ulong* plibNewPosition);

        [PreserveSig]
        int SetSize(ulong libNewSize);

        [PreserveSig]
        int CopyTo(INativeStream? destination, ulong cb, ulong* pcbRead, ulong* pcbWritten);

        [PreserveSig]
        int Commit(uint grfCommitFlags);

        [PreserveSig]
        int Revert();

        [PreserveSig]
        int LockRegion(ulong libOffset, ulong cb, uint dwLockType);

        [PreserveSig]
        int UnlockRegion(ulong libOffset, ulong cb, uint dwLockType);

        [PreserveSig]
        int Stat(NativeStatStg* stat, uint grfStatFlag);

        [PreserveSig]
        int Clone(out INativeStream? clone);
    }

    [GeneratedComClass]
    private sealed partial class DropSource : IDropSource
    {
        public int QueryContinueDrag(bool escapePressed, int keyState)
        {
            if (escapePressed)
                return DragDropSCancel;

            return (keyState & MkLButton) == 0 ? DragDropSDrop : SOk;
        }

        public int GiveFeedback(int effect)
        {
            return DragDropSUseDefaultCursors;
        }
    }

    [SupportedOSPlatform("windows")]
    [GeneratedComClass]
    private sealed partial class VirtualFileDataObject : INativeDataObject, IAsyncOperation
    {
        private static readonly short FileGroupDescriptorW = unchecked((short)RegisterClipboardFormat("FileGroupDescriptorW"));
        private static readonly short FileContents = unchecked((short)RegisterClipboardFormat("FileContents"));
        private readonly IReadOnlyList<VirtualDragFile> _files;
        private readonly NativeFormatEtc[] _formats;
        private readonly object _streamSync = new();
        private readonly List<RemoteComReadStream> _openStreams = [];
        private bool _asyncMode;
        private bool _inAsyncOperation;

        public VirtualFileDataObject(IReadOnlyList<VirtualDragFile> files)
        {
            _files = files;
            _formats =
            [
                new NativeFormatEtc
                {
                    cfFormat = FileGroupDescriptorW,
                    dwAspect = DvaspectContent,
                    lindex = -1,
                    tymed = TymedHGlobal
                },
                new NativeFormatEtc
                {
                    cfFormat = FileContents,
                    dwAspect = DvaspectContent,
                    lindex = -1,
                    tymed = TymedIStream
                }
            ];
        }

        public int GetData(in NativeFormatEtc format, out NativeStgMedium medium)
        {
            medium = default;

            if (format.cfFormat == FileGroupDescriptorW && Allows(format.tymed, TymedHGlobal))
            {
                medium.tymed = TymedHGlobal;
                medium.unionmember = CreateFileGroupDescriptor(_files);
                medium.pUnkForRelease = IntPtr.Zero;
                return SOk;
            }

            if (format.cfFormat == FileContents && Allows(format.tymed, TymedIStream))
            {
                var index = format.lindex < 0 ? 0 : format.lindex;
                if (index >= _files.Count)
                    return DvEFormatEtc;

                var file = _files[index];
                RemoteComReadStream stream;
                try
                {
                    file.CancellationToken.ThrowIfCancellationRequested();
                    DebugLog($"stream requested index={index} file={file.FileName} size={file.Size}");
                    var source = file.OpenReadStream();
                    file.NotifyStarted();
                    stream = new RemoteComReadStream(source, file);
                    lock (_streamSync)
                        _openStreams.Add(stream);
                }
                catch (OperationCanceledException)
                {
                    DebugLog($"stream request cancelled index={index} file={file.FileName}");
                    file.NotifyCancelled();
                    return EAbort;
                }
                catch (Exception ex)
                {
                    DebugLog($"stream request failed index={index} file={file.FileName} type={ex.GetType().Name} message={ex.Message}");
                    file.NotifyFailed(ex);
                    return Marshal.GetHRForException(ex);
                }

                var unknownPtr = ComWrappers.GetOrCreateComInterfaceForObject(stream, CreateComInterfaceFlags.None);
                try
                {
                    var iid = IidIStream;
                    var qiHr = Marshal.QueryInterface(unknownPtr, in iid, out var streamPtr);
                    if (qiHr < 0)
                        return qiHr;

                    medium.tymed = TymedIStream;
                    medium.unionmember = streamPtr;
                    medium.pUnkForRelease = IntPtr.Zero;
                    return SOk;
                }
                finally
                {
                    Marshal.Release(unknownPtr);
                }
            }

            return DvEFormatEtc;
        }

        public int GetDataHere(in NativeFormatEtc format, ref NativeStgMedium medium)
        {
            return DvEFormatEtc;
        }

        public int QueryGetData(in NativeFormatEtc format)
        {
            if (format.cfFormat == FileGroupDescriptorW && Allows(format.tymed, TymedHGlobal))
                return SOk;

            if (format.cfFormat == FileContents && Allows(format.tymed, TymedIStream))
                return SOk;

            return DvEFormatEtc;
        }

        public int GetCanonicalFormatEtc(in NativeFormatEtc formatIn, out NativeFormatEtc formatOut)
        {
            formatOut = formatIn;
            formatOut.ptd = IntPtr.Zero;
            return DataSUnableToRender;
        }

        public int SetData(in NativeFormatEtc formatIn, in NativeStgMedium medium, bool release)
        {
            return OleENotSupported;
        }

        public int EnumFormatEtc(uint direction, out INativeEnumFormatEtc? enumFormatEtc)
        {
            if (direction == DataDirGet)
            {
                enumFormatEtc = new FormatEtcEnumerator(_formats);
                return SOk;
            }

            enumFormatEtc = null;
            return OleENotSupported;
        }

        public int DAdvise(in NativeFormatEtc format, uint advf, IntPtr adviseSink, out uint connection)
        {
            connection = 0;
            return OleEAdviseNotSupported;
        }

        public int DUnadvise(uint connection)
        {
            return OleEAdviseNotSupported;
        }

        public int EnumDAdvise(out IntPtr enumAdvise)
        {
            enumAdvise = IntPtr.Zero;
            return OleEAdviseNotSupported;
        }

        public int SetAsyncMode(bool doOperationAsync)
        {
            _asyncMode = doOperationAsync;
            DebugLog($"async mode set enabled={doOperationAsync}");
            return SOk;
        }

        public int GetAsyncMode(out bool isOperationAsync)
        {
            isOperationAsync = _asyncMode;
            DebugLog($"async mode queried enabled={isOperationAsync}");
            return SOk;
        }

        public int StartOperation(IntPtr reservedBindContext)
        {
            _inAsyncOperation = true;
            DebugLog("async operation started");
            return SOk;
        }

        public int InOperation(out bool isInAsyncOperation)
        {
            isInAsyncOperation = _inAsyncOperation;
            return SOk;
        }

        public int EndOperation(int result, IntPtr reservedBindContext, int effects)
        {
            _inAsyncOperation = false;
            DebugLog($"async operation ended result=0x{result:X8} effects={effects}");
            if (result >= 0 && (effects & DropEffectCopy) != 0)
            {
                NotifyFilesCompleted();
            }
            else if (result == DragDropSCancel || effects == DropEffectNone)
            {
                NotifyFilesCancelled();
            }
            else
            {
                NotifyFilesFailed(Marshal.GetExceptionForHR(result) ?? new IOException("Windows file drop failed."));
            }

            DisposeStreamsInBackground();
            return SOk;
        }

        public void NotifyDragLoopCompleted(int result, int effect)
        {
            if (result == DragDropSCancel || effect == DropEffectNone)
            {
                NotifyFilesCancelled();
                DisposeStreamsInBackground();
                return;
            }

            if (_asyncMode && _inAsyncOperation)
                return;

            if (result >= 0 || result == DragDropSDrop)
                NotifyFilesCompleted();
            else
                NotifyFilesFailed(Marshal.GetExceptionForHR(result) ?? new IOException("Windows file drop failed."));

            DisposeStreamsInBackground();
        }

        public void NotifyDragFailed(Exception exception)
        {
            NotifyFilesFailed(exception);
            DisposeStreamsInBackground();
        }

        private void NotifyFilesCompleted()
        {
            foreach (var file in _files)
                file.NotifyCompleted();
        }

        private void NotifyFilesCancelled()
        {
            foreach (var file in _files)
                file.NotifyCancelled();
        }

        private void NotifyFilesFailed(Exception exception)
        {
            foreach (var file in _files)
                file.NotifyFailed(exception);
        }

        private void DisposeStreamsInBackground()
        {
            List<RemoteComReadStream> streams;
            lock (_streamSync)
            {
                streams = [.. _openStreams];
                _openStreams.Clear();
            }

            foreach (var stream in streams)
                stream.DisposeInBackground();
        }

        private static bool Allows(uint actual, uint expected)
        {
            return (actual & expected) == expected;
        }

        private static unsafe IntPtr CreateFileGroupDescriptor(IReadOnlyList<VirtualDragFile> files)
        {
            var descriptorSize = sizeof(NativeFileDescriptor);
            var totalSize = sizeof(uint) + descriptorSize * files.Count;
            var handle = Marshal.AllocHGlobal(totalSize);
            *(uint*)handle = (uint)files.Count;
            var descriptors = (NativeFileDescriptor*)((byte*)handle + sizeof(uint));

            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                var descriptor = new NativeFileDescriptor
                {
                    dwFlags = FileDescriptorFlags.FdAttributes | FileDescriptorFlags.FdFileSize | FileDescriptorFlags.FdWriteTime,
                    dwFileAttributes = FileAttributeNormal,
                    nFileSizeHigh = (uint)((ulong)file.Size >> 32),
                    nFileSizeLow = (uint)((ulong)file.Size & 0xffffffff)
                };

                var fileTime = file.LastModified.ToFileTimeUtc();
                descriptor.ftLastWriteTime.dwLowDateTime = unchecked((int)(fileTime & 0xffffffff));
                descriptor.ftLastWriteTime.dwHighDateTime = unchecked((int)(fileTime >> 32));

                var sanitized = SanitizeShellFileName(file.FileName);
                var copyLength = Math.Min(sanitized.Length, 259);
                sanitized.AsSpan(0, copyLength).CopyTo(new Span<char>(descriptor.cFileName, 260));
                descriptor.cFileName[copyLength] = '\0';

                descriptors[index] = descriptor;
            }

            return handle;
        }

        private static string SanitizeShellFileName(string name)
        {
            foreach (var invalidChar in Path.GetInvalidFileNameChars())
            {
                if (invalidChar is '\\' or '/')
                    continue;

                name = name.Replace(invalidChar, '_');
            }

            return string.IsNullOrWhiteSpace(name) ? "download" : name;
        }
    }

    [GeneratedComClass]
    private sealed unsafe partial class RemoteComReadStream : INativeStream
    {
        private Stream? _stream;
        private readonly VirtualDragFile _file;
        private long _bytesRead;
        private int _completionLogged;

        public RemoteComReadStream(Stream stream, VirtualDragFile file)
        {
            _stream = stream;
            _file = file;
        }

        ~RemoteComReadStream()
        {
            DisposeInBackground();
        }

        public int Read(byte* pv, uint cb, uint* pcbRead)
        {
            if (pcbRead != null)
                *pcbRead = 0;

            var stream = _stream;
            if (stream == null || cb == 0 || pv == null)
                return SOk;

            try
            {
                _file.CancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(cb, int.MaxValue);
                var read = stream.Read(new Span<byte>(pv, count));
                if (pcbRead != null)
                    *pcbRead = (uint)read;

                if (read <= 0)
                {
                    LogCompletion();
                    return SOk;
                }

                var position = stream.CanSeek
                    ? stream.Position
                    : Interlocked.Add(ref _bytesRead, read);
                _file.NotifyProgress(position);
                if (_file.Size >= 0 && position >= _file.Size)
                {
                    LogCompletion();
                }

                return SOk;
            }
            catch (OperationCanceledException)
            {
                _file.NotifyCancelled();
                return EAbort;
            }
            catch (Exception ex)
            {
                _file.NotifyFailed(ex);
                return Marshal.GetHRForException(ex);
            }
        }

        public int Write(byte* pv, uint cb, uint* pcbWritten)
        {
            if (pcbWritten != null)
                *pcbWritten = 0;
            return StgEAccessDenied;
        }

        public int Seek(long dlibMove, uint dwOrigin, ulong* plibNewPosition)
        {
            if (dwOrigin > 2)
                return StgEInvalidFunction;

            try
            {
                _file.CancellationToken.ThrowIfCancellationRequested();
                var stream = _stream ?? throw new ObjectDisposedException(nameof(RemoteComReadStream));
                var position = stream.Seek(dlibMove, (SeekOrigin)dwOrigin);
                if (plibNewPosition != null)
                    *plibNewPosition = (ulong)position;
                return SOk;
            }
            catch (OperationCanceledException)
            {
                _file.NotifyCancelled();
                return EAbort;
            }
            catch (Exception ex)
            {
                _file.NotifyFailed(ex);
                return Marshal.GetHRForException(ex);
            }
        }

        public int SetSize(ulong libNewSize)
        {
            return StgEAccessDenied;
        }

        public int CopyTo(INativeStream? destination, ulong cb, ulong* pcbRead, ulong* pcbWritten)
        {
            if (pcbRead != null)
                *pcbRead = 0;
            if (pcbWritten != null)
                *pcbWritten = 0;
            if (destination == null)
                return StgEInvalidPointer;

            var buffer = new byte[64 * 1024];
            ulong totalRead = 0;
            ulong totalWritten = 0;

            try
            {
                fixed (byte* bufferPtr = buffer)
                {
                    while (totalRead < cb)
                    {
                        _file.CancellationToken.ThrowIfCancellationRequested();
                        var toRead = (int)Math.Min((ulong)buffer.Length, cb - totalRead);
                        var stream = _stream;
                        if (stream == null)
                            break;

                        var read = stream.Read(buffer, 0, toRead);
                        if (read <= 0)
                            break;

                        totalRead += (ulong)read;
                        uint written = 0;
                        var writeHr = destination.Write(bufferPtr, (uint)read, &written);
                        if (writeHr < 0)
                            Marshal.ThrowExceptionForHR(writeHr);

                        totalWritten += written;
                        var position = stream.CanSeek ? stream.Position : (long)totalRead;
                        _file.NotifyProgress(position);
                    }
                }

                LogCompletion();
            }
            catch (OperationCanceledException)
            {
                _file.NotifyCancelled();
                return EAbort;
            }
            catch (Exception ex)
            {
                _file.NotifyFailed(ex);
                return Marshal.GetHRForException(ex);
            }

            if (pcbRead != null)
                *pcbRead = totalRead;
            if (pcbWritten != null)
                *pcbWritten = totalWritten;

            return SOk;
        }

        public int Commit(uint grfCommitFlags)
        {
            return SOk;
        }

        public int Revert()
        {
            return StgEReverted;
        }

        public int LockRegion(ulong libOffset, ulong cb, uint dwLockType)
        {
            return StgEInvalidFunction;
        }

        public int UnlockRegion(ulong libOffset, ulong cb, uint dwLockType)
        {
            return StgEInvalidFunction;
        }

        public int Stat(NativeStatStg* stat, uint grfStatFlag)
        {
            if (stat == null)
                return StgEInvalidPointer;

            *stat = new NativeStatStg
            {
                type = StgTypeStream,
                cbSize = (ulong)Math.Max(0, _file.Size)
            };
            return SOk;
        }

        public int Clone(out INativeStream? clone)
        {
            clone = null;
            return StgENotImplemented;
        }

        public void DisposeInBackground()
        {
            var stream = Interlocked.Exchange(ref _stream, null);
            if (stream == null)
                return;

            GC.SuppressFinalize(this);
            ThreadPool.QueueUserWorkItem(static state =>
            {
                try
                {
                    ((Stream)state!).Dispose();
                }
                catch
                {
                }
            }, stream);
        }

        private void LogCompletion()
        {
            if (Interlocked.Exchange(ref _completionLogged, 1) == 0)
                DebugLog($"stream completed file={_file.FileName} size={_file.Size}");
        }
    }

    [GeneratedComClass]
    private sealed unsafe partial class FormatEtcEnumerator : INativeEnumFormatEtc
    {
        private readonly NativeFormatEtc[] _formats;
        private int _index;

        public FormatEtcEnumerator(NativeFormatEtc[] formats)
        {
            _formats = formats;
        }

        public int Next(uint celt, NativeFormatEtc* rgelt, uint* pceltFetched)
        {
            if (pceltFetched != null)
                *pceltFetched = 0;

            if (celt == 0)
                return SOk;
            if (rgelt == null)
                return EInvalidArg;

            uint copied = 0;
            while (copied < celt && _index < _formats.Length)
            {
                rgelt[copied++] = _formats[_index++];
            }

            if (pceltFetched != null)
                *pceltFetched = copied;

            return copied == celt ? SOk : SFalse;
        }

        public int Skip(uint celt)
        {
            var remaining = (uint)Math.Max(0, _formats.Length - _index);
            var step = (int)Math.Min(celt, remaining);
            _index += step;
            return _index < _formats.Length ? SOk : SFalse;
        }

        public int Reset()
        {
            _index = 0;
            return SOk;
        }

        public int Clone(out INativeEnumFormatEtc? newEnum)
        {
            newEnum = new FormatEtcEnumerator(_formats) { _index = _index };
            return SOk;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFileTime
    {
        public int dwLowDateTime;
        public int dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFormatEtc
    {
        public short cfFormat;
        public IntPtr ptd;
        public uint dwAspect;
        public int lindex;
        public uint tymed;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeStgMedium
    {
        public uint tymed;
        public IntPtr unionmember;
        public IntPtr pUnkForRelease;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeStatStg
    {
        public IntPtr pwcsName;
        public uint type;
        public ulong cbSize;
        public NativeFileTime mtime;
        public NativeFileTime ctime;
        public NativeFileTime atime;
        public uint grfMode;
        public uint grfLocksSupported;
        public Guid clsid;
        public uint grfStateBits;
        public uint reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct NativeFileDescriptor
    {
        public FileDescriptorFlags dwFlags;
        public Guid clsid;
        public SizeL sizel;
        public PointL pointl;
        public uint dwFileAttributes;
        public NativeFileTime ftCreationTime;
        public NativeFileTime ftLastAccessTime;
        public NativeFileTime ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public fixed char cFileName[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SizeL
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PointL
    {
        public int x;
        public int y;
    }

    [Flags]
    internal enum FileDescriptorFlags : uint
    {
        FdAttributes = 0x00000004,
        FdWriteTime = 0x00000020,
        FdFileSize = 0x00000040
    }

    private const uint FileAttributeNormal = 0x00000080;
    private const uint StgTypeStream = 2;
    private const int DataSUnableToRender = 0x000401A0;
    private const int EAbort = unchecked((int)0x80004004);
    private const int EInvalidArg = unchecked((int)0x80070057);
    private const int OleENotSupported = unchecked((int)0x80040000);
    private const int OleEAdviseNotSupported = unchecked((int)0x80040003);
    private const int StgEInvalidFunction = unchecked((int)0x80030001);
    private const int StgEAccessDenied = unchecked((int)0x80030005);
    private const int StgEInvalidPointer = unchecked((int)0x80030009);
    private const int StgEReverted = unchecked((int)0x80030102);
    private const int StgENotImplemented = unchecked((int)0x80030201);

    private static void DebugLog(string message)
    {
        try
        {
            var directory = Path.GetDirectoryName(DebugLogPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {message}{Environment.NewLine}";
            lock (DebugLogSync)
                File.AppendAllText(DebugLogPath, line);
        }
        catch
        {
        }
    }
}
