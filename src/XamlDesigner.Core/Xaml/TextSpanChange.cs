using System.Text;
using XamlDesigner.Contracts.Geometry;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Represents a single surgical replacement over a character span in XAML source text.
/// </summary>
public readonly record struct TextSpanChange
{
    public TextSpanChange(TextSpan span, string replacement)
    {
        Span = span;
        Replacement = replacement ?? throw new ArgumentNullException(nameof(replacement));
    }

    public TextSpan Span { get; }

    public string Replacement { get; }
}

/// <summary>
/// Represents an ordered collection of non-overlapping surgical XAML text changes.
/// </summary>
public sealed record XamlEditResult
{
    public XamlEditResult(IReadOnlyList<TextSpanChange>? changes)
    {
        Changes = changes ?? Array.Empty<TextSpanChange>();
    }

    public IReadOnlyList<TextSpanChange> Changes { get; }

    /// <summary>
    /// Applies all recorded span replacements to <paramref name="original"/> without mutating untouched regions.
    /// </summary>
    public string Apply(string original)
    {
        if (original is null)
        {
            throw new ArgumentNullException(nameof(original));
        }

        if (Changes.Count == 0)
        {
            return original;
        }

        var ordered = new List<TextSpanChange>(Changes);
        ordered.Sort(static (a, b) =>
        {
            var startCompare = a.Span.Start.CompareTo(b.Span.Start);
            return startCompare != 0 ? startCompare : a.Span.Length.CompareTo(b.Span.Length);
        });

        var sb = new StringBuilder(original.Length);
        var cursor = 0;

        foreach (var change in ordered)
        {
            if (change.Span.End > original.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(Changes),
                    $"Change span [{change.Span.Start}, {change.Span.End}) exceeds input length {original.Length}.");
            }

            if (change.Span.Start < cursor)
            {
                throw new InvalidOperationException(
                    $"Change span [{change.Span.Start}, {change.Span.End}) overlaps a preceding change ending at {cursor}.");
            }

            if (change.Span.Start > cursor)
            {
                sb.Append(original, cursor, change.Span.Start - cursor);
            }

            sb.Append(change.Replacement);
            cursor = change.Span.End;
        }

        if (cursor < original.Length)
        {
            sb.Append(original, cursor, original.Length - cursor);
        }

        return sb.ToString();
    }
}
