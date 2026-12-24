using System.Net;
using System.Net.Http.Json;
using CutList.Web.Data.Entities;
using CutList.Web.DTOs;
using CutList.Web.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CutList.Web.Tests;

/// <summary>The same size in steel and aluminum is two materials.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MaterialTypeIdentityTests(SqlServerFixture db) : IAsyncLifetime
{
    private const string Size = "2\" x 2\" x 1/8\"";
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        client = db.Factory.CreateClient();
    }

    public Task DisposeAsync()
    {
        client.Dispose();
        return Task.CompletedTask;
    }

    private static CatalogData Catalog(string type, decimal length) => new()
    {
        Materials = new CatalogMaterialsDto
        {
            Angles =
            [
                new CatalogAngleDto
                {
                    Type = type, Size = Size, Leg1 = 2m, Leg2 = 2m, Thickness = 0.125m,
                    StockItems = [new CatalogStockItemDto { LengthInches = length }]
                }
            ]
        }
    };

    private async Task<ImportResultDto> ImportAsync(CatalogData catalog)
    {
        using var response = await client.PostAsJsonAsync("/api/catalog/import", catalog);
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<ImportResultDto>())!;
        Assert.Empty(result.Errors);
        return result;
    }

    private async Task<List<Material>> AnglesAsync()
    {
        await using var context = await db.CreateContextAsync();
        return await context.Materials.Include(m => m.StockItems).AsNoTracking()
            .Where(m => m.Shape == MaterialShape.Angle).OrderBy(m => m.Id).ToListAsync();
    }

    [Fact]
    public async Task Importing_aluminum_leaves_the_same_size_in_steel_alone()
    {
        await ImportAsync(Catalog("Steel", 240m));
        var steel = Assert.Single(await AnglesAsync());

        var added = await ImportAsync(Catalog("Aluminum", 288m));
        var repeated = await ImportAsync(Catalog("Aluminum", 288m));

        Assert.Equal((1, 0), (added.MaterialsCreated, added.MaterialsUpdated));
        Assert.Equal((0, 1), (repeated.MaterialsCreated, repeated.MaterialsUpdated));
        var angles = await AnglesAsync();
        Assert.Equal(new[] { MaterialType.Steel, MaterialType.Aluminum }, angles.Select(m => m.Type));
        Assert.Equal(steel.Id, angles[0].Id);
        Assert.Equal(240m, Assert.Single(angles[0].StockItems).LengthInches);
        Assert.Equal(288m, Assert.Single(angles[1].StockItems).LengthInches);
        Assert.Equal(new[] { $"Angle - {Size}", $"Angle - {Size} (Aluminum)" }, angles.Select(m => m.DisplayName));
    }

    [Fact]
    public async Task Adding_a_material_refuses_only_the_same_metal()
    {
        Task<HttpResponseMessage> Add(string type) => client.PostAsJsonAsync("/api/materials", new
        {
            shape = "Angle", type, size = Size,
            dimensions = new Dictionary<string, decimal> { ["Leg1"] = 2m, ["Leg2"] = 2m, ["Thickness"] = 0.125m }
        });

        Assert.Equal(HttpStatusCode.Created, (await Add("Steel")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Add("Aluminum")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Add("Aluminum")).StatusCode);
    }

    [Fact]
    public async Task A_generated_size_matches_the_stored_measurement()
    {
        using var response = await client.PostAsJsonAsync("/api/materials", new
        {
            shape = "RectangularTube", type = "Steel",
            dimensions = new Dictionary<string, decimal> { ["Width"] = 3.125m, ["Height"] = 1.875m, ["Wall"] = 0.083051m }
        });
        var created = (await response.Content.ReadFromJsonAsync<MaterialDto>())!;
        var stored = (await client.GetFromJsonAsync<MaterialDto>($"/api/materials/{created.Id}"))!;

        Assert.Equal("3-1/8\" x 1-7/8\" x 0.0831\" wall", stored.Size);
        Assert.Equal(0.0831m, stored.Dimensions!.Values["Wall"]);
        Assert.Equal((stored.Size, 0.0831m), (created.Size, created.Dimensions!.Values["Wall"]));
    }

    [Fact]
    public async Task An_explicit_size_is_the_one_checked_for_duplicates()
    {
        Task<HttpResponseMessage> Add() => client.PostAsJsonAsync("/api/materials", new
        {
            shape = "Channel", type = "Steel", size = "C6 x 8.2 lb/ft",
            dimensions = new Dictionary<string, decimal> { ["Height"] = 6m, ["Flange"] = 1.92m, ["Web"] = 0.2m }
        });

        Assert.Equal(HttpStatusCode.Created, (await Add()).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Add()).StatusCode);
    }
}
