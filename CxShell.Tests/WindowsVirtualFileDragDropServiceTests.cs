using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Text;
using CxShell.Services;

namespace CxShell.Tests;

public sealed class WindowsVirtualFileDragDropServiceTests
{
    [Fact]
    public unsafe void NativeStructSizesMatchWin32Abi()
    {
        Assert.Equal(592, sizeof(WindowsVirtualFileDragDropService.NativeFileDescriptor));
        Assert.Equal(IntPtr.Size == 8 ? 32 : 20, sizeof(WindowsVirtualFileDragDropService.NativeFormatEtc));
        Assert.Equal(IntPtr.Size * 3, sizeof(WindowsVirtualFileDragDropService.NativeStgMedium));
        Assert.Equal(IntPtr.Size == 8 ? 80 : 72, sizeof(WindowsVirtualFileDragDropService.NativeStatStg));
    }

    [Fact]
    public unsafe void GeneratedComWrappersExposeDataObjectAndStreamRoundTripOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;

        TestGeneratedComRoundTrip();
    }

    [SupportedOSPlatform("windows")]
    private static unsafe void TestGeneratedComRoundTrip()
    {
        var payload = "hello-virtual-drag"u8.ToArray();
        var file = new VirtualDragFile(
            "remote-note.txt",
            payload.Length,
            new DateTime(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc),
            () => new MemoryStream(payload));

        var dataObjectObj = WindowsVirtualFileDragDropService.CreateDataObjectForTest([file]);
        var dropSourceObj = WindowsVirtualFileDragDropService.CreateDropSourceForTest();

        var dataObjectPtr = WindowsVirtualFileDragDropService.ComWrappers.GetOrCreateComInterfaceForObject(
            dataObjectObj,
            CreateComInterfaceFlags.None);
        var dropSourcePtr = WindowsVirtualFileDragDropService.ComWrappers.GetOrCreateComInterfaceForObject(
            dropSourceObj,
            CreateComInterfaceFlags.None);

        try
        {
            var dataObject = (WindowsVirtualFileDragDropService.INativeDataObject)
                WindowsVirtualFileDragDropService.ComWrappers.GetOrCreateObjectForComInstance(
                    dataObjectPtr,
                    CreateObjectFlags.None);
            var asyncOp = (WindowsVirtualFileDragDropService.IAsyncOperation)dataObject;
            var dropSource = (WindowsVirtualFileDragDropService.IDropSource)
                WindowsVirtualFileDragDropService.ComWrappers.GetOrCreateObjectForComInstance(
                    dropSourcePtr,
                    CreateObjectFlags.None);

            Assert.Equal(WindowsVirtualFileDragDropService.SOk, asyncOp.SetAsyncMode(true));
            Assert.Equal(WindowsVirtualFileDragDropService.SOk, asyncOp.GetAsyncMode(out var isAsync));
            Assert.True(isAsync);

            Assert.Equal(
                WindowsVirtualFileDragDropService.DragDropSDrop,
                dropSource.QueryContinueDrag(false, 0));
            Assert.Equal(
                WindowsVirtualFileDragDropService.DragDropSCancel,
                dropSource.QueryContinueDrag(true, WindowsVirtualFileDragDropService.MkLButton));
            Assert.Equal(
                WindowsVirtualFileDragDropService.DragDropSUseDefaultCursors,
                dropSource.GiveFeedback(WindowsVirtualFileDragDropService.DropEffectCopy));

            Assert.Equal(
                WindowsVirtualFileDragDropService.SOk,
                dataObject.EnumFormatEtc(WindowsVirtualFileDragDropService.DataDirGet, out var enumFormats));
            Assert.NotNull(enumFormats);

            var formatArray = new WindowsVirtualFileDragDropService.NativeFormatEtc[2];
            fixed (WindowsVirtualFileDragDropService.NativeFormatEtc* pFormats = formatArray)
            {
                // Passing null for pceltFetched when celt == 1 is valid in OLE and used by Explorer.
                Assert.Equal(WindowsVirtualFileDragDropService.SOk, enumFormats!.Next(1, pFormats, null));
                uint fetched = 0;
                Assert.Equal(WindowsVirtualFileDragDropService.SOk, enumFormats.Next(1, pFormats + 1, &fetched));
                Assert.Equal(1u, fetched);
            }

            Assert.Equal(WindowsVirtualFileDragDropService.SOk, dataObject.QueryGetData(in formatArray[0]));
            Assert.Equal(WindowsVirtualFileDragDropService.SOk, dataObject.QueryGetData(in formatArray[1]));

            Assert.Equal(
                WindowsVirtualFileDragDropService.SOk,
                dataObject.GetData(in formatArray[0], out var descriptorMedium));
            try
            {
                Assert.Equal(WindowsVirtualFileDragDropService.TymedHGlobal, descriptorMedium.tymed);
                Assert.NotEqual(IntPtr.Zero, descriptorMedium.unionmember);

                var count = *(uint*)descriptorMedium.unionmember;
                Assert.Equal(1u, count);
                var descriptor = *(WindowsVirtualFileDragDropService.NativeFileDescriptor*)((byte*)descriptorMedium.unionmember + sizeof(uint));
                Assert.Equal((uint)payload.Length, descriptor.nFileSizeLow);
                var nameSpan = new ReadOnlySpan<char>(descriptor.cFileName, 260);
                var nullIndex = nameSpan.IndexOf('\0');
                Assert.Equal("remote-note.txt", new string(nameSpan[..nullIndex]));
            }
            finally
            {
                if (descriptorMedium.unionmember != IntPtr.Zero)
                    Marshal.FreeHGlobal(descriptorMedium.unionmember);
            }

            var contentFormat = formatArray[1];
            contentFormat.lindex = 0;
            Assert.Equal(
                WindowsVirtualFileDragDropService.SOk,
                dataObject.GetData(in contentFormat, out var streamMedium));
            try
            {
                Assert.Equal(WindowsVirtualFileDragDropService.TymedIStream, streamMedium.tymed);
                Assert.NotEqual(IntPtr.Zero, streamMedium.unionmember);

                var stream = (WindowsVirtualFileDragDropService.INativeStream)
                    WindowsVirtualFileDragDropService.ComWrappers.GetOrCreateObjectForComInstance(
                        streamMedium.unionmember,
                        CreateObjectFlags.None);

                WindowsVirtualFileDragDropService.NativeStatStg stat = default;
                Assert.Equal(WindowsVirtualFileDragDropService.SOk, stream.Stat(&stat, 0));
                Assert.Equal((ulong)payload.Length, stat.cbSize);

                var readBuffer = new byte[64];
                uint bytesRead = 0;
                fixed (byte* pRead = readBuffer)
                {
                    Assert.Equal(
                        WindowsVirtualFileDragDropService.SOk,
                        stream.Read(pRead, (uint)readBuffer.Length, &bytesRead));
                }

                Assert.Equal((uint)payload.Length, bytesRead);
                Assert.Equal("hello-virtual-drag", Encoding.UTF8.GetString(readBuffer, 0, (int)bytesRead));

                ulong newPos = 0;
                Assert.Equal(WindowsVirtualFileDragDropService.SOk, stream.Seek(0, 0, &newPos));
                Assert.Equal(0UL, newPos);
            }
            finally
            {
                if (streamMedium.unionmember != IntPtr.Zero)
                    Marshal.Release(streamMedium.unionmember);
            }
        }
        finally
        {
            Marshal.Release(dataObjectPtr);
            Marshal.Release(dropSourcePtr);
        }
    }
}
