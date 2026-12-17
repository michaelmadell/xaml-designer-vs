using System.IO.Pipes;
using StreamJsonRpc;
using XamlDesigner.Protocol.Rpc;

namespace XamlDesigner.Protocol.Transport;

/// <summary>
/// Out-of-process Named Pipe JSON-RPC server hosting an <see cref="IDesignHostRpc"/> implementation.
/// </summary>
public sealed class DesignHostPipeServer : IDisposable
{
    private readonly IDesignHostRpc _target;
    private readonly NamedPipeServerStream _pipeStream;
    private readonly CancellationTokenSource _disposeCts = new();
    private JsonRpc? _rpc;
    private int _started;
    private bool _disposed;

    public DesignHostPipeServer(string pipeName, IDesignHostRpc target)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        _target = target ?? throw new ArgumentNullException(nameof(target));
        _pipeStream = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DesignHostPipeServer));
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("DesignHostPipeServer.RunAsync can only be called once per server instance.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        try
        {
            await _pipeStream.WaitForConnectionAsync(linkedCts.Token).ConfigureAwait(false);

            var formatter = new JsonMessageFormatter();
            var handler = new HeaderDelimitedMessageHandler(_pipeStream, _pipeStream, formatter);
            var rpc = new JsonRpc(handler);
            rpc.AddLocalRpcTarget(typeof(IDesignHostRpc), _target, options: null);

            _rpc = rpc;
            rpc.StartListening();

            await rpc.Completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Expected during server disposal while awaiting client connection.
        }
        catch (ObjectDisposedException) when (_disposeCts.IsCancellationRequested)
        {
            // Expected when the pipe stream is disposed to stop the server.
        }
        catch (IOException) when (_disposeCts.IsCancellationRequested)
        {
            // Expected when the pipe is closed during shutdown.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        _rpc?.Dispose();
        _pipeStream.Dispose();
        _disposeCts.Dispose();
    }
}
