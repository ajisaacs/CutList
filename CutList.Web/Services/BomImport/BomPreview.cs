using System.Text.Json.Serialization;
using CutList.Web.Data.Entities;

namespace CutList.Web.Services.BomImport;

/// <summary>What a BOM workbook was read as. Nothing here is saved; the operator reviews it first.</summary>
public sealed record BomPreview(string DrawingNumber, IReadOnlyList<BomSheetPreview> Sheets);

/// <param name="Problem">Why the sheet could not be read, or null.</param>
public sealed record BomSheetPreview(string Name, IReadOnlyList<BomPreviewRow> Rows, string? Problem = null);

[JsonConverter(typeof(JsonStringEnumConverter<BomRowStatus>))]
public enum BomRowStatus
{
    Ready,
    NeedsQuantity,
    NeedsLength,
    NeedsMaterial,
    NotACut
}

public sealed record BomPreviewRow
{
    public required int RowNumber { get; init; }
    public required string Name { get; init; }
    public string? SourceItem { get; init; }
    public string? SourceFile { get; init; }
    public string Description { get; init; } = string.Empty;
    public string QuantityText { get; init; } = string.Empty;
    public BomRowStatus Status { get; init; }

    /// <summary>What the operator has to settle, or null.</summary>
    public string? Note { get; init; }

    /// <summary>Whether review starts with the row selected. A cut with a problem is, so it cannot be missed.</summary>
    public bool Include { get; init; }

    public int? Quantity { get; init; }
    public decimal? LengthInches { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter<MaterialShape>))]
    public MaterialShape? Shape { get; init; }
    public int? MaterialId { get; init; }

    /// <summary>A likely material that rests on an assumption, so it must be confirmed.</summary>
    public int? SuggestedMaterialId { get; init; }

    /// <summary>Equal for rows cut from the same stock, whatever their length.</summary>
    public string? StockKey { get; init; }
}

/// <summary>The workbook cannot be read; the message is written for the operator.</summary>
public sealed class BomImportException(string message, Exception? inner = null) : Exception(message, inner);
