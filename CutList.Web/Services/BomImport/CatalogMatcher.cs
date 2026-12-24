using CutList.Web.Data.Entities;

namespace CutList.Web.Services.BomImport;

/// <summary>Finds the catalog materials that have exactly the shape, metal and size a cut describes.</summary>
public static class CatalogMatcher
{
    // Covers a gauge written as 0.12 in one place and 0.1196 in the other, but not 1/8 for 11 gauge.
    private const decimal Tolerance = 0.0005m;

    public static List<Material> Find(IEnumerable<Material> catalog, CutDescription cut, BomMetal metal)
    {
        if (IsColdRolledBar(cut, metal)) return [];
        return catalog.Where(m => m.IsActive && m.Shape == cut.Shape && m.Type == metal.Type
            && !NamesAnotherMetal(m) && HasSize(m, cut)).ToList();
    }

    /// <summary>
    /// The catalog has no way to mark cold-rolled bar, so it must not be taken for hot-rolled. For other
    /// shapes the words only name a SolidWorks material, because the stock comes one way.
    /// </summary>
    public static bool IsColdRolledBar(CutDescription cut, BomMetal metal) => metal.IsColdRolled
        && (cut.Shape is MaterialShape.RoundBar or MaterialShape.SquareBar or MaterialShape.FlatBar);

    /// <summary>Some older entries are typed as steel but named as stainless.</summary>
    private static bool NamesAnotherMetal(Material material) =>
        material.Type != MaterialType.Stainless && material.Size.Contains("stainless", StringComparison.OrdinalIgnoreCase);

    private static bool HasSize(Material material, CutDescription cut)
    {
        // Channel weights and rebar numbers are only in the catalog name.
        if (cut.Shape == MaterialShape.Channel) return IsChannel(material, cut);
        if (cut.RebarNumber != null) return material.Size.Equals($"#{cut.RebarNumber} rebar", StringComparison.OrdinalIgnoreCase);

        var sizes = cut.Sizes;
        return material.Dimensions switch
        {
            RoundBarDimensions d => Same(sizes, d.Diameter),
            SquareBarDimensions d => Same(sizes, d.Size) || Same(sizes, d.Size, d.Size),
            FlatBarDimensions d => Same(sizes, d.Width, d.Thickness) || Same(sizes, d.Thickness, d.Width),
            AngleDimensions d => SameSides(sizes, d.Leg1, d.Leg2, d.Thickness),
            RoundTubeDimensions d => Same(sizes, d.OuterDiameter, d.Wall),
            SquareTubeDimensions d => Same(sizes, d.Size, d.Wall) || Same(sizes, d.Size, d.Size, d.Wall),
            RectangularTubeDimensions d => SameSides(sizes, d.Width, d.Height, d.Wall),
            PipeDimensions d => Same(sizes, d.NominalSize) && cut.PipeSchedule != null && d.Schedule == cut.PipeSchedule,
            _ => false
        };
    }

    private static bool IsChannel(Material material, CutDescription cut) =>
        cut.Sizes.Count == 1 && cut.PoundsPerFoot != null &&
        (material.Size == FormattableString.Invariant($"C{cut.Sizes[0]:0.##} x {cut.PoundsPerFoot:0.##} lb/ft")
            || material.Size == FormattableString.Invariant($"MC{cut.Sizes[0]:0.##} x {cut.PoundsPerFoot:0.##} lb/ft"));

    private static bool SameSides(IReadOnlyList<decimal> sizes, decimal first, decimal second, decimal thickness) =>
        Same(sizes, first, second, thickness) || Same(sizes, second, first, thickness);

    private static bool Same(IReadOnlyList<decimal> sizes, params decimal[] expected) =>
        sizes.Count == expected.Length
        && sizes.Zip(expected).All(pair => pair.Second > 0 && Math.Abs(pair.First - pair.Second) <= Tolerance);
}
