using HaCreator.MapEditor.Instance.Shapes;
using HaSharedLibrary.Configuration;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class RopeSnapTests
{
    [Theory]
    [InlineData(50, 66, 16, 50)]
    [InlineData(50, 67, 16, 67)]
    [InlineData(50, 40, 9, 40)]
    [InlineData(50, 40, 10, 50)]
    [InlineData(101, 101, 16, 101)]
    [InlineData(0, -5, 16, 0)]
    [InlineData(10, 85, 16, 85)]
    public void ResizeUsesBoundedVerticalDistance(int x, int y, int threshold, int expected) => TerrainBoard.Run(board =>
    {
        var original = HaCreatorUserSettings.RopeFootholdSnapDistance;
        try
        {
            HaCreatorUserSettings.RopeFootholdSnapDistance = threshold;
            FootholdAnchor Dot(int a, int b) => new(board, a, b, 0, 0, true);
            board.BoardItems.FootholdLines.Add(new FootholdLine(board, Dot(100, 100), Dot(0, 0)));
            board.BoardItems.FootholdLines.Add(new FootholdLine(board, Dot(x, 0), Dot(x, 110)));
            var rope = new Rope(board, x, y, 200, true, 0, true);
            board.Mouse.Move(x, y);
            board.Mouse.BindItem(rope.FirstAnchor, default);
            rope.FirstAnchor.DoSnap();
            Assert.Equal((x, expected), (rope.FirstAnchor.X, rope.FirstAnchor.Y));
            Assert.Equal((x, 200), (rope.SecondAnchor.X, rope.SecondAnchor.Y));
            Assert.True(rope.ladder);
        }
        finally { HaCreatorUserSettings.RopeFootholdSnapDistance = original; }
    });

    [Fact]
    public void PlaceBothEndsOnNearestSurfaceThenUndoAndRedo() => TerrainBoard.Run(board =>
    {
        foreach (int y in new[] { 10, 20, 150 })
            board.BoardItems.FootholdLines.Add(new FootholdLine(board,
                new FootholdAnchor(board, 0, y, 0, 0, true), new FootholdAnchor(board, 100, y, 0, 0, true)));
        board.Mouse.SetRopeMode();
        foreach (int y in new[] { 17, 156 })
        {
            board.Mouse.Move(40, y);
            foreach (var anchor in board.Mouse.BoundItems.Keys.Cast<RopeAnchor>()) anchor.DoSnap();
            board.Mouse.PlaceObject();
        }
        board.Mouse.SelectionMode();
        var rope = Assert.Single(board.BoardItems.Ropes);
        Assert.Equal((20, 150), (rope.FirstAnchor.Y, rope.SecondAnchor.Y));
        board.UndoRedoMan.Undo();
        Assert.Empty(board.BoardItems.Ropes);
        board.UndoRedoMan.Redo();
        Assert.Same(rope, Assert.Single(board.BoardItems.Ropes));
        Assert.Equal((20, 150), (rope.FirstAnchor.Y, rope.SecondAnchor.Y));
    });
}
