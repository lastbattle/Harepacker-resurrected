using HaCreator.GUI.FrameAnimation;
using MapleLib.Converters;
using MapleLib.Img;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace HaCreator.GUI.UiLayout;

public partial class UiLayoutEditor : Window
{
    private readonly AnimationAssetRepository repository = new();
    private readonly IDataSource dataSource;
    private readonly Func<MouseEventArgs, Point> pointerPosition;
    private readonly Func<string, MessageBoxButton, MessageBoxImage, MessageBoxResult> showMessage;
    private readonly Dictionary<LayoutNode, Image> artwork = [];
    private readonly Dictionary<LayoutNode, (int Layout, int Tab)> layoutChoices = [];
    private bool updatingLayout;
    private UiLayoutPreset CurrentLayout => (Layouts.SelectedItem as ComboBoxItem)?.Tag as UiLayoutPreset;
    private int unavailable;
    private readonly Canvas overlay = new();
    private LayoutNode boundsOwner;
    private string dragCorner;
    private System.Drawing.Point cornerPosition;
    private AnimationAssetDescriptor asset;
    private UiLayoutDocument document;
    private LayoutNode selected;
    private Point? dragStart;
    private double anchorX, anchorY;
    private ButtonState State => (ButtonState)States.SelectedIndex;

    public UiLayoutEditor() : this(new AnimationAssetRepository().GetAssets(AnimationAssetKind.UI), Program.DataSource) { }

    internal UiLayoutEditor(IReadOnlyList<AnimationAssetDescriptor> assets, IDataSource source,
        Func<MouseEventArgs, Point> position = null,
        Func<string, MessageBoxButton, MessageBoxImage, MessageBoxResult> message = null)
    {
        InitializeComponent();
        dataSource = source;
        showMessage = message ?? ((text, buttons, icon) => MessageBox.Show(this, text, Title, buttons, icon));
        pointerPosition = position ?? (e => e.GetPosition(Surface));
        States.ItemsSource = Enum.GetValues<ButtonState>();
        States.SelectedIndex = 0;
        Assets.ItemsSource = assets;
        Loaded += (_, _) =>
        {
            if (document == null)
                Assets.SelectedItem = assets.FirstOrDefault(a => a.ImageName == "UIWindow2.img") ?? assets.FirstOrDefault();
        };
        RefreshSelection();
        Status.Text = assets.Count == 0 ? "No UI images found in the current data source." : "Select a UI image.";
    }

