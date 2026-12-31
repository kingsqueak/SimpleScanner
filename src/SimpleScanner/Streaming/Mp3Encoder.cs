// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;

namespace SimpleScanner.Streaming;

/// <summary>
/// An MP3 encoder for a radio's stream, through the ss_encode native library (native/encode: LAME 3.100). Mono, constant
/// bitrate, no tags; the radio's 48 kHz sound in, LAME's own resampler down to the stream's rate. Use from one thread.
/// </summary>
public sealed unsafe partial class Mp3Encoder : IDisposable
{
    private const string Lib = "ss_encode";

    /// <summary>The stream's sample rate: Broadcastify's, and plenty for a scanner's speech.</summary>
    public const int StreamRate = 22050;
    /// <summary>The bitrates a stream may have at <see cref="StreamRate"/> (MPEG-2 Layer III allows these and more).</summary>
    public static readonly int[] Bitrates = [16, 24, 32, 48, 64];

    [LibraryImport(Lib)] private static partial nint ss_mp3_new_ch(int inRate, int outRate, int kbps, int channels);
    [LibraryImport(Lib)] private static partial void ss_mp3_free(nint m);
    [LibraryImport(Lib)] private static partial int ss_mp3_room(int n);
    [LibraryImport(Lib)] private static partial int ss_mp3_encode(nint m, float* pcm, int n, byte* output, int cap);
    [LibraryImport(Lib)] private static partial int ss_mp3_encode_stereo(nint m, float* pcm, int n, byte* output, int cap);
    [LibraryImport(Lib)] private static partial int ss_mp3_flush(nint m, byte* output, int cap);
    [LibraryImport(Lib)] private static partial nint ss_mp3_version();

    private nint _handle;
    private byte[] _out = new byte[8192];
    // LAME's output is not cut at frames: what it gives is held here until whole frames can be handed on, so that a
    // listener can join the stream at any piece of it.
    private byte[] _pending = new byte[8192];
    private int _pendingLength;

    private Mp3Encoder(nint handle, int kbps, int channels)
    {
        _handle = handle;
        Kbps = kbps;
        Channels = channels;
    }

    public int Kbps { get; }
    public int Channels { get; }

    /// <summary>
    /// A new encoder, or null when the native library is missing or refuses the rates. <paramref name="inRate"/>: the
    /// samples given; <paramref name="kbps"/>: one of <see cref="Bitrates"/>; <paramref name="channels"/>: 1 (mono) or 2 (joint stereo).
    /// </summary>
    public static Mp3Encoder? TryCreate(int inRate, int kbps, int outRate = StreamRate, int channels = 1)
    {
        try
        {
            nint h = ss_mp3_new_ch(inRate, outRate, kbps, channels);
            return h == 0 ? null : new Mp3Encoder(h, kbps, channels);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
    }

    /// <summary>LAME's version, or null without the library.</summary>
    public static string? Version
    {
        get
        {
            try { return Marshal.PtrToStringUTF8(ss_mp3_version()); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
        }
    }

    /// <summary>
    /// Encode samples (-1 to 1). The whole MP3 frames made so far, which are often none while LAME fills a frame; good
    /// until the next call. Throws if LAME fails.
    /// </summary>
    public ReadOnlySpan<byte> Encode(ReadOnlySpan<float> pcm)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        if (pcm.IsEmpty) return [];
        int room = ss_mp3_room(pcm.Length);
        if (_out.Length < room) _out = new byte[room];
        int k;
        fixed (float* p = pcm)
        fixed (byte* o = _out)
            k = ss_mp3_encode(_handle, p, pcm.Length, o, _out.Length);
        if (k < 0) throw new InvalidOperationException($"MP3 encoder failed ({k})");
        return WholeFrames(_out.AsSpan(0, k));
    }

    /// <summary>
    /// Encode interleaved stereo frames (-1 to 1, left and right alternating). The whole MP3 frames made so far; good
    /// until the next call. Throws if LAME fails.
    /// </summary>
    public ReadOnlySpan<byte> EncodeStereo(ReadOnlySpan<float> interleavedFrames)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        int frames = interleavedFrames.Length / 2;
        if (frames == 0) return [];
        int room = ss_mp3_room(frames);
        if (_out.Length < room) _out = new byte[room];
        int k;
        fixed (float* p = interleavedFrames)
        fixed (byte* o = _out)
            k = ss_mp3_encode_stereo(_handle, p, frames, o, _out.Length);
        if (k < 0) throw new InvalidOperationException($"MP3 encoder failed ({k})");
        return WholeFrames(_out.AsSpan(0, k));
    }

    /// <summary>The frames LAME still holds, padded out. The encoder can go on afterwards.</summary>
    public ReadOnlySpan<byte> Flush()
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        if (_out.Length < 8192) _out = new byte[8192];
        int k;
        fixed (byte* o = _out)
            k = ss_mp3_flush(_handle, o, _out.Length);
        if (k < 0) throw new InvalidOperationException($"MP3 encoder failed ({k})");
        return WholeFrames(_out.AsSpan(0, k));
    }

    // What LAME gave, after what it gave before: the whole frames at the front, the rest kept for next time.
    private ReadOnlySpan<byte> WholeFrames(ReadOnlySpan<byte> made)
    {
        if (_pending.Length < _pendingLength + made.Length) Array.Resize(ref _pending, 2 * (_pendingLength + made.Length));
        made.CopyTo(_pending.AsSpan(_pendingLength));
        _pendingLength += made.Length;
        var all = _pending.AsSpan(0, _pendingLength);
        // Anything before the first frame's header is not a frame (LAME starts at one, so this is only for safety).
        int start = 0;
        while (start < all.Length && FrameLength(all[start..]) < 0) start++;
        int end = start;
        while (FrameLength(all[end..]) is > 0 and var length && end + length <= all.Length) end += length;
        if (_out.Length < end - start) _out = new byte[end - start];
        all[start..end].CopyTo(_out);
        all[end..].CopyTo(_pending);
        _pendingLength = all.Length - end;
        return _out.AsSpan(0, end - start);
    }

    /// <summary>
    /// The length in bytes of the Layer III frame whose header starts <paramref name="b"/>: 0 when too little is there to
    /// tell, less than 0 when it is not a frame's header.
    /// </summary>
    internal static int FrameLength(ReadOnlySpan<byte> b)
    {
        if (b.Length < 3) return b.Length == 0 || b[0] == 0xFF && (b.Length == 1 || (b[1] & 0xE0) == 0xE0) ? 0 : -1;
        if (b[0] != 0xFF || (b[1] & 0xE0) != 0xE0) return -1;
        int version = (b[1] >> 3) & 3, layer = (b[1] >> 1) & 3;          // version: 0 = 2.5, 2 = 2, 3 = 1; layer 1 = III
        int index = b[2] >> 4, rateIndex = (b[2] >> 2) & 3, pad = (b[2] >> 1) & 1;
        if (version == 1 || layer != 1 || index is 0 or 15 || rateIndex == 3) return -1;
        bool mpeg1 = version == 3;
        int kbps = (mpeg1 ? Mpeg1Kbps : Mpeg2Kbps)[index];
        int rate = (rateIndex == 1 ? 48000 : rateIndex == 2 ? 32000 : 44100) / (mpeg1 ? 1 : version == 2 ? 2 : 4);
        return (mpeg1 ? 144 : 72) * kbps * 1000 / rate + pad;
    }

    private static readonly int[] Mpeg1Kbps = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Kbps = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    public void Dispose()
    {
        if (_handle == 0) return;
        ss_mp3_free(_handle);
        _handle = 0;
    }
}
