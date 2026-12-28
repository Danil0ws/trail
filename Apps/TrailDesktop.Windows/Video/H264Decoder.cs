using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TrailDesktop.MediaFoundation;

namespace TrailDesktop;

/// <summary>One synchronous Windows H.264 transform for the current stream geometry.</summary>
internal sealed class H264Decoder : IDisposable
{
    private readonly int width, height;
    private readonly IMFTransform transform;
    private IMFSample? outputSample;
    private byte[] compressed = [];
    private Nv12Converter converter = null!;
    private bool disposed;

    public H264Decoder(int width, int height)
    {
        this.width = width;
        this.height = height;
        try
        {
            MFStartup(0x20070, 1);
        }
        catch (DllNotFoundException e)
        {
            throw new NotSupportedException(nameof(MFStartup), e);
        }
        try
        {
            CoCreateInstance(Decoder, 0, 1, typeof(IMFTransform).GUID, out transform);
            transform.GetAttributes(out var attributes);
            try { attributes.SetUInt32(LowLatency, 1); }
            finally { Marshal.ReleaseComObject(attributes); }

            MFCreateMediaType(out var input);
            try
            {
                var format = (IMFAttributes)input;
                format.SetGuid(MajorType, Video);
                format.SetGuid(Subtype, H264);
                format.SetUInt64(FrameSize, ((ulong)width << 32) | (uint)height);
                format.SetUInt64(PixelAspect, (1UL << 32) | 1);
                format.SetUInt32(InterlaceMode, 2); // MFVideoInterlace_Progressive
                transform.SetInputType(0, input, 0);
            }
            finally { Marshal.ReleaseComObject(input); }
            ChooseOutput();
            transform.ProcessMessage(BeginStreaming, 0);
            transform.ProcessMessage(StartOfStream, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void ChooseOutput()
    {
        if (outputSample != null)
        {
            Marshal.ReleaseComObject(outputSample);
            outputSample = null;
        }
        for (int index = 0; ; index++)
        {
            int result = transform.GetOutputAvailableType(0, index, out var type);
            if (result == NoMoreTypes) throw new NotSupportedException();
            Marshal.ThrowExceptionForHR(result);
            try
            {
                var format = (IMFAttributes)type;
                format.GetGuid(Subtype, out var subtype);
                if (subtype != Nv12) continue;
                transform.SetOutputType(0, type, 0);
                converter = new Nv12Converter(format, width, height);
                transform.GetOutputStreamInfo(0, out var info);
                if ((info.Flags & ProvidesSamples) == 0)
                {
                    if (info.Size is <= 0 or > 64 * 1024 * 1024) throw new InvalidDataException();
                    outputSample = CreateSample(info.Size);
                }
                return;
            }
            finally { Marshal.ReleaseComObject(type); }
        }
    }

    private static IMFSample CreateSample(int size)
    {
        MFCreateSample(out var sample);
        try
        {
            MFCreateMemoryBuffer(size, out var buffer);
            try { sample.AddBuffer(buffer); }
            finally { Marshal.ReleaseComObject(buffer); }
            return sample;
        }
        catch
        {
            Marshal.ReleaseComObject(sample);
            throw;
        }
    }

    public BitmapSource? Decode(ReadOnlySpan<byte> annexB, long time)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (compressed.Length < annexB.Length) compressed = new byte[annexB.Length];
        annexB.CopyTo(compressed);
        var sample = CreateSample(annexB.Length);
        try
        {
            sample.ConvertToContiguousBuffer(out var buffer);
            try
            {
                buffer.Lock(out nint data, out int capacity, out _);
                try
                {
                    if (capacity < annexB.Length) throw new InvalidDataException();
                    Marshal.Copy(compressed, 0, data, annexB.Length);
                }
                finally { buffer.Unlock(); }
                buffer.SetCurrentLength(annexB.Length);
            }
            finally { Marshal.ReleaseComObject(buffer); }
            sample.SetSampleTime(time);
            transform.ProcessInput(0, sample, 0);
        }
        finally { Marshal.ReleaseComObject(sample); }

        BitmapSource? newest = null;
        while (true)
        {
            int result = ReadOutput(ref newest);
            if (result == NeedMoreInput) return newest;
            if (result == StreamChange) ChooseOutput();
            else Marshal.ThrowExceptionForHR(result);
        }
    }

    private int ReadOutput(ref BitmapSource? newest)
    {
        var output = new OutputBuffer();
        if (outputSample != null)
        {
            // Each ProcessOutput needs an empty buffer, including when draining
            // the transform immediately after displaying a picture.
            outputSample.ConvertToContiguousBuffer(out var buffer);
            try { buffer.SetCurrentLength(0); }
            finally { Marshal.ReleaseComObject(buffer); }
            output.Sample = Marshal.GetComInterfaceForObject<IMFSample, IMFSample>(outputSample);
        }
        nint provided = output.Sample;
        try
        {
            int result = transform.ProcessOutput(0, 1, ref output, out _);
            if (result < 0) return result;
            if (output.Sample == 0) throw new InvalidDataException();
            var sample = outputSample ?? (IMFSample)Marshal.GetObjectForIUnknown(output.Sample);
            try { newest = converter.Picture(sample); }
            finally
            {
                if (outputSample == null) Marshal.ReleaseComObject(sample);
            }
            return result;
        }
        finally
        {
            if (provided != 0) Marshal.Release(provided);
            if (output.Sample != 0 && output.Sample != provided) Marshal.Release(output.Sample);
            if (output.Events != 0) Marshal.Release(output.Events);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (outputSample != null) Marshal.ReleaseComObject(outputSample);
        if (transform != null) Marshal.ReleaseComObject(transform);
        MFShutdown();
    }
}

/// <summary>Converts a decoded NV12 surface to its visible, unpadded WPF picture.</summary>
internal sealed class Nv12Converter
{
    private readonly int width, height, columns, rows, stride;
    private readonly bool bt709, fullRange;
    private readonly byte[] nv12;
    private readonly int[] pixels;

    public Nv12Converter(IMFAttributes format, int width, int height)
    {
        format.GetUInt64(FrameSize, out ulong dimensions);
        columns = (int)(dimensions >> 32);
        rows = (int)dimensions;
        stride = Attribute(format, Stride, columns);
        if (width <= 0 || height <= 0 || columns < width || rows < height ||
            stride < columns || stride > 8192 || rows > 4096 || (rows & 1) != 0 || (stride & 1) != 0)
            throw new InvalidDataException();

        this.width = width;
        this.height = height;
        bt709 = Attribute(format, YuvMatrix, 1) == 1;
        fullRange = Attribute(format, NominalRange, 2) == 1;
        nv12 = new byte[stride * rows * 3 / 2];
        pixels = new int[width * height];
    }

    private static int Attribute(IMFAttributes format, Guid key, int fallback)
    {
        int result = format.GetUInt32(key, out int value);
        if (result == MissingAttribute) return fallback;
        Marshal.ThrowExceptionForHR(result);
        return value;
    }

    public BitmapSource Picture(IMFSample sample)
    {
        int pitch = stride;
        sample.ConvertToContiguousBuffer(out var buffer);
        try
        {
            buffer.Lock(out nint data, out _, out int length);
            try
            {
                // A 2D buffer can expose a tightly packed copy through Lock.
                if ((columns & 1) == 0 && length == columns * rows * 3 / 2) pitch = columns;
                int size = pitch * rows * 3 / 2;
                if (length < size) throw new InvalidDataException();
                Marshal.Copy(data, nv12, 0, size);
            }
            finally { buffer.Unlock(); }
        }
        finally { Marshal.ReleaseComObject(buffer); }

        // Both planes use the same pitch. Chroma starts after the coded
        // rows, even when only a smaller rectangle is visible.
        int yOffset = fullRange ? 0 : 16;
        int yScale = fullRange ? 256 : 298;
        var (rv, gu, gv, bu) = (bt709, fullRange) switch
        {
            (true, true) => (403, 48, 120, 475),
            (true, false) => (459, 55, 136, 541),
            (false, true) => (359, 88, 183, 454),
            (false, false) => (409, 100, 208, 516)
        };
        for (int y = 0; y < height; y++)
        {
            int luma = y * pitch;
            int chroma = (rows + y / 2) * pitch;
            for (int x = 0; x < width; x++)
            {
                int uv = chroma + (x & ~1);
                int u = nv12[uv] - 128, v = nv12[uv + 1] - 128;
                int light = (nv12[luma + x] - yOffset) * yScale + 128;
                int red = Math.Clamp((light + rv * v) >> 8, 0, 255);
                int green = Math.Clamp((light - gu * u - gv * v) >> 8, 0, 255);
                int blue = Math.Clamp((light + bu * u) >> 8, 0, 255);
                pixels[y * width + x] = (red << 16) | (green << 8) | blue;
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
