// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using SimpleScanner.Radio;
using SimpleScanner.Radio.Rtl;

namespace SimpleScanner.Tests.Rtl;

/// <summary>
/// An RTL-SDR served by rtl_tcp: here only to drive <see cref="RtlSourceBase"/> against <see cref="FakeRtlTcpServer"/>
/// (the app has no rtl_tcp window: the dongle is on the same computer). Ported from SimpleHPSDR's station engine.
///
/// The protocol (osmocom librtlsdr, src/rtl_tcp.c): the server greets with twelve bytes ("RTL0", the tuner type and its
/// number of gains, big-endian), then sends unsigned 8-bit I/Q without framing; the client sends five-byte commands (an
/// opcode, then the argument big-endian) that are never answered. One client at a time.
/// </summary>
public class RtlTcpSource : RtlSourceBase
{
    public const int DefaultPort = 1234;
    internal static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(3);
    /// <summary>The server's stream carries samples at its old rate for a moment after a rate command.</summary>
    internal static readonly TimeSpan RateSettle = TimeSpan.FromMilliseconds(200);
    private const int ReceiveBuffer = 65_536, ReadBuffer = 65_536;

    internal enum Cmd : byte
    {
        Freq = 0x01, SampleRate = 0x02, GainMode = 0x03, Gain = 0x04, Ppm = 0x05,
        RtlAgc = 0x08, DirectSampling = 0x09, OffsetTuning = 0x0a, BiasTee = 0x0e,
    }

    private readonly object _write = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private Thread? _reader;
    private long _discardUntil;

    /// <summary>What may be on its way when a call returns: the socket's buffers at both ends, a read, and the
    /// server's chunk. More than that, to be safe: a larger figure only drops more.</summary>
    public long InFlight { get; set; } = (ReceiveBuffer + 32_768 + ReadBuffer + 65_536) / 2;
    protected override long InFlightPairs => InFlight;

    /// <summary>Make each frequency call take this long, as librtlsdr's does (about 30 ms on an R820T).</summary>
    public TimeSpan TuneCallTime { get; set; }
    /// <summary>Read in pieces of odd sizes, so an I/Q pair is split across reads. (Done here, not by a server sending
    /// small pieces: those fill the socket's buffer on Linux and the stream falls to a fraction of its rate.)</summary>
    public bool OddReads { get; set; }
    /// <summary>A frequency the "device" refuses.</summary>
    public uint? RefuseHz { get; set; }
    /// <summary>Refuse every frequency but the one a start asks for: opened, sending, and deaf to tuning.</summary>
    public bool RefuseRetunes { get; set; }
    protected override TimeSpan FailingFor => TimeSpan.FromSeconds(0.2);
    /// <summary>A short wait for the first samples, so a server that never sends fails a start quickly.</summary>
    protected override TimeSpan FirstSamplesWait => TimeSpan.FromSeconds(1);
    /// <summary>Shorter than a dongle's, so a test of a server gone for good ends sooner.</summary>
    protected override TimeSpan[] RecoverWaits => [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];
    /// <summary>Shorter than a dongle's, so every test's start is not held up.</summary>
    protected override TimeSpan SteadyWait => TimeSpan.FromSeconds(0.2);

    public override IReadOnlyList<RadioInfo> Radios() =>
        Radio is { } r ? [r] : Serial is { } s && NormalizeAddress(s) is { } a ? [new RadioInfo("rtl_tcp server", a, RadioFamily.Rtl)] : [];

    /// <summary>"host:port" from what was typed; null when it is not an address.</summary>
    public static string? NormalizeAddress(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        foreach (string scheme in new[] { "rtl_tcp://", "rtltcp://", "tcp://" })
            if (t.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) t = t[scheme.Length..];
        t = t.TrimEnd('/');
        string host;
        int port = DefaultPort;
        if (t.StartsWith('['))
        {
            int close = t.IndexOf(']');
            if (close < 2) return null;
            host = t[1..close];
            string rest = t[(close + 1)..];
            if (rest.Length > 0 && (!rest.StartsWith(':') || !int.TryParse(rest[1..], out port))) return null;
            host = "[" + host + "]";
        }
        else
        {
            int colon = t.LastIndexOf(':');
            if (colon >= 0 && t.IndexOf(':') == colon)
            {
                host = t[..colon];
                if (!int.TryParse(t[(colon + 1)..], out port)) return null;
            }
            else if (colon >= 0) return null;
            else host = t;
        }
        if (host.Length == 0 || port is < 1 or > 65535 || host.Any(char.IsWhiteSpace)) return null;
        return $"{host.ToLowerInvariant()}:{port}";
    }

