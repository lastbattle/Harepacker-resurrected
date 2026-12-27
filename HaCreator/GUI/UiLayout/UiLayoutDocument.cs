#nullable enable
using HaCreator.GUI.FrameAnimation;
using HaCreator.MapEditor.UndoRedo;
using MapleLib.Img;
using MapleLib.WzLib;
using MapleLib.WzLib.Serializer;
using System.IO;
using MapleLib.WzLib.WzProperties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;

namespace HaCreator.GUI.UiLayout;

internal enum ButtonState { Normal, Hover, Pressed, Disabled }

internal sealed class LayoutNode : INotifyPropertyChanged
{
    private static readonly string[] StateNames = ["normal", "mouseOver", "pressed", "disabled"];
    internal WzImageProperty Property { get; }
    internal LayoutNode? Parent { get; }
    internal bool IsAlias { get; }
    public string Name { get; }
    public List<LayoutNode> Children { get; } = [];
    internal bool IsButton => Children.Any(c => StateIndex(c.Name) == 0);
    internal string Path => Parent == null ? Name : $"{Parent.Path}/{Name}";

    // Visibility belongs to this occurrence in the preview, never to the shared WZ property.
    // Button states and their frames render as one layer, controlled by the button row.
    public bool CanToggleVisibility => Parent == null || (!Parent.IsButton && Parent.CanToggleVisibility);
    public bool? IsShown { get; private set; } = true;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetShown(bool show)
    {
        SetSubtreeShown(show);
        for (var group = Parent; group != null; group = group.Parent)
        {
            bool? first = group.Children[0].IsShown;
            group.UpdateShown(group.Children.All(child => child.IsShown == first) ? first : null);
        }
    }

    private void SetSubtreeShown(bool show)
    {
        if (IsShown == show) return;
        foreach (var child in Children) child.SetSubtreeShown(show);
        UpdateShown(show);
    }

    private void UpdateShown(bool? value)
    {
        if (IsShown == value) return;
        IsShown = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsShown)));
    }

    private LayoutNode(WzImageProperty property, LayoutNode? parent, string name, bool alias)
    {
        Property = property;
        Parent = parent;
        Name = name;
        IsAlias = alias;
    }

    internal static LayoutNode? Read(WzImageProperty source, LayoutNode? parent = null, int depth = 0)
    {
        var property = AnimationAssetRepository.ResolveProperty(source);
        if (depth > 64 || property is not (WzSubProperty or WzCanvasProperty))
            return null;
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
            if (ReferenceEquals(ancestor.Property, property)) return null;

        var node = new LayoutNode(property, parent, source.Name, source != property || parent?.IsAlias == true);
        if (property is WzSubProperty && property.GetChildrenOrDefault() is { } children)
            foreach (var child in children)
                if (Read(child, node, depth + 1) is { } item) node.Children.Add(item);
        return property is WzCanvasProperty || node.Children.Count != 0 || node.Vector("lt") != null ? node : null;
    }

    private static int StateIndex(string name) => Array.FindIndex(StateNames,
        state => string.Equals(name, state, StringComparison.OrdinalIgnoreCase));

    internal IEnumerable<LayoutNode> Descendants()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var item in child.Descendants()) yield return item;
    }

    internal WzVectorProperty? Vector(string name) =>
        Property.GetChildOrDefault(name) as WzVectorProperty;

    internal int? Depth => Property.GetChildOrDefault("z") switch
    {
        WzIntProperty number => number.Value,
        WzShortProperty number => number.Value,
        _ => null
    };

    internal LayoutNode? Preview(ButtonState state)
    {
        if (!IsButton) return Property is WzCanvasProperty ? this : null;
        // State animations share one placement. Show the first frame, preserving every frame on edit.
        LayoutNode? Frame(int index) => Children.FirstOrDefault(c => StateIndex(c.Name) == index)?
            .Descendants().FirstOrDefault(c => c.Property is WzCanvasProperty);
        return Frame((int)state) ?? Frame(0);
    }

    internal IEnumerable<LayoutNode> Layers()
    {
        if (IsButton || Property is WzCanvasProperty) yield return this;
        else
            foreach (var child in Children)
                foreach (var layer in child.Layers()) yield return layer;
    }

    internal IEnumerable<LayoutNode> Origins() => IsButton
        ? Children.Where(c => StateIndex(c.Name) >= 0).SelectMany(c => c.Descendants())
            .Where(c => c.Property is WzCanvasProperty && !c.IsAlias)
        : [this];
}

// Keep the shared asset untouched until the user commits. Each gesture records one
// HaCreator ValueChanged action, including all animation frames of a button.
internal sealed class UiLayoutDocument : IDisposable
{
    internal WzImage Image { get; }
    internal List<LayoutNode> Roots { get; } = [];
    private readonly Dictionary<WzImageProperty, Point?> origins = [];
    private readonly Dictionary<WzVectorProperty, Point> corners = [];
    private readonly Stack<UndoRedoAction> undo = new(), redo = new();
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;
    internal bool Dirty => origins.Count > 0 || corners.Count > 0;

    private string? imgPath;
    private bool ownsImage;
    private DateTime lastWrite;

