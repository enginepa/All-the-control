using System.Net;
using System.Text.Json;
using ATC.Sdk.Adapters;
using ATC.Sdk.Ipc;
using ATC.Sdk.Models;

namespace ATC.Core.Gateway;

/// <summary>
/// Handles local/LAN HTTP REST endpoints alongside the WebSocket gateway using identical Token auth.
/// Routes: /health, /api/v1/devices/*, /api/v1/instances/*, /api/v1/plugins/*.
/// </summary>
public static class HttpRestRouter
{
    public static async Task<HttpGatewayResponse> HandleAsync(
        AtcEngine engine,
        HttpGatewayRequest req,
        CancellationToken ct)
    {
        var method = req.Method.ToUpperInvariant();
        var path = req.Path.TrimEnd('/');
        if (string.IsNullOrEmpty(path)) path = "/";

        try
        {
            if (method == "GET" && path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                return HttpGatewayResponse.Ok(new
                {
                    status = "ok",
                    service = "all-the-control",
                    runtime = "dotnet8",
                    port = engine.Gateway.ActualPort,
                    wsClients = engine.Gateway.ClientCount,
                    devices = engine.Broker.GetAllDevices().Count,
                    instances = engine.Scheduler.ListInstances().Count,
                    plugins = engine.Catalog.Plugins.Count,
                });
            }

            if (path.Equals("/api/v1/devices", StringComparison.OrdinalIgnoreCase) && method == "GET")
            {
                var all = engine.Broker.GetAllDevices();
                return HttpGatewayResponse.Ok(new { count = all.Count, devices = all });
            }

            if (path.Equals("/api/v1/devices/refresh-all", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                var res = await engine.RefreshAllDevicesAsync(ct).ConfigureAwait(false);
                return HttpGatewayResponse.Ok(new { count = res.Count, results = res });
            }

            if (path.StartsWith("/api/v1/devices/", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleDeviceRouteAsync(engine, method, path["/api/v1/devices/".Length..], req, ct)
                    .ConfigureAwait(false);
            }

            if (path.Equals("/api/v1/instances", StringComparison.OrdinalIgnoreCase) && method == "GET")
            {
                var insts = engine.Scheduler.ListInstances();
                return HttpGatewayResponse.Ok(new { count = insts.Count, instances = insts });
            }

            if (path.StartsWith("/api/v1/instances/", StringComparison.OrdinalIgnoreCase))
            {
                return await HandleInstanceRouteAsync(engine, method, path["/api/v1/instances/".Length..], ct)
                    .ConfigureAwait(false);
            }

            if (path.Equals("/api/v1/plugins", StringComparison.OrdinalIgnoreCase) && method == "GET")
            {
                var plugins = engine.Catalog.Plugins.Values.Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.Version,
                    p.Runtime,
                    p.Arch,
                    p.RunMode,
                    deviceProfiles = p.DeviceProfiles.Values.Select(d => new { d.Id, d.Name, d.Description }).ToArray(),
                    uiWindows = p.UiWindows,
                }).ToArray();
                return HttpGatewayResponse.Ok(new
                {
                    count = plugins.Length,
                    plugins,
                    errors = engine.Catalog.PluginErrors,
                });
            }

            if (path.Equals("/api/v1/plugins/reload", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                await engine.ReloadPluginsAsync(ct).ConfigureAwait(false);
                return HttpGatewayResponse.Ok(new
                {
                    reloaded = true,
                    count = engine.Catalog.Plugins.Count,
                    plugins = engine.Catalog.Plugins.Keys.OrderBy(x => x).ToArray(),
                    errors = engine.Catalog.PluginErrors,
                });
            }

            return HttpGatewayResponse.NotFound($"Unknown REST endpoint: {method} {req.Path}");
        }
        catch (KeyNotFoundException ex)
        {
            return HttpGatewayResponse.NotFound(ex.Message);
        }
        catch (AtcRpcException rpcEx)
        {
            return HttpGatewayResponse.Error(400, "Bad Request", rpcEx.Message);
        }
        catch (JsonException jEx)
        {
            return HttpGatewayResponse.BadRequest($"Invalid JSON body: {jEx.Message}");
        }
        catch (Exception ex)
        {
            return HttpGatewayResponse.Error(500, "Internal Server Error", ex.Message);
        }
    }

    private static async Task<HttpGatewayResponse> HandleDeviceRouteAsync(
        AtcEngine engine,
        string method,
        string subPath,
        HttpGatewayRequest req,
        CancellationToken ct)
    {
        var segs = subPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0) return HttpGatewayResponse.NotFound("Device ID missing.");

        var devId = WebUtility.UrlDecode(segs[0]);
        if (segs.Length == 1)
        {
            if (method == "GET")
            {
                var dev = engine.Broker.GetDevice(devId);
                return dev is null ? HttpGatewayResponse.NotFound($"Device '{devId}' not found.") : HttpGatewayResponse.Ok(dev);
            }
            if (method == "DELETE")
            {
                bool ignore = req.Query.TryGetValue("ignore", out var igVal) &&
                              bool.TryParse(igVal, out var igParsed) && igParsed;
                bool deleted = await engine.Broker.DeleteDeviceAsync(devId, ignore, ct).ConfigureAwait(false);
                return deleted
                    ? HttpGatewayResponse.Ok(new { deleted = true, logicalDeviceId = devId, ignored = ignore })
                    : HttpGatewayResponse.NotFound($"Device '{devId}' not found.");
            }
            return HttpGatewayResponse.NotFound($"Unsupported method {method} on device.");
        }

        var action = segs[1].ToLowerInvariant();
        switch (action)
        {
            case "refresh" when method == "POST":
                return HttpGatewayResponse.Ok(await engine.RefreshDeviceAsync(devId, ct).ConfigureAwait(false));

            case "control" when method == "POST":
            {
                var cmd = JsonSerializer.Deserialize<ControlCommand>(
                              string.IsNullOrWhiteSpace(req.BodyText) ? "{}" : req.BodyText,
                              JsonRpcCodec.Options)
                          ?? throw new JsonException("ControlCommand required.");
                cmd.TargetDeviceId ??= devId;
                var result = await engine.Scheduler.SendControlAsync(devId, cmd, ct).ConfigureAwait(false);
                if (cmd.Capability.Equals("stateful_switch", StringComparison.OrdinalIgnoreCase) && cmd.Payload.Count > 0)
                {
                    engine.Broker.UpdateDeviceConfig(devId, cmd.Payload, merge: true);
                }
                return HttpGatewayResponse.Ok(result);
            }

            case "config" when method == "PUT":
            {
                if (engine.Broker.GetDevice(devId) is null)
                {
                    return HttpGatewayResponse.NotFound($"Device '{devId}' not found.");
                }
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.BodyText) ? "{}" : req.BodyText);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return HttpGatewayResponse.BadRequest("Config body must be a JSON object.");
                }
                var cfg = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    cfg[prop.Name] = AdapterValueHelpers.ConvertJsonElement(prop.Value);
                }
                bool merge = !req.Query.TryGetValue("merge", out var mVal) || !bool.TryParse(mVal, out var mParsed) || mParsed;
                engine.Broker.UpdateDeviceConfig(devId, cfg, merge);
                return HttpGatewayResponse.Ok(engine.Broker.GetDevice(devId));
            }

            case "disconnect" when method == "POST":
            {
                var dev = await engine.Broker.DisconnectDeviceAsync(devId, ct).ConfigureAwait(false);
                return dev is null ? HttpGatewayResponse.NotFound($"Device '{devId}' not found.") : HttpGatewayResponse.Ok(dev);
            }

            case "reconnect" when method == "POST":
            {
                var dev = await engine.Broker.ReconnectDeviceAsync(devId, ct).ConfigureAwait(false);
                return dev is null ? HttpGatewayResponse.NotFound($"Device '{devId}' not found.") : HttpGatewayResponse.Ok(dev);
            }

            case "preferred-transport" when method == "PUT":
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.BodyText) ? "{}" : req.BodyText);
                var prefStr = doc.RootElement.TryGetProperty("preferredTransport", out var pEl) ? pEl.GetString() : "Auto";
                var pref = Enum.TryParse<TransportPreference>(prefStr, true, out var parsed) ? parsed : TransportPreference.Auto;
                var dev = await engine.Broker.SetPreferredTransportAsync(devId, pref, ct).ConfigureAwait(false);
                return dev is null ? HttpGatewayResponse.NotFound($"Device '{devId}' not found.") : HttpGatewayResponse.Ok(dev);
            }

            default:
                return HttpGatewayResponse.NotFound($"Unknown device route: {method} /api/v1/devices/{subPath}");
        }
    }

    private static async Task<HttpGatewayResponse> HandleInstanceRouteAsync(
        AtcEngine engine,
        string method,
        string subPath,
        CancellationToken ct)
    {
        var segs = subPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length != 2 || method != "POST")
        {
            return HttpGatewayResponse.NotFound($"Unknown instance route: {method} /api/v1/instances/{subPath}");
        }

        var instId = WebUtility.UrlDecode(segs[0]);
        var action = segs[1].ToLowerInvariant();
        return action switch
        {
            "start" => HttpGatewayResponse.Ok(await engine.Scheduler.StartInstanceAsync(instId, ct).ConfigureAwait(false)),
            "stop" => HttpGatewayResponse.Ok(await engine.Scheduler.StopInstanceAsync(instId, "http_rest", ct).ConfigureAwait(false)),
            "restart" => HttpGatewayResponse.Ok(await engine.Scheduler.RestartInstanceAsync(instId, ct).ConfigureAwait(false)),
            _ => HttpGatewayResponse.NotFound($"Unknown instance action '{action}'."),
        };
    }
}
