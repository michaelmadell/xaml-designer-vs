namespace XamlDesigner.Contracts.Extensibility;

/// <summary>
/// Process launch specification returned by a framework provider for its out-of-process DesignHost.
/// </summary>
public sealed record HostLaunchSpec
{
    public HostLaunchSpec(
        string executablePath,
        string arguments,
        string workingDirectory,
        bool isUnbuiltFallback)
    {
        ExecutablePath = executablePath ?? throw new ArgumentNullException(nameof(executablePath));
        Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
        WorkingDirectory = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));
        IsUnbuiltFallback = isUnbuiltFallback;
    }

    public string ExecutablePath { get; }

    public string Arguments { get; }

    public string WorkingDirectory { get; }

    public bool IsUnbuiltFallback { get; }
}
