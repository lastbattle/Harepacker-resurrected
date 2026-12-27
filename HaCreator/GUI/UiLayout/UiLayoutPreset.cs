#nullable enable
using MapleLib.WzLib.WzProperties;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HaCreator.GUI.UiLayout;

// A preset is a visibility selection, never a transform or a change to the IMG.
internal sealed class UiLayoutPreset
{
    private static readonly Regex Background = new(
        @"^(?<family>[a-z_]*)backgrnd(?<part>[0-9]*)(?:_(?<variant>[\w-]+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal string Label { get; }
    internal LayoutNode Panel { get; }
    internal List<LayoutNode> Layers { get; } = [];
    internal List<(LayoutNode Active, LayoutNode Idle)> Tabs { get; } = [];

    private UiLayoutPreset(LayoutNode panel, string label)
    {
        Panel = panel;
        Label = label;
    }

    internal static IEnumerable<UiLayoutPreset> Detect(LayoutNode root)
    {
        foreach (var panel in Panels(root))
        {
            var backgrounds = panel.Children
                .Where(node => node.Property is WzCanvasProperty)
                .Select(node => (Node: node, Match: Background.Match(node.Name)))
                .Where(entry => entry.Match.Success);
            foreach (var family in backgrounds.GroupBy(entry => entry.Match.Groups["family"].Value,
                         StringComparer.OrdinalIgnoreCase))
            {
                var frame = family.FirstOrDefault(e => e.Match.Groups["part"].Length == 0 &&
                    e.Match.Groups["variant"].Length == 0).Node;
                if (frame?.Property is not WzCanvasProperty { PngProperty: { Width: > 1, Height: > 1 } png }) continue;
                string path = panel == root ? root.Name : panel.Path[(root.Name.Length + 1)..];
                if (family.Key.Length != 0) path += " / " + family.Key.TrimEnd('_');
                foreach (string variant in family.Select(e => e.Match.Groups["variant"].Value)
                             .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v.Length != 0))
                {
                    string label = variant.Length == 0 ? path : $"{path} / {variant}";
                    var view = new UiLayoutPreset(panel, $"{label}  ·  {png.Width} × {png.Height}");
                    // A class-specific part replaces just that numbered part of the base frame.
                    foreach (var part in family.GroupBy(e => e.Match.Groups["part"].Value))
                    {
                        var chosen = part.FirstOrDefault(e => e.Match.Groups["variant"].Value.Equals(variant,
                            StringComparison.OrdinalIgnoreCase)).Node ??
                            part.FirstOrDefault(e => e.Match.Groups["variant"].Length == 0).Node;
                        if (chosen == null) continue;
                        if (chosen != frame && chosen.Vector("origin")?.Pos is not { IsEmpty: false }) continue;
                        view.Layers.Add(chosen);
                    }
                    view.AddControls(frame, family.Key);
                    yield return view;
                }
            }
        }
    }

    private static IEnumerable<LayoutNode> Panels(LayoutNode node)
    {
        if (node.IsButton || node.Children.Count == 0) yield break;
        yield return node;
        foreach (var child in node.Children)
            foreach (var panel in Panels(child)) yield return panel;
    }

    private void AddControls(LayoutNode frame, string family)
    {
        var png = ((WzCanvasProperty)frame.Property).PngProperty;
        var anchor = frame.Vector("origin")?.Pos ?? default;
        bool Inside(LayoutNode? canvas)
        {
            if (canvas?.Vector("origin")?.Pos is not { } origin) return false;
            long x = (long)anchor.X - origin.X, y = (long)anchor.Y - origin.Y;
            return (x != 0 || y != 0) && x >= 0 && y >= 0 && x < png.Width && y < png.Height;
        }

        // Several mutually exclusive commands can occupy one socket. Keep one in file order.
        var positions = new HashSet<System.Drawing.Point>();
        bool full = family.Equals("Full", StringComparison.OrdinalIgnoreCase);
        foreach (var button in Panel.Children.Where(n => n.IsButton))
        {
            var face = button.Preview(ButtonState.Normal);
            if (!Inside(face)) continue;
            if (Panel.Name == "Item")
            {
                if (button.Name.StartsWith(full ? "BtFull" : "BtSmall", StringComparison.OrdinalIgnoreCase)) continue;
                // Item uses paired compact/expanded controls such as BtUpgrade3 and BtUpgrade4.
                string suffix = full ? "3" : "4";
                if (button.Name.EndsWith(suffix, StringComparison.Ordinal) &&
                    Panel.Children.Any(n => n.Name == button.Name[..^1] + (full ? "4" : "3"))) continue;
            }
            if (positions.Add(face!.Vector("origin")!.Pos)) Layers.Add(button);
        }

        var tab = Panel.Children.FirstOrDefault(n => n.Name.Equals("Tab", StringComparison.OrdinalIgnoreCase));
        if (tab == null) return;
        var enabled = tab.Children.FirstOrDefault(n => n.Name is "enabled" or "En");
        var disabled = tab.Children.FirstOrDefault(n => n.Name is "disabled" or "Ds");
        if (enabled == null || disabled == null) return;
        foreach (var active in enabled.Children)
        {
            var idle = disabled.Children.FirstOrDefault(n => n.Name == active.Name);
            if (active.Property is WzCanvasProperty && idle?.Property is WzCanvasProperty &&
                Inside(active) && Inside(idle)) Tabs.Add((active, idle));
        }
    }

    internal void Apply(LayoutNode root, int activeTab)
    {
        root.SetShown(false);
        foreach (var layer in Layers) layer.SetShown(true);
        ShowTab(activeTab);
    }

    internal void ShowTab(int activeTab)
    {
        for (int i = 0; i < Tabs.Count; i++)
        {
            Tabs[i].Active.SetShown(i == activeTab);
            Tabs[i].Idle.SetShown(i != activeTab);
        }
    }
}
