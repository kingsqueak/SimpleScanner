// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace SimpleScanner.Streaming;

/// <summary>
/// The built-in stream server: the radios' sound for listening from another computer or a phone on the same network.
///
///   /              a web page with a player for each radio, what it is receiving and the calls heard lately
///   /radio1, …     each radio's MP3 stream (also as /radio1.mp3); a player that asks for it (VLC and others send
///                  Icy-MetaData: 1) gets the display's text as the stream's title, once a second when it changes
///   /listen.m3u    a playlist of every radio's stream, for a player
///   /status        what the page shows, as JSON
///   POST /radio1/scan, /skip, /avoid   the page's buttons: start or stop the radio's scan ({"on":true|false}), Skip,
///                  Avoid. Mutations need the headers X-SimpleScanner: 1 and X-SimpleScanner-Token, the token being a
///                  fresh per-run value only the page this server serves carries; a page from another site cannot send
///                  them without asking first, and this server never says yes.
///
/// Every request must name this computer in its Host header (localhost, the machine's name or one of its addresses),
/// and a request with an Origin header must have this server's origin, so DNS rebinding cannot make another site
/// same-origin with it. With a password set every request needs it too (HTTP Basic, any user name). A plain HTTP server
/// of its own on a TCP port, so it is the same on macOS, Linux and Windows and needs no administrator's rights; GET and
/// HEAD, and POST for the buttons. Without a password, anyone who can reach the port on the network can open the page
/// and control the scanner: the browser checks above keep other web sites out, not other devices; set a password on a
/// shared network.
/// </summary>
public sealed class StreamServer : IDisposable
{
    /// <summary>The port a new user's server listens on.</summary>
    public const int DefaultPort = 8090;
    /// <summary>The most listeners at once, over all the radios.</summary>
    public const int MostListeners = 20;
    private const int PumpMs = 50;
    /// <summary>Connections at once, listening or not yet past their request: more are closed at once.</summary>
    public const int MostConnections = MostListeners + 30;
    /// <summary>A listener whose player takes nothing for this long has gone, though its connection is still open.</summary>
    private static readonly TimeSpan WriteStall = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly byte[]? _password;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _pump;
    private volatile IReadOnlyList<StreamRadio> _radios = [];
    private int _listening;
    private int _connections;
    /// <summary>The per-run token only the page carries; sent with every mutation.</summary>
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private const string TokenPlaceholder = "__SS_TOKEN__";

    /// <summary>Listen on every address of this computer at this port (0: any free one, for tests). Throws if it is taken.</summary>
    public StreamServer(int port, string? password, IPAddress? address = null)
    {
        // Kept as its hash, so that comparing what a player sends takes the same time whatever the lengths.
        _password = string.IsNullOrEmpty(password) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(password));
        if (address is null && !Socket.OSSupportsIPv6) address = IPAddress.Any;
        if (address is null)
        {
            _listener = new TcpListener(IPAddress.IPv6Any, port);
            try { _listener.Server.DualMode = true; }
            catch (Exception e) when (e is SocketException or NotSupportedException) { _listener = new TcpListener(IPAddress.Any, port); }
        }
        else _listener = new TcpListener(address, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
        _pump = new Thread(Pump) { IsBackground = true, Name = "stream server" };
        _pump.Start();
    }

    public int Port { get; }
    public bool HasPassword => _password is not null;

    /// <summary>The header the page's buttons send, which only the page itself can.</summary>
    public const string ControlHeader = "X-SimpleScanner";
    /// <summary>The header carrying the per-run token from the page; a page from another site cannot read it.</summary>
    public const string TokenHeader = "X-SimpleScanner-Token";
    /// <summary>What the page's buttons ask for: start or stop the scan, Skip, Avoid.</summary>
    public static readonly string[] Actions = ["scan", "skip", "avoid"];
    /// <summary>
    /// Does what the page's buttons ask, given the radio's number (from 1) and the action; answers null when done, or
    /// what to say on the page. For "scan", <c>on</c> is the desired state. Null: the buttons do nothing.
    /// </summary>
    public Func<int, string, bool?, Task<string?>>? Control { get; set; }

