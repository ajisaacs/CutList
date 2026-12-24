using System.Globalization;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;

namespace CutList.Web.Services.BomImport;

public sealed record BomSourceSheet(string Name, IReadOnlyList<BomSourceRow> Rows, string? Problem = null);

public sealed record BomSourceRow(
    int RowNumber, string Item, string File, string Quantity, string Description, string Part, string Material);

/// <summary>
/// Reads the rows of an .xlsx BOM. Formulas and links are never followed; only stored values are used.
/// </summary>
public static class BomWorkbookReader
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public const int MaxRows = 5000;
    private const long MaxExpandedBytes = 100 * 1024 * 1024;
    private const int HeaderSearchRows = 10;

    // ExcelDataReader looks up Windows-1252, which .NET only has once this is registered.
    static BomWorkbookReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IReadOnlyList<BomSourceSheet> Read(byte[] workbook)
    {
        if (workbook.Length > MaxFileBytes)
            throw new BomImportException("The file is larger than 5 MB.");
        RequireSafeArchive(workbook);
        try
        {
            using var reader = ExcelReaderFactory.CreateOpenXmlReader(new MemoryStream(workbook));
            var sheets = new List<BomSourceSheet>();
            do
            {
                sheets.Add(ReadSheet(reader));
            } while (reader.NextResult());
            return sheets;
        }
        catch (Exception ex) when (ex is ExcelReaderException or InvalidDataException or System.Xml.XmlException
            or FormatException or NullReferenceException or KeyNotFoundException or ArgumentException)
        {
            throw NotAWorkbook(ex);
        }
    }

    /// <summary>Expands every entry within a budget, because the sizes a zip file declares can be false.</summary>
    private static void RequireSafeArchive(byte[] workbook)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(workbook), ZipArchiveMode.Read);
            if (archive.GetEntry("[Content_Types].xml") == null) throw NotAWorkbook();
            var remaining = MaxExpandedBytes;
            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                using var content = entry.Open();
                int read;
                while ((read = content.Read(buffer)) > 0)
                {
                    remaining -= read;
                    if (remaining < 0) throw new BomImportException("The workbook is too large to read.");
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw NotAWorkbook(ex);
        }
    }

    private static BomImportException NotAWorkbook(Exception? inner = null) =>
        new("This is not a readable .xlsx workbook. Save older .xls files as .xlsx first.", inner);

    private static BomSourceSheet ReadSheet(IExcelDataReader reader)
    {
        var name = reader.Name;
        Dictionary<string, int>? columns = null;
        var rows = new List<BomSourceRow>();
        for (var number = 1; reader.Read(); number++)
        {
            if (number > MaxRows)
                return new BomSourceSheet(name, [], $"The sheet has more than {MaxRows:N0} rows.");
            var cells = Enumerable.Range(0, reader.FieldCount).Select(i => Text(reader, i)).ToArray();
            if (columns == null)
            {
                columns = HeaderColumns(cells);
                if (columns == null && number >= HeaderSearchRows) break;
                continue;
            }

            if (cells.All(string.IsNullOrEmpty)) continue;
            string Cell(string header) => columns.TryGetValue(header, out var i) && i < cells.Length ? cells[i] : "";
            rows.Add(new BomSourceRow(number, Cell("ITEM"), Cell("FILE NAME"), Cell("QTY"),
                Cell("DESCRIPTION"), Cell("PART"), Cell("MATERIAL")));
        }

        return columns == null
            ? new BomSourceSheet(name, [], "No heading row with Qty and Description columns was found.")
            : new BomSourceSheet(name, rows);
    }

    private static Dictionary<string, int>? HeaderColumns(string[] cells)
    {
        var columns = new Dictionary<string, int>();
        for (var i = 0; i < cells.Length; i++)
            columns.TryAdd(cells[i].ToUpperInvariant().TrimEnd('#', '.', ' '), i);
        return columns.ContainsKey("QTY") && columns.ContainsKey("DESCRIPTION") ? columns : null;
    }

    private static string Text(IExcelDataReader reader, int column) =>
        reader.GetCellError(column) != null
            ? ""
            : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture)?.Trim() ?? "";
}
