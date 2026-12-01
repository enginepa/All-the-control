using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

namespace ATC.Core.Gateway;

/// <summary>
/// Pure native RFC 6455 WebSocket server built over TcpListener + WebSocket.CreateFromStream
/// (zero ASP.NET Core / browser dependency; supports LAN 0.0.0.0 binding without urlacl).
/// </summary>
public sealed class WebSocketGateway : IAsyncDisposable
{
    private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private sealed class ClientSession(string id, WebSocket socket)
    {
        public string Id { get; } = id;
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }

    private readonly GatewaySecurityOptions _options;
    private readonly ConcurrentDictionary<string, ClientSession> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _disposed;

    public Func<object?>? SnapshotProvider { get; set; }
    public Func<JsonRpcRequest, CancellationToken, Task<object?>>? OnRpcRequestAsync { get; set; }
    public Func<HttpGatewayRequest, CancellationToken, Task<HttpGatewayResponse>>? OnHttpRequestAsync { get; set; }

    public int ActualPort { get; private set; }
    public bool IsListening => _listener is not null;
    public int ClientCount => _clients.Count;

    public event Action<int>? ClientCountChanged;
    public event Action? StateChanged;

    public WebSocketGateway(GatewaySecurityOptions options)
    {
        _options = options;
    }

    public static bool TryValidateEndpoint(
        string? bindAddress,
        int port,
        out IPAddress? parsedIp,
        out string normalizedAddress,
        out string? errorMessage,
        bool allowEphemeralZero = false)
    {
        parsedIp = null;
        normalizedAddress = string.Empty;
        errorMessage = null;

        var trimmed = (bindAddress ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            errorMessage = "监听地址不能为空，请输入有效的 IPv4/IPv6 地址（如 127.0.0.1 或 0.0.0.0）。";
            return false;
        }

        bool looksLikeCanonicalIp =
            trimmed.Contains(':') ||
            trimmed.Count(c => c == '.') == 3;

        if (!looksLikeCanonicalIp || !IPAddress.TryParse(trimmed, out var ip))
        {
            errorMessage = $"无效的监听 IP 地址 \"{trimmed}\"，请输入标准 IPv4/IPv6 地址（如 127.0.0.1 或 0.0.0.0，不支持主机名）。";
            return false;
        }

        int minPort = allowEphemeralZero ? 0 : 1;
        if (port < minPort || port > 65535)
        {
            errorMessage = $"无效的监听端口 {port}，端口号必须在 {minPort}~65535 之间。";
            return false;
        }

        parsedIp = ip;
        normalizedAddress = ip.ToString();
        return true;
    }

    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }
        if (!TryValidateEndpoint(_options.BindAddress, _options.Port, out var ip, out var normalized, out var err, allowEphemeralZero: true) || ip is null)
        {
            throw new ArgumentException(err ?? "无效的网关监听配置。");
        }

        var listener = new TcpListener(ip, _options.Port);
        try
        {
            listener.Start();
        }
        catch
        {
            try { listener.Stop(); } catch { }
            throw;
        }

        _options.BindAddress = normalized;
        _listener = listener;
        ActualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        StateChanged?.Invoke();
    }

    public async Task RestartAsync(string bindAddress, int port, bool allowLoopbackWithoutToken, string token)
    {
        if (!TryValidateEndpoint(bindAddress, port, out _, out var normalized, out var err, allowEphemeralZero: false))
        {
            throw new ArgumentException(err ?? "无效的网关监听配置。");
        }

        bool wasRunning = _listener is not null;
        string prevAddr = _options.BindAddress;
        int prevPort = ActualPort > 0 ? ActualPort : _options.Port;
        bool prevAllowLoopback = _options.AllowLoopbackWithoutToken;
        string prevToken = _options.Token;

        if (wasRunning &&
            string.Equals(prevAddr, normalized, StringComparison.OrdinalIgnoreCase) &&
            prevPort == port)
        {
            _options.AllowLoopbackWithoutToken = allowLoopbackWithoutToken;
            _options.Token = token;
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _options.BindAddress = normalized;
        _options.Port = port;
        _options.AllowLoopbackWithoutToken = allowLoopbackWithoutToken;
        _options.Token = token;

        try
        {
            Start();
        }
        catch (Exception ex)
        {
            _listener = null;
            _options.BindAddress = prevAddr;
            _options.Port = prevPort;
            _options.AllowLoopbackWithoutToken = prevAllowLoopback;
            _options.Token = prevToken;

            bool rolledBack = false;
            if (wasRunning)
            {
                try
                {
                    Start();
                    rolledBack = true;
                }
                catch
                {
                    // Rollback failed; report original failure cleanly.
                }
            }

            var suffix = rolledBack
                ? $"；已自动回滚至原监听 {prevAddr}:{ActualPort}。"
                : "。";
            throw new InvalidOperationException(
                $"无法在 {normalized}:{port} 启动监听（端口可能已被占用或地址不可用）：{ex.Message}{suffix}",
                ex);
        }
    }

    public void UpdateToken(string token)
    {
        _options.Token = token;
    }

    public async Task BroadcastEventAsync(string eventName, object? data, CancellationToken ct = default)
    {
        if (_clients.IsEmpty)
        {
            return;
        }
        var envelope = new
        {
            @event = eventName,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
            data,
        };
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonRpcCodec.Options));

        foreach (var kv in _clients)
        {
            var session = kv.Value;
            if (session.Socket.State != WebSocketState.Open)
            {
                if (_clients.TryRemove(kv.Key, out _))
                {
                    NotifyClientCountChanged();
                }
                continue;
            }
            _ = SendFrameSafeAsync(session, bytes, ct);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken ct)
    {
        using var clientScope = tcpClient;
        tcpClient.NoDelay = true;
        var remoteIp = (tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address;

        NetworkStream stream;
        try
        {
            stream = tcpClient.GetStream();
        }
        catch
        {
            return;
        }

        string? headerText;
        try
        {
            headerText = await ReadHttpUpgradeHeadersAsync(stream, ct).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(headerText))
        {
            return;
        }

        var lines = headerText.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return;
        }

        var requestParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2)
        {
            await WriteHttpErrorAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
            return;
        }

        var method = requestParts[0].Trim().ToUpperInvariant();
        var rawTarget = requestParts[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }

        var query = ParseQueryString(rawTarget);
        var suppliedToken = ExtractToken(headers, query);
        var isAuthorized = IsAuthorized(suppliedToken, remoteIp);

        bool isWsUpgrade = headers.TryGetValue("Upgrade", out var upgrade) &&
                           string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase);

        if (!isWsUpgrade)
        {
            await HandleHttpRestRequestAsync(stream, method, rawTarget, query, headers, remoteIp, isAuthorized, ct)
                .ConfigureAwait(false);
            return;
        }

        if (!headers.TryGetValue("Sec-WebSocket-Key", out var wsKey) ||
            string.IsNullOrWhiteSpace(wsKey))
        {
            await WriteHttpErrorAsync(stream, 400, "Bad WebSocket Upgrade Request", ct).ConfigureAwait(false);
            return;
        }

        var closeWith4401 = query.TryGetValue("auth_mode", out var modeVal) &&
                            string.Equals(modeVal, "close4401", StringComparison.OrdinalIgnoreCase);

        if (!isAuthorized && !closeWith4401)
        {
            await WriteHttpErrorAsync(stream, 401, "Unauthorized", ct).ConfigureAwait(false);
            return;
        }

        var acceptKey = ComputeWebSocketAcceptKey(wsKey);
        var handshake = $"HTTP/1.1 101 Switching Protocols\r\n" +
                        $"Upgrade: websocket\r\n" +
                        $"Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
        var handshakeBytes = Encoding.ASCII.GetBytes(handshake);
        await stream.WriteAsync(handshakeBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        using var ws = WebSocket.CreateFromStream(
            stream,
            new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(20),
            });

        if (!isAuthorized)
        {
            await ws.CloseAsync(
                (WebSocketCloseStatus)AtcErrorCodes.WsUnauthorizedCloseCode,
                "Unauthorized",
                ct).ConfigureAwait(false);
            return;
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var session = new ClientSession(sessionId, ws);
        _clients[sessionId] = session;
        NotifyClientCountChanged();

        try
        {
            if (SnapshotProvider is not null)
            {
                var snapshot = new
                {
                    @event = "snapshot",
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
                    data = SnapshotProvider(),
                };
                var snapBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot, JsonRpcCodec.Options));
                await SendFrameSafeAsync(session, snapBytes, ct).ConfigureAwait(false);
            }

            await ReceiveLoopAsync(session, ct).ConfigureAwait(false);
        }
        finally
        {
            if (_clients.TryRemove(sessionId, out _))
            {
                NotifyClientCountChanged();
            }
            session.SendLock.Dispose();
        }
    }

    private async Task ReceiveLoopAsync(ClientSession session, CancellationToken ct)
    {
        var buffer = new byte[16384];
        using var ms = new MemoryStream();

        while (!ct.IsCancellationRequested && session.Socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await session.Socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                try
                {
                    await session.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Bye", ct).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore close errors.
                }
                break;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            ms.Write(buffer, 0, result.Count);
            if (ms.Length > 2 * 1024 * 1024)
            {
                break;
            }
            if (!result.EndOfMessage)
            {
                continue;
            }

            var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            ms.SetLength(0);

            await HandleIncomingTextAsync(session, text, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleIncomingTextAsync(ClientSession session, string text, CancellationToken ct)
    {
        var trimmed = text.Trim();
        if (string.Equals(trimmed, "ping", StringComparison.OrdinalIgnoreCase))
        {
            await SendPongAsync(session, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.TryGetProperty("event", out var evtEl) &&
                string.Equals(evtEl.GetString(), "ping", StringComparison.OrdinalIgnoreCase))
            {
                await SendPongAsync(session, ct).ConfigureAwait(false);
                return;
            }

            if (root.TryGetProperty("method", out var methodEl))
            {
                var method = methodEl.GetString() ?? string.Empty;
                var id = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
                if (string.Equals(method, "ping", StringComparison.OrdinalIgnoreCase))
                {
                    await SendPongAsync(session, ct).ConfigureAwait(false);
                    return;
                }

                var req = JsonSerializer.Deserialize<JsonRpcRequest>(trimmed, JsonRpcCodec.Options);
                if (req is null)
                {
                    return;
                }

                try
                {
                    var resultObj = OnRpcRequestAsync is not null
                        ? await OnRpcRequestAsync(req, ct).ConfigureAwait(false)
                        : throw new AtcRpcException(AtcErrorCodes.MethodNotFound, $"Unknown RPC method '{method}'.");
                    var respBytes = JsonRpcCodec.EncodeSuccessResponse(req.Id, resultObj);
                    await SendFrameSafeAsync(session, respBytes[..^1], ct).ConfigureAwait(false);
                }
                catch (AtcRpcException rpcEx)
                {
                    var errBytes = JsonRpcCodec.EncodeErrorResponse(req.Id, rpcEx.Code, rpcEx.Message, rpcEx.ErrorData);
                    await SendFrameSafeAsync(session, errBytes[..^1], ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var errBytes = JsonRpcCodec.EncodeErrorResponse(req.Id, AtcErrorCodes.InternalError, ex.Message);
                    await SendFrameSafeAsync(session, errBytes[..^1], ct).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Ignore malformed client text frames safely.
        }
    }

    private async Task SendPongAsync(ClientSession session, CancellationToken ct)
    {
        var pong = JsonSerializer.Serialize(new
        {
            @event = "pong",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        }, JsonRpcCodec.Options);
        await SendFrameSafeAsync(session, Encoding.UTF8.GetBytes(pong), ct).ConfigureAwait(false);
    }

    private async Task SendFrameSafeAsync(ClientSession session, byte[] utf8Payload, CancellationToken ct)
    {
        if (session.Socket.State != WebSocketState.Open)
        {
            return;
        }
        await session.SendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.Socket.State == WebSocketState.Open)
            {
                await session.Socket.SendAsync(utf8Payload, WebSocketMessageType.Text, endOfMessage: true, ct)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            if (_clients.TryRemove(session.Id, out _))
            {
                NotifyClientCountChanged();
            }
        }
        finally
        {
            session.SendLock.Release();
        }
    }

    private bool IsAuthorized(string? suppliedToken, IPAddress? remoteIp)
    {
        if (_options.AllowLoopbackWithoutToken &&
            remoteIp is not null &&
            IPAddress.IsLoopback(remoteIp) &&
            string.IsNullOrEmpty(suppliedToken))
        {
            return true;
        }

        if (string.IsNullOrEmpty(suppliedToken) || string.IsNullOrEmpty(_options.Token))
        {
            return false;
        }

        var suppliedBytes = Encoding.UTF8.GetBytes(suppliedToken);
        var expectedBytes = Encoding.UTF8.GetBytes(_options.Token);
        return CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
    }

    private static string? ExtractToken(
        Dictionary<string, string> headers,
        Dictionary<string, string> query)
    {
        if (headers.TryGetValue("Authorization", out var auth) &&
            auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return auth[7..].Trim();
        }
        if (headers.TryGetValue("X-ATC-Token", out var headerToken) &&
            !string.IsNullOrWhiteSpace(headerToken))
        {
            return headerToken.Trim();
        }
        if (query.TryGetValue("token", out var qToken) &&
            !string.IsNullOrWhiteSpace(qToken))
        {
            return qToken.Trim();
        }
        return null;
    }

    private static Dictionary<string, string> ParseQueryString(string rawTarget)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var qIndex = rawTarget.IndexOf('?');
        if (qIndex < 0 || qIndex >= rawTarget.Length - 1)
        {
            return result;
        }
        var q = rawTarget[(qIndex + 1)..];
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0)
            {
                var k = WebUtility.UrlDecode(part[..eq]);
                var v = WebUtility.UrlDecode(part[(eq + 1)..]);
                result[k] = v;
            }
        }
        return result;
    }

    private static string ComputeWebSocketAcceptKey(string secWebSocketKey)
    {
        var concat = secWebSocketKey.Trim() + WsMagicGuid;
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(concat));
        return Convert.ToBase64String(hash);
    }

    private static async Task<string> ReadHttpUpgradeHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        var buf = new byte[1];
        var acc = new List<byte>(512);
        while (acc.Count < 16384)
        {
            var read = await stream.ReadAsync(buf, timeoutCts.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            acc.Add(buf[0]);
            var n = acc.Count;
            if (n >= 4 &&
                acc[n - 4] == '\r' && acc[n - 3] == '\n' &&
                acc[n - 2] == '\r' && acc[n - 1] == '\n')
            {
                break;
            }
        }
        return Encoding.ASCII.GetString(acc.ToArray());
    }

    private async Task HandleHttpRestRequestAsync(
        NetworkStream stream,
        string method,
        string rawTarget,
        Dictionary<string, string> query,
        Dictionary<string, string> headers,
        IPAddress? remoteIp,
        bool isAuthorized,
        CancellationToken ct)
    {
        if (method == "OPTIONS")
        {
            var preflight = "HTTP/1.1 204 No Content\r\n" +
                            "Access-Control-Allow-Origin: *\r\n" +
                            "Access-Control-Allow-Methods: GET, POST, PUT, DELETE, OPTIONS\r\n" +
                            "Access-Control-Allow-Headers: Authorization, Content-Type, X-ATC-Token\r\n" +
                            "Connection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(preflight);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return;
        }

        int qIdx = rawTarget.IndexOf('?');
        string path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;

        string bodyText = string.Empty;
        if (headers.TryGetValue("Content-Length", out var clRaw) &&
            int.TryParse(clRaw, out var clLen) && clLen > 0)
        {
            if (clLen > 2 * 1024 * 1024)
            {
                await WriteHttpJsonAsync(stream, HttpGatewayResponse.Error(413, "Payload Too Large", "Body exceeds 2MB."), ct)
                    .ConfigureAwait(false);
                return;
            }
            var bodyBuf = new byte[clLen];
            int offset = 0;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            while (offset < clLen)
            {
                int n = await stream.ReadAsync(bodyBuf.AsMemory(offset, clLen - offset), timeoutCts.Token)
                    .ConfigureAwait(false);
                if (n <= 0) break;
                offset += n;
            }
            bodyText = Encoding.UTF8.GetString(bodyBuf, 0, offset);
        }

        if (!path.TrimEnd('/').Equals("/health", StringComparison.OrdinalIgnoreCase) && !isAuthorized)
        {
            await WriteHttpJsonAsync(stream, HttpGatewayResponse.Error(401, "Unauthorized", "Valid gateway token required."), ct)
                .ConfigureAwait(false);
            return;
        }

        var resp = OnHttpRequestAsync is not null
            ? await OnHttpRequestAsync(new HttpGatewayRequest(method, path, query, headers, bodyText, remoteIp), ct).ConfigureAwait(false)
            : HttpGatewayResponse.NotFound("HTTP REST handler not configured.");
        await WriteHttpJsonAsync(stream, resp, ct).ConfigureAwait(false);
    }

    private static async Task WriteHttpJsonAsync(NetworkStream stream, HttpGatewayResponse resp, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(resp.BodyJson);
        var head = $"HTTP/1.1 {resp.StatusCode} {resp.ReasonPhrase}\r\n" +
                   $"Content-Type: application/json; charset=utf-8\r\n" +
                   $"Access-Control-Allow-Origin: *\r\n" +
                   $"Content-Length: {bodyBytes.Length}\r\n" +
                   $"Connection: close\r\n\r\n";
        var headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteHttpErrorAsync(NetworkStream stream, int code, string reason, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(reason);
        var resp = $"HTTP/1.1 {code} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{reason}";
        var bytes = Encoding.UTF8.GetBytes(resp);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private void NotifyClientCountChanged()
    {
        try
        {
            ClientCountChanged?.Invoke(_clients.Count);
        }
        catch
        {
            // Never let subscriber exceptions disrupt gateway IO.
        }
    }

    public async Task StopAsync()
    {
        bool hadListener = _listener is not null;
        _cts?.Cancel();
        _listener?.Stop();
        _listener = null;
        ActualPort = 0;

        bool removedAny = false;
        foreach (var kv in _clients)
        {
            if (_clients.TryRemove(kv.Key, out var session))
            {
                removedAny = true;
                try
                {
                    if (session.Socket.State == WebSocketState.Open)
                    {
                        await session.Socket.CloseAsync(
                            WebSocketCloseStatus.NormalClosure, "Server shutting down", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    session.Socket.Dispose();
                }
                catch
                {
                    // Ignore teardown errors.
                }
            }
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout.
            }
        }
        _cts?.Dispose();
        _cts = null;
        _acceptLoop = null;

        if (removedAny)
        {
            NotifyClientCountChanged();
        }
        if (hadListener)
        {
            StateChanged?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        await StopAsync().ConfigureAwait(false);
    }
}
