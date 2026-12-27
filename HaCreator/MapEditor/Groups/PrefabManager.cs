using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using HaCreator.MapEditor.UndoRedo;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Point = Microsoft.Xna.Framework.Point;

namespace HaCreator.MapEditor
{
    internal sealed record PrefabItem(string Kind, int Dx, int Dy, int? LayerOffset, int? Parent, JObject Properties);
    internal sealed record PrefabEdge(int Start, int End, int? Previous, int? Next, FootholdLine.SerializationForm Properties);
    internal sealed record Prefab(int Version, PrefabItem[] Items, PrefabEdge[] Footholds, FolderData[] Groups, string Thumbnail);

    internal static class PrefabManager
    {
        internal static string Library => Path.Combine(GroupMetadata.Home, "Prefabs");
        private static readonly JsonSerializerSettings Settings = new()
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(), MaxDepth = 64, DateParseHandling = DateParseHandling.None
        };

        private static string Kind(BoardItem item) => item switch
        {
            ObjectInstance => "obj", TileInstance => "tile", FootholdAnchor => "anchor", Chair => "chair",
            PortalInstance => "portal", ReactorInstance => "reactor", NpcInstance => "npc", MobInstance => "mob",
            _ => null
        };
        internal static bool Supports(BoardItem item) => Kind(item) != null;

        internal static string Capture(Board board, bool preview = true)
        {
            var items = GroupHierarchy.Expand(board.SelectedItems);
            if (items.Length == 0 || items.Any(i => !Supports(i)))
                throw new InvalidOperationException("Select only objects, tiles, footholds, portals, reactors, chairs, NPCs or mobs.");
            int x = (int)(((long)items.Min(i => i.X) + items.Max(i => i.X)) / 2);
            int y = (int)(((long)items.Min(i => i.Y) + items.Max(i => i.Y)) / 2);
            int layer = items.OfType<IContainsLayerInfo>().Select(i => i.LayerNumber).DefaultIfEmpty().Min();
            var indices = items.Select((item, i) => (item, i)).ToDictionary(t => t.item, t => t.i);
            var nodes = items.Select(item =>
            {
                var props = JObject.FromObject(item.Serialize());
                props.Remove("x");
                props.Remove("y");
                props.Remove("layer");
                return new PrefabItem(Kind(item), checked(item.X - x), checked(item.Y - y),
                    (item as IContainsLayerInfo)?.LayerNumber - layer,
                    item.Parent != null && indices.TryGetValue(item.Parent, out int parent) ? parent : null, props);
            }).ToArray();
            var lines = board.BoardItems.FootholdLines.Where(f => indices.ContainsKey(f.FirstDot) && indices.ContainsKey(f.SecondDot)).ToArray();
            var ids = lines.Select((line, i) => (line, i)).ToDictionary(t => t.line, t => t.i);
            int? Ref(FootholdLine line) => line != null && ids.TryGetValue(line, out int index) ? index : null;
            var edges = lines.Select(f => new PrefabEdge(indices[f.FirstDot], indices[f.SecondDot], Ref(f.prevOverride),
                Ref(f.nextOverride), (FootholdLine.SerializationForm)f.Serialize())).ToArray();
            var groups = FolderData.Capture(board.Groups.Roots, indices);
            return JsonConvert.SerializeObject(new Prefab(1, nodes, edges, groups,
                preview ? PrefabThumbnail.Render(items, lines) : null), Formatting.Indented, Settings);
        }

        internal static Prefab Read(string json)
        {
            var data = JsonConvert.DeserializeObject<Prefab>(json, Settings);
            if (data?.Version != 1 || data.Items == null || data.Items.Length is 0 or > 50000 ||
                data.Footholds == null || data.Footholds.Length > 100000 || data.Groups == null)
                throw new InvalidDataException("Invalid or unsupported prefab.");
            return data;
        }

        internal static int ChooseLayer(PrefabItem[] items, int preferred, string[] tilesets)
        {
            var tileSets = new Dictionary<int, string>();
            int highest = 0;
            foreach (var item in items)
            {
                if (item.Kind is not ("tile" or "obj" or "anchor")) continue;
                if (item.LayerOffset is not int offset || offset < 0 || offset >= tilesets.Length)
                    throw new InvalidDataException("Invalid layer offset.");
                highest = Math.Max(highest, offset);
                if (item.Kind != "tile") continue;
                string ts = item.Properties.Value<string>("ts");
                if (string.IsNullOrEmpty(ts) || (tileSets.TryGetValue(offset, out var other) && other != ts))
                    throw new InvalidDataException("Each tile layer needs a single tileset.");
                tileSets[offset] = ts;
            }
            foreach (int start in Enumerable.Range(0, tilesets.Length - highest).OrderBy(i => Math.Abs(i - preferred)))
                if (tileSets.All(t => tilesets[start + t.Key] == null || tilesets[start + t.Key] == t.Value)) return start;
            throw new InvalidOperationException("No compatible layer range is available for these tilesets.");
        }

