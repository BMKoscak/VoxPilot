namespace VoxPilot.Core;

/// <summary>Rectangle in physical screen pixels.</summary>
public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public int CenterX => Left + Width / 2;
    public int CenterY => Top + Height / 2;
}

public enum PillEdge { Top, Bottom }

/// <summary>
/// Where the pill sits: an edge of the screen and a position along it from 0 (left) to 1 (right). Stored relative to
/// the screen, so it stays on screen when a laptop is docked, undocked, rotated or its scaling changes.
/// </summary>
public readonly record struct PillAnchor(PillEdge Edge, double Along)
{
    public static readonly PillAnchor Default = new(PillEdge.Top, 0.5);

    private const int MarginDip = 10;

    /// <summary>Top-left of the pill window for this anchor, in physical pixels.</summary>
    public (int X, int Y) Place(PixelRect workArea, int widthPx, int heightPx, double scale)
    {
        int margin = (int)Math.Round(MarginDip * scale);
        double along = double.IsFinite(Along) ? Math.Clamp(Along, 0, 1) : 0.5;
        int room = Math.Max(0, workArea.Width - widthPx);
        int x = workArea.Left + (int)Math.Round(room * along);
        int y = Edge == PillEdge.Top ? workArea.Top + margin : workArea.Bottom - heightPx - margin;
        return (x, Math.Max(workArea.Top, y));
    }

    /// <summary>The anchor nearest to where the user dropped the pill. Snaps to left, centre and right.</summary>
    public static PillAnchor FromDrop(PixelRect workArea, PixelRect pill)
    {
        double room = Math.Max(1, workArea.Width - pill.Width);
        double along = Math.Clamp((pill.Left - workArea.Left) / room, 0, 1);
        foreach (double snap in new[] { 0.0, 0.5, 1.0 })
            if (Math.Abs(along - snap) < 0.06) along = snap;
        var edge = pill.CenterY > workArea.CenterY ? PillEdge.Bottom : PillEdge.Top;
        return new PillAnchor(edge, Math.Round(along, 3));
    }
}
