using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using HaCreator.MapEditor.UndoRedo;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace HaCreator.MapEditor.TilesDesign;

internal static class TileFootholdGenerator
{
    private sealed class State
    {
        internal bool Locked;
        internal HashSet<FootholdLine> Generated = new();
    }

    private readonly record struct Edge(Point A, Point B);
    private static readonly ConditionalWeakTable<Layer, State> States = new();

    internal static bool Locked(Layer layer) => States.TryGetValue(layer, out var state) && state.Locked;

    internal static void SetLocked(Board board, bool locked, List<UndoRedoAction> actions)
    {
        var state = States.GetOrCreateValue(board.SelectedLayer);
        if (state.Locked == locked) return;
        state.Locked = locked;
        actions.Add(UndoRedoManager.ValueChanged(() => state.Locked = !locked, () => state.Locked = locked));
    }

    internal static void Bake(Board board)
    {
        var actions = new List<UndoRedoAction>();
        var layer = board.SelectedLayer;
        if (Locked(layer)) return;
        foreach (int platform in layer.Items.OfType<TileInstance>().Select(t => t.PlatformNumber).Distinct())
            Rebuild(board, layer, platform, actions, true);
        if (actions.Count == 0) return;
        SetLocked(board, true, actions);
        board.Dirty = true;
        board.UndoRedoMan.AddUndoBatch(actions);
    }

    internal static void Rebuild(Board board, Layer layer, int platform, List<UndoRedoAction> actions, bool includeManual = false)
    {
        var state = States.GetOrCreateValue(layer);
        if (state.Locked) return;
        var lines = board.BoardItems.FootholdLines;
        var current = lines.Where(f => f.LayerNumber == layer.LayerNumber && f.PlatformNumber == platform).ToList();
        var previous = state.Generated;
        var grouped = board.Groups.Roots.SelectMany(group => group.Members).ToHashSet();
        var replace = current.Where(f => previous.Contains(f) && !grouped.Contains(f.FirstDot) &&
            !grouped.Contains(f.SecondDot)).ToHashSet();
        var keep = current.Where(f => !replace.Contains(f)).Select(f =>
            new Edge(new(f.FirstDot.X, f.FirstDot.Y), new(f.SecondDot.X, f.SecondDot.Y))).ToList();
        var tiles = layer.Items.OfType<TileInstance>().Where(t => t.PlatformNumber == platform &&
            (includeManual || t.BrushStamp is { } stamp && stamp.Origin == new Point(t.X, t.Y))).ToList();
        var planned = new List<Edge>();
        foreach (var edge in Trace(tiles))
        {
            if (edge.A == edge.B || keep.Any(other => Overlap(edge, other))) continue;
            keep.Add(edge);
            planned.Add(edge);
        }
        if (planned.Count == 0 && replace.Count == 0) return;

        var oldAnchors = replace.SelectMany(f => new[] { f.FirstDot, f.SecondDot }).Distinct().ToArray();
        foreach (var line in replace) line.Remove(false, actions);
        foreach (var anchor in oldAnchors)
            if (anchor.connectedLines.Count == 0 && anchor.Parent == null) anchor.RemoveItem(actions);

        // Keep generated chains independent of hand-edited anchors. Limit vertices to two
        // incident edges so the native saver has a unique previous and next line.
        var anchors = new Dictionary<Point, FootholdAnchor>();
        FootholdAnchor Anchor(Point p)
        {
            if (anchors.TryGetValue(p, out var found) && found.connectedLines.Count < 2) return found;
            var anchor = new FootholdAnchor(board, p.X, p.Y, layer.LayerNumber, platform, true);
            board.BoardItems.FHAnchors.Add(anchor);
            anchors[p] = anchor;
            return anchor;
        }

        int number = lines.Select(f => f.num).DefaultIfEmpty().Max();
        var created = new List<FootholdLine>();
        foreach (var edge in planned)
        {
            var line = new FootholdLine(board, Anchor(edge.A), Anchor(edge.B)) { num = ++number };
            lines.Add(line);
            created.Add(line);
            actions.Add(UndoRedoManager.LineAdded(line, line.FirstDot, line.SecondDot));
        }
        foreach (var dot in created.SelectMany(f => new[] { f.FirstDot, f.SecondDot }).Distinct())
            actions.Add(UndoRedoManager.ItemAdded(dot));
        foreach (var line in created)
        {
            line.prev = ((FootholdAnchor)line.FirstDot).GetOtherLine(line)?.num ?? 0;
            line.next = ((FootholdAnchor)line.SecondDot).GetOtherLine(line)?.num ?? 0;
        }
        var next = previous.Except(replace).Concat(created).ToHashSet();
        state.Generated = next;
        actions.Add(UndoRedoManager.ValueChanged(() => state.Generated = previous, () => state.Generated = next));
    }

