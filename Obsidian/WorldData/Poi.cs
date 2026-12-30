namespace Obsidian.WorldData;

/// <summary>A point of interest as <see cref="PoiIndex"/> held it when it was read.</summary>
internal readonly record struct Poi(Vector Position, PoiType Type, int FreeTickets)
{
    /// <summary>Whether someone can still take one of its tickets.</summary>
    public bool HasSpace => this.FreeTickets > 0;

    /// <summary>Whether any of its tickets is taken. A type without tickets is never occupied.</summary>
    public bool IsOccupied => this.FreeTickets != this.Type.MaxTickets;

    /// <summary>Whether <paramref name="occupancy"/> accepts it.</summary>
    public bool Matches(PoiOccupancy occupancy) => occupancy switch
    {
        PoiOccupancy.HasSpace => this.HasSpace,
        PoiOccupancy.IsOccupied => this.IsOccupied,
        _ => true
    };
}

/// <summary>Which points of interest a query wants, by their tickets.</summary>
internal enum PoiOccupancy
{
    Any,
    HasSpace,
    IsOccupied
}
