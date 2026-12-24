using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Bunit;
using CutList.Web.Data;
using CutList.Web.Data.Entities;
using CutList.Web.Services;
using CutList.Web.Services.BomImport;
using CutList.Web.Tests.Infrastructure;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ImportPage = CutList.Web.Components.Pages.PartSets.Import;

namespace CutList.Web.Tests;

[Collection(SqlServerCollection.Name)]
public sealed class BomImportTests(SqlServerFixture db) : IAsyncLifetime
{
    private BunitContext ctx = null!;
    private int tube, rod, pipe;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(db.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>());
        ctx.Services.AddScoped<PartSetService>();
        ctx.Services.AddScoped<MaterialService>();
        ctx.Services.AddScoped<BomImportService>();
        tube = await AddMaterial(MaterialShape.SquareTube, new SquareTubeDimensions { Size = 2, Wall = 0.1196m });
        rod = await AddMaterial(MaterialShape.RoundBar, new RoundBarDimensions { Diameter = 0.375m });
        pipe = await AddMaterial(MaterialShape.Pipe, new PipeDimensions { NominalSize = 0.5m, Schedule = "40" });
    }

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    private async Task<int> AddMaterial(MaterialShape shape, MaterialDimensions dimensions) =>
        (await ctx.Services.GetRequiredService<MaterialService>().CreateWithDimensionsAsync(new Material { Shape = shape }, dimensions)).Id;

    private async Task<IReadOnlyList<BomPreviewRow>> Preview(params object?[][] rows) =>
        Assert.Single((await ctx.Services.GetRequiredService<BomImportService>().PreviewAsync("a.xlsx", BomWorkbook.Create(rows))).Sheets).Rows;

    private async Task<int> SetCount() { await using var c = await db.CreateContextAsync(); return await c.PartSets.CountAsync(); }

    private static readonly object?[] TubeRow = BomWorkbook.Row(1, 4, "2\" X 2\" X 11GA STEEL TUBING, 49 3/4\" LG", "Frame rail");
    private static readonly object?[] StainlessRod = BomWorkbook.Row(2, 2, "3/8\" DIA. 304 SS ROD, 18\" LG");
    private static readonly object?[] LongerStainlessRod = BomWorkbook.Row(3, 1, "3/8\" DIA. 304 SS ROD, 24\" LG");
    private static readonly object?[] LaserRow = BomWorkbook.Row(4, 6, "3/16\" TK STL LASER AND FORM");

    [Fact]
    public async Task Rows_match_only_the_exact_material()
    {
        var rows = await Preview(TubeRow, StainlessRod, LaserRow,
            BomWorkbook.Row(5, 1, "3/8\" DIA CRS ROD, 10\" LG"),
            BomWorkbook.Row(6, 1, "2\" X 2\" X 1/8\" WALL STEEL TUBE, 10\" LG"),
            BomWorkbook.Row(7, 1, "1/2\" SCH #40 PIPE 10-5/16\" LG"),
            BomWorkbook.Row(8, 1, "3/8\" DIA STEEL ROD, 10\" LG", material: "AISI 304"));

        Assert.Equal((BomRowStatus.Ready, tube, 49.75m, 4, "Frame rail"),
            (rows[0].Status, rows[0].MaterialId, rows[0].LengthInches, rows[0].Quantity, rows[0].Name));
        Assert.Equal((BomRowStatus.NeedsMaterial, null, "Item 2"), (rows[1].Status, rows[1].MaterialId, rows[1].Name));
        Assert.Equal((BomRowStatus.NotACut, false), (rows[2].Status, rows[2].Include));
        Assert.All(rows.Skip(3), r => Assert.Equal((BomRowStatus.NeedsMaterial, null, true), (r.Status, r.MaterialId, r.Include)));
        Assert.Contains("cold-rolled", rows[3].Note);
        Assert.Null(rows[4].SuggestedMaterialId);
        Assert.Equal((pipe, "The metal is not written."), (rows[5].SuggestedMaterialId, rows[5].Note));
        Assert.Equal(rod, rows[6].SuggestedMaterialId);
        Assert.Contains("AISI 304", rows[6].Note);
    }

    [Theory]
    [InlineData(2.9)]
    [InlineData("12 EA")]
    [InlineData("1,200")]
    [InlineData(-1)]
    [InlineData(null)]
    public async Task An_unreadable_quantity_is_never_guessed(object? quantity)
    {
        var row = Assert.Single(await Preview(BomWorkbook.Row(1, quantity, "3/8\" DIA STEEL ROD, 10\" LG")));

        Assert.Equal((BomRowStatus.NeedsQuantity, null, true), (row.Status, row.Quantity, row.Include));
    }

    [Fact]
    public async Task Preview_endpoint_reads_the_upload_and_saves_nothing()
    {
        using var client = db.Factory.CreateClient();
        using var good = Upload("SYN-500  FRAME BOM.xlsx", BomWorkbook.Create(("Notes", [["nothing here"]]), ("Cuts", [BomWorkbook.Header, TubeRow])));
        var response = await client.PostAsync("/api/part-sets/import-preview", good);
        var preview = (await response.Content.ReadFromJsonAsync<JsonNode>())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SYN-500 FRAME", (string?)preview["drawingNumber"]);
        Assert.NotNull((string?)preview["sheets"]![0]!["problem"]);
        Assert.Equal(tube, (int)Assert.Single(preview["sheets"]![1]!["rows"]!.AsArray())!["materialId"]!);
        Assert.Equal(0, await SetCount());
    }

    public static TheoryData<byte[]> UnreadableFiles => new()
    {
        "not a workbook"u8.ToArray(),
        Array.Empty<byte>(),
        BomWorkbook.Zip(new() { ["readme.txt"] = "a zip, but not a workbook" }),
        BomWorkbook.Zip(new() { ["[Content_Types].xml"] = "<Types/>" }),
        // Small on disk, but expands past the reading limit.
        BomWorkbook.Zip(new() { ["[Content_Types].xml"] = "<Types/>", ["big.xml"] = new string(' ', 101 * 1024 * 1024) })
    };

    [Theory]
    [MemberData(nameof(UnreadableFiles), DisableDiscoveryEnumeration = true)]
    public async Task Unreadable_files_are_refused(byte[] file)
    {
        using var client = db.Factory.CreateClient();
        using var upload = Upload("a.xlsx", file);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/part-sets/import-preview", upload)).StatusCode);
    }

    private static MultipartFormDataContent Upload(string name, byte[] file) => new() { { new ByteArrayContent(file), "file", name } };

    private async Task<IRenderedComponent<ImportPage>> Open(string name, params object?[][] rows)
    {
        var page = ctx.Render<ImportPage>();
        page.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(BomWorkbook.Create(rows), name));
        await page.WaitForAssertionAsync(() => Assert.NotEmpty(page.FindAll("#save-import")));
        return page;
    }

    [Fact]
    public async Task Review_holds_the_save_until_every_selected_cut_is_complete()
    {
        var page = await Open("SYN-500 BOM.xlsx", TubeRow, StainlessRod, LongerStainlessRod, LaserRow);

        Assert.Equal("SYN-500", page.Find("#drawing-number").GetAttribute("value"));
        Assert.Equal(3, page.FindAll("tbody tr").Count);
        Assert.Contains("2 still need attention", page.Find("#import-summary").TextContent);
        Assert.True(page.Find("#save-import").HasAttribute("disabled"));

        page.Find("tr[data-row='3'] .member-material").Change(rod.ToString());
        await page.Find(".use-for-same").ClickAsync(new());
        Assert.False(page.Find("#save-import").HasAttribute("disabled"));
        page.Find("tr[data-row='4'] .row-include").Change(false);
        await page.Find("#save-import").ClickAsync(new());

        await using var context = await db.CreateContextAsync();
        var set = await context.PartSets.Include(s => s.Members).SingleAsync();
        Assert.Equal([("Frame rail", tube, 49.75m, 4), ("Item 2", rod, 18m, 2)],
            set.Members.OrderBy(m => m.SortOrder).Select(m => (m.Name, m.MaterialId, m.LengthInches, m.Quantity)));
        Assert.EndsWith($"part-sets/{set.Id}", ctx.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri);
    }

    [Fact]
    public async Task An_existing_drawing_is_not_replaced()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var page = await Open("SYN-500 BOM.xlsx", TubeRow);
            await page.Find("#save-import").ClickAsync(new());
            if (attempt == 1) Assert.Contains("already exists", page.Find("[role='alert']").TextContent);
        }

        Assert.Equal(1, await SetCount());
    }

    [Fact]
    public async Task An_unreadable_upload_shows_why()
    {
        var page = ctx.Render<ImportPage>();
        page.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("plain text", "a.xlsx"));

        await page.WaitForAssertionAsync(() => Assert.Contains("not a readable .xlsx", page.Find("[role='alert']").TextContent));
        Assert.Empty(page.FindAll("#save-import"));
    }
}
