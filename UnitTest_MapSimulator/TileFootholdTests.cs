using HaCreator;
using HaCreator.MapEditor;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using HaCreator.MapEditor.Simulation;
using HaCreator.MapEditor.TilesDesign;
using HaCreator.MapSimulator.Assets;
using HaCreator.MapSimulator.Contracts;
using HaCreator.Wz;
using MapleLib.Img;
using MapleLib.WzLib;
using MapleLib.WzLib.Serializer;
using MapleLib.WzLib.WzProperties;
using Point = Microsoft.Xna.Framework.Point;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class TileFootholdTests
{
    private static void AssertChain(Board board, int count)
    {
        var lines = board.BoardItems.FootholdLines.ToArray();
        Assert.Equal(count, lines.Length);
        Assert.Equal(count + 1, board.BoardItems.FHAnchors.Count);
        Assert.All(board.BoardItems.FHAnchors, dot => Assert.InRange(dot.connectedLines.Count, 1, 2));
        Assert.Equal(2, board.BoardItems.FHAnchors.Count(dot => dot.connectedLines.Count == 1));
        var byNumber = lines.ToDictionary(line => line.num);
        var current = Assert.Single(lines, line => line.prev == 0);
        var visited = new HashSet<int>();
        while (true)
        {
            Assert.True(visited.Add(current.num));
            Assert.NotEqual((current.FirstDot.X, current.FirstDot.Y), (current.SecondDot.X, current.SecondDot.Y));
            if (current.next == 0) break;
            var next = byNumber[current.next];
            Assert.Equal(current.num, next.prev);
            Assert.Same(current.SecondDot, next.FirstDot);
            current = next;
        }
        Assert.Equal(count, visited.Count);
    }

    [Fact]
    public void StrokeAndReplacementRestoreSharedEndpointsAndTiles() => TerrainBoard.Run(board =>
    {
        var brush = new TileAutoBrush(board, TileAutoBrushTests.Palette(), false, true);
        TileAutoBrushTests.Rectangle(brush);
        AssertChain(board, 10);
        Assert.Single(board.UndoRedoMan.UndoList);
        var original = board.BoardItems.FootholdLines.ToHashSet();
        brush.Begin(new Point(100, 90), true);
        brush.Finish();
        board.UndoRedoMan.Undo();
        AssertChain(board, 10);
        Assert.True(original.SetEquals(board.BoardItems.FootholdLines));
        board.UndoRedoMan.Undo();
        Assert.Empty(board.BoardItems.FootholdLines);
        Assert.Empty(board.BoardItems.FHAnchors);
        Assert.Empty(board.BoardItems.TileObjs);
        board.UndoRedoMan.Redo();
        AssertChain(board, 10);
        board.UndoRedoMan.Redo();
        Assert.DoesNotContain(board.BoardItems.FHAnchors, a => a.connectedLines.Count == 0);
        board.UndoRedoMan.Undo();
        brush.Begin(new Point(-170, -50), true);
        brush.Continue(new Point(100, -50));
        brush.Finish();
        AssertChain(board, 8);
    });

    [Fact]
    public void ManualBakeLocksVerticesAndPreservesExistingGeometry() => TerrainBoard.Run(board =>
    {
        board.SelectedPlatform = 4;
        var palette = TileAutoBrushTests.Palette();
        var floor = new FootholdLine(board, new FootholdAnchor(board, -180, -60, 0, 4, true),
            new FootholdAnchor(board, -90, -60, 0, 4, true)) { num = 70 };
        board.BoardItems.FootholdLines.Add(floor);
        board.BoardItems.FHAnchors.Add((FootholdAnchor)floor.FirstDot);
        board.BoardItems.FHAnchors.Add((FootholdAnchor)floor.SecondDot);
        TileAutoBrushTests.Rectangle(new TileAutoBrush(board, palette, false));
        TileFootholdGenerator.Bake(board);
        Assert.True(TileFootholdGenerator.Locked(board.SelectedLayer));
        Assert.Equal(10, board.BoardItems.FootholdLines.Count);
        Assert.All(board.BoardItems.FootholdLines, f => Assert.Equal(4, f.PlatformNumber));
        board.UndoRedoMan.Undo();
        Assert.False(TileFootholdGenerator.Locked(board.SelectedLayer));
        Assert.Same(floor, Assert.Single(board.BoardItems.FootholdLines));
        board.UndoRedoMan.Redo();
        var anchor = board.BoardItems.FHAnchors.Last();
        anchor.Move(333, 444);
        var brush = new TileAutoBrush(board, palette, false, true);
        brush.Begin(new Point(90, 60), true);
        brush.Finish();
        Assert.Contains(anchor, board.BoardItems.FHAnchors);
        Assert.Equal((333, 444), (anchor.X, anchor.Y));
        Assert.Contains(floor, board.BoardItems.FootholdLines);
    });

    [Fact]
    public void GroupingProtectsGeneratedMembersFromSubsequentStrokes() => TerrainBoard.Run(board =>
    {
        var brush = new TileAutoBrush(board, TileAutoBrushTests.Palette(), false, true);
        TileAutoBrushTests.Rectangle(brush);
        var original = board.BoardItems.TileObjs.Cast<BoardItem>().Concat(board.BoardItems.FHAnchors).ToArray();
        foreach (var item in original) item.Selected = true;
        board.Groups.GroupSelection("platform");
        board.Mouse.SelectionMode();
        brush.Begin(new Point(10, 10), true);
        brush.Finish();
        brush.Begin(new Point(400, 50), false);
        brush.Finish();
        Assert.All(original, item => Assert.Contains(item, board.BoardItems.Items));
        Assert.Equal(original.Length, board.Groups.LiveMembers(Assert.Single(board.Groups.Roots)).Length);
    });

    [Fact]
    public void SteppedTerrainConnectsTheSlopeBetweenBothFloors() => TerrainBoard.Run(board =>
    {
        var brush = new TileAutoBrush(board, TileAutoBrushTests.Palette(), true, true);
        brush.Begin(new Point(0, 0), false);
        brush.Continue(new Point(180, 0));
        brush.Continue(new Point(180, -60));
        brush.Continue(new Point(90, -60));
        brush.Finish();
        AssertChain(board, 6);
        var slope = Assert.Single(board.BoardItems.FootholdLines, line =>
            !line.IsWall && line.FirstDot.Y != line.SecondDot.Y);
        Assert.Equal((90, 0, 180, -60), (slope.FirstDot.X, slope.FirstDot.Y, slope.SecondDot.X, slope.SecondDot.Y));
    });

    [Fact]
    public void FillOnlySetHasNoInteriorWalls() => TerrainBoard.Run(board =>
    {
        var brush = new TileAutoBrush(board, TileAutoBrushTests.Palette().Where(t => t.u == "bsc"), false, true);
        TileAutoBrushTests.Rectangle(brush);
        AssertChain(board, 10);
        Assert.All(board.BoardItems.FootholdLines.Where(f => f.IsWall),
            f => Assert.True(f.FirstDot.X is -180 or 180));
    });

    [Fact]
    public void ManualSlopeRespectsAuthoredOffsets() => TerrainBoard.Run(board =>
    {
        TileInfo info = TileAutoBrushTests.Palette().Single(t => t.u == "slLU");
        info.FootholdOffsets.AddRange([new(-90, -25), new(-45, -55), new(0, -85)]);
        board.BoardItems.Add(new TileInstance(info, board.SelectedLayer, board, 100, 100, 0, 0), false);
        TileFootholdGenerator.Bake(board);
        AssertChain(board, 2);
        Assert.Contains(board.BoardItems.FHAnchors, dot => dot.X == 55 && dot.Y == 45);
    });

    [Fact]
    [Trait("Category", "OptInRealData")]
    public void GrassySoilChainsSurviveNativeImgAndRuntimeSnapshot()
    {
        string? root = Environment.GetEnvironmentVariable("HACREATOR_TERRAIN_TEST_IMG_ROOT");
        if (string.IsNullOrEmpty(root)) return;
        TerrainBoard.Run(board =>
        {
            var previous = Program.InfoManager;
            using var source = new ImgFileSystemDataSource(root);
            try
            {
                Program.InfoManager = new WzInformationManager();
                Program.InfoManager.TileSets["grassySoil"] = source.GetImageByPath("Map/Tile/grassySoil.img");
                TileAutoBrushTests.Rectangle(new TileAutoBrush(board, TileAutoBrush.LoadPalette("grassySoil"), true, true));
                AssertChain(board, 14);
                Assert.Contains(board.BoardItems.FHAnchors, a => a.X == -219 && a.Y == -85);
                var saver = new MapSaver(board);
                typeof(MapSaver).GetMethod("CreateImage", System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance)!.Invoke(saver, null);
                saver.SaveLayers();
                saver.SaveFootholds();
                using var img = saver.MapImage;
                var bounds = new WzSubProperty("info");
                bounds.AddProperty(new WzIntProperty("VRLeft", -600));
                bounds.AddProperty(new WzIntProperty("VRRight", 600));
                bounds.AddProperty(new WzIntProperty("VRTop", -400));
                bounds.AddProperty(new WzIntProperty("VRBottom", 400));
                img.AddProperty(bounds);
                img.Changed = true;
                var bytes = WzImgSerializer.CreateForImgExtraction().SerializeImage(img);
                using var reopened = new WzImgDeserializer(false).WzImageFromIMGBytes(bytes, WzMapleVersion.BMS, img.Name, false);
                Assert.True(reopened.ParseImage());
                var copy = new Board(board.MapSize, board.CenterPoint, board.ParentControl, true, board.Menu,
                    board.VisibleTypes, board.EditedTypes);
                copy.CreateMapLayers();
                MapLoader.LoadLayers(reopened, copy);
                MapLoader.LoadFootholds(reopened, copy);
                Assert.Equal(30, copy.BoardItems.TileObjs.Count);
                AssertChain(copy, 14);
                using var snapshot = new BoardSnapshotBuilder(_ => false).Create(copy);
                Assert.Equal(30, snapshot.Tiles.Count);
                Assert.Equal(14, snapshot.Footholds.Count);
                var assets = new Moq.Mock<IRuntimeAssetSource>();
                assets.Setup(s => s.FindImage("Map", "Tile/grassySoil.img")).Returns(Program.InfoManager.TileSets["grassySoil"]);
                using var decoded = new WzRuntimeMapReader().Read(reopened, new WzRuntimeMapReaderOptions
                {
                    MapId = 100000001, AssetSource = assets.Object
                });
                Assert.Equal(snapshot.Tiles.Count, decoded.Tiles.Count);
                Assert.Equal(snapshot.Footholds.OrderBy(f => f.Number).Select(f => (f.Number, f.Previous, f.Next, f.X1, f.Y1, f.X2, f.Y2)),
                    decoded.Footholds.OrderBy(f => f.Number).Select(f => (f.Number, f.Previous, f.Next, f.X1, f.Y1, f.X2, f.Y2)));
            }
            finally { Program.InfoManager = previous; }
        });
    }
}
