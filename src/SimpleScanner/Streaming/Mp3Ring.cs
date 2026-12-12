// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Streaming;

/// <summary>Reads a radio's stream at a bitrate from where the reader last was (see <see cref="Mp3Ring.Read"/>).</summary>
public delegate byte[]? Mp3Reader(int kbps, ref long position);

/// <summary>
/// The last few seconds of a stream's MP3, in chunks that each start on a frame. Any number of readers (the stream
/// server, each feed to a server, a helper's link to the window) read it, each from its own place, so none takes
/// what another needs. A place is a count of bytes: each ring counts from a base of its own, so a place from an earlier
/// ring (the bitrate changed, the encoder was made again) is told apart and the reader starts again from now.
/// </summary>
public sealed class Mp3Ring
{
    private static long s_bases;
    private readonly object _gate = new();
    private readonly List<(long At, byte[] Bytes)> _chunks = [];
    private readonly int _mostBytes;
    private readonly long _base;
    private long _end;
    private int _kept;

    /// <param name="mostBytes">How much is kept: what is older goes, a whole chunk at a time.</param>
    public Mp3Ring(int mostBytes)
    {
        _mostBytes = mostBytes;
        _base = _end = Interlocked.Add(ref s_bases, 1L << 40);
    }

    /// <summary>For the given bitrate, enough to keep this many seconds.</summary>
    public static Mp3Ring ForSeconds(int kbps, double seconds) => new((int)(Math.Max(kbps, 8) * 1000 / 8 * seconds));

    /// <summary>The place just after the newest byte: where a reader that has read everything is.</summary>
    public long End
    {
        get
        {
            lock (_gate) return _end;
        }
    }

    /// <summary>A chunk of MP3 that starts on a frame.</summary>
    public void Add(ReadOnlySpan<byte> mp3)
    {
        if (mp3.IsEmpty) return;
        lock (_gate)
        {
            _chunks.Add((_end, mp3.ToArray()));
            _end += mp3.Length;
            _kept += mp3.Length;
            int drop = 0;
            while (_kept > _mostBytes && drop < _chunks.Count - 1)
                _kept -= _chunks[drop++].Bytes.Length;
            if (drop > 0) _chunks.RemoveRange(0, drop);
        }
    }

    /// <summary>
    /// What was added since <paramref name="position"/>, which moves to the end; null if nothing. A new reader passes -1
    /// and starts from now. A reader that fell behind what is kept goes on from the oldest chunk kept.
    /// </summary>
    public byte[]? Read(ref long position)
    {
        lock (_gate)
        {
            if (position < _base || position > _end)
            {
                position = _end;
                return null;
            }
            if (position == _end || _chunks.Count == 0) return null;
            int first = 0;
            while (first < _chunks.Count && _chunks[first].At + _chunks[first].Bytes.Length <= position) first++;
            if (first == _chunks.Count)
            {
                position = _end;
                return null;
            }
            // Readers stop at a chunk's end, so they are at a chunk's start, unless they fell behind the oldest kept.
            long from = Math.Max(position, _chunks[first].At);
            var all = new byte[(int)(_end - from)];
            int o = 0;
            for (int k = first; k < _chunks.Count; k++)
            {
                var (at, bytes) = _chunks[k];
                int skip = (int)Math.Max(0, from - at);
                bytes.AsSpan(skip).CopyTo(all.AsSpan(o));
                o += bytes.Length - skip;
            }
            position = _end;
            return all;
        }
    }

    /// <summary>About the last <paramref name="bytes"/> (whole chunks, so it starts on a frame), and the place after it.</summary>
    public byte[] Recent(int bytes, out long position)
    {
        lock (_gate)
        {
            position = _end;
            int first = _chunks.Count, length = 0;
            while (first > 0 && length < bytes)
                length += _chunks[--first].Bytes.Length;
            var all = new byte[length];
            int o = 0;
            for (int k = first; k < _chunks.Count; k++)
            {
                _chunks[k].Bytes.CopyTo(all, o);
                o += _chunks[k].Bytes.Length;
            }
            return all;
        }
    }
}
