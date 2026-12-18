using System.IO.Pipes;
using StreamJsonRpc;
using XamlDesigner.Protocol.Rpc;

namespace XamlDesigner.Protocol.Transport;

/// <summary>
/// Named Pipe JSON-RPC client connecting the IDE/coordinator process to an out-of-process design host.
/// </summary>
public sealed class DesignHostPipeClient : IAsyncDisposable, IDisposable
{
    private readonly NamedPipeClientStream _pipeStream;
    private readonly JsonRpc _jsonRpc;
    private bool _disposed;

    private DesignHostPipeClient(NamedPipeClientStream pipeStream, JsonRpc jsonRpc, IDesignHostRpc rpc)
    {
        _pipeStream = pipeStream;
        _jsonRpc = jsonRpc;
        Rpc = rpc;
    }

    public IDesignHostRpc Rpc { get; }

    public static async Task<DesignHostPipeClient> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        int timeoutMs;
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            timeoutMs = Timeout.Infinite;
        }
        else if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be non-negative and fit within 32-bit milliseconds.");
        }
        else
        {
            timeoutMs = (int)timeout.TotalMilliseconds;
        }

        var pipeStream = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            await pipeStream.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);

            var formatter = new JsonMessageFormatter();
            var handler = new HeaderDelimitedMessageHandler(pipeStream, pipeStream, formatter);
            var jsonRpc = new JsonRpc(handler);
            var rpc = jsonRpc.Attach<IDesignHostRpc>();
            jsonRpc.StartListening();

            return new DesignHostPipeClient(pipeStream, jsonRpc, rpc);
        }
        catch
        {
            pipeStream.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _jsonRpc.Dispose();
        _pipeStream.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
}
