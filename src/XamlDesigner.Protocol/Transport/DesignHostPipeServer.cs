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
    private readonly object _syncLock = new();
    private JsonRpc? _rpc;
    private int _started;
    private int _disposed;
    private bool _disposeCancelled;
    private bool _runExited;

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
        CancellationTokenSource linkedCts;
        lock (_syncLock)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(DesignHostPipeServer));
            }

            if (_started != 0)
            {
                throw new InvalidOperationException("DesignHostPipeServer.RunAsync can only be called once per server instance.");
            }

            _started = 1;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        }

        JsonRpc? rpc = null;
        try
        {
            await _pipeStream.WaitForConnectionAsync(linkedCts.Token).ConfigureAwait(false);

            var formatter = new JsonMessageFormatter();
            var handler = new HeaderDelimitedMessageHandler(_pipeStream, _pipeStream, formatter);
            rpc = new JsonRpc(handler);
            rpc.AddLocalRpcTarget(typeof(IDesignHostRpc), _target, options: null);

            bool alreadyDisposed;
            lock (_syncLock)
            {
                alreadyDisposed = _disposed != 0;
                if (!alreadyDisposed)
                {
                    _rpc = rpc;
                }
            }

            if (alreadyDisposed)
            {
                return;
            }

            rpc.StartListening();

            await rpc.Completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 && !ct.IsCancellationRequested)
        {
            // Expected during server disposal while awaiting client connection.
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            // Expected when the pipe stream is disposed to stop the server.
        }
        catch (IOException) when (Volatile.Read(ref _disposed) != 0)
        {
            // Expected when the pipe is closed during shutdown.
        }
        finally
        {
            bool disposeCtsNow;
            lock (_syncLock)
            {
                _rpc = null;
                _runExited = true;
                disposeCtsNow = _disposeCancelled;
            }

            rpc?.Dispose();
            linkedCts.Dispose();
            if (disposeCtsNow)
            {
                _disposeCts.Dispose();
            }
        }
    }

    public void Dispose()
    {
        JsonRpc? rpcToDispose;
        lock (_syncLock)
        {
            if (_disposed != 0)
            {
                return;
            }

            _disposed = 1;
            rpcToDispose = _rpc;
            _rpc = null;
        }

        _disposeCts.Cancel();
        rpcToDispose?.Dispose();
        _pipeStream.Dispose();

        bool disposeCtsNow;
        lock (_syncLock)
        {
            _disposeCancelled = true;
            disposeCtsNow = _started == 0 || _runExited;
        }

        if (disposeCtsNow)
        {
            _disposeCts.Dispose();
        }
    }
}
