using System;
using System.Buffers;
using System.IO;
using System.Windows.Media.Imaging;
using static System.Buffers.Binary.BinaryPrimitives;

namespace TrailDesktop;

/// <summary>One serial consumer per screen stream. Each returned picture is safe to display on the UI thread.</summary>
internal sealed class VideoDecoder : IDisposable
{
    private const int HeaderLength = 44;
    private const int MaxPayload = 8 * 1024 * 1024;
    private enum Kind : byte { Configuration = 1, Keyframe, Delta }

    private H264Decoder? decoder;
    private readonly ArrayBufferWriter<byte> accessUnit = new();
    private byte[] parameterSets = [];
    private int lengthSize;
    private ulong epoch, sequence, capturedAt;
    private int width, height;
    private bool awaitingKeyframe = true;
    private bool disposed;

    public int? QuarterTurns { get; private set; }
    public int RecoveryCount { get; private set; }
    public bool NeedsKeyframe { get; private set; }

    public BitmapSource? Decode(byte[] envelope)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ReadOnlySpan<byte> bytes = envelope;
        if (bytes.Length <= HeaderLength || bytes.Length > HeaderLength + MaxPayload ||
            !bytes[..4].SequenceEqual("TRS1"u8) || ReadUInt32BigEndian(bytes[40..]) != bytes.Length - HeaderLength)
            throw new InvalidDataException();

        var kind = (Kind)bytes[4];
        byte flags = bytes[7];
        ulong nextEpoch = ReadUInt64BigEndian(bytes[8..]);
        ulong nextSequence = ReadUInt64BigEndian(bytes[16..]);
        ulong timestamp = ReadUInt64BigEndian(bytes[24..]);
        int w = ReadInt32BigEndian(bytes[32..]);
        int h = ReadInt32BigEndian(bytes[36..]);
        int? rotation = (flags & 2) != 0 ? flags >> 2 : null;
        if (kind is not (Kind.Configuration or Kind.Keyframe or Kind.Delta) ||
            bytes[5] is not (1 or 2) || bytes[6] != 1 || flags > 15 || (rotation == null && flags > 1) ||
            nextEpoch == 0 || nextSequence == 0 || w <= 0 || h <= 0)
            throw new InvalidDataException();

        // A folding device's companion track has its own independent sequence.
        if ((flags & 1) != 0) return null;
        if (bytes[5] != 1 || w > 4096 || h > 4096 || w * h > 4096 * 2304)
            throw new NotSupportedException();

        if (nextEpoch < epoch || (nextEpoch != epoch && kind != Kind.Configuration))
            throw new InvalidDataException();
        if (nextEpoch == epoch && (nextSequence <= sequence || w != width || h != height ||
            rotation != QuarterTurns || timestamp < capturedAt ||
            (timestamp == capturedAt && !(awaitingKeyframe && kind == Kind.Keyframe))))
            throw new InvalidDataException();

        ReadOnlySpan<byte> payload = bytes[HeaderLength..];
        if (kind == Kind.Configuration)
        {
            (lengthSize, parameterSets) = ReadConfiguration(payload);
            if (nextEpoch != epoch)
            {
                decoder?.Dispose();
                decoder = null;
            }
            width = w;
            height = h;
            QuarterTurns = rotation;
            epoch = nextEpoch;
            awaitingKeyframe = true;
        }
        sequence = nextSequence;
        capturedAt = timestamp;
        if (kind == Kind.Configuration) return null;
        if (awaitingKeyframe && kind == Kind.Delta)
        {
            NeedsKeyframe = true;
            return null;
        }

        accessUnit.ResetWrittenCount();
        if (kind == Kind.Keyframe) accessUnit.Write(parameterSets);
        while (!payload.IsEmpty) WriteNal(accessUnit, ref payload, lengthSize);
        awaitingKeyframe = NeedsKeyframe = false;
        decoder ??= new H264Decoder(width, height);
        try
        {
            var picture = decoder.Decode(accessUnit.WrittenSpan, (long)(timestamp / 100));
            if (picture != null) RecoveryCount = 0;
            return picture;
        }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80004005))
        {
            // A transform that rejected a picture cannot use subsequent predictive frames.
            decoder.Dispose();
            decoder = null;
            awaitingKeyframe = NeedsKeyframe = true;
            RecoveryCount++;
            return null;
        }
    }

    // Media Foundation consumes Annex B. Convert the avcC sequence and picture parameter
    // sets once, then prepend them to the next IDR, including after a resynchronization.
    private static (int LengthSize, byte[] ParameterSets) ReadConfiguration(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 7 || bytes[0] != 1 || (bytes[4] & 252) != 252 || (bytes[5] & 224) != 224)
            throw new InvalidDataException();
        int size = (bytes[4] & 3) + 1;
        int sps = bytes[5] & 31;
        if (size == 3 || sps == 0) throw new InvalidDataException();
        bytes = bytes[6..];
        var sets = new ArrayBufferWriter<byte>();
        for (int i = 0; i < sps; i++) WriteNal(sets, ref bytes, 2, 7);
        if (bytes.IsEmpty || bytes[0] == 0) throw new InvalidDataException();
        int pps = bytes[0];
        bytes = bytes[1..];
        for (int i = 0; i < pps; i++) WriteNal(sets, ref bytes, 2, 8);
        return (size, sets.WrittenSpan.ToArray());
    }

    private static void WriteNal(ArrayBufferWriter<byte> output, ref ReadOnlySpan<byte> data, int size, int? type = null)
    {
        if (data.Length < size) throw new InvalidDataException();
        int length = size switch
        {
            1 => data[0],
            2 => ReadUInt16BigEndian(data),
            _ => ReadInt32BigEndian(data)
        };
        data = data[size..];
        if (length <= 0 || length > data.Length || (type.HasValue && (data[0] & 31) != type))
            throw new InvalidDataException();
        output.Write("\0\0\0\u0001"u8);
        output.Write(data[..length]);
        data = data[length..];
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        decoder?.Dispose();
    }
}
