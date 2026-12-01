namespace ATC.Core.Gateway;

/// <summary>
/// WebSocket gateway configuration.
/// Security boundary: designed for localhost (127.0.0.1) or trusted LAN (0.0.0.0);
/// direct WAN exposure must sit behind TLS / WireGuard / Tailscale / reverse proxy.
/// </summary>
public sealed class GatewaySecurityOptions
{
    public bool Enabled { get; set; } = true;
    public string BindAddress { get; set; } = "127.0.0.1"; // "127.0.0.1" or "0.0.0.0"
    public int Port { get; set; } = 17650;
    public bool AllowLoopbackWithoutToken { get; set; } = false;
    public string Token { get; set; } = string.Empty;
}
