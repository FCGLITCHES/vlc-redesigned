using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VlcRedesign.Services;

/// <summary>What the remote page shows; read on the UI thread.</summary>
public sealed record RemoteStatus(string Title, string State, long Time, long Length, int Volume, int MaxVolume, bool Muted, bool Fullscreen, string Accent);

/// <summary>
/// Settings → Controls → "Web remote control": a small HTTP server on the chosen port (all IPv4 interfaces, so a phone
/// on the same network can reach it) serving one control page. Every request needs the password (HTTP Basic, any user
/// name, as VLC's own web interface); a wrong one costs a second. Commands are POSTs that must carry the X-VLC-Remote
/// header, which a cross-site form can't add, so another web page can't drive the player through a cached login.
/// Requests are small and short-lived: headers over 8 KB or slower than 5 s are dropped, at most 8 at a time.
/// </summary>
public sealed class WebRemote : IDisposable
{
    private const int MaxHeader = 8192;
    private readonly TcpListener _listener;
    private readonly byte[] _password;
    private readonly Func<Task<RemoteStatus>> _status;
    private readonly Func<string, double, Task> _command;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(8);

    public int Port { get; }

    private WebRemote(int port, string password, Func<Task<RemoteStatus>> status, Func<string, double, Task> command)
    {
        Port = port;
        _password = Encoding.UTF8.GetBytes(password);
        _status = status;
        _command = command;
        _listener = new TcpListener(IPAddress.Any, port);
    }

    /// <summary>Starts listening; throws <see cref="SocketException"/> when the port is taken.</summary>
    public static WebRemote Start(int port, string password, Func<Task<RemoteStatus>> status, Func<string, double, Task> command)
    {
        var remote = new WebRemote(port, password, status, command);
        remote._listener.Start();
        _ = remote.AcceptLoop();
        return remote;
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            if (!await _slots.WaitAsync(0)) { client.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await Serve(client); }
                catch (Exception e) when (e is System.IO.IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                catch (Exception e) { Diagnostics.Note("web remote: " + e.Message); }
                finally
                {
                    client.Dispose();
                    _slots.Release();
                }
            });
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var stream = client.GetStream();
        var head = await ReadHead(stream, timeout.Token);
        if (head == null) return;
        var lines = head.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 3) { await Respond(stream, 400, "text/plain", "Bad request"u8.ToArray()); return; }
        string method = request[0], target = request[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        if (!Authorised(headers.GetValueOrDefault("Authorization")))
        {
            await Task.Delay(1000, _stop.Token);
            await Respond(stream, 401, "text/plain", "Password required"u8.ToArray(), "WWW-Authenticate: Basic realm=\"VLC remote\", charset=\"UTF-8\"\r\n");
            return;
        }

        int query = target.IndexOf('?');
        string path = query < 0 ? target : target[..query];
        double value = 0;
        if (query >= 0)
            foreach (var pair in target[(query + 1)..].Split('&'))
                if (pair.StartsWith("v=", StringComparison.Ordinal))
                    double.TryParse(Uri.UnescapeDataString(pair[2..]), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out value);

        if (method == "GET" && path is "/" or "/index.html")
            await Respond(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(WebRemotePage.Html));
        else if (method == "GET" && path == "/status")
            await Respond(stream, 200, "application/json", JsonSerializer.SerializeToUtf8Bytes(await _status(), JsonOptions));
        else if (method == "POST" && path.StartsWith("/cmd/", StringComparison.Ordinal) && headers.ContainsKey("X-VLC-Remote"))
        {
            var name = path[5..];
            if (!Commands.Contains(name)) { await Respond(stream, 404, "text/plain", "Unknown command"u8.ToArray()); return; }
            await _command(name, double.IsFinite(value) ? value : 0);
            // libVLC applies play/pause and seeks asynchronously: let them land so the reply shows the new state.
            await Task.Delay(250, _stop.Token);
            await Respond(stream, 200, "application/json", JsonSerializer.SerializeToUtf8Bytes(await _status(), JsonOptions));
        }
        else await Respond(stream, 404, "text/plain", "Not found"u8.ToArray());
    }

    /// <summary>play (toggle), stop, next, previous, seek (v = seconds, relative), position (v = 0..1), volume (v = percent), mute, fullscreen.</summary>
    public static readonly HashSet<string> Commands = ["play", "stop", "next", "previous", "seek", "position", "volume", "mute", "fullscreen"];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private bool Authorised(string? header)
    {
        if (header == null || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        byte[] decoded;
        try { decoded = Convert.FromBase64String(header[6..].Trim()); }
        catch (FormatException) { return false; }
        int colon = Array.IndexOf(decoded, (byte)':');
        if (colon < 0) return false;
        return CryptographicOperations.FixedTimeEquals(decoded.AsSpan(colon + 1), _password);
    }

    private static async Task<string?> ReadHead(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MaxHeader];
        int filled = 0;
        while (filled < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(filled), token);
            if (n == 0) return null;
            filled += n;
            int end = buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return null;
    }

    private static async Task Respond(NetworkStream stream, int code, string type, byte[] body, string extraHeaders = "")
    {
        var reason = code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", _ => "Not Found" };
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n" +
            $"Content-Security-Policy: default-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'\r\nConnection: close\r\n{extraHeaders}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(body);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
