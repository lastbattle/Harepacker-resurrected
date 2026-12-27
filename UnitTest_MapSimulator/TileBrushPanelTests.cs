using HaCreator.GUI;
using HaCreator.MapEditor;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Input;
using HaCreator.Wz;
using MapleLib.WzLib;
using MapleLib.WzLib.WzProperties;
using MapleLib.WzLib.WzStructure.Data;
using System.Windows;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Program = HaCreator.Program;
using Point = Microsoft.Xna.Framework.Point;
using Rectangle = Microsoft.Xna.Framework.Rectangle;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class TileBrushPanelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChoosingTilesStartsBrushAndItsActualStateControlsFeedback(bool existingSet) => TerrainBoard.Run(_ =>
    {
        var old = (Program.InfoManager, Program.HaEditorWindow);
        using var bitmap = new System.Drawing.Bitmap(90, 60);
        using var image = new WzImage("soil.img") { Parsed = true };
        try
        {
            var category = new WzSubProperty("bsc");
            category.AddProperty(new WzCanvasProperty("0")
            {
                HCTag = new TileInfo(bitmap, default, "soil", "bsc", "0", 1, 0, null)
            });
            image.AddProperty(new WzSubProperty("info"));
            image.AddProperty(category);
            Program.InfoManager = new WzInformationManager();
            Program.InfoManager.TileSets["soil"] = image;
            var editor = new HaEditor();
            var view = editor.multiBoard;
            var board = new Board(new Point(1200, 800), new Point(600, 400), view, true, null, ItemTypes.All, ItemTypes.All);
            board.CreateMapLayers();
            board.SelectedLayerIndex = 0;
            board.SelectedLayer.zMList.Add(0);
            if (existingSet) board.SelectedLayer.tS = "soil";
            view.SelectedBoard = board;
            editor.hcsm = new HaCreatorStateManager(view, editor, editor.tabControl1, new InputHandler(view), editor.editorPanel,
                editor.textblock_CursorX, editor.textblock_CursorY, editor.textblock_RCursorX, editor.textblock_RCursorY, editor.textblock_selectedItem);
            var panel = editor.tilePanel;
            Assert.Null(board.Mouse.AutoBrush);
            editor.tileToolRadioButton.IsChecked = true;
            Assert.True(editor.tileExpander.IsExpanded);
            if (!existingSet)
            {
                Assert.Null(board.Mouse.AutoBrush);
                Assert.False(panel.brushToggle.IsChecked);
                panel.tileSetList.SelectedItem = "soil";
            }
            Assert.True(panel.brushToggle.IsChecked);
            panel.brushToggle.ApplyTemplate();
            var badge = Assert.IsType<System.Windows.Controls.TextBlock>(
                panel.brushToggle.Template.FindName("state", panel.brushToggle));
            Assert.Contains("ON", badge.Text);
            Assert.Contains("Right-drag", panel.brushHint.Text);
            Assert.Same(Cursors.Cross, view.DxContainer.Cursor);
            var brush = Assert.IsType<HaCreator.MapEditor.TilesDesign.TileAutoBrush>(board.Mouse.AutoBrush);
            Assert.Equal(new Rectangle(-90, -120, 90, 60), brush.PreviewBounds(new Point(-1, -61)));
            brush.Begin(new Point(22, 20), true);
            Assert.True(brush.IsErasing);
            brush.Finish();
            Assert.False(brush.IsErasing);
            Assert.Empty(board.UndoRedoMan.UndoList);

            panel.brushFootholds.IsChecked = true;
            panel.brushFootholds.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.NotSame(brush, board.Mouse.AutoBrush);
            board.Mouse.AutoBrush.Begin(new Point(40, 20), false);
            board.Mouse.AutoBrush.Finish();
            Assert.Equal(3, board.BoardItems.FootholdLines.Count);
            Assert.Single(board.UndoRedoMan.UndoList);

            panel.brushToggle.IsChecked = false;
            panel.brushToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Null(board.Mouse.AutoBrush);
            Assert.Equal("OFF", badge.Text);
            Assert.Same(Cursors.Default, view.DxContainer.Cursor);
            Assert.Equal(MouseState.Selection, board.Mouse.State);
            panel.brushToggle.IsChecked = true;
            panel.brushToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.NotNull(board.Mouse.AutoBrush);
            view.DxContainer_KeyDown(view, new KeyEventArgs(Keys.Escape));
            Assert.Null(board.Mouse.AutoBrush);
            Assert.False(panel.brushToggle.IsChecked);
            editor.tileExpander.IsExpanded = false;
            editor.selectionToolRadioButton.IsChecked = true;
            editor.tileExpander.IsExpanded = true;
            Assert.True(editor.tileToolRadioButton.IsChecked);
            Assert.True(panel.brushToggle.IsChecked);
            var previous = board.Mouse.AutoBrush;
            board.SelectedLayerIndex = 1;
            board.SelectedLayer.zMList.Add(0);
            panel.RefreshBrushForLayer(null);
            Assert.NotNull(board.Mouse.AutoBrush);
            Assert.NotSame(previous, board.Mouse.AutoBrush);
            board.SelectedLayer.tS = "unavailable";
            panel.RefreshBrushForLayer("unavailable");
            Assert.Null(board.Mouse.AutoBrush);
            Assert.False(panel.brushToggle.IsChecked);
            board.SelectedLayerIndex = 0;
            panel.RefreshBrushForLayer("soil");
            Assert.True(panel.brushToggle.IsChecked);
            editor.selectionToolRadioButton.IsChecked = true;
            Assert.False(panel.brushToggle.IsChecked);
            Assert.Null(board.Mouse.AutoBrush);
            panel.brushToggle.IsChecked = true;
            panel.brushToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(editor.tileToolRadioButton.IsChecked);
            Assert.NotNull(board.Mouse.AutoBrush);
            editor.selectionToolRadioButton.IsChecked = true;
            Assert.Null(board.Mouse.AutoBrush);
        }
        finally { (Program.InfoManager, Program.HaEditorWindow) = old; }
    });
}
