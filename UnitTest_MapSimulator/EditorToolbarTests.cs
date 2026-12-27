using HaCreator.GUI;
using HaCreator.GUI.Localization;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MenuItem = System.Windows.Controls.MenuItem;
using Program = HaCreator.Program;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class EditorToolbarTests
{
    [Theory]
    [InlineData("en-US", 1024)]
    [InlineData("en-US", 1111)]
    [InlineData("ja-JP", 1111)]
    [InlineData("zh-CN", 1111)]
    [InlineData("ko-KR", 1111)]
    public void AllEditorsAndPreviewFitWithLongMapName(string culture, int width) => TerrainBoard.Run(_ =>
    {
        var previous = Program.HaEditorWindow;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var editor = new HaEditor();
            var entries = editor.editorsMenu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(7, entries.Length);
            Assert.Contains(entries, item => Equals(item.Header, LocExtension.Get("Editor_UiLayout")));
            Assert.Contains(entries, item => item.Command == HaEditor.ShowWorldMapEditorWindow);
            Assert.Equal(5, entries.Count(item => item.Command != null));
            Assert.All(entries, item => Assert.False(string.IsNullOrWhiteSpace(item.Header as string)));

            var bar = editor.commandBar;
            editor.currentMapName.Text = new string('M', 160);
            bar.Measure(new System.Windows.Size(width, 52));
            bar.Arrange(new Rect(0, 0, width, 52));
            bar.UpdateLayout();
            var grid = Assert.IsType<Grid>(bar.Child);
            var actions = Assert.IsType<StackPanel>(grid.Children.Cast<UIElement>().Single(e => Grid.GetColumn(e) == 3));
            var preview = Assert.IsType<System.Windows.Controls.Button>(actions.Children[actions.Children.Count - 1]);
            Assert.Same(HaEditor.MapSim, preview.Command);
            Assert.True(preview.ActualWidth > 30);
            Assert.True(preview.TranslatePoint(new System.Windows.Point(preview.ActualWidth, 0), bar).X <= width);
            Assert.True(editor.currentMapName.ActualWidth > 0);
            Assert.True(editor.currentMapName.TranslatePoint(new System.Windows.Point(editor.currentMapName.ActualWidth, 0), bar).X
                <= actions.TranslatePoint(default, bar).X);
            Assert.Equal(TextTrimming.CharacterEllipsis, editor.currentMapName.TextTrimming);
        }
        finally { Program.HaEditorWindow = previous; }
    });
}
