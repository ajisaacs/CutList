using System.IO.Compression;
using System.Security;
using System.Text;

namespace CutList.Web.Tests.Infrastructure;

/// <summary>Builds small made-up .xlsx files, so no shop BOM is kept in the repository.</summary>
public static class BomWorkbook
{
    public static readonly object?[] Header =
        ["Item #", "File Name", "Qty", "Description", "Part", "Configuration", "Thickness", "Material", "K-Factor", "Default Bend Radius"];

    public static object?[] Row(object item, object? quantity, string description, string? part = null, string? material = null) =>
        [item, null, quantity, description, part, null, null, material];

    public static byte[] Create(params object?[][] rows) => Create(("Sheet1", [Header, .. rows]));

    public static byte[] Create(params (string Name, object?[][] Rows)[] sheets)
    {
        const string relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string package = "http://schemas.openxmlformats.org/package/2006";
        const string content = "application/vnd.openxmlformats-officedocument.spreadsheetml";
        var numbers = Enumerable.Range(1, sheets.Length).ToList();
        var files = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = $"<Types xmlns=\"{package}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"{content}.sheet.main+xml\"/>"
                + string.Concat(numbers.Select(n => $"<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"{content}.worksheet+xml\"/>")) + "</Types>",
            ["_rels/.rels"] = $"<Relationships xmlns=\"{package}/relationships\"><Relationship Id=\"rId1\" Type=\"{relations}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{package}/relationships\">"
                + string.Concat(numbers.Select(n => $"<Relationship Id=\"rId{n}\" Type=\"{relations}/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>")) + "</Relationships>",
            ["xl/workbook.xml"] = $"<workbook xmlns=\"{main}\" xmlns:r=\"{relations}\"><sheets>"
                + string.Concat(numbers.Select(n => $"<sheet name=\"{SecurityElement.Escape(sheets[n - 1].Name)}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>")) + "</sheets></workbook>"
        };
        foreach (var n in numbers)
            files[$"xl/worksheets/sheet{n}.xml"] = $"<worksheet xmlns=\"{main}\"><sheetData>{string.Concat(sheets[n - 1].Rows.Select(RowXml))}</sheetData></worksheet>";
        return Zip(files);
    }

    public static byte[] Zip(Dictionary<string, string> files)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return output.ToArray();
    }

    private static string RowXml(object?[] cells, int index) =>
        $"<row r=\"{index + 1}\">{string.Concat(cells.Select((value, column) => CellXml(value, $"{(char)('A' + column)}{index + 1}")))}</row>";

    private static string CellXml(object? value, string cell) => value switch
    {
        null => "",
        string text => $"<c r=\"{cell}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{SecurityElement.Escape(text)}</t></is></c>",
        _ => FormattableString.Invariant($"<c r=\"{cell}\"><v>{value}</v></c>")
    };
}
