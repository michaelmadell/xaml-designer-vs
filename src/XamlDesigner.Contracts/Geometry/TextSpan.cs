namespace XamlDesigner.Contracts.Geometry;

/// <summary>
/// Represents an immutable half-open character span [Start, End) in a XAML source document.
/// </summary>
public readonly record struct TextSpan
{
    public TextSpan(int start, int length)
    {
        if (start < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "Start must be non-negative.");
        }

        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "Length must be non-negative.");
        }

        Start = start;
        Length = length;
    }

    public int Start { get; }

    public int Length { get; }

    public int End => Start + Length;
}