    private void AssetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Assets.SelectedItem is not AnimationAssetDescriptor next || next == asset) return;
        try
        {
            if (!ConfirmClose()) return;
            var imgSource = dataSource as ImgFileSystemDataSource ?? (dataSource as HybridDataSource)?.ImgSource;
            var loaded = imgSource != null && imgSource.ImageExists("UI", next.LookupName)
                ? UiLayoutDocument.OpenImg(imgSource, next.LookupName)
                : new UiLayoutDocument(repository.LoadImage(next).image ?? throw new InvalidOperationException("The UI image could not be loaded."));
            ShowDocument(next, loaded);
        }
        catch (Exception ex) { Report(ex); }
        finally
        {
            // A canceled prompt, failed save or unreadable image leaves the old document active.
            if (next != asset) Assets.SelectedItem = asset;
        }
    }

    internal void ShowDocument(AnimationAssetDescriptor next, UiLayoutDocument loaded)
    {
        var previous = document;
        document = loaded;
        asset = next;
        Assets.SelectedItem = next;
        layoutChoices.Clear();
        Roots.ItemsSource = loaded.Roots;
        Roots.SelectedIndex = 0;
        previous?.Dispose();
        if (loaded.Roots.Count == 0)
        {
            Draw();
            Status.Text = "No canvas or bounds found in this image.";
        }
    }

    private bool ConfirmClose()
    {
        if (document?.Dirty != true) return true;
        return showMessage($"Save edits to {asset.ImageName}?",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => SaveDocument(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        document?.Dispose();
        base.OnClosed(e);
    }

    private void OnClosing(object sender, CancelEventArgs e) => e.Cancel = !ConfirmClose();
    private void Report(Exception ex) => showMessage(ex.Message, MessageBoxButton.OK, MessageBoxImage.Error);
    private void Save(object sender, RoutedEventArgs e) => SaveDocument();

    private bool SaveDocument()
    {
        if (document?.Dirty != true) return true;
        try
        {
            using var lease = Program.BeginRuntimeAssetWrite("save UI layout");
            document.Save(image =>
            {
                if (dataSource == null) Program.MarkImageUpdated("UI", image);
                else if (!dataSource.SaveImage("UI", image, asset.LookupName))
                    throw new InvalidOperationException($"Failed to save {asset.WzPath}.");
            });
            RefreshSelection();
            Status.Text = dataSource is null or WzFileDataSource ? "Marked for WZ repacking." : $"Saved {asset.WzPath}.";
            return true;
        }
        catch (Exception ex) { Report(ex); return false; }
    }

    private void RootChanged(object sender, SelectionChangedEventArgs e)
    {
        selected = null;
        Hierarchy.ItemsSource = Roots.SelectedItem is LayoutNode root ? new[] { root } : null;
        Hierarchy.UpdateLayout();
        if (Hierarchy.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem item) item.IsExpanded = true;
        LoadLayouts(Roots.SelectedItem as LayoutNode);
        Draw();
    }

    private void LoadLayouts(LayoutNode root)
    {
        updatingLayout = true;
        try
        {
            Layouts.Items.Clear();
            Layouts.Items.Add(new ComboBoxItem { Content = "All layers" });
            Layouts.Items.Add(new ComboBoxItem { Content = "Custom layers", Visibility = Visibility.Collapsed });
            if (root != null)
                foreach (var view in UiLayoutPreset.Detect(root))
                    Layouts.Items.Add(new ComboBoxItem { Content = view.Label, Tag = view });
            Layouts.IsEnabled = root != null;
            var choice = root == null ? default : layoutChoices.GetValueOrDefault(root);
            Layouts.SelectedIndex = choice.Layout;
            LoadTabs(choice.Tab);
        }
        finally { updatingLayout = false; }
    }

    private void LoadTabs(int index)
    {
        ActiveTab.ItemsSource = CurrentLayout?.Tabs.Select(pair => pair.Active.Name).ToArray();
        TabOptions.Visibility = ActiveTab.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ActiveTab.Items.Count != 0) ActiveTab.SelectedIndex = index;
    }

    private void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingLayout || Roots.SelectedItem is not LayoutNode root) return;
        updatingLayout = true;
        try { LoadTabs(0); }
        finally { updatingLayout = false; }
        if (CurrentLayout is { } view)
        {
            view.Apply(root, 0);
            RevealNode(view.Panel);
        }
        else root.SetShown(true);
        layoutChoices[root] = (Layouts.SelectedIndex, 0);
        RefreshVisibility();
        if (CurrentLayout is { } preset && artwork.TryGetValue(preset.Layers[0], out var frame))
            frame.BringIntoView();
    }

    private void ActiveTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingLayout || ActiveTab.SelectedIndex < 0 || Roots.SelectedItem is not LayoutNode root) return;
        CurrentLayout?.ShowTab(ActiveTab.SelectedIndex);
        layoutChoices[root] = (Layouts.SelectedIndex, ActiveTab.SelectedIndex);
        RefreshVisibility();
    }

    private void RevealNode(LayoutNode node)
    {
        var path = new Stack<LayoutNode>();
        for (var current = node; current != null; current = current.Parent) path.Push(current);
        ItemsControl parent = Hierarchy;
        while (path.TryPop(out var step))
        {
            parent.UpdateLayout();
            if (parent.ItemContainerGenerator.ContainerFromItem(step) is not TreeViewItem item) return;
            if (path.Count != 0 || step == CurrentLayout?.Panel) item.IsExpanded = true;
            if (path.Count == 0)
            {
                item.IsSelected = true;
                item.BringIntoView();
            }
            parent = item;
        }
    }

    private void PreviewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (document != null) Draw();
    }

    private void TreeChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        selected = e.NewValue as LayoutNode;
        for (var node = selected; node != null; node = node.Parent)
            if (node.IsButton) { selected = node; break; }
        RefreshSelection();
    }

    private void ToggleLayer(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: LayoutNode layer })
            ToggleVisibility(layer);
    }

    private void ToggleAllLayers(object sender, RoutedEventArgs e)
    {
        if (Roots.SelectedItem is LayoutNode root) ToggleVisibility(root);
    }

    private void IsolateLayer(object sender, RoutedEventArgs e)
    {
        if (Roots.SelectedItem is not LayoutNode root || selected == null) return;
        root.SetShown(false);
        selected.SetShown(true);
        MarkCustom(root);
    }

    private void ToggleVisibility(LayoutNode node)
    {
        node.SetShown(node.IsShown != true);
        if (Roots.SelectedItem is LayoutNode root) MarkCustom(root);
    }

    private void MarkCustom(LayoutNode root)
    {
        updatingLayout = true;
        try
        {
            Layouts.SelectedIndex = root.IsShown == true ? 0 : 1;
            layoutChoices[root] = (Layouts.SelectedIndex, 0);
            LoadTabs(0);
        }
        finally { updatingLayout = false; }
        RefreshVisibility();
    }

    private void RefreshVisibility()
    {
        if (dragStart != null)
        {
            dragStart = null;
            dragCorner = null;
            if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        }
        // Keep the original extents, stacking order and decoded images when isolating a layer.
        int visible = 0;
        foreach (var (layer, image) in artwork)
        {
            bool show = layer.IsShown == true;
            image.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            if (show) visible++;
        }
        var root = Roots.SelectedItem as LayoutNode;
        ToggleAll.IsEnabled = root != null;
        ToggleAll.Content = root?.IsShown == true ? "Hide all" : "Show all";
        string hint = CurrentLayout == null ? "Dragging a button moves all its local states."
            : "Inferred from the IMG. Game code may place additional controls.";
        Status.Text = $"{visible} of {artwork.Count} layers visible  •  {unavailable} unavailable  •  {hint}";
        RefreshSelection();
    }

    private void Draw()
    {
        Surface.Children.Clear();
        artwork.Clear();
        var (width, height) = Resolution.SelectedIndex switch
        {
            1 => (1024, 768), 2 => (1366, 768), 3 => (1920, 1080), _ => (800, 600)
        };
        double scale = (Zoom.SelectedIndex + 1) * 0.5;
        Surface.LayoutTransform = new ScaleTransform(scale, scale);
        var frame = new Rectangle { Width = width, Height = height, Stroke = Brushes.SlateGray, Fill = Brushes.DarkSlateGray };
        Surface.Children.Add(frame);
        double minX = 0, minY = 0, maxX = width, maxY = height;
        unavailable = 0;
        if (Roots.SelectedItem is LayoutNode root)
        {
            // The window draws its panels first, then controls. Preserve file order for equal z.
            foreach (var layer in root.Layers().OrderBy(layer => layer.IsButton)
                         .ThenBy(layer => layer.Preview(State)?.Depth ?? 0))
            {
                var preview = layer.Preview(State);
                if (preview?.Property is not WzCanvasProperty canvas) continue;
                BitmapSource source;
                try
                {
                    using var bitmap = canvas.GetLinkedWzCanvasBitmap();
                    source = bitmap.ToWpfBitmap();
                }
                catch (Exception) { unavailable++; continue; }
                var image = new Image
                {
                    Source = source, Width = source.PixelWidth, Height = source.PixelHeight,
                    Tag = layer, ToolTip = preview.Path, Cursor = document.CanMove(layer, State) ? Cursors.SizeAll : Cursors.Arrow
                };
                var origin = document.Origin(preview);
                minX = Math.Min(minX, -(double)origin.X);
                minY = Math.Min(minY, -(double)origin.Y);
                maxX = Math.Max(maxX, image.Width - origin.X);
                maxY = Math.Max(maxY, image.Height - origin.Y);
                artwork.Add(layer, image);
                Surface.Children.Add(image);
            }
        }
        anchorX = 32 - minX;
        anchorY = 32 - minY;
        Surface.Width = maxX + anchorX + 32;
        Surface.Height = maxY + anchorY + 32;
        Place(frame, anchorX, anchorY);
        Surface.Children.Add(overlay);
        RefreshVisibility();
    }

    private static void Place(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
    }

    private void RefreshSelection(int dx = 0, int dy = 0)
    {
        overlay.Children.Clear();
        Title = document == null ? "UI Layout Editor" : $"{(document.Dirty ? "*" : "")}{asset.WzPath} — UI Layout Editor";
        SaveButton.IsEnabled = document?.Dirty == true;
        UndoButton.IsEnabled = document?.CanUndo == true;
        RedoButton.IsEnabled = document?.CanRedo == true;
        OriginX.IsEnabled = OriginY.IsEnabled = ApplyButton.IsEnabled = selected?.IsShown == true && document.CanMove(selected, State);
        Isolate.IsEnabled = selected?.Parent != null;
        Selection.Text = selected?.Path ?? "Select a layer";
        Geometry.Text = Bounds.Text = OriginX.Text = OriginY.Text = "";
        foreach (var (layer, image) in artwork)
        {
            var origin = document.Origin(layer.Preview(State));
            Place(image, anchorX - origin.X + (layer == selected ? dx : 0), anchorY - origin.Y + (layer == selected ? dy : 0));
        }
        boundsOwner = null;
        if (selected == null) return;
        if (selected.IsShown == false)
        {
            Selection.Text = selected.Path + " (hidden)";
            return;
        }
        var preview = selected.Preview(State);
        if (preview != null)
        {
            var origin = document.Origin(preview);
            OriginX.Text = ((long)origin.X - dx).ToString();
            OriginY.Text = ((long)origin.Y - dy).ToString();
            Selection.Text = preview.Path + (preview.IsAlias ? " (linked, read only)" : "");
        }
        if (artwork.TryGetValue(selected, out var visual))
        {
            double x = Canvas.GetLeft(visual), y = Canvas.GetTop(visual);
            Geometry.Text = $"X {x - anchorX:0}   Y {y - anchorY:0}   ·   {visual.Width} × {visual.Height} px" +
                (preview.Depth is int z ? $"   ·   z {z}" : "");
            Outline(x, y, visual.Width, visual.Height, Brushes.Cyan);
            overlay.Children.Add(new Line { IsHitTestVisible = false, X1 = x, X2 = x, Y2 = Surface.Height, Stroke = Brushes.LightSkyBlue });
            overlay.Children.Add(new Line { IsHitTestVisible = false, Y1 = y, Y2 = y, X2 = Surface.Width, Stroke = Brushes.LightSkyBlue });
        }
        boundsOwner = preview?.Vector("lt") != null ? preview : selected;
        if (boundsOwner.Vector("lt") is { } lt && boundsOwner.Vector("rb") is { } rb)
        {
            var a = dragCorner == "lt" ? cornerPosition : document.Corner(lt);
            var b = dragCorner == "rb" ? cornerPosition : document.Corner(rb);
            Bounds.Text = $"lt ({a.X}, {a.Y})   rb ({b.X}, {b.Y})";
            Outline(anchorX + Math.Min(a.X, b.X), anchorY + Math.Min(a.Y, b.Y),
                Math.Abs((double)b.X - a.X), Math.Abs((double)b.Y - a.Y), Brushes.Orange);
            if (!boundsOwner.IsAlias)
            {
                AddHandle(a, "lt");
                AddHandle(b, "rb");
            }
        }
    }

    private void AddHandle(System.Drawing.Point point, string name)
    {
        var handle = new Rectangle
        {
            Width = 10, Height = 10, Fill = Brushes.Orange, Stroke = Brushes.Black,
            Cursor = Cursors.SizeNWSE, Tag = name, ToolTip = $"Drag to adjust {name}"
        };
        Place(handle, anchorX + point.X - 5, anchorY + point.Y - 5);
        overlay.Children.Add(handle);
    }

    private void Outline(double x, double y, double width, double height, Brush stroke)
    {
        var box = new Rectangle { IsHitTestVisible = false, Width = width, Height = height, Stroke = stroke, StrokeThickness = 1.5 };
        Place(box, x, y);
        overlay.Children.Add(box);
    }

    // Routed input also works on an off-screen surface without an HWND to capture.
    private bool CapturePointer() => PresentationSource.FromVisual(Surface) == null || Surface.CaptureMouse();

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        Surface.Focus();
        if (e.OriginalSource is Rectangle { Tag: string corner } && CapturePointer())
        {
            dragCorner = corner;
            dragStart = pointerPosition(e);
            cornerPosition = document.Corner(boundsOwner.Vector(corner));
            return;
        }
        selected = (e.OriginalSource as Image)?.Tag as LayoutNode;
        if (selected != null) RevealNode(selected);
        RefreshSelection();
        if (ApplyButton.IsEnabled && CapturePointer()) dragStart = pointerPosition(e);
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (dragStart is not { } start) return;
        var delta = pointerPosition(e) - start;
        if (dragCorner != null)
        {
            var initial = document.Corner(boundsOwner.Vector(dragCorner));
            cornerPosition = new System.Drawing.Point(
                (int)Math.Clamp(initial.X + Math.Round(delta.X), int.MinValue, int.MaxValue),
                (int)Math.Clamp(initial.Y + Math.Round(delta.Y), int.MinValue, int.MaxValue));
            RefreshSelection();
        }
        else RefreshSelection((int)Math.Round(delta.X), (int)Math.Round(delta.Y));
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (dragStart is not { } start) return;
        var delta = pointerPosition(e) - start;
        if (dragCorner != null) Drag(sender, e);
        dragStart = null;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        if (dragCorner != null)
        {
            document.Resize(boundsOwner, dragCorner, cornerPosition);
            dragCorner = null;
            RefreshSelection();
        }
        else MoveSelection((int)Math.Round(delta.X), (int)Math.Round(delta.Y));
    }

    private void CancelDrag(object sender, MouseEventArgs e)
    {
        if (dragStart == null) return;
        dragStart = null;
        dragCorner = null;
        RefreshSelection();
    }

    private void MoveSelection(int dx, int dy)
    {
        try { document.Move(selected, State, dx, dy); }
        catch (OverflowException) { Status.Text = "The move exceeds the 32-bit coordinate range."; }
        RefreshSelection();
    }

    private void ApplyOrigin(object sender, RoutedEventArgs e)
    {
        if (!WzParse.TryInt(OriginX.Text, out int x) || !WzParse.TryInt(OriginY.Text, out int y))
        {
            Status.Text = "Enter whole numbers for both origin coordinates.";
            return;
        }
        var point = document.Origin(selected.Preview(State));
        try { MoveSelection(checked(point.X - x), checked(point.Y - y)); }
        catch (OverflowException) { Status.Text = "The move exceeds the 32-bit coordinate range."; }
    }

    private void Undo(object sender, RoutedEventArgs e) { document?.Undo(); RefreshSelection(); }
    private void Redo(object sender, RoutedEventArgs e) { document?.Redo(); RefreshSelection(); }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (dragStart != null)
        {
            if (e.Key == Key.Escape) Surface.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.S) SaveDocument();
            else if (e.OriginalSource is TextBox) return;
            else if (e.Key == Key.Z) Undo(sender, e);
            else if (e.Key == Key.Y) Redo(sender, e);
            else return;
            e.Handled = true;
        }
        else if (Surface.IsKeyboardFocused && ApplyButton.IsEnabled)
        {
            int step = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
            switch (e.Key)
            {
                case Key.Left: MoveSelection(-step, 0); break;
                case Key.Right: MoveSelection(step, 0); break;
                case Key.Up: MoveSelection(0, -step); break;
                case Key.Down: MoveSelection(0, step); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