    private static (string Host, int Port) Split(string address)
    {
        int colon = address.LastIndexOf(':');
        return (address[..colon].Trim('[', ']'), int.Parse(address[(colon + 1)..]));
    }

    protected override Opened OpenDevice(string? serial, bool onlyThis)
    {
        string address = NormalizeAddress(serial)
            ?? throw new InvalidOperationException($"Could not start the receiver: '{serial}' is not an rtl_tcp address (host:port).");
        var (host, port) = Split(address);
        var client = new TcpClient { NoDelay = true, ReceiveBufferSize = ReceiveBuffer };
        try
        {
            using (var cts = new CancellationTokenSource(ConnectTime))
            {
                try { client.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult(); }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException($"Could not start the receiver: no answer from the rtl_tcp server at {address}.");
                }
                catch (SocketException ex)
                {
                    throw new InvalidOperationException($"Could not start the receiver: the rtl_tcp server at {address} refused ({ex.SocketErrorCode}).");
                }
            }
            var stream = client.GetStream();
            stream.ReadTimeout = (int)ConnectTime.TotalMilliseconds;
            var greeting = new byte[12];
            try { stream.ReadExactly(greeting); }
            catch (IOException)
            {
                throw new InvalidOperationException($"Could not start the receiver: the rtl_tcp server at {address} did not greet. It serves one program at a time: close the other one.");
            }
            var (tuner, _) = ParseGreeting(greeting)
                ?? throw new InvalidOperationException($"Could not start the receiver: {address} is not an rtl_tcp server (its greeting was not \"RTL0\").");
            stream.ReadTimeout = Timeout.Infinite;
            _client = client;
            _stream = stream;
            _libRate = _libWidth = FilterHz = TunedBelowHz = ConverterAtHz = 0;
            _libDirect = 0;
            // A Blog V4 is an R828D, and the server's librtlsdr upconverts its HF.
            return new Opened(new RadioInfo($"RTL-SDR ({TunerName(tuner)}) over rtl_tcp", address, RadioFamily.Rtl), tuner, GainsFor(tuner), tuner == RtlTuner.R828D);
        }
        catch
        {
            client.Dispose();
            _client = null;
            _stream = null;
            throw;
        }
    }

    internal static (RtlTuner Tuner, int Gains)? ParseGreeting(ReadOnlySpan<byte> g)
    {
        if (g.Length < 12 || g[0] != 'R' || g[1] != 'T' || g[2] != 'L' || g[3] != '0') return null;
        uint tuner = BinaryPrimitives.ReadUInt32BigEndian(g[4..]);
        uint gains = BinaryPrimitives.ReadUInt32BigEndian(g[8..]);
        return (tuner <= 6 ? (RtlTuner)tuner : RtlTuner.Unknown, (int)Math.Min(gains, 1000));
    }

    internal static byte[] Frame(Cmd cmd, uint arg)
    {
        var f = new byte[5];
        f[0] = (byte)cmd;
        BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(1), arg);
        return f;
    }

    // ---- what librtlsdr's calls do to the tuner's filter and to the offset (rtl_tcp has no filter command, and the fake
    // server does not act on these): librtlsdr.c 2.0.3, rtlsdr_set_direct_sampling, _sample_rate, _tuner_bandwidth and
    // _offset_tuning. FilterHz 0 is the tuner as its init leaves it: wide open.

    /// <summary>The tuner filter's width now; 0 as the tuner's init leaves it, whatever was set before.</summary>
    public double FilterHz { get; private set; }
    /// <summary>How far below the frequency the tuner is tuned, and where the converter then looks: the same, or the dongle is off frequency.</summary>
    public double TunedBelowHz { get; private set; }
    public double ConverterAtHz { get; private set; }
    private double _libRate, _libWidth;
    private int _libDirect;

    protected override void DeviceSetBandwidth(uint hz)
    {
        _libWidth = hz;
        FilterHz = hz > 0 ? hz : _libRate;
    }

    private void LibOffset(bool on)
    {
        if (_libDirect != 0) throw new InvalidOperationException("librtlsdr refused offset tuning (error -3).");
        TunedBelowHz = ConverterAtHz = on ? _libRate / 2 * 1.7 : 0;
        FilterHz = on ? 2 * TunedBelowHz : _libWidth > 0 ? _libWidth : _libRate;
    }

    private void Send(Cmd cmd, uint arg)
    {
        var stream = _stream ?? throw new InvalidOperationException("rtl_tcp is not connected.");
        lock (_write) stream.Write(Frame(cmd, arg));
    }

    protected override void CloseDevice()
    {
        var client = _client;
        _client = null;
        _stream = null;
        client?.Dispose();
    }

    protected override void DeviceSetSampleRate(int hz)
    {
        Send(Cmd.SampleRate, (uint)hz);
        _libRate = hz;
        FilterHz = _libWidth > 0 ? _libWidth : hz;
        if (TunedBelowHz > 0) LibOffset(true);
        Volatile.Write(ref _discardUntil, Stopwatch.GetTimestamp() + (long)(RateSettle.TotalSeconds * Stopwatch.Frequency));
    }

    protected override void DeviceSetCenter(uint hz)
    {
        if (TuneCallTime > TimeSpan.Zero) Thread.Sleep(TuneCallTime);
        if (hz == RefuseHz || RefuseRetunes && IsRunning && _readerStop is not null) throw new InvalidOperationException($"librtlsdr refused the frequency (error -1).");
        Send(Cmd.Freq, hz);
    }

    protected override void DeviceSetDirectSampling(int mode)
    {
        Send(Cmd.DirectSampling, (uint)mode);
        _libDirect = mode;
        // Off: the tuner's init and the default IF again; the offset it tunes by is left as it was.
        if (mode == 0) FilterHz = ConverterAtHz = 0;
    }

    protected override void DeviceSetTunerGainMode(bool manual) => Send(Cmd.GainMode, manual ? 1u : 0u);
    protected override void DeviceSetTunerGain(int tenthsDb) => Send(Cmd.Gain, unchecked((uint)tenthsDb));
    protected override void DeviceSetRtlAgc(bool on) => Send(Cmd.RtlAgc, on ? 1u : 0u);
    /// <summary>The bias T as last sent to the "device".</summary>
    public bool? BiasTeeSent { get; private set; }
    /// <summary>For failure tests: refuse the next N bias-Tee commands (both on and off).</summary>
    public int FailBiasTeeCalls { get; set; }
    /// <summary>For failure tests: refuse only commands switching the bias T off.</summary>
    public bool FailBiasTeeOff { get; set; }
    public int BiasTeeAttempts { get; private set; }
    public int BiasTeeOffAttempts { get; private set; }
    protected override void DeviceSetBiasTee(bool on)
    {
        BiasTeeAttempts++;
        if (!on) BiasTeeOffAttempts++;
        if (FailBiasTeeCalls > 0) { FailBiasTeeCalls--; throw new InvalidOperationException("the dongle refused the bias T (test)."); }
        if (!on && FailBiasTeeOff) throw new InvalidOperationException("the dongle refused to switch the bias T off (test).");
        Send(Cmd.BiasTee, on ? 1u : 0u);
        BiasTeeSent = on;
    }
    protected override void DeviceSetPpm(int ppm) => Send(Cmd.Ppm, unchecked((uint)ppm));
    protected override void DeviceSetOffsetTuning(bool on)
    {
        LibOffset(on);
        Send(Cmd.OffsetTuning, on ? 1u : 0u);
    }

    protected override void DeviceStartStream()
    {
        var stream = _stream ?? throw new InvalidOperationException("rtl_tcp is not connected.");
        var flag = new StopFlag();
        var reader = new Thread(() => ReadLoop(stream, flag)) { IsBackground = true, Name = "rtl-tcp" };
        _readerStop = flag;
        _reader = reader;
        reader.Start();
    }

    // One per connection, so a reader that outlives its stop can't be revived by the next connection's start.
    private sealed class StopFlag { public volatile bool Set; }
    private StopFlag? _readerStop;

    private void ReadLoop(NetworkStream stream, StopFlag stop)
    {
        var buffer = new byte[ReadBuffer];
        string why = "the server closed the connection";
        int reads = 0;
        try
        {
            while (!stop.Set)
            {
                int n = stream.Read(buffer, 0, OddReads ? 1 + 2 * (++reads % 700) : buffer.Length);     // 3, 5, ... bytes
                if (n <= 0 || stop.Set) break;
                // Still at the server's old rate: thrown away whole (an even count, so pairs stay whole).
                if (Stopwatch.GetTimestamp() < Volatile.Read(ref _discardUntil) && n % 2 == 0) continue;
                OnRawBytes(buffer.AsSpan(0, n));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            why = "the connection to the server was lost";
        }
        if (!stop.Set) OnStreamEnded(why);
    }

    protected override void DeviceStopStream()
    {
        var reader = _reader;
        _reader = null;
        if (_readerStop is { } stop) stop.Set = true;
        _readerStop = null;
        // Closing the socket ends a read in progress.
        CloseDevice();
        if (reader is not null && reader != Thread.CurrentThread) reader.Join(TimeSpan.FromSeconds(3));
    }
}
