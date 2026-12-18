namespace XamlDesigner.Contracts.Geometry;

/// <summary>
/// Represents an immutable axis-aligned rectangle in logical or viewport design coordinates.
/// </summary>
public readonly record struct DesignRect(double X, double Y, double Width, double Height)
{
    public static DesignRect Empty => new(0, 0, 0, 0);

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool IsEmpty =>
        Width <= 0 ||
        Height <= 0 ||
        double.IsNaN(X) ||
        double.IsNaN(Y) ||
        double.IsNaN(Width) ||
        double.IsNaN(Height);

    public bool Contains(double x, double y)
    {
        if (IsEmpty || double.IsNaN(x) || double.IsNaN(y))
        {
            return false;
        }

        return x >= X && x <= X + Width && y >= Y && y <= Y + Height;
    }
}
