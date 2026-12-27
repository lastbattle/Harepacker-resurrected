using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.UndoRedo;
using MapleLib.WzLib.WzProperties;
using Microsoft.Xna.Framework;

namespace HaCreator.MapEditor.TilesDesign;

internal sealed class TileAutoBrush
{
    private readonly Board board;
    private readonly Layer layer;
    private readonly int platform;
    private readonly Dictionary<string, TileInfo> palette;
    private readonly HashSet<string> available;
    private readonly bool slopes;
    private readonly bool footholds;
    private readonly int width, height;
    private readonly Dictionary<Point, List<TileInstance>> cells = new();
    private readonly HashSet<Point> groupedCells = new();
    private readonly HashSet<TileInstance> added = new(), removed = new();
    private Point? previous;
    private bool erase;

    internal TileAutoBrush(Board board, IEnumerable<TileInfo> variants, bool slopes, bool footholds = false)
    {
        this.board = board;
        layer = board.SelectedLayer;
        platform = board.SelectedPlatform < 0 ? layer.zMList.FirstOrDefault() : board.SelectedPlatform;
        palette = variants.ToDictionary(info => info.u);
        available = palette.Keys.ToHashSet();
        this.slopes = slopes;
        this.footholds = footholds;
        var first = palette.Values.First();
        int mag = first.mag is > 0 and <= 100 ? first.mag : 1;
        width = 90 * mag;
        height = 60 * mag;
    }

    internal static IEnumerable<TileInfo> LoadPalette(string set)
    {
        var image = Program.InfoManager.GetTileSet(set);
        if (image == null) yield break;
        foreach (string category in TileAutoBrushResolver.Categories)
        {
            var children = image[category]?.GetChildrenOrDefault();
            if (children == null) continue;
            foreach (var canvas in children.OfType<WzCanvasProperty>().OrderBy(c => c.Name != "0"))
            {
                if (!int.TryParse(canvas.Name, NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
                var info = TileInfo.Get(set, category, canvas.Name);
                if (info?.Image == null) continue;
                yield return info;
                break;
            }
        }
    }

    private Point Cell(Point world) => new((int)Math.Floor((double)world.X / width), (int)Math.Floor((double)world.Y / height));

    internal Rectangle PreviewBounds(Point world)
    {
        var cell = Cell(world);
        return new Rectangle(cell.X * width, cell.Y * height, width, height);
    }

    internal bool IsErasing => previous.HasValue && erase;

    internal void Begin(Point world, bool erase)
    {
        Finish();
        if (layer != board.SelectedLayer || (layer.tS != null && layer.tS != palette.Values.First().tS)) return;
        this.erase = erase;
        // Re-index live instances so undo, deletion and a new tool session cannot leave stale cells.
        cells.Clear();
        groupedCells.Clear();
        var grouped = board.Groups.Roots.SelectMany(group => group.Members).ToHashSet();
        foreach (var tile in layer.Items.OfType<TileInstance>())
        {
            if (tile.PlatformNumber != platform || tile.BrushStamp is not { } stamp ||
                stamp.Origin != new Point(tile.X, tile.Y) || tile.BoundItems.Count != 0) continue;
            if (grouped.Contains(tile)) groupedCells.Add(stamp.Cell);
            if (!cells.TryGetValue(stamp.Cell, out var list)) cells[stamp.Cell] = list = new();
            list.Add(tile);
        }
        previous = Cell(world);
        Paint(previous.Value);
    }

    internal void Continue(Point world)
    {
        if (previous is not Point start) return;
        var end = Cell(world);
        if (end == start) return;
        // Visit every crossed row or column even when mouse events are coalesced.
        int dx = end.X - start.X, dy = end.Y - start.Y;
        int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        for (int i = 1; i <= steps; i++)
            Paint(new Point(start.X + (int)Math.Round((double)i * dx / steps),
                            start.Y + (int)Math.Round((double)i * dy / steps)));
        previous = end;
    }

    private void Paint(Point cell)
    {
        if (groupedCells.Contains(cell)) return;
        if (erase)
        {
            if (!cells.Remove(cell, out var old)) return;
            foreach (var tile in old) Remove(tile);
        }
        else if (!cells.TryAdd(cell, new())) return;
        board.Dirty = true;

        for (int y = cell.Y - 1; y <= cell.Y + 1; y++)
        for (int x = cell.X - 1; x <= cell.X + 1; x++)
        {
            var p = new Point(x, y);
            if (groupedCells.Contains(p) || !cells.TryGetValue(p, out var tiles)) continue;
            var mask = TileAutoBrushResolver.Mask(p, cells.ContainsKey);
            var wanted = TileAutoBrushResolver.Resolve(mask, available, slopes)
                .Select(piece => (Info: palette[piece.Category], Origin: new Point((x + piece.Column) * width, (y + piece.Row) * height))).ToList();
            foreach (var tile in tiles.ToArray())
            {
                if (wanted.Remove(((TileInfo)tile.BaseInfo, new Point(tile.X, tile.Y)))) continue;
                tiles.Remove(tile);
                Remove(tile);
            }
            foreach (var (info, origin) in wanted)
            {
                var tile = new TileInstance(info, layer, board, origin.X, origin.Y, info.z, platform)
                {
                    BrushStamp = (p, origin)
                };
                board.BoardItems.Add(tile, false);
                tiles.Add(tile);
                added.Add(tile);
            }
        }
        board.BoardItems.Sort();
        board.ParentControl.RequestRender();
    }

    private void Remove(TileInstance tile)
    {
        tile.RemoveItem(null);
        if (!added.Remove(tile)) removed.Add(tile);
    }

    internal void Finish()
    {
        if (previous == null) return;
        previous = null;
        var actions = removed.Select(UndoRedoManager.ItemDeleted).Concat(added.Select(UndoRedoManager.ItemAdded)).ToList();
        if (footholds && actions.Count != 0)
            TileFootholdGenerator.Rebuild(board, layer, platform, actions);
        board.UndoRedoMan.AddUndoBatch(actions);
        added.Clear();
        removed.Clear();
        cells.Clear();
    }
}