    private static bool Overlap(Edge a, Edge b)
    {
        long Cross(Point p) => ((long)a.B.X - a.A.X) * (p.Y - (long)a.A.Y) - ((long)a.B.Y - a.A.Y) * (p.X - (long)a.A.X);
        if (Cross(b.A) != 0 || Cross(b.B) != 0) return false;
        int Axis(Point p) => a.A.X == a.B.X ? p.Y : p.X;
        return Math.Max(Math.Min(Axis(a.A), Axis(a.B)), Math.Min(Axis(b.A), Axis(b.B))) <
               Math.Min(Math.Max(Axis(a.A), Axis(a.B)), Math.Max(Axis(b.A), Axis(b.B)));
    }

    private static IEnumerable<Edge> Trace(List<TileInstance> tiles)
    {
        var positions = tiles.Select(t => (((TileInfo)t.BaseInfo).u, t.X, t.Y)).ToHashSet();
        var tops = new Dictionary<Point, Point>();
        var walls = new List<Edge>();
        foreach (var tile in tiles)
        {
            var info = (TileInfo)tile.BaseInfo;
            int x = tile.X, y = tile.Y;
            int mag = info.mag is > 0 and <= 100 ? info.mag : 1;
            int w = 90 * mag, h = 60 * mag;
            var origin = new Point(x, y);
            Point[] path = info.FootholdOffsets.Select(offset => origin + offset).ToArray();
            if (info.u == "bsc")
            {
                // A fill-only tileset has no edge sprites. Trace its exposed cells directly.
                if (!positions.Contains(("bsc", x, y - h)) && !positions.Contains(("enH0", x, y)) &&
                    !positions.Contains(("slLU", x + w, y)) && !positions.Contains(("slRU", x, y)))
                {
                    tops[origin] = origin;
                    tops[new(x + w, y)] = new(x + w, y);
                    yield return new(origin, new(x + w, y));
                }
                if (!positions.Contains(("bsc", x - w, y)) && !positions.Contains(("enV0", x, y)) &&
                    !positions.Contains(("slLU", x, y + h)) && !positions.Contains(("slLD", x, y)))
                    walls.Add(new(new(x, y + h), origin));
                if (!positions.Contains(("bsc", x + w, y)) && !positions.Contains(("enV1", x + w, y)) &&
                    !positions.Contains(("slRU", x + w, y + h)) && !positions.Contains(("slRD", x + w, y)))
                    walls.Add(new(new(x + w, y), new(x + w, y + h)));
                continue;
            }
            if (info.u is not ("enH0" or "slLU" or "slRU" or "enV0" or "enV1")) continue;
            if (path.Length < 2)
                path = info.u switch
                {
                    "enV0" => [new(x, y + h), origin],
                    "enV1" => [origin, new(x, y + h)],
                    "slLU" => [new(x - w, y), new(x, y - h)],
                    "slRU" => [new(x, y - h), new(x + w, y)],
                    _ => [origin, new(x + w, y)]
                };
            if (info.u is "enV0" or "enV1")
            {
                for (int i = 1; i < path.Length; i++) walls.Add(new(path[i - 1], path[i]));
                continue;
            }
            if (path[0].X > path[^1].X) Array.Reverse(path);
            tops[new(info.u == "slLU" ? x - w : x, info.u == "slRU" ? y - h : y)] = path[0];
            tops[new(info.u == "slLU" ? x : x + w, info.u == "slLU" ? y - h : y)] = path[^1];
            for (int i = 1; i < path.Length; i++) yield return new(path[i - 1], path[i]);
        }

        // An edU cap includes BOTH sides of a platform. Only bridge the outside
        // half between this wall and its top edge, avoiding duplicate interior floors.
        foreach (var wall in walls) yield return wall;
        foreach (var tile in tiles)
        {
            var info = (TileInfo)tile.BaseInfo;
            if (info.u is not ("enV0" or "enV1")) continue;
            var origin = new Point(tile.X, tile.Y);
            if (!tops.TryGetValue(origin, out var surface)) continue;
            bool left = info.u == "enV0";
            var wall = info.FootholdOffsets.Count < 2 ? origin :
                origin + (left ? info.FootholdOffsets[^1] : info.FootholdOffsets[0]);
            var corner = new Point(wall.X, surface.Y);
            yield return left ? new(wall, corner) : new(corner, wall);
            yield return left ? new(corner, surface) : new(surface, corner);
        }
    }
}
