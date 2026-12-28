using System;
using System.Runtime.InteropServices;

namespace TrailDesktop;

/// <summary>Windows SDK media types, samples and synchronous transform ABI.</summary>
internal static class MediaFoundation
{
    internal static readonly Guid Decoder = new("62ce7e72-4c71-4d20-b15d-452831a87d9d");
    internal static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    internal static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    internal static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    internal static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    internal static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    internal static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    internal static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    internal static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    internal static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    internal static readonly Guid Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    internal static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    internal static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");

    internal const int StreamChange = unchecked((int)0xc00d6d61);
    internal const int NeedMoreInput = unchecked((int)0xc00d6d72);
    internal const int NoMoreTypes = unchecked((int)0xc00d36b9);
    internal const int MissingAttribute = unchecked((int)0xc00d36e6);
    internal const int ProvidesSamples = 0x100;
    internal const int BeginStreaming = 0x10000000;
    internal const int StartOfStream = 0x10000003;

    [DllImport("mfplat.dll", PreserveSig = false)]
    internal static extern void MFStartup(int version, int flags);

    [DllImport("mfplat.dll", PreserveSig = false)]
    internal static extern void MFShutdown();

    [DllImport("mfplat.dll", PreserveSig = false)]
    internal static extern void MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfplat.dll", PreserveSig = false)]
    internal static extern void MFCreateSample(out IMFSample sample);

    [DllImport("mfplat.dll", PreserveSig = false)]
    internal static extern void MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);

    [DllImport("ole32.dll", PreserveSig = false)]
    internal static extern void CoCreateInstance(in Guid clsid, nint outer, int context, in Guid iid, out IMFTransform transform);

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamInfo
    {
        public int Flags, Size, Alignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OutputBuffer
    {
        public int Stream;
        public nint Sample;
        public int Status;
        public nint Events;
    }

    // Unused methods reserve their position in the COM vtable. Preserve HRESULTs
    // where an empty queue, a missing attribute or a format change is expected.
    [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFTransform
    {
        void GetStreamLimits();
        void GetStreamCount();
        void GetStreamIDs();
        void GetInputStreamInfo();
        void GetOutputStreamInfo(int stream, out StreamInfo info);
        void GetAttributes(out IMFAttributes attributes);
        void GetInputStreamAttributes();
        void GetOutputStreamAttributes();
        void DeleteInputStream();
        void AddInputStreams();
        void GetInputAvailableType();
        [PreserveSig] int GetOutputAvailableType(int stream, int index, out IMFMediaType type);
        void SetInputType(int stream, IMFMediaType type, int flags);
        void SetOutputType(int stream, IMFMediaType type, int flags);
        void GetInputCurrentType();
        void GetOutputCurrentType();
        void GetInputStatus();
        void GetOutputStatus();
        void SetOutputBounds();
        void ProcessEvent();
        void ProcessMessage(int message, nuint parameter);
        void ProcessInput(int stream, IMFSample sample, int flags);
        [PreserveSig] int ProcessOutput(int flags, int count, ref OutputBuffer buffer, out int status);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType { }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAttributes
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        [PreserveSig] int GetUInt32(in Guid key, out int value);
        void GetUInt64(in Guid key, out ulong value);
        void GetDouble();
        void GetGuid(in Guid key, out Guid value);
        void GetStringLength();
        void GetString();
        void GetAllocatedString();
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        void SetUInt32(in Guid key, int value);
        void SetUInt64(in Guid key, ulong value);
        void SetDouble();
        void SetGuid(in Guid key, in Guid value);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        void Lock(out nint data, out int capacity, out int length);
        void Unlock();
        void GetCurrentLength();
        void SetCurrentLength(int length);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        // IMFSample inherits the 30 IMFAttributes slots before GetSampleFlags.
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        void GetUInt32();
        void GetUInt64();
        void GetDouble();
        void GetGuid();
        void GetStringLength();
        void GetString();
        void GetAllocatedString();
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        void SetUInt32();
        void SetUInt64();
        void SetDouble();
        void SetGuid();
        void SetString();
        void SetBlob();
        void SetUnknown();
        void LockStore();
        void UnlockStore();
        void GetCount();
        void GetItemByIndex();
        void CopyAllItems();
        void GetSampleFlags();
        void SetSampleFlags();
        void GetSampleTime();
        void SetSampleTime(long time);
        void GetSampleDuration();
        void SetSampleDuration(long duration);
        void GetBufferCount();
        void GetBufferByIndex();
        void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        void AddBuffer(IMFMediaBuffer buffer);
    }
}
