namespace ATC.Sdk.Models;

public static class AtcErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public const int DeviceStandby = -32001;
    public const int DeviceOffline = -32002;
    public const int AdapterError = -32003;
    public const int TimeoutError = -32004;
    public const int DeviceDisconnected = -32005;
    public const int DependencyMissing = -32006;

    public const int WsUnauthorizedCloseCode = 4401;
}

public sealed class AtcRpcException : Exception
{
    public int Code { get; }

    public object? ErrorData { get; }

    public AtcRpcException(int code, string message, object? errorData = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        ErrorData = errorData;
    }
}
