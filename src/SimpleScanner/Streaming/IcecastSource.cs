// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace SimpleScanner.Streaming;

/// <summary>Where a feed goes and how: an Icecast server's mount, with the source's own user name and password.</summary>
public sealed record IcecastTarget(string Host, int Port, string Mount, string User, string Password, int Kbps)
{
    /// <summary>The stream's name and description, as the server lists them.</summary>
    public string Name { get; init; } = "SimpleScanner";
    public string Description { get; init; } = "SimpleScanner";
    /// <summary>Send the display's text as the stream's title (Icecast's metadata call) when it changes.</summary>
    public bool Titles { get; init; } = true;
}

/// <summary>
/// A source client for an Icecast server (Broadcastify's feeds are Icecast mounts): connects, sends a radio's MP3 as it
/// is made, and connects again after any failure, waiting longer each time (2 s up to a minute). The stream's title
/// goes by Icecast's metadata call (<c>/admin/metadata?mode=updinfo</c>), at most every few seconds.
///
/// It asks with HTTP PUT (Icecast 2.4 and later) and falls back to the older SOURCE request when the server does not
/// know PUT. Runs on a thread of its own; nothing here touches the window.
/// </summary>
public sealed class IcecastSource : IDisposable
{
    /// <summary>How often the radio's MP3 is read and sent.</summary>
    private const int SendMs = 50;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    /// <summary>The quickest a title follows another.</summary>
    internal static TimeSpan TitleGap = TimeSpan.FromSeconds(3);
    internal static TimeSpan FirstWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
    /// <summary>No MP3 from the radio for this long: the connection is ended and made again, not left on air with nothing.</summary>
    internal static TimeSpan Starved = TimeSpan.FromSeconds(15);
    private static readonly HttpClient Http = new() { Timeout = Timeout };

    private readonly IcecastTarget _target;
    private readonly Mp3Reader _read;
    private readonly Func<string> _title;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _run;
    private volatile string _state = "Connecting";
    private volatile bool _onAir, _trouble;
    private long _sent;
    private DateTime _since;
    private bool _usePut = true;
    private bool _titleRefused;

    /// <param name="read">The radio's stream, read at the target's bitrate.</param>
    /// <param name="title">What the radio's display says now, for the titles.</param>
    public IcecastSource(IcecastTarget target, Mp3Reader read, Func<string> title)
    {
        _target = target;
        _read = read;
        _title = title;
        _run = Task.Run(RunAsync);
    }

    /// <summary>The address as a person would write it: host:port/mount.</summary>
    public string Address => $"{HostPort}{_target.Mount}";

    // host:port, with an IPv6 address in brackets as HTTP writes it.
    private string HostPort => System.Net.IPAddress.TryParse(_target.Host, out var a) && a.AddressFamily == AddressFamily.InterNetworkV6
        ? $"[{_target.Host}]:{_target.Port}" : $"{_target.Host}:{_target.Port}";
    /// <summary>Connected and sending.</summary>
    public bool OnAir => _onAir;
    /// <summary>The last attempt failed: <see cref="State"/> says why and when it tries again.</summary>
    public bool Trouble => _trouble;
    /// <summary>What it is doing, in words.</summary>
    public string State => _state;
    /// <summary>Bytes of MP3 sent on this connection.</summary>
    public long Sent => Interlocked.Read(ref _sent);
    /// <summary>When this connection started sending (local time).</summary>
    public DateTime Since => _since;

