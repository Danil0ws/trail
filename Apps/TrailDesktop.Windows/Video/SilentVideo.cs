using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using static TrailDesktop.MediaFoundation;

namespace TrailDesktop;

/// <summary>Plays a silent local export when Windows cannot initialize an audio endpoint.</summary>
internal sealed class SilentVideo(string path)
{
    private const int MediaSource = -1, AllStreams = -2, FirstAudio = -3, FirstVideo = -4;
    private const int InvalidStream = unchecked((int)0xc00d36b3);
    private const int Error = 1, EndOfStream = 2, FormatChanged = 0x20;
    private static readonly Guid Duration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

    // Unlike the slider, the reader cannot address the end of the presentation.
    internal static long SeekTicks(TimeSpan start, TimeSpan? duration) =>
        duration is { } end ? Math.Min(start.Ticks, Math.Max(0, end.Ticks - 1)) : start.Ticks;

    static TimeSpan? MediaDuration(IMFSourceReader reader)
    {
        int result = reader.GetPresentationAttribute(MediaSource, Duration, out var duration);
        if (result == MissingAttribute) return null;
        Marshal.ThrowExceptionForHR(result);
        if (duration.Type != (ushort)VarEnum.VT_UI8 || duration.Ticks < 0) throw new InvalidDataException();
        return TimeSpan.FromTicks(duration.Ticks);
    }

    // Keep the synchronous reader on one worker. A synchronous frame sink also
    // bounds the number of pending pictures when the UI thread is busy.
    public Task PlayAsync(Action<BitmapSource, TimeSpan> frame, CancellationToken ct, TimeSpan start = default,
        Action<TimeSpan>? opened = null) => Task.Run(() => Play(frame, ct, start, opened), ct);

    void Play(Action<BitmapSource, TimeSpan> frame, CancellationToken ct, TimeSpan start, Action<TimeSpan>? opened)
    {
        if (start < TimeSpan.Zero || !Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        MFStartup(0x20070, 1);
        try
        {
            MFCreateSourceReaderFromURL(path, 0, out var reader);
            try
            {
                Configure(reader);
                ct.ThrowIfCancellationRequested();
                var duration = MediaDuration(reader);
                if (duration is { } length)
                {
                    if (start > length) start = length;
                    opened?.Invoke(length);
                    ct.ThrowIfCancellationRequested();
                }
                var ticks = SeekTicks(start, duration);
                if (ticks > 0)
                {
                    var position = new TimeValue { Type = (ushort)VarEnum.VT_I8, Ticks = ticks };
                    reader.SetCurrentPosition(Guid.Empty, position);
                }
                Present(reader, frame, ct, start, duration);
            }
            finally { Marshal.ReleaseComObject(reader); }
        }
        finally { MFShutdown(); }
    }

    private static void Configure(IMFSourceReader reader)
    {
        int result = reader.GetNativeMediaType(FirstAudio, 0, out var audio);
        if (result != InvalidStream)
        {
            Marshal.ThrowExceptionForHR(result);
            Marshal.ReleaseComObject(audio);
            throw new NotSupportedException();
        }

        reader.SetStreamSelection(AllStreams, 0);
        reader.SetStreamSelection(FirstVideo, 1);
        MFCreateMediaType(out var request);
        try
        {
            var format = (IMFAttributes)request;
            format.SetGuid(MajorType, Video);
            format.SetGuid(Subtype, Nv12);
            reader.SetCurrentMediaType(FirstVideo, 0, request);
        }
        finally { Marshal.ReleaseComObject(request); }
    }

    private static Nv12Converter Converter(IMFSourceReader reader)
    {
        reader.GetCurrentMediaType(FirstVideo, out var output);
        try
        {
            var format = (IMFAttributes)output;
            format.GetGuid(Subtype, out var subtype);
            if (subtype != Nv12) throw new NotSupportedException();
            // The decoder can pad both planes to macroblock boundaries. Crop to
            // the track dimensions while the converter reads the negotiated pitch.
            Marshal.ThrowExceptionForHR(reader.GetNativeMediaType(FirstVideo, 0, out var native));
            try
            {
                ((IMFAttributes)native).GetUInt64(FrameSize, out ulong size);
                return new Nv12Converter(format, (int)(size >> 32), (int)size);
            }
            finally { Marshal.ReleaseComObject(native); }
        }
        finally { Marshal.ReleaseComObject(output); }
    }

    private static void Present(IMFSourceReader reader, Action<BitmapSource, TimeSpan> frame,
        CancellationToken ct, TimeSpan start, TimeSpan? duration)
    {
        var converter = Converter(reader);
        var clock = new Stopwatch();
        void WaitUntil(TimeSpan position)
        {
            var delay = position - start - clock.Elapsed;
            if (delay > TimeSpan.Zero) ct.WaitHandle.WaitOne(delay);
            ct.ThrowIfCancellationRequested();
        }

        // Seeking lands on a preceding keyframe. Keep only the last picture at or
        // before the target, so seeking inside a long still interval also works.
        IMFSample? before = null;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                reader.ReadSample(FirstVideo, 0, 0, out int flags, out long time, out var sample);
                try
                {
                    if ((flags & Error) != 0) throw new InvalidDataException();
                    if (before != null && (sample != null || (flags & EndOfStream) != 0))
                    {
                        if (sample == null || time > start.Ticks)
                        {
                            var still = converter.Picture(before);
                            clock.Start();
                            frame(still, start);
                            ct.ThrowIfCancellationRequested();
                        }
                        Marshal.ReleaseComObject(before);
                        before = null;
                    }
                    if ((flags & FormatChanged) != 0) converter = Converter(reader);
                    if (sample != null && time < start.Ticks && (flags & EndOfStream) == 0)
                    {
                        before = sample;
                        sample = null;
                    }
                    else if (sample != null)
                    {
                        var position = TimeSpan.FromTicks(Math.Max(time, start.Ticks));
                        var bitmap = converter.Picture(sample);
                        if (!clock.IsRunning) clock.Start();
                        WaitUntil(position);
                        frame(bitmap, position);
                    }
                }
                finally
                {
                    if (sample != null) Marshal.ReleaseComObject(sample);
                }
                if ((flags & EndOfStream) != 0) break;
            }
        }
        finally
        {
            if (before != null) Marshal.ReleaseComObject(before);
        }
        if (!clock.IsRunning) throw new InvalidDataException();
        // MP4 can hold the last frame until well after its presentation time.
        if (duration.HasValue) WaitUntil(duration.Value);
    }

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void MFCreateSourceReaderFromURL(string file, nint attributes, out IMFSourceReader reader);

    // PROPVARIANT for the source reader's 100 ns VT_I8 position and VT_UI8 duration.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct TimeValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Ticks;
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        void GetStreamSelection();
        void SetStreamSelection(int stream, int selected);
        [PreserveSig] int GetNativeMediaType(int stream, int index, out IMFMediaType type);
        void GetCurrentMediaType(int stream, out IMFMediaType type);
        void SetCurrentMediaType(int stream, nint reserved, IMFMediaType type);
        void SetCurrentPosition(in Guid format, in TimeValue position);
        void ReadSample(int stream, int control, nint actualStream, out int flags, out long timestamp, out IMFSample? sample);
        void Flush();
        void GetServiceForStream();
        [PreserveSig] int GetPresentationAttribute(int stream, in Guid key, out TimeValue value);
    }
}
