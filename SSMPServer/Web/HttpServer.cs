// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SSMP.Logging;

namespace SSMPServer.Web;

internal record HttpRequest(
    string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body, IPAddress Remote
) {
    public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : "";
}

internal record HttpResponse(int Status, string ContentType, byte[] Body) {
    public List<(string Name, string Value)> Headers { get; } = [];

    /// <summary>A foreign host that this page may load pictures from, as scheme://host.</summary>
    public string? PictureHost { get; init; }
}

/// <summary>
/// A very small HTTP/1.1 server for the web page: one request per connection, hard limits on size, time and number of
/// connections, all on own threads so that nothing here can hold up the game server. It never touches the file system.
/// HttpListener is not used: on Windows it needs administrator rights for other addresses than localhost, and it does
/// not let us limit header size or how long a request may take.
/// </summary>
internal sealed class HttpServer : IDisposable {
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxBodyBytes = 16 * 1024;
    private const int MaxConnections = 32;

    /// <summary>Per address, if it is not this computer: a proxy or tunnel on it brings everybody.</summary>
    private const int MaxConnectionsPerAddress = 8;

    /// <summary>How long a whole request may take to arrive, and the answer to leave.</summary>
    internal TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly List<TcpListener> _listeners = [];
    private readonly Func<HttpRequest, HttpResponse> _handler;
    private readonly Dictionary<IPAddress, int> _open = new();
    private int _total;
    private volatile bool _stopped;

    public int Port { get; }

    /// <param name="addresses">What to listen on. An IPv6 address is left out on a computer without IPv6.</param>
    /// <param name="port">The port, the same on each address; 0 for a free one.</param>
    /// <param name="handler">Answers a request.</param>
    /// <exception cref="SocketException">The port cannot be listened on.</exception>
    public HttpServer(IReadOnlyList<IPAddress> addresses, int port, Func<HttpRequest, HttpResponse> handler) {
        _handler = handler;
        try {
            foreach (var address in addresses) {
                var optional = _listeners.Count > 0 && address.AddressFamily == AddressFamily.InterNetworkV6;
                if (optional && !Socket.OSSupportsIPv6) continue;

                try {
                    var listener = new TcpListener(address, port);
                    // Windows would otherwise share a port that another program listens on more widely
                    if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
                    listener.Start(16);
                    _listeners.Add(listener);
                    port = ((IPEndPoint) listener.LocalEndpoint).Port;
                } catch (SocketException e) when (optional && e.SocketErrorCode is
                                                      SocketError.AddressNotAvailable or
                                                      SocketError.AddressFamilyNotSupported) {
                    // IPv6 is switched off
                }
            }
        } catch {
            Dispose();
            throw;
        }

        Port = port;
        foreach (var listener in _listeners) {
            new Thread(() => Accept(listener)) { IsBackground = true, Name = "SSMP Web Accept" }.Start();
        }
    }

    public void Dispose() {
        _stopped = true;
        foreach (var listener in _listeners) listener.Stop();
    }

    private void Accept(TcpListener from) {
        while (!_stopped) {
            try {
                var socket = from.AcceptSocket();
                var address = ((IPEndPoint) socket.RemoteEndPoint!).Address;
                if (!Enter(address)) {
                    socket.Dispose();
                    continue;
                }

                try {
                    new Thread(() => Serve(socket, address), 256 * 1024) {
                        IsBackground = true, Name = "SSMP Web", Priority = ThreadPriority.BelowNormal
                    }.Start();
                } catch {
                    socket.Dispose();
                    Leave(address);
                    throw;
                }
            } catch (Exception e) {
                if (_stopped) return;

                Logger.Warn($"Web page: could not take a connection: {e.Message}");
                Thread.Sleep(500);
            }
        }
    }

    private bool Enter(IPAddress address) {
        lock (_open) {
            var count = _open.GetValueOrDefault(address);
            if (_total >= MaxConnections ||
                !IPAddress.IsLoopback(address) && count >= MaxConnectionsPerAddress) {
                return false;
            }

            _total++;
            _open[address] = count + 1;
            return true;
        }
    }

    private void Leave(IPAddress address) {
        lock (_open) {
            _total--;
            if (--_open[address] <= 0) _open.Remove(address);
        }
    }

