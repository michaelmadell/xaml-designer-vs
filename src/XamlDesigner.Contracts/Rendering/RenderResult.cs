namespace XamlDesigner.Contracts.Rendering;

/// <summary>
/// Severity level for XAML parse or design-host render diagnostics.
/// </summary>
public enum DiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>
/// Structured diagnostic produced by XAML parsing or out-of-process rendering.
/// </summary>
public sealed record DesignDiagnostic
{
    public DesignDiagnostic(DiagnosticSeverity severity, string message, int line, int column)
    {
        Severity = severity;
        Message = message ?? throw new ArgumentNullException(nameof(message));
        Line = line;
        Column = column;
    }

    public DiagnosticSeverity Severity { get; }

    public string Message { get; }

    public int Line { get; }

    public int Column { get; }
}

/// <summary>
/// Result of a design-host render pass including frame metadata, visual tree bounds, and diagnostics.
/// </summary>
public sealed record RenderResult
{
    public RenderResult(
        bool success,
        long frameSequence,
        int pixelWidth,
        int pixelHeight,
        double dpiScale,
        VisualNodeInfo? rootNode,
        IReadOnlyList<DesignDiagnostic>? diagnostics = null)
    {
        Success = success;
        FrameSequence = frameSequence;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        DpiScale = dpiScale;
        RootNode = rootNode;
        Diagnostics = diagnostics ?? Array.Empty<DesignDiagnostic>();
    }

    public bool Success { get; }

    public long FrameSequence { get; }

    public int PixelWidth { get; }

    public int PixelHeight { get; }

    public double DpiScale { get; }

    public VisualNodeInfo? RootNode { get; }

    public IReadOnlyList<DesignDiagnostic> Diagnostics { get; }

    public static RenderResult Failure(IReadOnlyList<DesignDiagnostic>? diagnostics = null) =>
        new(
            success: false,
            frameSequence: 0,
            pixelWidth: 0,
            pixelHeight: 0,
            dpiScale: 1.0,
            rootNode: null,
            diagnostics: diagnostics);
}
