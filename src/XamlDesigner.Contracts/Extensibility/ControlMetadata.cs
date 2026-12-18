using XamlDesigner.Contracts.Geometry;

namespace XamlDesigner.Contracts.Extensibility;

/// <summary>
/// Serializable metadata describing a control property for the Properties inspector.
/// </summary>
public sealed record PropertyMetadataModel
{
    public PropertyMetadataModel(
        string name,
        string typeName,
        string category = "Common",
        string? defaultValue = null,
        bool isReadOnly = false,
        string? description = null)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        TypeName = typeName ?? throw new ArgumentNullException(nameof(typeName));
        Category = category ?? throw new ArgumentNullException(nameof(category));
        DefaultValue = defaultValue;
        IsReadOnly = isReadOnly;
        Description = description;
    }

    public string Name { get; }

    public string TypeName { get; }

    public string Category { get; }

    public string? DefaultValue { get; }

    public bool IsReadOnly { get; }

    public string? Description { get; }
}

/// <summary>
/// Serializable Toolbox and design-surface metadata for a UI control.
/// </summary>
public sealed record ControlMetadata
{
    public ControlMetadata(
        string typeName,
        string displayName,
        string category,
        string xmlNamespace,
        string defaultXamlSnippet,
        bool isContainer = false,
        IReadOnlyList<PropertyMetadataModel>? properties = null)
    {
        TypeName = typeName ?? throw new ArgumentNullException(nameof(typeName));
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        Category = category ?? throw new ArgumentNullException(nameof(category));
        XmlNamespace = xmlNamespace ?? throw new ArgumentNullException(nameof(xmlNamespace));
        DefaultXamlSnippet = defaultXamlSnippet ?? throw new ArgumentNullException(nameof(defaultXamlSnippet));
        IsContainer = isContainer;
        Properties = properties ?? Array.Empty<PropertyMetadataModel>();
    }

    public string TypeName { get; }

    public string DisplayName { get; }

    public string Category { get; }

    public string XmlNamespace { get; }

    public string DefaultXamlSnippet { get; }

    public bool IsContainer { get; }

    public IReadOnlyList<PropertyMetadataModel> Properties { get; }
}

/// <summary>
/// Declarative vector adorner descriptor emitted by out-of-process toolkit plugins for the VS overlay.
/// </summary>
public sealed record AdornerDescriptor
{
    public AdornerDescriptor(
        string adornerId,
        string kind,
        string label,
        DesignRect bounds,
        string? commandName = null)
    {
        AdornerId = adornerId ?? throw new ArgumentNullException(nameof(adornerId));
        Kind = kind ?? throw new ArgumentNullException(nameof(kind));
        Label = label ?? throw new ArgumentNullException(nameof(label));
        Bounds = bounds;
        CommandName = commandName;
    }

    public string AdornerId { get; }

    public string Kind { get; }

    public string Label { get; }

    public DesignRect Bounds { get; }

    public string? CommandName { get; }
}
