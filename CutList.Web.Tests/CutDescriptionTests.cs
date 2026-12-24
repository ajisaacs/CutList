using CutList.Web.Data.Entities;
using CutList.Web.Services.BomImport;

namespace CutList.Web.Tests;

public sealed class CutDescriptionTests
{
    [Theory]
    [InlineData("2\" x 2\" x 1/8\" WALL, STEEL TUBE, 41 3/4\" LG", MaterialShape.SquareTube, 41.75)]
    [InlineData("2\" X 2\" X 11GA STEEL TUBING, 46.669 LG", MaterialShape.SquareTube, 46.669)]
    [InlineData("2-1/2\" SQ STEEL TUBE X 11GA WALL, 19\" LG, DRILL PER DWG", MaterialShape.SquareTube, 19)]
    [InlineData("137 11/16\" OF 8\" X 4\" X 1/4\" STEEL TUBE", MaterialShape.RectangularTube, 137.6875)]
    [InlineData("1-3/8\" DIA. X 0.065\" WALL 304 SS TUBE, 53\" LG", MaterialShape.RoundTube, 53)]
    [InlineData("4\" X 5.4#/FT STEEL CHANNEL, 46 11/16\" LG, 45 DEG CUT END PER DWG", MaterialShape.Channel, 46.6875)]
    [InlineData("C4X5.4 BY 52 1/2\" LONG CHANNEL", MaterialShape.Channel, 52.5)]
    [InlineData("1/8\"x1 1/2\"x50\" Lg STEEL FLAT BAR", MaterialShape.FlatBar, 50)]
    [InlineData("1/2\" X 1/2\" STEEL BAR, 2 1/4\" LG, DRILL & TAP HOLE", MaterialShape.SquareBar, 2.25)]
    [InlineData("1/2\" X 1/2\" 304 SS, 1 1/2\" LG", MaterialShape.SquareBar, 1.5)]
    [InlineData("2\" X 2\" X 3/16\" STEEL ANGLE, 52\" LG", MaterialShape.Angle, 52)]
    [InlineData("1/2\" SCH #40 PIPE, CUT TO 115\" AND TRIM AFTER BENDING", MaterialShape.Pipe, 115)]
    [InlineData("3/8\" DIA. 304 SS ROD, 56 5/8\" LG, THREAD BOTH ENDS", MaterialShape.RoundBar, 56.625)]
    [InlineData("#6 STEEL REBAR, 23-1/8\" LG.", MaterialShape.RoundBar, 23.125)]
    [InlineData("2\" X 2\" X 1/4\" STEEL ANGLE, 5'-6 1/2\" LG", MaterialShape.Angle, 66.5)]
    [InlineData("2\" SCH 40 STEEL PIPE, 20FT LG", MaterialShape.Pipe, 240)]
    public void Reads_the_shape_and_length(string description, MaterialShape shape, double length)
    {
        var cut = CutDescription.Parse(description);

        Assert.Equal(shape, cut.Shape);
        Assert.Equal((decimal)length, cut.LengthInches);
        Assert.Null(cut.LengthProblem);
    }

    [Theory]
    [InlineData("3/16\" TK STL LASER AND FORM")]
    [InlineData("1/4\" TK 304 S.S. FLAT BAR LASER")]
    [InlineData("1/2\"-13 STEEL HEX BOLT, 1-1/2\" LG")]
    [InlineData("316 SS Threaded Pipe Fitting, Straight Connector, 1 NPT Female")]
    [InlineData("HANDRAIL ASSEMBLY 2, 128 5/16\" Lg")]
    [InlineData("UHMW PLASTIC \"U\" CHANNEL, 1 1/4\" WIDE X 120\" LG")]
    [InlineData("11GA STEEL, 4\" X 103 9/16\"")]
    [InlineData("")]
    public void Rows_that_are_not_saw_cuts_have_no_shape(string description) =>
        Assert.Null(CutDescription.Parse(description).Shape);

    [Theory]
    [InlineData("2\" X 2\" X 11GA STEEL TUBING", "No length is written.")]
    [InlineData("4\" SCH 40 304SS PIPE xx\" LG", "No length is written.")]
    [InlineData("C4x5.4X 13: Lg CHANNEL", "No length is written.")]
    [InlineData("2\" SCH 40 STEEL PIPE, 1,200\" LG", "No length is written.")]
    [InlineData("1\" DIA. STEEL ROD, 10\" LG OR 12\" LG", "More than one length is written.")]
    [InlineData("2\" X 2\" X 11GA STEEL TUBING, \"D1@Boss-Extrude1@frame tube 10.SLDPRT\" LG", "The spreadsheet has a SolidWorks link instead of a length.")]
    public void A_length_that_is_not_plain_is_left_for_the_operator(string description, string problem)
    {
        var cut = CutDescription.Parse(description);

        Assert.NotNull(cut.Shape);
        Assert.Null(cut.LengthInches);
        Assert.Equal(problem, cut.LengthProblem);
    }

    [Theory]
    [InlineData("AISI 304", MaterialType.Stainless, false)]
    [InlineData("1 1/2\" DIA 304 S.S. ROUND", MaterialType.Stainless, false)]
    [InlineData("1023 Carbon Steel Sheet (SS)", MaterialType.Steel, false)]
    [InlineData("3\" DIA CRS SHAFT", MaterialType.Steel, true)]
    [InlineData("6061 ALUMINUM", MaterialType.Aluminum, false)]
    public void Reads_the_metal(string text, MaterialType type, bool coldRolled) =>
        Assert.Equal(new BomMetal(type, coldRolled), CutDescription.FindMetal(text));

    [Fact]
    public void Cuts_from_the_same_stock_share_a_key_whatever_their_length()
    {
        string Key(string text) => CutDescription.Parse(text).StockKey;

        Assert.Equal(Key("2\" X 2\" X 11GA STEEL TUBING, 49\" LG"), Key("2\" X 2\" X 11GA STEEL TUBE, 12 3/8\" LG"));
        Assert.NotEqual(Key("2\" X 2\" X 11GA STEEL TUBING, 49\" LG"), Key("2\" X 2\" X 11GA 304 SS TUBING, 49\" LG"));
    }
}
