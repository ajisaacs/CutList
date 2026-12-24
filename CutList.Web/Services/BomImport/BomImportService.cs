using System.Globalization;
using System.Text.RegularExpressions;
using CutList.Web.Data.Entities;

namespace CutList.Web.Services.BomImport;

/// <summary>Reads a BOM workbook into rows for review. It never writes to the database.</summary>
public sealed partial class BomImportService(MaterialService materials)
{
    public async Task<BomPreview> PreviewAsync(string fileName, byte[] workbook)
    {
        var sheets = BomWorkbookReader.Read(workbook);
        var catalog = await materials.GetAllAsync();
        return new BomPreview(DrawingNumberFrom(fileName), sheets.Select(sheet => new BomSheetPreview(
            sheet.Name, sheet.Rows.Select(row => PreviewRow(row, catalog)).ToList(), sheet.Problem)).ToList());
    }

    /// <summary>The file name without its extension and the word BOM, which the operator can change.</summary>
    private static string DrawingNumberFrom(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/').Split('/')[^1]);
        return Spaces().Replace(BomWord().Replace(name, " "), " ").Trim();
    }

    private static BomPreviewRow PreviewRow(BomSourceRow source, List<Material> catalog)
    {
        var cut = CutDescription.Parse(source.Description);
        var row = new BomPreviewRow
        {
            RowNumber = source.RowNumber,
            Name = NameOf(source),
            SourceItem = source.Item.Length > 0 ? source.Item : null,
            SourceFile = source.File.Length > 0 ? source.File : null,
            Description = source.Description,
            QuantityText = source.Quantity,
            Quantity = ParseQuantity(source.Quantity),
            LengthInches = cut.LengthInches,
            Shape = cut.Shape,
            Status = BomRowStatus.NotACut
        };
        if (cut.Shape == null) return row;

        var match = MatchMaterial(cut, source.Material, catalog);
        row = row with
        {
            Include = source.Quantity != "0",
            StockKey = $"{cut.StockKey}|{CutDescription.FindMetal(source.Material)}",
            MaterialId = match.MaterialId,
            SuggestedMaterialId = match.SuggestedId
        };
        var quantityProblem = row.Quantity == null ? $"The quantity is \"{source.Quantity}\"." : null;
        var problems = new[] { quantityProblem, cut.LengthProblem, match.Problem }.OfType<string>().ToList();
        return row with
        {
            Status = quantityProblem != null ? BomRowStatus.NeedsQuantity
                : cut.LengthProblem != null ? BomRowStatus.NeedsLength
                : match.Problem != null ? BomRowStatus.NeedsMaterial
                : BomRowStatus.Ready,
            Note = problems.Count > 0 ? string.Join(' ', problems) : null
        };
    }

    private static string NameOf(BomSourceRow source) =>
        source.Part.Length > 0 ? source.Part
        : source.File.Length > 0 ? source.File
        : source.Item.Length > 0 ? $"Item {source.Item}"
        : $"Row {source.RowNumber}";

    private static int? ParseQuantity(string text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
        && value is > 0 and <= int.MaxValue && value == decimal.Truncate(value)
            ? (int)value
            : null;

    private sealed record MaterialMatch(int? MaterialId, int? SuggestedId, string? Problem);

    private static MaterialMatch MatchMaterial(CutDescription cut, string materialText, List<Material> catalog)
    {
        var listed = CutDescription.FindMetal(materialText);
        var metal = MoreSpecific(cut.Metal, listed) ?? new BomMetal(MaterialType.Steel);
        var assumption = cut.Metal == null && listed == null ? "The metal is not written."
            : cut.Metal != null && listed != null && cut.Metal.Type != listed.Type
                ? $"The description says {cut.Metal.Type}, but the Material column says {materialText}."
                : null;

        var found = CatalogMatcher.Find(catalog, cut, metal);
        if (found.Count != 1)
        {
            var metalName = CatalogMatcher.IsColdRolledBar(cut, metal) ? "cold-rolled steel" : metal.Type.ToString().ToLowerInvariant();
            var result = found.Count == 0 ? $"No {metalName} size in the catalog matches." : $"{found.Count} catalog sizes match.";
            return new MaterialMatch(null, null, assumption == null ? result : $"{assumption} {result}");
        }

        return assumption == null
            ? new MaterialMatch(found[0].Id, null, null)
            : new MaterialMatch(null, found[0].Id, assumption);
    }

    /// <summary>The description wins, except that either source can say the steel is cold-rolled.</summary>
    private static BomMetal? MoreSpecific(BomMetal? described, BomMetal? listed) =>
        described == null || (described.Type == listed?.Type && listed.IsColdRolled) ? listed : described;

    [GeneratedRegex(@"\bBOM\b", RegexOptions.IgnoreCase)]
    private static partial Regex BomWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
