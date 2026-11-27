using System.Net;
using System.Text.Json;
using ATC.Sdk.Ipc;

namespace ATC.Core.Gateway;

public sealed record HttpGatewayRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Headers,
    string BodyText,
    IPAddress? RemoteIp);

public sealed record HttpGatewayResponse(
    int StatusCode,
    string ReasonPhrase,
    string BodyJson)
{
    public static HttpGatewayResponse Ok(object? payload) =>
        Json(200, "OK", payload);

    public static HttpGatewayResponse BadRequest(string message) =>
        Json(400, "Bad Request", new { error = message, code = 400 });

    public static HttpGatewayResponse NotFound(string message) =>
        Json(404, "Not Found", new { error = message, code = 404 });

    public static HttpGatewayResponse Error(int statusCode, string reason, string message) =>
        Json(statusCode, reason, new { error = message, code = statusCode });

    public static HttpGatewayResponse Json(int statusCode, string reason, object? payload) =>
        new(statusCode, reason, JsonSerializer.Serialize(payload, JsonRpcCodec.Options));
}
