using System.Globalization;
using System.Text.RegularExpressions;
using CutList.Web.Data.Entities;

namespace CutList.Web.Services.BomImport;

/// <summary>A metal named by a BOM. Cold-rolled steel is kept apart because it is different stock.</summary>
public sealed record BomMetal(MaterialType Type, bool IsColdRolled = false);

/// <summary>
/// The saw cut a BOM description asks for, such as <c>2" X 2" X 11GA STEEL TUBE, 49 3/4" LG</c>.
/// Anything not plainly written stays null for the operator to settle.
/// </summary>
public sealed partial record CutDescription
{
    private static readonly Dictionary<int, decimal> GaugeInches = new()
    {
        [7] = 0.1793m, [10] = 0.1345m, [11] = 0.1196m, [12] = 0.1046m, [13] = 0.0897m,
        [14] = 0.0747m, [16] = 0.0598m, [18] = 0.0478m, [20] = 0.0359m
    };

    /// <summary>Null when the row is not a saw cut.</summary>
    public MaterialShape? Shape { get; private init; }
    public decimal? LengthInches { get; private init; }
    public string? LengthProblem { get; private init; }
    public BomMetal? Metal { get; private init; }

    /// <summary>Cross-section measurements in the order written, gauges converted to inches.</summary>
    public IReadOnlyList<decimal> Sizes { get; private init; } = [];
    public string? PipeSchedule { get; private init; }
    public decimal? PoundsPerFoot { get; private init; }
    public int? RebarNumber { get; private init; }

    public string StockKey => string.Join('|', Shape, Metal, string.Join('x', Sizes), PipeSchedule, PoundsPerFoot, RebarNumber);

    public static CutDescription Parse(string description)
    {
        var text = Normalize(description);
        var hasDimensionLink = DimensionLink().IsMatch(text);
        text = DimensionLink().Replace(text, " ");
        if (NotSawCut().IsMatch(text)) return new CutDescription();

        var lengths = Lengths(text);
        var stock = StockText(text, lengths);
        var metal = FindMetal(text);
        var shape = FindShape(stock) ?? FindShape(text)
            ?? (lengths.Count > 0 && metal != null ? FindUnnamedBar(stock) : null);
        if (shape == null) return new CutDescription();

        var values = lengths.Select(LengthOf).Distinct().ToList();
        return Measure(stock, shape.Value) with
        {
            LengthInches = values.Count == 1 && values[0] > 0 ? values[0] : null,
            LengthProblem = values.Count switch
            {
                1 when values[0] > 0 => null,
                > 1 => "More than one length is written.",
                _ when hasDimensionLink => "The spreadsheet has a SolidWorks link instead of a length.",
                _ => "No length is written."
            },
            Metal = metal
        };
    }

    /// <summary>The metal a description or material name states, or null when it states none.</summary>
    public static BomMetal? FindMetal(string text)
    {
        // SolidWorks ends its sheet metal names with "(SS)", which does not mean stainless.
        text = Normalize(text).Replace("(SS)", "");
        if (Stainless().IsMatch(text)) return new BomMetal(MaterialType.Stainless);
        if (Aluminum().IsMatch(text)) return new BomMetal(MaterialType.Aluminum);
        if (text.Contains("BRASS")) return new BomMetal(MaterialType.Brass);
        if (text.Contains("COPPER")) return new BomMetal(MaterialType.Copper);
        if (ColdRolled().IsMatch(text)) return new BomMetal(MaterialType.Steel, IsColdRolled: true);
        return Steel().IsMatch(text) ? new BomMetal(MaterialType.Steel) : null;
    }

    private static string Normalize(string text) => Whitespace().Replace(
        text.ToUpperInvariant().Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u2033', '"')
            .Replace('\u2019', '\'').Replace('\u2032', '\'').Replace("''", "\""), " ").Trim();

    private static List<Match> Lengths(string text)
    {
        var leading = LeadingLength().Match(text);
        if (leading.Success) return [leading];
        var written = WrittenLength().Matches(text).ToList();
        return written.Count > 0 ? written : CutToLength().Matches(text).ToList();
    }

