using HaCreator;
using HaCreator.MapEditor;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.TilesDesign;
using HaCreator.Wz;
using MapleLib.Img;
using Point = Microsoft.Xna.Framework.Point;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class TileAutoBrushTests
{
    internal static TileInfo[] Palette(int mag = 1) => TileAutoBrushResolver.Categories.Select(c =>
        new TileInfo(null, default, "soil", c, "0", mag, 0, null)).ToArray();

    internal static void Rectangle(TileAutoBrush brush)
    {
        brush.Begin(new Point(-180, -60), false);
        brush.Continue(new Point(90, -60));
        brush.Continue(new Point(90, 0));
        brush.Continue(new Point(-180, 0));
        brush.Continue(new Point(-180, 60));
        brush.Continue(new Point(90, 60));
        brush.Finish();
    }

    [Fact]
    public void FastDragAndEraseRestoreExactTilesWithOneUndoPerStroke() => TerrainBoard.Run(board =>
    {
        var brush = new TileAutoBrush(board, Palette(), false);
        Rectangle(brush);
        var original = board.SelectedLayer.Items.ToHashSet();
        Assert.True(board.Dirty);
        Assert.Equal(30, original.Count);
        Assert.Single(board.UndoRedoMan.UndoList);
        Assert.Equal(original.Count, board.BoardItems.TileObjs.Count);
        board.UndoRedoMan.Undo();
        Assert.Empty(board.BoardItems.TileObjs);
        Assert.Empty(board.SelectedLayer.Items);
        Assert.Null(board.SelectedLayer.tS);
        board.UndoRedoMan.Redo();
        Assert.True(original.SetEquals(board.SelectedLayer.Items));
        brush.Begin(new Point(-1, -1), true);
        brush.Continue(new Point(1, -1));
        brush.Finish();
        Assert.Equal(2, board.UndoRedoMan.UndoList.Count);
        Assert.Equal(10, board.SelectedLayer.Items.Count(t => ((TileInfo)t.BaseInfo).u == "bsc"));
        Assert.Contains(board.SelectedLayer.Items, t => t.X == -90 && t.Y == 0 && ((TileInfo)t.BaseInfo).u == "enH0");
        var erased = board.SelectedLayer.Items.ToHashSet();
        board.UndoRedoMan.Undo();
        Assert.True(original.SetEquals(board.BoardItems.TileObjs));
        board.UndoRedoMan.Redo();
        Assert.True(erased.SetEquals(board.BoardItems.TileObjs));
    });

    [Fact]
    public void ZoomedCanvasRoutesBothMouseButtonsAndFinishesEachStroke() => TerrainBoard.Run(board =>
    {
        var view = board.ParentControl;
        view.SelectedBoard = board;
        board.Zoom = 0.5f;
        board.Mouse.SetAutoBrush(new TileAutoBrush(board, Palette(), false));
        void Send(string name, MouseButtons button, int x)
        {
            var handler = typeof(MultiBoard).GetMethod("DxContainer_Mouse" + name,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            handler.Invoke(view, [view, new MouseEventArgs(button, 1, (600 + x) / 2, 205, 0)]);
        }
        Send("Down", MouseButtons.Left, 10);
        Send("Move", MouseButtons.Left, 285);
        Send("Up", MouseButtons.Left, 285);
        Assert.Single(board.UndoRedoMan.UndoList);
        Assert.Equal(4, board.SelectedLayer.Items.Count(i => ((TileInfo)i.BaseInfo).u == "bsc"));
        Send("Down", MouseButtons.Right, 100);
        Send("Move", MouseButtons.Right, 190);
        Send("Click", MouseButtons.Right, 190);
        Send("Up", MouseButtons.Right, 190);
        Assert.Equal(2, board.UndoRedoMan.UndoList.Count);
        Assert.Equal(2, board.SelectedLayer.Items.Count(i => ((TileInfo)i.BaseInfo).u == "bsc"));
        board.Mouse.SelectionMode();
        Assert.Null(board.Mouse.AutoBrush);
    });

    [Fact]
    public void MagnificationAndManualTilesAreRespected() => TerrainBoard.Run(board =>
    {
        var palette = Palette(2);
        var manual = new TileInstance(palette[0], board.SelectedLayer, board, 0, 0, 0, 0);
        board.BoardItems.Add(manual, false);
        var brush = new TileAutoBrush(board, palette, false);
        brush.Begin(new Point(-1, -1), false);
        brush.Continue(new Point(179, -1));
        brush.Finish();
        Assert.Contains(board.SelectedLayer.Items, t => t.X == -180 && t.Y == -120);
        Assert.Equal(3, board.SelectedLayer.Items.Count(t => ((TileInfo)t.BaseInfo).u == "bsc"));
        brush.Begin(new Point(0, 0), true);
        brush.Finish();
        Assert.Single(board.UndoRedoMan.UndoList);
        board.UndoRedoMan.Undo();
        Assert.Same(manual, Assert.Single(board.BoardItems.TileObjs));
    });

    [Fact]
    [Trait("Category", "OptInRealData")]
    public void GrassySoilUsesActualCanvasVariants()
    {
        var root = Environment.GetEnvironmentVariable("HACREATOR_TERRAIN_TEST_IMG_ROOT");
        if (string.IsNullOrEmpty(root)) return;
        TerrainBoard.Run(board =>
        {
            var previous = Program.InfoManager;
            using var source = new ImgFileSystemDataSource(root);
            try
            {
                Program.InfoManager = new WzInformationManager();
                Program.InfoManager.TileSets["grassySoil"] = source.GetImageByPath("Map/Tile/grassySoil.img");
                var palette = TileAutoBrush.LoadPalette("grassySoil").ToArray();
                Assert.Equal(11, palette.Length);
                Assert.All(palette, info => Assert.True(info.Width > 0 && info.Height > 0));
                Rectangle(new TileAutoBrush(board, palette, true));
                Assert.Equal(30, board.BoardItems.TileObjs.Count);
                Assert.Equal("grassySoil", board.SelectedLayer.tS);
            }
            finally { Program.InfoManager = previous; }
        });
    }
}
