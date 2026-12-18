using System.Diagnostics;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.Protocol.Transport;

namespace XamlDesigner.Core.Session;

/// <summary>
/// Represents a running out-of-process framework design host and its JSON-RPC client channel.
/// </summary>
public interface IDesignHostProcess : IAsyncDisposable
{
    IDesignHostRpc Rpc { get; }

    bool HasExited { get; }

    event EventHandler? Exited;
}

/// <summary>
/// Launches an out-of-process design host from a framework provider's launch specification and connects over Named Pipes.
/// </summary>
public interface IDesignHostProcessLauncher
{
    Task<IDesignHostProcess> LaunchAsync(HostLaunchSpec spec, string pipeName, CancellationToken ct);
}

/// <summary>
/// Default <see cref="IDesignHostProcessLauncher"/> implementation that spawns an OS process and connects via <see cref="DesignHostPipeClient"/>.
/// </summary>
public sealed class ProcessDesignHostLauncher : IDesignHostProcessLauncher
{
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly TimeSpan _connectTimeout;

    public ProcessDesignHostLauncher(TimeSpan? connectTimeout = null)
    {
        var timeout = connectTimeout ?? DefaultConnectTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout), timeout, "Connect timeout must be positive.");
        }

        _connectTimeout = timeout;
    }

    public async Task<IDesignHostProcess> LaunchAsync(HostLaunchSpec spec, string pipeName, CancellationToken ct)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        ct.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = spec.ExecutablePath,
            Arguments = spec.Arguments,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        using var earlyExitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void OnEarlyExit(object? sender, EventArgs e)
        {
            try
            {
                earlyExitCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        process.Exited += OnEarlyExit;

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Failed to start design host process '{spec.ExecutablePath}'.");
            }

            if (process.HasExited)
            {
                throw new InvalidOperationException($"Design host process '{spec.ExecutablePath}' exited prematurely with code {process.ExitCode}.");
            }

            var pipeClient = await DesignHostPipeClient
                .ConnectAsync(pipeName, _connectTimeout, earlyExitCts.Token)
                .ConfigureAwait(false);

            process.Exited -= OnEarlyExit;
            return new OutOfProcessDesignHost(process, pipeClient);
        }
        catch
        {
            process.Exited -= OnEarlyExit;
            TerminateProcess(process);
            process.Dispose();
            throw;
        }
    }

    private static void TerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch
        {
            // Best-effort cleanup when process already exited or was never started.
        }
    }

    private sealed class OutOfProcessDesignHost : IDesignHostProcess
    {
        private readonly Process _process;
        private readonly DesignHostPipeClient _pipeClient;
        private bool _disposed;

        public OutOfProcessDesignHost(Process process, DesignHostPipeClient pipeClient)
        {
            _process = process;
            _pipeClient = pipeClient;
            _process.Exited += OnProcessExited;
        }

        public IDesignHostRpc Rpc => _pipeClient.Rpc;

        public bool HasExited
        {
            get
            {
                if (_disposed)
                {
                    return true;
                }

                try
                {
                    return _process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
        }

        public event EventHandler? Exited;

        public ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return default;
            }

            _disposed = true;
            _process.Exited -= OnProcessExited;
            _pipeClient.Dispose();

            try
            {
                if (!_process.HasExited)
                {
                    if (!_process.WaitForExit(500))
                    {
                        _process.Kill();
                    }
                }
            }
            catch
            {
                // Process may have exited concurrently.
            }
            finally
            {
                _process.Dispose();
            }

            return default;
        }

        private void OnProcessExited(object? sender, EventArgs e)
        {
            Exited?.Invoke(this, EventArgs.Empty);
        }
    }
}
