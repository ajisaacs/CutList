namespace CutList.Core.Nesting
{
    /// <summary>
    /// Packs items across multiple stock types with different lengths, in priority order (then
    /// shortest first), running one single-length engine for every stock type, then moves bars onto
    /// shorter stock where their parts still fit (see <see cref="Pack"/>).
    /// </summary>
    public class MultiBinPacker
    {
        private readonly IPackingEngine _engine;
        private readonly List<MultiBin> _bins = new();

        /// <param name="engine">Single-length engine, normally from <see cref="IPackingEngineCatalog.Create"/>.</param>
        public MultiBinPacker(IPackingEngine engine)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        /// <summary>
        /// Gets the read-only collection of bin types.
        /// Use SetBins() to configure bins for packing.
        /// </summary>
        public IReadOnlyList<MultiBin> Bins => _bins.AsReadOnly();

        /// <summary>
        /// Sets the bin types to use for packing.
        /// </summary>
        public void SetBins(IEnumerable<MultiBin> bins)
        {
            _bins.Clear();
            if (bins != null)
            {
                _bins.AddRange(bins);
            }
        }

        /// <summary>
        /// The spacing/kerf between items.
        /// </summary>
        public double Spacing { get; set; }

        /// <summary>
        /// Packs items across all configured bin types. Each stock type is filled in priority order;
        /// afterwards each bar may move, unchanged, onto a shorter stock type (see <see cref="DownsizeBars"/>).
        /// </summary>
        public PackResult Pack(List<BinItem> items)
        {
            var sortedBinTypes = _bins
                .Where(b => b.Length > 0)
                .OrderBy(b => b.Priority)
                .ThenBy(b => b.Length)
                .ToList();

            var result = new PackResult();
            var packed = new List<PackedBar>();
            var used = new int[sortedBinTypes.Count];
            var remainingItems = new List<BinItem>(items);

            for (int type = 0; type < sortedBinTypes.Count; type++)
            {
                if (remainingItems.Count == 0)
                    break;

                var binType = sortedBinTypes[type];
                var request = new PackingRequest(
                    items: remainingItems,
                    stockLength: binType.Length,
                    spacing: Spacing,
                    maxBinCount: binType.Quantity
                );

                var packResult = _engine.Pack(request);

                packed.AddRange(packResult.Bins.Select(bin => new PackedBar(bin, type)));
                used[type] += packResult.Bins.Count;
                result.FallbackEngine ??= packResult.FallbackEngine;
                remainingItems = packResult.ItemsNotUsed.ToList();
            }

            result.DownsizedBars = DownsizeBars(packed, sortedBinTypes, used);
            result.AddBins(packed.Select(p => p.Bin));
            result.AddItemsNotUsed(remainingItems);

            return result;
        }

        /// <summary>
        /// Moves each bar, least-used first, onto the shortest configured stock type that is shorter
        /// than the bar, still fits its parts (by <see cref="CutFit"/>) and has quantity left, whatever
        /// that type's priority: priority decides the packing order, this pass then saves material.
        /// Parts and bar count never change; each bar moves at most once. Returns the number of bars moved.
        /// </summary>
        private int DownsizeBars(List<PackedBar> packed, List<MultiBin> types, int[] used)
        {
            // Shortest first, then better priority (so a catalog row beats a custom row of the same length).
            var candidates = Enumerable.Range(0, types.Count)
                .OrderBy(t => CutFit.Units(types[t].Length))
                .ThenBy(t => types[t].Priority)
                .ThenBy(t => t)
                .ToList();

            var order = Enumerable.Range(0, packed.Count)
                .OrderBy(i => packed[i].Bin.Utilization)
                .ThenBy(i => i)
                .ToList();

            int moved = 0;
            foreach (var index in order)
            {
                var bar = packed[index];
                var barUnits = CutFit.Units(bar.Bin.Length);
                var lengths = bar.Bin.Items.Select(i => i.Length).ToList();

                foreach (var target in candidates)
                {
                    var type = types[target];
                    if (CutFit.Units(type.Length) >= barUnits)
                        break;
                    if (!type.IsUnlimited && used[target] >= type.Quantity)
                        continue;
                    if (!CutFit.Fits(lengths, type.Length, Spacing))
                        continue;

                    var shorter = new Bin(type.Length) { Spacing = Spacing };
                    shorter.AddItems(bar.Bin.Items);
                    packed[index] = new PackedBar(shorter, target);

                    used[bar.Type]--;
                    used[target]++;
                    moved++;
                    break;
                }
            }

            return moved;
        }

        private readonly record struct PackedBar(Bin Bin, int Type);
    }
}