    // A lazy disk reader keeps the destination open on Windows. Keep lazy PNG
    // decoding, but back it with the original bytes so atomic replacement works.
    internal static UiLayoutDocument OpenImg(ImgFileSystemDataSource source, string name)
    {
        string path = source.Manager.GetImagePath("UI", name);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        var image = new WzImgDeserializer(false, false).WzImageFromIMGBytes(
            File.ReadAllBytes(path), source.Manager.MapleVersion, name, false);
        try
        {
            if (!image.ParseImage()) throw new InvalidDataException($"Cannot parse UI/{name}.");
            return new UiLayoutDocument(image) { imgPath = path, lastWrite = timestamp, ownsImage = true };
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (ownsImage) Image.Dispose();
        ownsImage = false;
        undo.Clear();
        redo.Clear();
        corners.Clear();
        origins.Clear();
        Roots.Clear();
    }

    internal UiLayoutDocument(WzImage image)
    {
        Image = image;
        // WzImage exposes a non-null root collection. Below it use tolerant property accessors.
        foreach (var property in image.WzProperties)
            if (LayoutNode.Read(property) is { } root) Roots.Add(root);
    }

    private Point? CurrentOrigin(LayoutNode frame) =>
        origins.TryGetValue(frame.Property, out var value) ? value : frame.Vector("origin")?.Pos;

    internal Point Origin(LayoutNode frame) => CurrentOrigin(frame) ?? Point.Empty;

    internal bool CanMove(LayoutNode layer, ButtonState state) =>
        layer.Preview(state) is { IsAlias: false } && layer.Origins().All(c =>
            c.Property.GetChildOrDefault("origin") is null or WzVectorProperty);

    internal void Move(LayoutNode layer, ButtonState state, int dx, int dy)
    {
        if ((dx == 0 && dy == 0) || !CanMove(layer, state)) return;
        var changes = layer.Origins().Select(frame =>
        {
            var before = CurrentOrigin(frame);
            var point = before ?? Point.Empty;
            var after = new Point(checked(point.X - dx), checked(point.Y - dy));
            return (frame, before, after);
        }).ToList();
        void Apply(bool forward)
        {
            foreach (var (frame, before, after) in changes)
            {
                Point? value = forward ? after : before;
                if (value == frame.Vector("origin")?.Pos) origins.Remove(frame.Property);
                else origins[frame.Property] = value;
            }
        }
        Apply(true);
        undo.Push(UndoRedoManager.ValueChanged(() => Apply(false), () => Apply(true)));
        redo.Clear();
    }

    internal Point Corner(WzVectorProperty vector) => corners.GetValueOrDefault(vector, vector.Pos);

    internal void Resize(LayoutNode node, string name, Point after)
    {
        if (node.IsAlias || name is not ("lt" or "rb") || node.Vector(name) is not { } vector) return;
        Point before = Corner(vector);
        if (before == after) return;
        void Apply(Point point)
        {
            if (point == vector.Pos) corners.Remove(vector);
            else corners[vector] = point;
        }
        Apply(after);
        undo.Push(UndoRedoManager.ValueChanged(() => Apply(before), () => Apply(after)));
        redo.Clear();
    }

    internal void Undo() => Replay(undo, redo);
    internal void Redo() => Replay(redo, undo);

    private static void Replay(Stack<UndoRedoAction> source, Stack<UndoRedoAction> target)
    {
        if (!source.TryPop(out var action)) return;
        action.UndoRedo([]);
        action.SwitchAction();
        target.Push(action);
    }

    internal void Save(Action<WzImage> persist)
    {
        if (!Dirty) return;
        if (imgPath != null && File.GetLastWriteTimeUtc(imgPath) != lastWrite)
            throw new InvalidOperationException("The IMG changed on disk. Reopen it before editing.");
        bool wasChanged = Image.Changed;
        var restore = new Stack<Action>();
        try
        {
            foreach (var (frame, value) in origins)
            {
                if (frame is not WzCanvasProperty canvas || canvas.ParentImage != Image)
                    throw new InvalidOperationException("The asset changed. Reopen it before editing.");
                if (canvas.GetChildOrDefault("origin") is WzVectorProperty vector)
                {
                    if (value is { } position)
                    {
                        Point previous = vector.Pos;
                        restore.Push(() => vector.SetValue(previous));
                        vector.SetValue(position);
                    }
                    else
                    {
                        // Undo after save must restore an originally absent origin.
                        canvas.RemoveProperty(vector);
                        restore.Push(() => canvas.AddProperty(vector));
                    }
                }
                else if (value is { } added)
                {
                    var created = new WzVectorProperty("origin", added.X, added.Y);
                    canvas.AddProperty(created);
                    restore.Push(() => canvas.RemoveProperty(created));
                }
            }
            foreach (var (corner, value) in corners)
            {
                if (corner.ParentImage != Image)
                    throw new InvalidOperationException("The asset changed. Reopen it before editing.");
                Point previous = corner.Pos;
                restore.Push(() => corner.SetValue(previous));
                corner.SetValue(value);
            }
            Image.Changed = true;
            persist(Image);
            // SaveImage publishes this instance in the active data source's cache.
            // Its reader must stay alive for subsequent lazy canvas decodes.
            ownsImage = false;
            origins.Clear();
            corners.Clear();
            if (imgPath != null) lastWrite = File.GetLastWriteTimeUtc(imgPath);
        }
        catch
        {
            while (restore.TryPop(out var rollback)) rollback();
            Image.Changed = wasChanged;
            throw;
        }
    }
}
