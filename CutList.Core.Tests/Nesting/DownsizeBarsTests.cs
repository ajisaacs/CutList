using CutList.Core.Nesting;
using Xunit;

namespace CutList.Core.Tests.Nesting;

/// <summary>
/// MultiBinPacker's post-pass that moves a packed bar, unchanged, onto shorter configured stock.
/// A one-part-per-bar engine makes each scenario's priority pass exact, so only the pass is under test.
/// </summary>
public class DownsizeBarsTests
{
    private const double Kerf = 0.125;

    /// <summary>Puts each fitting part on its own bar, in input order, up to the bar limit.</summary>
    private sealed class OnePartPerBarEngine : IPackingEngine
    {
        public PackResult Pack(PackingRequest request)
        {
            var result = new PackResult();
            foreach (var item in request.Items)
            {
                if (result.Bins.Count < request.MaxBinCount && item.Length <= request.StockLength)
                {
                    var bin = new Bin(request.StockLength) { Spacing = request.Spacing };
                    bin.AddItem(item);
                    result.AddBin(bin);
                }
                else
                {
                    result.AddItemNotUsed(item);
                }
            }
            return result;
        }
    }

    private static (PackResult Result, List<BinItem> Items) Pack(
        (double Length, int Quantity, int Priority)[] stock, params double[] parts)
    {
        var items = parts.Select((length, i) => new BinItem($"P{i}", length)).ToList();
        var packer = new MultiBinPacker(new OnePartPerBarEngine()) { Spacing = Kerf };
        packer.SetBins(stock.Select(s => new MultiBin(s.Length, s.Quantity, s.Priority)));
        return (packer.Pack(items), items);
    }

    private static double BarOf(PackResult result, BinItem item) =>
        result.Bins.Single(b => b.Items.Any(i => ReferenceEquals(i, item))).Length;

    [Fact]
    public void Leftover_moves_onto_shorter_lower_priority_stock()
    {
        // 20' in stock (priority 1, unlimited) takes every part; the 30" part's bar then moves to a
        // 10' bar (priority 2) even though no 10' bar was used in the priority pass.
        var (result, items) = Pack(new[] { (240.0, -1, 1), (120.0, -1, 2) }, 200, 30);

        Assert.Equal(240.0, BarOf(result, items[0]));
        Assert.Equal(120.0, BarOf(result, items[1]));
        Assert.Equal(1, result.DownsizedBars);
        Assert.Equal(2, result.Bins.Count);
    }

    [Fact]
    public void Bar_stays_when_no_shorter_stock_fits_its_parts()
    {
        var (result, items) = Pack(new[] { (240.0, -1, 1), (120.0, -1, 2) }, 200, 150);

        Assert.All(items, item => Assert.Equal(240.0, BarOf(result, item)));
        Assert.Equal(0, result.DownsizedBars);
    }

    [Fact]
    public void Shortest_fitting_length_wins()
    {
        var (result, items) = Pack(new[] { (240.0, -1, 1), (120.0, -1, 2), (60.0, -1, 3) }, 200, 100, 30);

        Assert.Equal(240.0, BarOf(result, items[0]));
        Assert.Equal(120.0, BarOf(result, items[1]));  // too long for 60"
        Assert.Equal(60.0, BarOf(result, items[2]));
        Assert.Equal(2, result.DownsizedBars);
    }

    [Fact]
    public void Target_quantity_is_respected_least_used_bar_first()
    {
        // One 120" bar is available; the emptiest bar (30") gets it and the 100" bar stays on 240".
        var (result, items) = Pack(new[] { (240.0, -1, 1), (120.0, 1, 2) }, 200, 100, 30);

        Assert.Equal(240.0, BarOf(result, items[1]));
        Assert.Equal(120.0, BarOf(result, items[2]));
        Assert.Equal(1, result.DownsizedBars);
    }

    [Fact]
    public void A_bar_that_fits_only_with_its_trailing_kerf_off_the_end_may_move()
    {
        // 119.95" + kerf exceeds 120", but the last kerf may run off the end, so it fits by CutFit.
        var (result, items) = Pack(new[] { (240.0, -1, 1), (120.0, -1, 2) }, 200, 119.95);

        Assert.Equal(120.0, BarOf(result, items[1]));
        Assert.Equal(1, result.DownsizedBars);
    }

    [Fact]
    public void Parts_bar_count_and_finite_stock_are_preserved()
    {
        var (result, items) = Pack(new[] { (240.0, 4, 1), (120.0, 2, 2), (60.0, -1, 3) },
            230, 20, 10, 5, 110, 100, 50, 40);

        var returned = result.Bins.SelectMany(b => b.Items).Concat(result.ItemsNotUsed).ToList();
        Assert.Equal(items.Count, returned.Count);
        Assert.Equal(items.Count, returned.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(items.Count, result.Bins.Count);
        Assert.True(result.Bins.Count(b => b.Length == 240.0) <= 4);
        Assert.True(result.Bins.Count(b => b.Length == 120.0) <= 2);
        Assert.All(result.Bins, b => Assert.True(CutFit.Fits(b.Items.Select(i => i.Length), b.Length, Kerf)));
        Assert.True(result.DownsizedBars > 0);
    }
}