        private static BoardItem Build(Board board, PrefabItem entry, Point pivot, int layer)
        {
            // Only these known constructors are reachable from an imported file.
            var p = (JObject)entry.Properties.DeepClone();
            p["x"] = checked(pivot.X + entry.Dx);
            p["y"] = checked(pivot.Y + entry.Dy);
            p["layer"] = checked(layer + entry.LayerOffset.GetValueOrDefault());
            BoardItem item = entry.Kind switch
            {
                "obj" => new ObjectInstance(board, p.ToObject<ObjectInstance.SerializationForm>()),
                "tile" => new TileInstance(board, p.ToObject<TileInstance.SerializationForm>()),
                "anchor" => new FootholdAnchor(board, p.ToObject<FootholdAnchor.SerializationForm>()),
                "chair" => new Chair(board, p.ToObject<BoardItem.SerializationForm>()),
                "portal" => new PortalInstance(board, p.ToObject<PortalInstance.SerializationForm>()),
                "reactor" => new ReactorInstance(board, p.ToObject<ReactorInstance.SerializationForm>()),
                "npc" => new NpcInstance(board, p.ToObject<NpcInstance.SerializationForm>()),
                "mob" => new MobInstance(board, p.ToObject<MobInstance.SerializationForm>()),
                _ => throw new InvalidDataException($"Unknown prefab item '{entry.Kind}'.")
            };
            if (item is not MapleDot && item.BaseInfo == null)
                throw new InvalidDataException($"Missing {entry.Kind} asset in this map source.");
            return item;
        }

        internal static void Place(Board board, Prefab data, Point pivot, string name)
        {
            lock (board.ParentControl)
            {
                int layer = ChooseLayer(data.Items, board.SelectedLayerIndex, board.Layers.Select(l => l.tS).ToArray());
                var items = data.Items.Select(i => Build(board, i, pivot, layer)).ToArray();
                for (int i = 0; i < items.Length; i++)
                {
                    if (data.Items[i].Parent is not int index) continue;
                    if ((uint)index >= items.Length || items[index] is not LayeredItem parent || items[i] is not MapleDot)
                        throw new InvalidDataException("Invalid anchor binding.");
                    parent.BindItem(items[i], new Point(items[i].X - parent.X, items[i].Y - parent.Y));
                }

                var lines = new List<FootholdLine>();
                int id = board.BoardItems.FootholdLines.Select(l => l.num).DefaultIfEmpty().Max();
                var endpoints = new HashSet<(int, int)>();
                foreach (var edge in data.Footholds)
                {
                    if ((uint)edge.Start >= items.Length || (uint)edge.End >= items.Length ||
                        items[edge.Start] is not FootholdAnchor a || items[edge.End] is not FootholdAnchor b ||
                        a.LayerNumber != b.LayerNumber || a.PlatformNumber != b.PlatformNumber ||
                        (a.X == b.X && a.Y == b.Y) || !endpoints.Add((Math.Min(edge.Start, edge.End), Math.Max(edge.Start, edge.End))))
                        throw new InvalidDataException("Invalid foothold endpoints.");
                    var props = edge.Properties;
                    lines.Add(new FootholdLine(board, a, b, props.forbidfalldown, props.cantthrough, props.piece, props.force)
                        { num = checked(++id) });
                }
                for (int i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    FootholdLine Link(int? index)
                    {
                        if (index == null) return null;
                        if ((uint)index.Value >= lines.Count || index == i ||
                            (!line.FirstDot.connectedLines.Contains(lines[index.Value]) && !line.SecondDot.connectedLines.Contains(lines[index.Value])))
                            throw new InvalidDataException("Invalid foothold chain override.");
                        return lines[index.Value];
                    }
                    line.prevOverride = Link(data.Footholds[i].Previous);
                    line.nextOverride = Link(data.Footholds[i].Next);
                    line.prev = line.prevOverride?.num ?? ((FootholdAnchor)line.FirstDot).GetOtherLine(line)?.num ?? 0;
                    line.next = line.nextOverride?.num ?? ((FootholdAnchor)line.SecondDot).GetOtherLine(line)?.num ?? 0;
                }

                var claimed = new HashSet<int>();
                var children = data.Groups.Select(g => g.Resolve(items, claimed)).ToArray();
                var group = children.Length == 1 && claimed.Count == items.Length
                    ? children[0] with { Name = name }
                    : new GroupNode(name, items.Where((_, i) => !claimed.Contains(i)).ToArray(), children);
                var before = board.Groups.Roots;
                GroupNode[] after = [.. before, group];
                var layers = items.OfType<IContainsLayerInfo>().Select(i => (Layer: board.Layers[i.LayerNumber], i.PlatformNumber)).Distinct().ToArray();
                var addedPlatforms = layers.Where(t => !t.Layer.zMList.Contains(t.PlatformNumber)).ToArray();

                // Preserve the detached graph on undo. Removing individual anchors recursively
                // would dismantle their bindings and enqueue each connecting line twice.
                void Remove()
                {
                    foreach (var line in lines) board.BoardItems.FootholdLines.Remove(line);
                    foreach (var item in items)
                    {
                        item.Selected = false;
                        board.BoardItems.Remove(item);
                        if (item is LayeredItem li) li.Layer.Items.Remove(li);
                    }
                    foreach (var pair in addedPlatforms) pair.Layer.zMList.Remove(pair.PlatformNumber);
                    foreach (var l in layers.Select(t => t.Layer).Distinct()) l.RecheckTileSet();
                    board.Groups.Restore(before);
                }
                void Insert()
                {
                    foreach (var item in items) item.AddToBoard(null);
                    foreach (var line in lines) line.AddToBoard(null);
                    foreach (var pair in addedPlatforms) pair.Layer.zMList.Add(pair.PlatformNumber);
                    foreach (var l in layers.Select(t => t.Layer).Distinct()) l.RecheckTileSet();
                    board.BoardItems.Sort();
                    board.Groups.Restore(after);
                    board.Groups.Select(group, false);
                }
                try { Insert(); }
                catch { Remove(); throw; }
                board.Dirty = true;
                board.UndoRedoMan.AddUndoBatch([UndoRedoManager.ValueChanged(
                    () => { Remove(); board.Dirty = true; },
                    () => { Insert(); board.Dirty = true; })]);
            }
        }
    }
}