    private static decimal LengthOf(Match match)
    {
        var feet = match.Groups["feet"].Success ? Number(match.Groups["feet"].Value) : 0;
        var inches = match.Groups["inches"].Success ? Number(match.Groups["inches"].Value) : 0;
        return Math.Round(feet * 12 + inches, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>The part of the text that describes the stock, leaving out the length and later shop notes.</summary>
    private static string StockText(string text, List<Match> lengths)
    {
        if (lengths.Count == 0) return text;
        var before = text[..lengths[0].Index];
        if (FindShape(before) != null) return before;
        foreach (var length in lengths.AsEnumerable().Reverse())
            text = text.Remove(length.Index, length.Length).Insert(length.Index, " ");
        return text;
    }

    private static MaterialShape? FindShape(string text)
    {
        if (NotMetal().IsMatch(text)) return null;
        if (ChannelWords().IsMatch(text)) return MaterialShape.Channel;
        if (text.Contains("REBAR")) return MaterialShape.RoundBar;
        if (AngleWord().IsMatch(text)) return MaterialShape.Angle;
        if (PipeWord().IsMatch(text) || Schedule().IsMatch(text)) return MaterialShape.Pipe;
        if (TubeWords().IsMatch(text)) return FindTubeShape(text);
        if (BeamWords().IsMatch(text)) return MaterialShape.IBeam;
        if (RoundWords().IsMatch(text)) return PlateWords().IsMatch(text) ? null : MaterialShape.RoundBar;
        return BarWords().IsMatch(text) ? FindBarShape(text) : null;
    }

    private static MaterialShape FindBarShape(string text)
    {
        var sizes = FindSizes(text);
        return SquareWord().IsMatch(text) || (sizes.Count == 2 && sizes[0] == sizes[1])
            ? MaterialShape.SquareBar
            : MaterialShape.FlatBar;
    }

    /// <summary>Two sizes, a metal and a length describe a bar even when the word is left out.</summary>
    private static MaterialShape? FindUnnamedBar(string text) =>
        !NotMetal().IsMatch(text) && FindSizes(text).Count == 2 ? FindBarShape(text) : null;

    private static MaterialShape FindTubeShape(string text)
    {
        if (RoundWords().IsMatch(text)) return MaterialShape.RoundTube;
        var sizes = FindSizes(text);
        return SquareWord().IsMatch(text) || (sizes.Count >= 2 && sizes[0] == sizes[1])
            ? MaterialShape.SquareTube
            : MaterialShape.RectangularTube;
    }

    private static CutDescription Measure(string text, MaterialShape shape)
    {
        var weight = ChannelName().Match(text) is { Success: true } name ? name : Weight().Match(text);
        var schedule = Schedule().Match(text);
        var rebar = Rebar().Match(text);
        return new CutDescription
        {
            Shape = shape,
            Sizes = FindSizes(text),
            PoundsPerFoot = weight.Success ? Number(weight.Groups["pounds"].Value) : null,
            PipeSchedule = schedule.Success ? schedule.Groups["schedule"].Value : null,
            RebarNumber = rebar.Success ? int.Parse(rebar.Groups["number"].Value, CultureInfo.InvariantCulture) : null
        };
    }

    private static List<decimal> FindSizes(string text)
    {
        text = ChannelName().Replace(text, "${height}\" ");
        foreach (var other in new[] { Weight(), Schedule(), Grade(), Rebar() })
            text = other.Replace(text, " ");
        return Measurement().Matches(text).Select(SizeOf).ToList();
    }

    private static decimal SizeOf(Match match)
    {
        var value = Number(match.Groups["inches"].Value);
        if (!match.Groups["gauge"].Success) return value;
        // An unknown gauge becomes zero, which no catalog size matches.
        return value == decimal.Truncate(value) ? GaugeInches.GetValueOrDefault((int)value) : 0;
    }

    /// <summary>Reads <c>49</c>, <c>49.75</c>, <c>3/4</c>, <c>49 3/4</c> or <c>49-3/4</c>.</summary>
    private static decimal Number(string text)
    {
        var total = 0m;
        foreach (var piece in text.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries))
        {
            var fraction = piece.Split('/');
            if (!decimal.TryParse(fraction[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                return 0;
            if (fraction.Length == 2)
            {
                if (!decimal.TryParse(fraction[1], NumberStyles.None, CultureInfo.InvariantCulture, out var divisor) || divisor == 0)
                    return 0;
                value /= divisor;
            }
            total += value;
        }
        return total;
    }

    // A number must not start inside another one, so "1,200" is never read as 200.
    private const string StartOfNumber = @"(?<![\d./]|\d,)";
    private const string Figure = @"(?:\d{1,6}[ -]\d{1,3}/\d{1,3}|\d{1,3}/\d{1,3}|\d{0,6}\.\d{1,8}|\d{1,6})";
    private const string FeetAndInches =
        "(?:(?<feet>" + Figure + @")\s*(?:'|FT\b|FEET\b)[ -]*)?(?:(?<inches>" + Figure + @")\s*(?:""|IN\b|INCH(?:ES)?\b)?)?";
    private const string RequireLength = "(?=" + Figure + ")";

    [GeneratedRegex("^" + RequireLength + "(?<inches>" + Figure + @")\s*""\s*OF\b")]
    private static partial Regex LeadingLength();

    [GeneratedRegex(StartOfNumber + RequireLength + FeetAndInches + @"\s*(?:LG|LONG)\b")]
    private static partial Regex WrittenLength();

    [GeneratedRegex(@"\bCUT TO " + RequireLength + FeetAndInches)]
    private static partial Regex CutToLength();

    [GeneratedRegex(StartOfNumber + "(?<inches>" + Figure + @")\s*(?<gauge>GA(?:UGE)?\b)?")]
    private static partial Regex Measurement();

    [GeneratedRegex(@"""[^""]*@[^""]*""")]
    private static partial Regex DimensionLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\b(?:LASER|PLASMA|SHEAR|WATER ?JET|PLATE|BOLTS?|SCREWS?|NUTS?|WASHERS?|ALL ?THREAD|THREAD SIZE|FITTING|CONNECTOR|"
        + @"COUPLING|CPLG|ELBOW|REDUCER|FLANGED?|BEARINGS?|BUSHING|SPROCKET|SPRING|HOSE|VALVE|HINGE|CLAMPS?|KNOB|SWITCH|HANDLE|COLLAR|"
        + @"CASTER|PLUGS?|BRUSH|GASKET|LATCH|PULL|HUB|REGULATOR|ORIFICE|"
        + @"ASSEMBLY|COTTER|CLEVIS|RINGS?|SEAL|ROLLERS?|MESH|TIGHTENER|PORT)\b")]
    private static partial Regex NotSawCut();

    [GeneratedRegex(@"\b(?:UHMW|PLASTIC|PVC|RUBBER|PTFE|TEFLON|POLY\w*|NYLON|FOAM|UNISTRUT|EDGING)\b")]
    private static partial Regex NotMetal();

    [GeneratedRegex(@"\bCHANNEL|\bM?C\d+ ?X ?\d")]
    private static partial Regex ChannelWords();

    [GeneratedRegex(@"\bM?C(?<height>\d+) ?X ?(?<pounds>\d+(?:\.\d+)?)")]
    private static partial Regex ChannelName();

    [GeneratedRegex(@"\bANGLE\b(?! (?:CUT|ENDS?)\b)")]
    private static partial Regex AngleWord();

    [GeneratedRegex(@"\bPIPE\b")]
    private static partial Regex PipeWord();

    [GeneratedRegex(@"\bTUB(?:E|ES|ING)\b")]
    private static partial Regex TubeWords();

    [GeneratedRegex(@"\bBEAM\b")]
    private static partial Regex BeamWords();

    [GeneratedRegex(@"\b(?:DIA(?:METER)?|O\.? ?D|ROUND|ROD|SHAFT)\b")]
    private static partial Regex RoundWords();

    [GeneratedRegex(@"\b(?:FLAT ?BAR|BAR|KEY ?STOCK|F\.? ?B)\b")]
    private static partial Regex BarWords();

    [GeneratedRegex(@"\b(?:TK|THK|THICK)\b")]
    private static partial Regex PlateWords();

    [GeneratedRegex(@"\bSQ(?:UARE)?\b|KEY ?STOCK")]
    private static partial Regex SquareWord();

    [GeneratedRegex(@"(?<pounds>\d+(?:\.\d+)?) ?(?:#|LBS?\.?) ?/ ?FT")]
    private static partial Regex Weight();

    [GeneratedRegex(@"\bSC?H(?:EDULE|\.)? ?#? ?(?<schedule>\d+)")]
    private static partial Regex Schedule();

    [GeneratedRegex(@"#(?<number>\d+)(?=.*REBAR)")]
    private static partial Regex Rebar();

    [GeneratedRegex(@"\b(?:304|316|330)L?(?:/304L)?(?:[ -]2B)?\b|\b(?:304|316)L?(?=SS)|\b18-8\b|\bA ?36\b|\b6061(?:-T6)?\b")]
    private static partial Regex Grade();

    [GeneratedRegex(@"\b(?:304|316)(?:L|SS|\b)|\b18-8\b|STAINLESS|\bS\.? ?S\b")]
    private static partial Regex Stainless();

    [GeneratedRegex(@"\bALUM|\b6061\b")]
    private static partial Regex Aluminum();

    [GeneratedRegex(@"\bCRS\b|\bC\.?R\b|COLD[ -]?(?:ROLL|DRAW|FINISH)|KEY ?STOCK")]
    private static partial Regex ColdRolled();

    [GeneratedRegex(@"STEEL|\bSTL\b|\bMS\b|\bHRS?\b|\bA ?36\b")]
    private static partial Regex Steel();
}
