using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATC.Sdk.Ipc;

public static class RpcMethods
{
    public const string InstanceRegister = "instance.register";
    public const string InstanceHeartbeat = "instance.heartbeat";
    public const string InstanceStatusChanged = "instance.status_changed";
    public const string InstanceError = "instance.error";
    public const string InstancePing = "instance.ping";
    public const string InstanceShutdown = "instance.shutdown";

    public const string DeviceRefresh = "device.refresh";
    public const string DeviceRequestTelemetry = "device.request_telemetry";
    public const string DeviceSetControl = "device.set_control";
    public const string DevicePollStatus = "device.poll_status";
    public const string DeviceAttach = "device.attach";
    public const string DeviceDetach = "device.detach";
    public const string DeviceRenderNotify = "device.render_notify";
}

public sealed class JsonRpcError
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Data { get; set; }
}

public sealed class JsonRpcRequest
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; set; }

    [JsonPropertyName("method")]
    public string Method { get; set; } = string.Empty;

    [JsonPropertyName("params")]
    public JsonElement Params { get; set; }

    [JsonIgnore]
    public bool IsNotification => string.IsNullOrEmpty(Id);
}

public sealed class JsonRpcResponse
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Result { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonRpcError? Error { get; set; }
}

public static class JsonRpcCodec
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] EncodeRequest(string method, object? @params = null, string? id = null)
    {
        var paramsEl = @params is null
            ? JsonSerializer.SerializeToElement(new { }, Options)
            : JsonSerializer.SerializeToElement(@params, Options);

        var req = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = id,
            Method = method,
            Params = paramsEl,
        };
        var json = JsonSerializer.Serialize(req, Options) + "\n";
        return Encoding.UTF8.GetBytes(json);
    }

    public static byte[] EncodeNotification(string method, object? @params = null) =>
        EncodeRequest(method, @params, id: null);

    public static byte[] EncodeSuccessResponse(string? id, object? result)
    {
        var resEl = JsonSerializer.SerializeToElement(result ?? new { ok = true }, Options);
        var resp = new JsonRpcResponse
        {
            JsonRpc = "2.0",
            Id = id,
            Result = resEl,
        };
        var json = JsonSerializer.Serialize(resp, Options) + "\n";
        return Encoding.UTF8.GetBytes(json);
    }

    public static byte[] EncodeErrorResponse(string? id, int code, string message, object? data = null)
    {
        var resp = new JsonRpcResponse
        {
            JsonRpc = "2.0",
            Id = id,
            Error = new JsonRpcError
            {
                Code = code,
                Message = message,
                Data = data,
            },
        };
        var json = JsonSerializer.Serialize(resp, Options) + "\n";
        return Encoding.UTF8.GetBytes(json);
    }

    public static object DecodeLine(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (!root.TryGetProperty("jsonrpc", out var ver) || ver.GetString() != "2.0")
        {
            throw new InvalidDataException("Invalid JSON-RPC 2.0 envelope.");
        }

        if (root.TryGetProperty("method", out _))
        {
            return JsonSerializer.Deserialize<JsonRpcRequest>(line, Options)
                ?? throw new InvalidDataException("Failed to deserialize JSON-RPC request.");
        }

        if (root.TryGetProperty("result", out _) || root.TryGetProperty("error", out _))
        {
            return JsonSerializer.Deserialize<JsonRpcResponse>(line, Options)
                ?? throw new InvalidDataException("Failed to deserialize JSON-RPC response.");
        }

        throw new InvalidDataException("JSON-RPC message must contain method, result, or error.");
    }
}