    private async Task RunAsync()
    {
        var token = _stop.Token;
        var wait = FirstWait;
        while (!token.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            string why;
            try { why = await ConnectAndSendAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                why = e is OperationCanceledException ? "The server stopped answering" : Plain(e);
            }
            catch (Exception e)
            {
                // Anything else (a server name the system will not look up, say) is tried again like any failure.
                Radio.RadioLog.Write($"feed {Address}: {e.GetType().Name}: {e.Message}");
                why = "The connection failed: " + e.Message.TrimEnd('.');
            }
            _onAir = false;
            if (token.IsCancellationRequested) break;
            // A connection that held for a while was not the trouble: start the waits again.
            if (DateTime.UtcNow - started > LongestWait) wait = FirstWait;
            _trouble = true;
            var again = DateTime.Now + wait;
            _state = $"{why}. Trying again at {again.ToString("T", CultureInfo.CurrentCulture)}.";
            try { await Task.Delay(wait, token); }
            catch (OperationCanceledException) { break; }
            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, LongestWait.Ticks));
        }
        _onAir = false;
    }

    private static string Plain(Exception e) => e switch
    {
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => "The server's name was not found",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "Nothing is listening at that port",
        SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable } => "The server could not be reached",
        IOException { InnerException: SocketException s } => Plain(s),
        _ => "The connection failed: " + e.Message.TrimEnd('.'),
    };

    // A connection with the server's answer to the request: PUT first, then (a server older than Icecast 2.4) SOURCE.
    private async Task<(TcpClient Client, int Code, string Reason)> OpenAsync(CancellationToken token)
    {
        while (true)
        {
            _state = $"Connecting to {Address}";
            // A small send buffer: a server that stops taking the stream fills it in seconds, not minutes, and the
            // write that then waits is timed out. Keepalive notices a connection a router or Wi-Fi has dropped.
            var client = new TcpClient { NoDelay = true, SendBufferSize = 16 * 1024 };
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    connect.CancelAfter(Timeout);
                    await client.ConnectAsync(_target.Host, _target.Port, connect.Token);
                }
                var (code, reason) = await AskAsync(client.GetStream(), _usePut, token);
                if (_usePut && code is 400 or 405 or 501)
                {
                    _usePut = false;
                    client.Dispose();
                    continue;
                }
                return (client, code, reason);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    // One connection: until it fails or the source is stopped. Returns why it ended, in words.
    private async Task<string> ConnectAndSendAsync(CancellationToken token)
    {
        var (client, code, reason) = await OpenAsync(token);
        using var connection = client;
        var net = client.GetStream();
        if (code is not (100 or 200))
            return code switch
            {
                401 => "The server refused the user name or password",
                403 => $"The server refused the mount ({reason}): it may be in use by another source",
                404 => "The server has no such mount",
                _ => $"The server answered {code} {reason}",
            };

        _onAir = true;
        _trouble = false;
        _since = DateTime.Now;
        Interlocked.Exchange(ref _sent, 0);
        _state = "On air";
        long position = -1;
        string? titled = null;
        DateTime titledAt = DateTime.MinValue;
        Task<bool> titling = Task.FromResult(true);
        var heard = DateTime.UtcNow;
        // The server says nothing more; a read that ends means it has closed the connection.
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(token);
        _ = Task.Run(async () =>
        {
            var b = new byte[256];
            try
            {
                while (await net.ReadAsync(b, gone.Token) > 0) { }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            try { gone.Cancel(); }
            catch (ObjectDisposedException) { }
        });
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (gone.IsCancellationRequested) return "The server closed the connection, or stopped taking the stream";
            var mp3 = _read(_target.Kbps, ref position);
            if (mp3 is { Length: > 0 }) heard = DateTime.UtcNow;
            else if (DateTime.UtcNow - heard > Starved) return "The radio's stream stopped coming";
            if (mp3 is { Length: > 0 })
            {
                gone.CancelAfter(Timeout);       // a write the server will not take ends the connection
                try { await net.WriteAsync(mp3, gone.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
                gone.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
                Interlocked.Add(ref _sent, mp3.Length);
            }
            // One title on its way at a time, so an older one cannot arrive after a newer; one that did not get there
            // is sent again.
            if (titling.IsCompletedSuccessfully && !titling.Result) titled = null;
            if (_target.Titles && DateTime.UtcNow - titledAt >= TitleGap && titling.IsCompleted
                && _title() is { Length: > 0 } title && title != titled)
            {
                titled = title;
                titledAt = DateTime.UtcNow;
                titling = SendTitleAsync(title, gone.Token);
            }
            await Task.Delay(SendMs, gone.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    // The request, and the server's answer: its status code and reason.
    private async Task<(int Code, string Reason)> AskAsync(NetworkStream net, bool put, CancellationToken token)
    {
        var t = _target;
        var head = new StringBuilder();
        head.Append(put ? $"PUT {t.Mount} HTTP/1.1\r\n" : $"SOURCE {t.Mount} HTTP/1.0\r\n");
        head.Append($"Host: {HostPort}\r\n");
        head.Append($"Authorization: Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes(t.User + ":" + t.Password))}\r\n");
        head.Append($"User-Agent: SimpleScanner/{AppInfo.Version}\r\n");
        head.Append("Content-Type: audio/mpeg\r\n");
        head.Append($"Ice-Name: {Header(t.Name)}\r\nIce-Description: {Header(t.Description)}\r\nIce-Public: 0\r\n");
        head.Append($"Ice-Bitrate: {t.Kbps}\r\nIce-Audio-Info: ice-bitrate={t.Kbps};ice-channels=1;ice-samplerate={Mp3Encoder.StreamRate}\r\n");
        if (put) head.Append("Expect: 100-continue\r\n");
        head.Append("\r\n");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        // Latin-1, as HTTP headers are read (the names are kept to it by Header): "·" is one byte, not two.
        await net.WriteAsync(Encoding.Latin1.GetBytes(head.ToString()), timeout.Token);

        // The status line and headers, up to the blank line.
        var buffer = new byte[4096];
        int length = 0, end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (length == buffer.Length) return (0, "an answer too long to read");
            int k = await net.ReadAsync(buffer.AsMemory(length), timeout.Token);
            if (k == 0) return (0, "no answer");
            length += k;
        }
        string first = Encoding.Latin1.GetString(buffer, 0, buffer.AsSpan(0, end).IndexOf("\r\n"u8) is int n and >= 0 ? n : end);
        var parts = first.Split(' ', 3);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal) || !int.TryParse(parts[1], out int code))
            return (0, "an answer that is not HTTP");
        return (code, parts.Length > 2 ? parts[2].Trim() : "");
    }

    // A header's value on one line, in the characters a header can carry.
    private static string Header(string text) => StreamServer.Latin(text);

    // True when it is done with: taken, or refused (a refusal is not tried again). False when it did not get there.
    private async Task<bool> SendTitleAsync(string title, CancellationToken token)
    {
        var t = _target;
        string url = $"http://{HostPort}/admin/metadata?mount={Uri.EscapeDataString(t.Mount)}&mode=updinfo"
            + $"&song={Uri.EscapeDataString(title)}&charset=UTF-8";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(t.User + ":" + t.Password)));
            request.Headers.UserAgent.ParseAdd($"SimpleScanner/{AppInfo.Version}");
            using var answer = await Http.SendAsync(request, token);
            if ((int)answer.StatusCode >= 500) return false;
            // Said once: a server that will not take titles refuses every one.
            if (!answer.IsSuccessStatusCode && !_titleRefused)
            {
                _titleRefused = true;
                Radio.RadioLog.Write($"feed {Address}: the server refused the stream's title ({(int)answer.StatusCode})");
            }
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            return false;
        }
    }

    // Stops it without waiting long: a name lookup on a dead network cannot be cancelled, and the window must not wait
    // for it. The task ends by itself once it returns.
    public void Dispose()
    {
        _stop.Cancel();
        try { _run.Wait(200); }
        catch (AggregateException) { }
    }
}
