using XamlDesigner.Protocol.Transport;

namespace XamlDesigner.WinUI3.DesignHost;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!TryParseArguments(args, out var options, out var errorMessage))
        {
            Console.Error.WriteLine(errorMessage);
            Console.Error.WriteLine("Usage: XamlDesigner.WinUI3.DesignHost --pipe <pipeName> --mmf <mmfName> [--project-dir <dir>] [--app-xaml <path>] [--pri <path>]");
            return 1;
        }

        using var shutdownCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        using var service = new WinUI3DesignHostService(
            defaultMmfName: options.MmfName,
            projectDirectory: options.ProjectDirectory,
            appXamlPath: options.AppXamlPath,
            priPath: options.PriPath,
            onShutdownRequested: () => shutdownCts.Cancel());

        using var server = new DesignHostPipeServer(options.PipeName, service);
        using var shutdownRegistration = shutdownCts.Token.Register(() =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(50).ConfigureAwait(false);
                server.Dispose();
            });
        });

        try
        {
            await server.RunAsync(shutdownCts.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (shutdownCts.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WinUI3.DesignHost fatal error: {ex}");
            return 2;
        }
    }

    internal static bool TryParseArguments(string[] args, out HostCliOptions options, out string errorMessage)
    {
        string? pipeName = null;
        string? mmfName = null;
        string? projectDir = null;
        string? appXamlPath = null;
        string? priPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!TryConsumeOption(args, ref i, arg, "--pipe", ref pipeName, out errorMessage) ||
                !TryConsumeOption(args, ref i, arg, "--mmf", ref mmfName, out errorMessage) ||
                !TryConsumeOption(args, ref i, arg, "--project-dir", ref projectDir, out errorMessage) ||
                !TryConsumeOption(args, ref i, arg, "--app-xaml", ref appXamlPath, out errorMessage) ||
                !TryConsumeOption(args, ref i, arg, "--pri", ref priPath, out errorMessage))
            {
                options = default;
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(pipeName))
        {
            options = default;
            errorMessage = "Missing required argument: --pipe <pipeName>.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(mmfName))
        {
            options = default;
            errorMessage = "Missing required argument: --mmf <mmfName>.";
            return false;
        }

        options = new HostCliOptions(pipeName!, mmfName!, projectDir, appXamlPath, priPath);
        errorMessage = string.Empty;
        return true;
    }

    private static bool TryConsumeOption(
        string[] args,
        ref int index,
        string currentArg,
        string optionName,
        ref string? destination,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!string.Equals(currentArg, optionName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            errorMessage = $"Option '{optionName}' requires a non-empty value.";
            return false;
        }

        destination = args[++index];
        return true;
    }

    internal readonly record struct HostCliOptions(
        string PipeName,
        string MmfName,
        string? ProjectDirectory,
        string? AppXamlPath,
        string? PriPath);
}
