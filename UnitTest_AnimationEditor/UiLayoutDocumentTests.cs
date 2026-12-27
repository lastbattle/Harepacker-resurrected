using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using CheckBox = System.Windows.Controls.CheckBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using TreeView = System.Windows.Controls.TreeView;
using Button = System.Windows.Controls.Button;
using WpfPoint = System.Windows.Point;
using System.Runtime.ExceptionServices;
using HaCreator.GUI.FrameAnimation;
using WpfImage = System.Windows.Controls.Image;
using ButtonState = HaCreator.GUI.UiLayout.ButtonState;
using HaCreator.GUI.UiLayout;
using MapleLib.Img;
using MapleLib.WzLib;
using MapleLib.WzLib.WzProperties;
using Point = System.Drawing.Point;

namespace UnitTest_AnimationEditor;

public sealed class UiLayoutDocumentTests
{
    [Fact]
    public void MovePreservesFrameOffsetsAndUndoAcrossSave()
    {
        using var image = new WzImage("Dialog.img");
        var dialog = new WzSubProperty("Dialog");
        image.AddProperty(dialog);
        var button = new WzSubProperty("button:ok");
        dialog.AddProperty(button);
        foreach (string name in new[] { "normal", "mouseOver", "pressed", "disabled" })
        {
            var state = new WzSubProperty(name);
            button.AddProperty(state);
            var frame = new WzCanvasProperty("0");
            frame.AddProperty(new WzVectorProperty("origin", name == "pressed" ? 1 : 0, 4));
            state.AddProperty(frame);
            state.AddProperty(new WzCanvasProperty("1"));
        }
        var document = new UiLayoutDocument(image);
        var control = Assert.Single(Assert.Single(document.Roots).Layers());
        Assert.True(control.IsButton);
        Assert.Equal("mouseOver", control.Preview(ButtonState.Hover)!.Parent!.Name);
        var pressed = control.Preview(ButtonState.Pressed)!;
        document.Move(control, ButtonState.Hover, 12, -3);
        Assert.Equal(new Point(-11, 7), document.Origin(pressed));
        Assert.Equal(new Point(1, 4), pressed.Vector("origin")!.Pos);
        document.Undo();
        Assert.False(document.Dirty);
        document.Redo();
        Assert.Throws<IOException>(() => document.Save(_ => throw new IOException()));
        Assert.Equal(new Point(1, 4), pressed.Vector("origin")!.Pos);
        Assert.Null(control.Origins().Last().Vector("origin"));
        Assert.True(document.Dirty);
        document.Save(_ => { });
        Assert.False(document.Dirty);
        Assert.Equal(new Point(-11, 7), pressed.Vector("origin")!.Pos);
        Assert.Equal(new Point(-12, 3), control.Origins().Last().Vector("origin")!.Pos);
        document.Undo();
        Assert.True(document.Dirty);
        document.Redo();
        Assert.False(document.Dirty);
        document.Undo();
        document.Save(_ => { });
        Assert.Null(control.Origins().Last().Vector("origin"));
        document.Move(control, ButtonState.Normal, 1, 1);
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void BoundsAreIndependentAndReversible()
    {
        using var image = new WzImage("Bounds.img");
        var group = new WzSubProperty("hitbox");
        var lt = new WzVectorProperty("lt", 1, 2);
        group.AddProperty(lt);
        group.AddProperty(new WzVectorProperty("rb", 11, 12));
        image.AddProperty(group);
        var document = new UiLayoutDocument(image);
        var node = Assert.Single(document.Roots);
        document.Resize(node, "lt", new Point(-4, 3));
        Assert.Equal(new Point(1, 2), lt.Pos);
        Assert.Equal(new Point(-4, 3), document.Corner(lt));
        document.Undo();
        Assert.False(document.Dirty);
        document.Redo();
        document.Save(_ => { });
        Assert.Equal(new Point(-4, 3), lt.Pos);
        Assert.Equal(new Point(11, 12), node.Vector("rb")!.Pos);
    }

    [Fact]
    public void AliasesCannotMutateTheirSharedSource()
    {
        using var image = new WzImage("Linked.img");
        var root = new WzSubProperty("root");
        image.AddProperty(root);
        root.AddProperty(new WzCanvasProperty("original"));
        root.AddProperty(new WzUOLProperty("linked", "original"));
        var document = new UiLayoutDocument(image);
        var alias = document.Roots.Single().Children.Single(c => c.Name == "linked");
        Assert.True(alias.IsAlias);
        document.Move(alias, ButtonState.Normal, 10, 10);
        Assert.False(document.Dirty);
        document.Move(document.Roots.Single().Children.First(), ButtonState.Normal, 3, 7);
        Assert.Equal(new Point(-3, -7), document.Origin(alias));
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var node in Visuals<T>(child)) yield return node;
        }
    }

    [Fact]
    public void VisibilityCheckboxesIsolateArtworkAndRememberEachDialog()
    {
        RunOnSta(() =>
        {
            static WzCanvasProperty Frame(string name) => new(name)
            {
                PngProperty = new WzPngProperty { PNG = new System.Drawing.Bitmap(24, 16) }
            };
            using var image = new WzImage("Layers.img");
            var dialog = new WzSubProperty("Dialog");
            var group = new WzSubProperty("controls");
            var button = new WzSubProperty("ok");
            button.AddProperty(Frame("normal"));
            button.AddProperty(Frame("pressed"));
            group.AddProperty(button);
            group.AddProperty(Frame("icon"));
            dialog.AddProperty(Frame("background"));
            dialog.AddProperty(group);
            image.AddProperty(dialog);
            image.AddProperty(Frame("Other"));
            using var document = new UiLayoutDocument(image);
            var asset = new AnimationAssetDescriptor { ImageName = image.Name, Category = "UI" };
            // InputHitTest requires a presentation source. Keep the test window off the desktop.
            var editor = new UiLayoutEditor([asset], null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                ShowActivated = false, ShowInTaskbar = false
            };
            editor.Show();
            Assert.False(editor.ToggleAll.IsEnabled);
            editor.ShowDocument(asset, document);
            var tree = editor.Hierarchy;
            tree.UpdateLayout();
            foreach (string name in new[] { "Dialog", "controls", "ok" })
            {
                var item = Visuals<TreeViewItem>(tree).Single(i => ((LayoutNode)i.DataContext).Name == name);
                item.IsExpanded = true;
                tree.UpdateLayout();
            }
            CheckBox Toggle(string name) => Visuals<CheckBox>(tree).Single(c => c.DataContext is LayoutNode n && n.Name == name);
            WpfImage Art(string name) => editor.Surface.Children.OfType<WpfImage>().Single(i => ((LayoutNode)i.Tag).Name == name);
            void Check(string name)
            {
                var box = Toggle(name);
                box.SetCurrentValue(CheckBox.IsCheckedProperty, box.IsChecked != true);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            Assert.Equal("Hide all", editor.ToggleAll.Content);
            Assert.Equal(Visibility.Collapsed, Toggle("pressed").Visibility);
            Assert.True(Toggle("ok").IsChecked);
            var top = Art("ok");
            var underneath = Art("icon");
            editor.UpdateLayout();
            var point = new WpfPoint(Canvas.GetLeft(top) + 4, Canvas.GetTop(top) + 4);
            Assert.Same(top, editor.Surface.InputHitTest(point));
            Visuals<TreeViewItem>(tree).Single(i => i.DataContext == top.Tag).IsSelected = true;
            Assert.True(editor.ApplyButton.IsEnabled);
            Check("ok");
            editor.UpdateLayout();
            Assert.Same(underneath, editor.Surface.InputHitTest(point));
            Assert.False(editor.ApplyButton.IsEnabled);
            Assert.Empty(editor.Surface.Children.OfType<Canvas>().Single().Children);
            Assert.Null(Toggle("controls").IsChecked);
            Assert.Null(Toggle("Dialog").IsChecked);
            Assert.Equal("Show all", editor.ToggleAll.Content);
            Check("controls");
            Assert.Same(top, Art("ok"));
            Assert.True(Toggle("Dialog").IsChecked);
            Assert.True(editor.ApplyButton.IsEnabled);
            Check("controls");
            Assert.Equal(Visibility.Hidden, underneath.Visibility);
            Assert.Equal(Visibility.Visible, Art("background").Visibility);
            Assert.False(Toggle("ok").IsChecked);
            Check("icon");
            editor.States.SelectedItem = ButtonState.Pressed;
            editor.Zoom.SelectedIndex = 2;
            editor.Resolution.SelectedIndex = 1;
            Assert.Equal(Visibility.Hidden, Art("ok").Visibility);
            Assert.Equal(Visibility.Visible, Art("icon").Visibility);
            editor.Roots.SelectedIndex = 1;
            Assert.Equal(Visibility.Visible, Art("Other").Visibility);
            Click(editor.ToggleAll);
            Assert.Equal(Visibility.Hidden, Art("Other").Visibility);
            editor.Roots.SelectedIndex = 0;
            Assert.Equal(Visibility.Hidden, Art("ok").Visibility);
            Assert.Equal(Visibility.Visible, Art("icon").Visibility);
            Click(editor.ToggleAll);
            Assert.All(editor.Surface.Children.OfType<WpfImage>(), i => Assert.Equal(Visibility.Visible, i.Visibility));
            Click(editor.ToggleAll);
            Assert.All(editor.Surface.Children.OfType<WpfImage>(), i => Assert.Equal(Visibility.Hidden, i.Visibility));
            Assert.False(document.Dirty);
            Assert.False(document.CanUndo);
            editor.ShowDocument(asset, new UiLayoutDocument(image));
            Assert.All(editor.Surface.Children.OfType<WpfImage>(), i => Assert.Equal(Visibility.Visible, i.Visibility));
            editor.Close();
        });
    }

    private static void Drag(UiLayoutEditor editor, UIElement hit, Action move)
    {
        hit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Mouse.MouseDownEvent });
        move();
        editor.Surface.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 1) { RoutedEvent = Mouse.MouseMoveEvent });
        editor.Surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 2, MouseButton.Left)
            { RoutedEvent = Mouse.MouseUpEvent });
    }

    [Fact]
    public void BoundsHandleDragAndHistoryUseRoutedInput()
    {
        RunOnSta(() =>
        {
            using var image = new WzImage("Bounds.img");
            var group = new WzSubProperty("hitbox");
            var lt = new WzVectorProperty("lt", 12, 19);
            group.AddProperty(lt);
            group.AddProperty(new WzVectorProperty("rb", 45, 53));
            image.AddProperty(group);
            using var document = new UiLayoutDocument(image);
            var cursor = new WpfPoint(12, 19);
            var asset = new AnimationAssetDescriptor { ImageName = image.Name, Category = "UI" };
            var editor = new UiLayoutEditor([asset], null, _ => cursor);
            editor.ShowDocument(asset, document);
            editor.Hierarchy.RaiseEvent(new RoutedPropertyChangedEventArgs<object>(
                null!, document.Roots.Single(), TreeView.SelectedItemChangedEvent));
            var overlay = editor.Surface.Children.OfType<Canvas>().Single();
            var handle = overlay.Children.OfType<System.Windows.Shapes.Rectangle>().Single(r => Equals(r.Tag, "lt"));
            Drag(editor, handle, () => cursor = new WpfPoint(22, 16));
            Assert.Equal(new Point(22, 16), document.Corner(lt));
            Click(editor.UndoButton);
            Assert.False(document.Dirty);
            Click(editor.RedoButton);
            Assert.Equal(new Point(22, 16), document.Corner(lt));
            Click(editor.ToggleAll);
            Assert.Empty(overlay.Children);
            Click(editor.ToggleAll);
            Assert.Contains(overlay.Children.OfType<System.Windows.Shapes.Rectangle>(), r => Equals(r.Tag, "lt"));
            Click(editor.UndoButton);
            editor.Close();
            Assert.Equal("Bounds.img", image.Name);
        });
    }

    [Fact]
    public void SwitchingAndClosingReleasePrivatelyLoadedImageReaders()
    {
        string root = Directory.CreateTempSubdirectory("HaCreatorLayout_").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "UI"));
            using var fixture = new WzImage("Dialog.img");
            var box = new WzSubProperty("box");
            box.AddProperty(new WzVectorProperty("lt", 1, 2));
            fixture.AddProperty(box);
            MapleLib.WzLib.Serializer.WzImgSerializer.CreateForImgExtraction()
                .SerializeImage(fixture, Path.Combine(root, "UI", fixture.Name));
            using var source = new ImgFileSystemDataSource(root);
            RunOnSta(() =>
            {
                var asset = new AnimationAssetDescriptor { ImageName = fixture.Name, Category = "UI" };
                var editor = new UiLayoutEditor([asset], source);
                var first = UiLayoutDocument.OpenImg(source, fixture.Name);
                editor.ShowDocument(asset, first);
                var second = UiLayoutDocument.OpenImg(source, fixture.Name);
                editor.ShowDocument(asset, second);
                Assert.Null(first.Image.Name);
                Assert.Equal(fixture.Name, second.Image.Name);
                editor.Close();
                Assert.Null(second.Image.Name);
            });
        }
        finally { Directory.Delete(root, true); }
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "WPF interaction timed out.");
        failure?.Throw();
    }

    [Fact]
    [Trait("Category", "OptInRealData")]
    public void CopiedUiWindowRoundTripsAllLocalButtonStates()
    {
        string? input = Environment.GetEnvironmentVariable("HACREATOR_UI_TEST_IMG_ROOT");
        if (string.IsNullOrWhiteSpace(input)) return;
        const string path = "UI/UIWindow2.img";
        string root = Directory.CreateTempSubdirectory("HaCreatorLayout_").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "UI"));
            File.Copy(Path.Combine(input, "manifest.json"), Path.Combine(root, "manifest.json"));
            File.Copy(Path.Combine(input, path), Path.Combine(root, path));
            string buttonPath;
            Dictionary<string, Point> expected;
            int layerCount;
            using (var source = new ImgFileSystemDataSource(root))
            {
                var document = UiLayoutDocument.OpenImg(source, "UIWindow2.img");
                var layers = document.Roots.SelectMany(r => r.Layers()).ToArray();
                layerCount = layers.Length;
                var button = layers.First(b => b.IsButton && b.Children.Count >= 3 &&
                    b.Children.Any(c => c.Name == "mouseOver") && b.Children.Any(c => c.Name == "pressed") &&
                    document.CanMove(b, ButtonState.Normal) && document.CanMove(b, ButtonState.Hover));
                buttonPath = button.Path;
                using var bitmap = Assert.IsType<WzCanvasProperty>(button.Preview(ButtonState.Normal)!.Property).GetLinkedWzCanvasBitmap();
                Assert.True(bitmap.Width > 0);
                expected = button.Origins().ToDictionary(f => f.Path, f =>
                    new Point(document.Origin(f).X - 17, document.Origin(f).Y + 8));
                RunOnSta(() =>
                {
                    var cursor = new WpfPoint(12, 12);
                    var asset = new AnimationAssetDescriptor { ImageName = document.Image.Name, Category = "UI" };
                    var editor = new UiLayoutEditor([asset], source, _ => cursor);
                    editor.ShowDocument(asset, document);
                    LayoutNode dialog = button;
                    while (dialog.Parent != null) dialog = dialog.Parent;
                    editor.Roots.SelectedItem = dialog;
                    foreach (var state in Enum.GetValues<ButtonState>())
                    {
                        editor.States.SelectedItem = state;
                        var image = Assert.Single(editor.Surface.Children.OfType<WpfImage>(), i => i.Tag == button);
                        Assert.Equal(button.Preview(state)!.Path, image.ToolTip);
                    }
                    editor.Resolution.SelectedIndex = 3;
                    Assert.True(editor.Surface.Width >= 1920 && editor.Surface.Height >= 1080);
                    editor.States.SelectedItem = ButtonState.Normal;
                    var hit = editor.Surface.Children.OfType<WpfImage>().Single(i => i.Tag == button);
                    double left = Canvas.GetLeft(hit), top = Canvas.GetTop(hit);
                    Drag(editor, hit, () => cursor = new WpfPoint(29, 4));
                    Assert.Equal(left + 17, Canvas.GetLeft(hit));
                    Assert.Equal(top - 8, Canvas.GetTop(hit));
                    Click(editor.UndoButton);
                    Assert.Equal(left, Canvas.GetLeft(hit));
                    Assert.False(document.Dirty);
                    Click(editor.RedoButton);
                    Assert.Equal(expected, button.Origins().ToDictionary(f => f.Path, document.Origin));
                    Click(editor.ToggleAll);
                    Assert.Equal(Visibility.Hidden, hit.Visibility);
                    Click(editor.SaveButton);
                    Assert.False(document.Dirty);
                    editor.Close();
                    Assert.Same(document.Image, source.GetImageByPath(path));
                    Assert.Equal("UIWindow2.img", document.Image.Name);
                });
            }
            using var reopened = new ImgFileSystemDataSource(root);
            var saved = new UiLayoutDocument(reopened.GetImageByPath(path));
            var savedLayers = saved.Roots.SelectMany(r => r.Layers()).ToArray();
            Assert.Equal(layerCount, savedLayers.Length);
            var reopenedButton = Assert.Single(savedLayers, b => b.Path == buttonPath);
            Assert.True(reopenedButton.IsShown);
            Assert.Equal(expected, reopenedButton.Origins().ToDictionary(f => f.Path, saved.Origin));
        }
        finally { Directory.Delete(root, true); }
    }
}