    private void Serve(Socket socket, IPAddress address) {
        try {
            var watch = Stopwatch.StartNew();
            var (request, status) = Read(socket, address, watch);
            if (request == null && status == 0) return;

            HttpResponse response;
            try {
                response = request != null ? _handler(request) : Plain(status);
            } catch (Exception e) {
                Logger.Warn($"Web page: a request failed: {e.GetType().Name}: {e.Message}");
                response = Plain(500);
            }

            Write(socket, response, request?.Method == "HEAD");

            // Read away what was not wanted, or closing can destroy the answer before it arrives
            socket.Shutdown(SocketShutdown.Send);
            var rest = new byte[4096];
            watch.Restart();
            var total = 0;
            int read;
            do {
                socket.ReceiveTimeout = 500;
                read = socket.Receive(rest);
                total += read;
            } while (read > 0 && total < 256 * 1024 && watch.ElapsedMilliseconds < 1000);
        } catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException) {
            // Gone or too slow
        } catch (Exception e) {
            Logger.Warn($"Web page: a connection failed: {e.GetType().Name}: {e.Message}");
        } finally {
            socket.Dispose();
            Leave(address);
        }
    }

    private int Receive(Socket socket, byte[] buffer, int offset, Stopwatch watch) {
        var left = (int) (Timeout - watch.Elapsed).TotalMilliseconds;
        if (left <= 0) throw new IOException("too slow");

        socket.ReceiveTimeout = left;
        return socket.Receive(buffer, offset, buffer.Length - offset, SocketFlags.None);
    }

    /// <returns>The request; or the status to answer with; or neither if there is nobody to answer.</returns>
    private (HttpRequest?, int) Read(Socket socket, IPAddress address, Stopwatch watch) {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        int end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0) {
            if (length == buffer.Length) return (null, 431);

            var read = Receive(socket, buffer, length, watch);
            if (read == 0) return (null, 0);

            length += read;
        }

        var lines = Encoding.Latin1.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) ||
            !first[1].StartsWith('/')) {
            return (null, 400);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1)) {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[..colon].Any(char.IsWhiteSpace)) return (null, 400);

            var name = line[..colon];
            var value = line[(colon + 1)..].Trim();
            if (headers.TryAdd(name, value)) continue;

            // Two of these could be read differently by a proxy in front
            if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Origin", StringComparison.OrdinalIgnoreCase)) {
                return (null, 400);
            }

            headers[name] += (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ? "; " : ", ") + value;
        }

        if (first[0] is not ("GET" or "HEAD" or "POST")) return (null, 405);
        if (headers.ContainsKey("Transfer-Encoding")) return (null, 400);

        var bodyLength = 0;
        if (headers.TryGetValue("Content-Length", out var declared)) {
            if (!long.TryParse(declared, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) {
                return (null, 400);
            }

            if (number > MaxBodyBytes) return (null, 413);
            bodyLength = (int) number;
        }

        var body = new byte[bodyLength];
        var have = System.Math.Min(length - end - 4, bodyLength);
        Array.Copy(buffer, end + 4, body, 0, have);
        while (have < bodyLength) {
            var read = Receive(socket, body, have, watch);
            if (read == 0) return (null, 0);

            have += read;
        }

        var path = first[1].Split('?')[0];
        return (new HttpRequest(first[0], path, headers, body, address), 0);
    }

    private static HttpResponse Plain(int status) =>
        new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(Reason(status)));

    private void Write(Socket socket, HttpResponse response, bool headOnly) {
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\n")
            .Append($"Content-Type: {response.ContentType}\r\n")
            .Append($"Content-Length: {response.Body.Length}\r\n")
            .Append("Connection: close\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append(
                "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'" +
                (response.PictureHost == null ? "" : " " + response.PictureHost) + "; " +
                "font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'\r\n"
            )
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("X-Frame-Options: DENY\r\n")
            .Append("Referrer-Policy: same-origin\r\n")
            .Append("Cross-Origin-Resource-Policy: same-origin\r\n");
        foreach (var (name, value) in response.Headers) head.Append($"{name}: {value}\r\n");
        head.Append("\r\n");

        socket.SendTimeout = (int) Timeout.TotalMilliseconds;
        var watch = Stopwatch.StartNew();
        Send(socket, Encoding.ASCII.GetBytes(head.ToString()), watch);
        if (!headOnly) Send(socket, response.Body, watch);
    }

    private void Send(Socket socket, byte[] data, Stopwatch watch) {
        for (var sent = 0; sent < data.Length;) {
            if (watch.Elapsed > Timeout) throw new IOException("too slow");

            sent += socket.Send(data, sent, System.Math.Min(data.Length - sent, 16 * 1024), SocketFlags.None);
        }
    }

    private static string Reason(int status) => status switch {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Content Too Large",
        415 => "Unsupported Media Type",
        429 => "Too Many Requests",
        431 => "Request Header Fields Too Large",
        503 => "Service Unavailable",
        _ => "Error"
    };
}