    /// <summary>
    /// Handles /api/... requests other than /api/radio/{n}/calls, given HTTP method, path and raw JSON body.
    /// Returns the HTTP status code and UTF-8 JSON response bytes.
    /// </summary>
    public Func<string, string, byte[], Task<(int Code, byte[] Json)>>? Api { get; set; }

    /// <summary>The largest request body accepted on POST.</summary>
    public const int MaxBodyBytes = 65536;

    /// <summary>The per-run token the page carries; internal for tests.</summary>
    internal string Token => _token;

    /// <summary>How long a request waits for the window before answering "still working" (tests shorten it).</summary>
    internal TimeSpan WaitTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The radios served, in order: /radio1 is the first. May be replaced at any time.</summary>
    public IReadOnlyList<StreamRadio> Radios
    {
        get => _radios;
        set
        {
            var old = _radios;
            _radios = value;
            foreach (var r in old)
                if (!value.Contains(r)) r.Close();
        }
    }

    /// <summary>The listeners connected now, over all the radios.</summary>
    public int Listening => Volatile.Read(ref _listening);

    /// <summary>This computer's network addresses (IPv4, not loopback), as the web page's address at this port.</summary>
    public static IReadOnlyList<string> Addresses(int port)
    {
        var found = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)
                        && !a.Address.ToString().StartsWith("169.254."))
                        found.Add($"http://{a.Address}:{port}/");
            }
        }
        catch (NetworkInformationException) { }
        return [.. found.Distinct()];
    }

    private void Pump()
    {
        while (!_stop.IsCancellationRequested)
        {
            foreach (var r in _radios)
            {
                try { r.Pump(); }
                catch (Exception e) { Radio.RadioLog.Write($"stream {r.Path}: {e.Message}"); }
            }
            _stop.Token.WaitHandle.WaitOne(PumpMs);
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) when (_stop.IsCancellationRequested) { return; }
            catch (SocketException)
            {
                // Out of sockets, for one: a moment before trying again, rather than spinning.
                try { await Task.Delay(200, _stop.Token); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            catch (ObjectDisposedException) { return; }
            if (Interlocked.Increment(ref _connections) > MostConnections)
            {
                Interlocked.Decrement(ref _connections);
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await ServeAsync(client); }
                finally { Interlocked.Decrement(ref _connections); }
            });
        }
    }

    // ---- one connection --------------------------------------------------------------------------------------

    private sealed record Request(string Method, string Path, string Query, Dictionary<string, string> Headers, byte[] Body);

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var net = client.GetStream();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            if (await ReadRequestAsync(net, timeout.Token) is not { } req)
            {
                await SendAsync(net, 400, "Bad Request", "text/plain", "Bad request\n"u8.ToArray(), false);
                return;
            }
            bool head = req.Method == "HEAD";
            if (req.Method is not ("GET" or "HEAD" or "POST"))
            {
                await SendAsync(net, 405, "Method Not Allowed", "text/plain", "Only GET and POST\n"u8.ToArray(), false);
                return;
            }
            if (!IsExpectedHost(req))
            {
                await SendAsync(net, 403, "Forbidden", "text/plain", "This server only answers to its own address\n"u8.ToArray(), head);
                return;
            }
            if (!BrowserAllowed(req))
            {
                await SendAsync(net, 403, "Forbidden", "text/plain", "This request did not come from the scanner's own page\n"u8.ToArray(), head);
                return;
            }
            if (!Allowed(req))
            {
                await Task.Delay(300, _stop.Token);       // a guesser waits
                await SendAsync(net, 401, "Unauthorized", "text/plain", "The scanner's stream needs its password\n"u8.ToArray(), head,
                    "WWW-Authenticate: Basic realm=\"SimpleScanner\", charset=\"UTF-8\"\r\n");
                return;
            }
            string path = req.Path;
            bool brief = req.Query.Split('&', StringSplitOptions.RemoveEmptyEntries).Contains("brief=1");
            if (req.Method == "POST")
            {
                if (!req.Headers.TryGetValue(ControlHeader, out var mark) || mark != "1"
                    || !req.Headers.TryGetValue(TokenHeader, out var token) || !TokenMatches(token))
                {
                    await SendAsync(net, 403, "Forbidden", "text/plain", "Only from the scanner's own page\n"u8.ToArray(), false);
                    return;
                }
                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                    await ApiAsync(net, req);
                else
                    await ControlAsync(net, path, req);
            }
            else if (path is "/" or "/index.html")
                await SendAsync(net, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PageHtml()), head);
            else if (path == "/app.css")
                await SendAsync(net, 200, "OK", "text/css; charset=utf-8", Encoding.UTF8.GetBytes(StreamPage.Css), head);
            else if (path == "/app.js")
                await SendAsync(net, 200, "OK", "application/javascript; charset=utf-8", Encoding.UTF8.GetBytes(StreamPage.Js), head);
            else if (path == "/manifest.json")
                await SendAsync(net, 200, "OK", "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(StreamPage.Manifest), head);
            else if (path == "/icon.png")
                await SendAsync(net, 200, "OK", "image/png", StreamPage.Icon, head);
            else if (path == "/status")
                await SendAsync(net, 200, "OK", "application/json", StatusJson(brief), head);
            else if (TryParseCallsPath(path, out int callRadio))
                await SendCallsAsync(net, callRadio, head);
            else if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                await ApiAsync(net, req, head);
            else if (path == "/listen.m3u")
                await SendAsync(net, 200, "OK", "audio/x-mpegurl", Encoding.UTF8.GetBytes(Playlist(req)), head);
            else if (FindRadio(path) is { } radio)
                await StreamAsync(net, radio, req, head);
            else
                await SendAsync(net, 404, "Not Found", "text/plain", "Not found\n"u8.ToArray(), head);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    // /api/radio/{n}/calls
    private static bool TryParseCallsPath(string path, out int number)
    {
        number = 0;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4 && parts[0] == "api" && parts[1] == "radio" && parts[3] == "calls"
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= 1;
    }

    private async Task SendCallsAsync(NetworkStream net, int number, bool head)
    {
        var radio = _radios.FirstOrDefault(r => r.Number == number);
        if (radio is null)
        {
            await SendAsync(net, 404, "Not Found", "application/json", JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = "There is no such radio" }), head);
            return;
        }
        var payload = new
        {
            radio = new { number = radio.Number, name = radio.Name, path = radio.Path },
            calls = radio.Calls.Select(c => new
            {
                id = c.Id,
                at = c.Start.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                seconds = Math.Round(c.Seconds, 0),
                freq = c.Frequency,
                title = c.Title,
                detail = c.Detail,
                digital = c.Digital,
                seat = c.Seat,
                encrypted = c.Encrypted,
            }),
        };
        await SendAsync(net, 200, "OK", "application/json", JsonSerializer.SerializeToUtf8Bytes(payload), head);
    }

    private async Task ApiAsync(NetworkStream net, Request req, bool head = false)
    {
        if (Api is not { } api)
        {
            await SendAsync(net, 404, "Not Found", "application/json", JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = "Not available" }), head);
            return;
        }
        try
        {
            var (code, json) = await api(req.Method, req.Path, req.Body).WaitAsync(WaitTimeout, _stop.Token);
            string reason = code switch
            {
                200 => "OK", 201 => "Created", 202 => "Accepted", 400 => "Bad Request",
                403 => "Forbidden", 404 => "Not Found", 409 => "Conflict", _ => "Error",
            };
            await SendAsync(net, code, reason, "application/json", json, head);
        }
        catch (TimeoutException)
        {
            // The work is queued on the window's thread and carries on: say accepted, not failed, so the page does
            // not retry as though nothing had happened. Desired-state actions make a retry harmless anyway.
            await SendAsync(net, 202, "Accepted", "application/json",
                JsonSerializer.SerializeToUtf8Bytes(new { ok = true, pending = true, message = "The scanner is still working on that" }), head);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await SendAsync(net, 500, "Internal Server Error", "application/json",
                JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = "The scanner could not do that" }), head);
        }
    }

    // A button on the page: /radioN/action, done on the window's thread.
    private async Task ControlAsync(NetworkStream net, string path, Request req)
    {
        int slash = path.LastIndexOf('/');
        string action = path[(slash + 1)..].ToLowerInvariant();
        if (slash <= 0 || !Actions.Contains(action) || FindRadio(path[..slash]) is not { } radio)
        {
            await SendAsync(net, 404, "Not Found", "text/plain", "Not found\n"u8.ToArray(), false);
            return;
        }
        bool? on = null;
        if (action == "scan")
        {
            if (!TryReadOn(req.Body, out bool wanted))
            {
                await SendAsync(net, 400, "Bad Request", "application/json",
                    JsonSerializer.SerializeToUtf8Bytes(new { ok = false, message = "Expected on: true or false" }), false);
                return;
            }
            on = wanted;
        }
        string? why;
        if (Control is not { } control) why = "The scanner cannot be worked from here";
        else
        {
            // The window does it; if it does not answer (closing, for one), the page is told rather than kept waiting.
            try { why = await control(radio.Number, action, on).WaitAsync(WaitTimeout, _stop.Token); }
            catch (TimeoutException)
            {
                await SendAsync(net, 202, "Accepted", "application/json",
                    JsonSerializer.SerializeToUtf8Bytes(new { ok = true, pending = true, message = "The scanner is still working on that" }), false);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException) { why = "The scanner could not do that"; }
        }
        await SendAsync(net, 200, "OK", "application/json", JsonSerializer.SerializeToUtf8Bytes(new { ok = why is null, message = why }), false);
    }

    private static bool TryReadOn(byte[] body, out bool on)
    {
        on = false;
        if (body.Length == 0) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("on", out var el)
                || el.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            on = el.GetBoolean();
            return true;
        }
        catch (JsonException) { return false; }
    }

    private string PageHtml() => StreamPage.Html.Replace(TokenPlaceholder, _token, StringComparison.Ordinal);

    private bool TokenMatches(string token)
    {
        byte[] given = Encoding.UTF8.GetBytes(token);
        byte[] expected = Encoding.UTF8.GetBytes(_token);
        return given.Length == expected.Length && CryptographicOperations.FixedTimeEquals(given, expected);
    }

    // The request must name this computer (localhost, its name or one of its addresses), and the port it was sent to.
    private bool IsExpectedHost(Request req) =>
        req.Headers.TryGetValue("host", out var host) && host.Length > 0 && IsLocalHost(host);

    internal bool IsLocalHost(string hostHeader)
    {
        if (!TrySplitHost(hostHeader, out var host, out var port)) return false;
        if (port is { } p) { if (p != Port) return false; }
        else if (Port != 80) return false;
        return IsLocalHostName(host);
    }

    private static bool TrySplitHost(string value, out string host, out int? port)
    {
        host = "";
        port = null;
        value = value.Trim();
        if (value.Length == 0) return false;
        foreach (char c in value)
            if (c <= ' ' || c is '/' or '\\' or '@' or '#' or '?') return false;
        if (value[0] == '[')
        {
            int close = value.IndexOf(']');
            if (close < 2) return false;
            host = value[1..close];
            string rest = value[(close + 1)..];
            if (rest.Length == 0) return true;
            if (rest[0] != ':') return false;
            if (!int.TryParse(rest[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p is <= 0 or > 65535) return false;
            port = p;
            return true;
        }
        int colon = value.LastIndexOf(':');
        if (colon >= 0)
        {
            if (value.IndexOf(':') != colon) return false;      // IPv6 in a Host header is bracketed
            host = value[..colon];
            if (!int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p is <= 0 or > 65535) return false;
            port = p;
            return host.Length > 0;
        }
        host = value;
        return host.Length > 0;
    }

    private static bool IsLocalHostName(string host)
    {
        string name = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (name.Length == 0) return false;
        if (name == "localhost") return true;
        if (IPAddress.TryParse(name, out var ip) && IsLocalAddress(ip)) return true;
        try
        {
            string machine = Environment.MachineName.Trim().TrimEnd('.').ToLowerInvariant();
            string dns = Dns.GetHostName().Trim().TrimEnd('.').ToLowerInvariant();
            foreach (string candidate in new[]
                     {
                         machine, dns, machine + ".local", dns + ".local",
                         dns.EndsWith(".local", StringComparison.Ordinal) ? dns[..^6] : dns,
                     })
                if (candidate.Length > 0 && name == candidate) return true;
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException) { }
        return false;
    }

    private static bool IsLocalAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.Equals(ip)) return true;
            }
        }
        catch (NetworkInformationException) { }
        return false;
    }

    // Another site's page carries its own Origin (and a cross-site fetch carries Sec-Fetch-Site): refuse it. The
    // Host check above already stops DNS rebinding; this also stops a cross-origin request straight to an IP.
    private bool BrowserAllowed(Request req)
    {
        if (req.Headers.TryGetValue("origin", out var origin) && origin.Length > 0 && !IsLocalOrigin(origin)) return false;
        if (req.Method == "POST"
            && req.Headers.TryGetValue("sec-fetch-site", out var site) && site.Length > 0
            && site is not ("same-origin" or "none")) return false;
        return true;
    }

    private bool IsLocalOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp || uri.Port != Port) return false;
        string host = uri.Host;
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        return IsLocalHostName(host);
    }

    private StreamRadio? FindRadio(string path)
    {
        if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        foreach (var r in _radios)
            if (string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) return r;
        return null;
    }

    private bool Allowed(Request req)
    {
        if (_password is null) return true;
        if (!req.Headers.TryGetValue("authorization", out var auth) || !auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        byte[] given;
        try { given = Convert.FromBase64String(auth[6..].Trim()); }
        catch (FormatException) { return false; }
        int colon = Array.IndexOf(given, (byte)':');
        return colon >= 0 && CryptographicOperations.FixedTimeEquals(SHA256.HashData(given.AsSpan(colon + 1)), _password);
    }

    // The request line, headers, and optional JSON body up to MaxBodyBytes; null if malformed.
    private static async Task<Request?> ReadRequestAsync(NetworkStream net, CancellationToken token)
    {
        var buffer = new byte[8192];
        int length = 0, end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (length == buffer.Length) return null;
            int k = await net.ReadAsync(buffer.AsMemory(length), token);
            if (k == 0) return null;
            length += k;
        }
        var lines = Encoding.Latin1.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/") || !first[1].StartsWith('/')) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        int contentLength = 0;
        if (headers.TryGetValue("content-length", out var clText)
            && (!int.TryParse(clText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength)
                || contentLength < 0 || contentLength > MaxBodyBytes))
            return null;
        var body = contentLength == 0 ? [] : new byte[contentLength];
        if (contentLength > 0)
        {
            int bodyStart = end + 4;
            int already = Math.Min(length - bodyStart, contentLength);
            if (already > 0) buffer.AsSpan(bodyStart, already).CopyTo(body);
            int got = already;
            while (got < contentLength)
            {
                int k = await net.ReadAsync(body.AsMemory(got, contentLength - got), token);
                if (k == 0) return null;
                got += k;
            }
        }
        string rawTarget = first[1];
        int q = rawTarget.IndexOf('?');
        string rawPath = q >= 0 ? rawTarget[..q] : rawTarget;
        string query = q >= 0 ? rawTarget[(q + 1)..] : "";
        for (int i = 0; i < rawPath.Length; i++)
        {
            if (rawPath[i] == '%' && (i + 2 >= rawPath.Length || !Uri.IsHexDigit(rawPath[i + 1]) || !Uri.IsHexDigit(rawPath[i + 2])))
                return null;
        }
        string path;
        try { path = Uri.UnescapeDataString(rawPath); }
        catch (UriFormatException) { return null; }
        return new Request(first[0].ToUpperInvariant(), path, query, headers, body);
    }

    private static async Task SendAsync(NetworkStream net, int code, string reason, string type, byte[] body, bool head, string extra = "")
    {
        string header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n"
            + "Cache-Control: no-cache, no-store\r\nConnection: close\r\n" + extra + "\r\n";
        await net.WriteAsync(Encoding.ASCII.GetBytes(header));
        if (!head) await net.WriteAsync(body);
    }

    // A radio's stream until the listener goes or the server stops. With Icy-MetaData asked for, the title every
    // metaint bytes: the display's text when it has changed since last sent, otherwise an empty one.
    private async Task StreamAsync(NetworkStream net, StreamRadio radio, Request req, bool head)
    {
        bool icy = req.Headers.TryGetValue("icy-metadata", out var m) && m.Trim() == "1";
        int metaint = Math.Max(radio.Kbps, 16) * 1000 / 8;        // about once a second
        var header = new StringBuilder();
        header.Append("HTTP/1.1 200 OK\r\nContent-Type: audio/mpeg\r\nCache-Control: no-cache, no-store\r\nConnection: close\r\n");
        header.Append($"icy-name: {Latin(radio.Name)}\r\nicy-description: SimpleScanner\r\nicy-br: {radio.Kbps}\r\nicy-pub: 0\r\n");
        if (icy) header.Append($"icy-metaint: {metaint}\r\n");
        header.Append("\r\n");
        if (Interlocked.Increment(ref _listening) > MostListeners)
        {
            Interlocked.Decrement(ref _listening);
            await SendAsync(net, 503, "Service Unavailable", "text/plain", "Too many listeners\n"u8.ToArray(), head);
            return;
        }
        ChannelReader<byte[]>? reader = null;
        // A player sends nothing after its request: when a read ends, it has gone, even while there is nothing to send it.
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var token = gone.Token;
        _ = Task.Run(async () =>
        {
            var b = new byte[256];
            try
            {
                while (await net.ReadAsync(b, token) > 0) { }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            try { gone.Cancel(); }
            catch (ObjectDisposedException) { }
        });
        // A write that waits too long on a player taking nothing ends the listener (gone is cancelled, and with it
        // the write); its queue being dropped by the radio would not reach a write already waiting.
        async Task Send(ReadOnlyMemory<byte> bytes)
        {
            gone.CancelAfter(WriteStall);
            await net.WriteAsync(bytes, token);
            gone.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        try
        {
            await Send(Encoding.Latin1.GetBytes(header.ToString()));
            if (head) return;
            reader = radio.Listen();
            int untilMeta = metaint;
            string? sent = null;
            while (await reader.WaitToReadAsync(token))
            {
                while (reader.TryRead(out var chunk))
                {
                    if (!icy)
                    {
                        await Send(chunk);
                        continue;
                    }
                    int at = 0;
                    while (at < chunk.Length)
                    {
                        int part = Math.Min(untilMeta, chunk.Length - at);
                        await Send(chunk.AsMemory(at, part));
                        at += part;
                        untilMeta -= part;
                        if (untilMeta > 0) continue;
                        string title = radio.Title;
                        await Send(IcyBlock(title == sent ? null : title));
                        sent = title;
                        untilMeta = metaint;
                    }
                }
            }
        }
        finally
        {
            if (reader is not null) radio.Leave(reader);
            Interlocked.Decrement(ref _listening);
            try { gone.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>An ICY metadata block: its length in 16-byte units, then StreamTitle='…'; padded. Null: the empty block.</summary>
    internal static byte[] IcyBlock(string? title)
    {
        if (title is null) return [0];
        // A quote would end the title early in most players.
        string text = $"StreamTitle='{title.Replace('\'', '’')}';";
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > 255 * 16)
        {
            bytes = Encoding.UTF8.GetBytes($"StreamTitle='{Shorten(title.Replace('\'', '’'), 1000)}';");
        }
        int units = (bytes.Length + 15) / 16;
        var block = new byte[1 + units * 16];
        block[0] = (byte)units;
        bytes.CopyTo(block, 1);
        return block;
    }

    private static string Shorten(string text, int most) => text.Length <= most ? text : text[..most] + "…";

    // A header's value: Latin-1 only, as headers are.
    internal static string Latin(string text) =>
        new([.. text.Select(c => c is >= ' ' and <= 'ÿ' ? c : '-')]);

    private string Playlist(Request req)
    {
        string host = req.Headers.TryGetValue("host", out var h) && h.Length > 0 ? h : $"localhost:{Port}";
        var text = new StringBuilder("#EXTM3U\n");
        foreach (var r in _radios)
            text.Append($"#EXTINF:-1,{r.Name}\nhttp://{host}{r.Path}\n");
        return text.ToString();
    }

    /// <summary>What the web page shows, as JSON. With <paramref name="brief"/> true, omits calls for fast 2 Hz polling.</summary>
    internal byte[] StatusJson(bool brief = false)
    {
        var radios = _radios.Select(r => new
        {
            number = r.Number,
            path = r.Path,
            name = r.Name,
            kbps = r.Kbps,
            stereo = r.Stereo,
            on = r.On,
            title = r.Title,
            open = r.Open,
            level = Math.Round(r.LevelDb, 1),
            scanning = r.Scanning,
            canSkip = r.CanSkip,
            canAvoid = r.CanAvoid,
            listeners = r.Listeners,
            callCount = r.CallCount,
            display = r.Display is { } d ? new
            {
                on = d.On,
                open = d.Open,
                level = Math.Round(d.LevelDb, 1),
                squelchDb = Math.Round(d.SquelchDb, 1),
                squelchOn = d.SquelchOn,
                autoSquelch = d.AutoSquelch,
                toneSquelch = d.ToneSquelch,
                shapingOn = d.ShapingOn,
                freq = d.Frequency,
                bandName = d.BandName,
                detail = d.Detail,
                info = d.Info,
                mode = d.Mode,
                digital = d.Digital,
                encrypted = d.Encrypted,
                overloaded = d.Overloaded,
                muted = d.Muted,
                stereo = d.Stereo,
                device = d.Device,
                gain = d.Gain,
                status = d.Status,
                scanning = d.Scanning,
                searching = d.Searching,
                hunting = d.Hunting,
                multiMonitor = d.MultiMonitor,
                trunking = d.Trunking,
                showSlots = d.ShowSlots,
                slotsHeader = d.SlotsHeader,
                canSkip = d.CanSkip,
                canAvoid = d.CanAvoid,
                slots = d.Slots.Select(s => new
                {
                    seat = s.Seat,
                    seatLabel = s.SeatLabel,
                    holding = s.Holding,
                    freq = s.Frequency,
                    title = s.Title,
                    detail = s.Detail,
                    info = s.Info,
                    mode = s.Mode,
                    digital = s.Digital,
                    encrypted = s.Encrypted,
                    level = Math.Round(s.LevelDb, 1),
                    open = s.Open,
                    waiting = s.Waiting,
                    trunked = s.Trunked,
                    canAvoid = s.CanAvoid,
                }),
            } : null,
            calls = brief ? null : r.Calls.Take(25).Select(c => new
            {
                id = c.Id,
                at = c.Start.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                title = c.Title,
                seconds = Math.Round(c.Seconds, 0),
                freq = c.Frequency,
                detail = c.Detail,
                digital = c.Digital,
                seat = c.Seat,
                encrypted = c.Encrypted,
            }),
        });
        return JsonSerializer.SerializeToUtf8Bytes(new { radios });
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        foreach (var r in _radios) r.Close();
        _pump.Join(500);
    }
}
