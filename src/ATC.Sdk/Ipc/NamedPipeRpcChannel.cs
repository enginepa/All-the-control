using System.Collections.Concurrent;
using System.Text;
using ATC.Sdk.Models;

namespace ATC.Sdk.Ipc;

/// <summary>
/// Full-duplex newline-delimited JSON-RPC 2.0 channel over a connected Windows Named Pipe stream.
/// </summary>
public sealed class NamedPipeRpcChannel : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonRpcResponse>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _readLoopTask;
    private int _disposed;

    public Func<JsonRpcRequest, Task<object?>>? OnRequestAsync { get; set; }
    public Func<JsonRpcRequest, Task>? OnNotificationAsync { get; set; }
    public event Action<Exception?>? Disconnected;

    public NamedPipeRpcChannel(Stream connectedStream)
    {
        _stream = connectedStream;
    }

    public void Start()
    {
        if (_readLoopTask is not null)
        {
            return;
        }
        _readLoopTask = Task.Run(() => ReadLoopAsync(_cts.Token));
    }

    public async Task<JsonRpcResponse> SendRequestAsync(
        string method,
        object? @params = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[reqId] = tcs;

        try
        {
            var bytes = JsonRpcCodec.EncodeRequest(method, @params, reqId);
            await WriteBytesAsync(bytes, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
            using var reg = timeoutCts.Token.Register(() =>
                tcs.TrySetException(new AtcRpcException(
                    AtcErrorCodes.TimeoutError,
                    $"NamedPipe RPC '{method}' timed out or was cancelled.")));

            var resp = await tcs.Task.ConfigureAwait(false);
            if (resp.Error is not null)
            {
                throw new AtcRpcException(resp.Error.Code, resp.Error.Message, resp.Error.Data);
            }
            return resp;
        }
        finally
        {
            _pending.TryRemove(reqId, out _);
        }
    }

    public Task SendNotificationAsync(string method, object? @params = null, CancellationToken ct = default)
    {
        var bytes = JsonRpcCodec.EncodeNotification(method, @params);
        return WriteBytesAsync(bytes, ct);
    }

    private async Task WriteBytesAsync(byte[] payload, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(payload, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        Exception? exitError = null;
        try
        {
            using var reader = new StreamReader(_stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 16384, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                object decoded;
                try
                {
                    decoded = JsonRpcCodec.DecodeLine(line);
                }
                catch
                {
                    continue;
                }

                if (decoded is JsonRpcResponse resp)
                {
                    if (!string.IsNullOrEmpty(resp.Id) && _pending.TryRemove(resp.Id, out var tcs))
                    {
                        tcs.TrySetResult(resp);
                    }
                    continue;
                }

                if (decoded is JsonRpcRequest req)
                {
                    _ = Task.Run(() => HandleIncomingRequestAsync(req), ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            exitError = ex;
        }
        finally
        {
            foreach (var kv in _pending)
            {
                if (_pending.TryRemove(kv.Key, out var tcs))
                {
                    tcs.TrySetException(new IOException("NamedPipe channel disconnected.", exitError));
                }
            }
            Disconnected?.Invoke(exitError);
        }
    }

    private async Task HandleIncomingRequestAsync(JsonRpcRequest req)
    {
        if (req.IsNotification)
        {
            if (OnNotificationAsync is not null)
            {
                try
                {
                    await OnNotificationAsync(req).ConfigureAwait(false);
                }
                catch
                {
                    // Swallow notification handler errors to keep pipe loop alive.
                }
            }
            return;
        }

        try
        {
            if (OnRequestAsync is null)
            {
                var notFound = JsonRpcCodec.EncodeErrorResponse(
                    req.Id, AtcErrorCodes.MethodNotFound, $"No handler for method '{req.Method}'.");
                await WriteBytesAsync(notFound, _cts.Token).ConfigureAwait(false);
                return;
            }

            var result = await OnRequestAsync(req).ConfigureAwait(false);
            var ok = JsonRpcCodec.EncodeSuccessResponse(req.Id, result);
            await WriteBytesAsync(ok, _cts.Token).ConfigureAwait(false);
        }
        catch (AtcRpcException rpcEx)
        {
            var err = JsonRpcCodec.EncodeErrorResponse(req.Id, rpcEx.Code, rpcEx.Message, rpcEx.ErrorData);
            await SafeWriteErrorAsync(err).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var err = JsonRpcCodec.EncodeErrorResponse(req.Id, AtcErrorCodes.AdapterError, ex.Message);
            await SafeWriteErrorAsync(err).ConfigureAwait(false);
        }
    }

    private async Task SafeWriteErrorAsync(byte[] bytes)
    {
        try
        {
            await WriteBytesAsync(bytes, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Ignore write errors during disconnect.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        if (_readLoopTask is not null)
        {
            try
            {
                await _readLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout/cancellation on shutdown.
            }
        }
        await _stream.DisposeAsync().ConfigureAwait(false);
        _writeLock.Dispose();
        _cts.Dispose();
    }
}
