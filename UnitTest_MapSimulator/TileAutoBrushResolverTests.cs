using HaCreator.MapEditor.TilesDesign;
using Point = Microsoft.Xna.Framework.Point;

namespace UnitTest_MapSimulator;

public class TileAutoBrushResolverTests
{
    private static readonly HashSet<string> All = TileAutoBrushResolver.Categories.ToHashSet();

    [Fact]
    public void RectangleUsesNativeGridOriginsAndNoInteriorBorders()
    {
        var cells = (from x in Enumerable.Range(-2, 4) from y in Enumerable.Range(-1, 3) select new Point(x, y)).ToHashSet();
        var actual = cells.SelectMany(cell => TileAutoBrushResolver.Resolve(TileAutoBrushResolver.Mask(cell, cells.Contains), All, true)
            .Select(piece => (piece.Category, X: cell.X + piece.Column, Y: cell.Y + piece.Row))).ToList();
        Assert.Equal(30, actual.Count);
        Assert.Equal(actual.Count, actual.Distinct().Count());
        foreach (var p in cells)
        {
            Assert.Contains(("bsc", p.X, p.Y), actual);
            if (p.Y == -1) Assert.Contains(("enH0", p.X, -1), actual);
            if (p.Y == 1) Assert.Contains(("enH1", p.X, 2), actual);
            if (p.X == -2) Assert.Contains(("enV0", -2, p.Y), actual);
            if (p.X == 1) Assert.Contains(("enV1", 2, p.Y), actual);
        }
        foreach (int x in new[] { -2, 2 })
        {
            Assert.Contains(("edU", x, -1), actual);
            Assert.Contains(("edD", x, 2), actual);
        }
    }

    [Theory]
    [InlineData(4 + 16 + 32, "slLU", 1, 1)]
    [InlineData(64 + 16 + 8, "slRU", 0, 1)]
    [InlineData(4 + 1 + 128, "slLD", 1, 0)]
    [InlineData(64 + 1 + 2, "slRD", 0, 0)]
    public void SlopesRequireTheDiagonalAndARealVariant(int mask, string category, int x, int y)
    {
        Assert.Equal(new TilePiece(category, x, y), Assert.Single(TileAutoBrushResolver.Resolve((TileNeighbors)mask, All, true)));
        Assert.DoesNotContain(TileAutoBrushResolver.Resolve((TileNeighbors)mask, All, false), p => p.Category == category);
        var without = All.Where(c => c != category).ToHashSet();
        Assert.Contains(new TilePiece("bsc", 0, 0), TileAutoBrushResolver.Resolve((TileNeighbors)mask, without, true));
    }

    [Fact]
    public void AllMasksFallbackOnlyToAvailableSprites()
    {
        foreach (string category in All)
        for (int mask = 0; mask <= 255; mask++)
        {
            var pieces = TileAutoBrushResolver.Resolve((TileNeighbors)mask, new HashSet<string> { category }, true).ToList();
            Assert.NotEmpty(pieces);
            Assert.All(pieces, piece => Assert.Equal(category, piece.Category));
        }
        Assert.Empty(TileAutoBrushResolver.Resolve(0, new HashSet<string>(), true));
    }
}
