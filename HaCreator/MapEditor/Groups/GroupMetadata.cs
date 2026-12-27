using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace HaCreator.MapEditor
{
    internal sealed record FolderData(string Name, bool Hidden, bool Locked, int[] Items, FolderData[] Children)
    {
        internal static FolderData[] Capture(IEnumerable<GroupNode> groups, Dictionary<BoardItem, int> indices)
            => groups.Select(g => new FolderData(g.Name, g.Hidden, g.Locked,
                g.Items.Where(indices.ContainsKey).Select(i => indices[i]).ToArray(), Capture(g.Children, indices)))
                .Where(g => g.Items.Length + g.Children.Length > 0).ToArray();

        internal GroupNode Resolve(BoardItem[] lookup, HashSet<int> claimed)
        {
            if (string.IsNullOrWhiteSpace(Name) || Items == null || Children == null)
                throw new InvalidDataException("Invalid folder.");
            foreach (int index in Items)
                if ((uint)index >= lookup.Length || !claimed.Add(index))
                    throw new InvalidDataException("Invalid or repeated folder member.");
            return new GroupNode(Name, Items.Select(i => lookup[i]).OfType<BoardItem>().ToArray(),
                Children.Select(child => child.Resolve(lookup, claimed)).Where(g => g.Members.Any()).ToArray(), Hidden, Locked);
        }
    }

    internal static class GroupMetadata
    {
        internal static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HaCreator");
        private sealed record Metadata(int Version, string SourceKey, int MapId, string[] Keys, FolderData[] Groups);
        internal sealed record Snapshot(string SourceKey, string Path, string Digest);

        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        private static string SourceDirectory => Program.DataSource?.VersionInfo?.DirectoryPath ?? Program.WzManager?.BaseDirectory;

        internal static string SourceKey(string source)
        {
            if (string.IsNullOrWhiteSpace(source) || !Path.IsPathFullyQualified(source))
                throw new InvalidDataException("Cannot identify the map source directory.");
            return Hash(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)).ToUpperInvariant());
        }

        // Identical items are disambiguated by their occurrence among exact matches.
        private static Dictionary<string, BoardItem> Index(Board board)
        {
            var result = new Dictionary<string, BoardItem>();
            var counts = new Dictionary<string, int>();
            foreach (var item in board.BoardItems.Items.Where(PrefabManager.Supports))
            {
                string asset = item switch
                {
                    FootholdAnchor => "anchor",
                    Chair => "chair",
                    PortalInstance p => $"portal/{p.pt}/{p.pn}",
                    _ => item.BaseInfo switch
                    {
                        ObjectInfo o => $"obj/{o.oS}/{o.l0}/{o.l1}/{o.l2}",
                        TileInfo t => $"tile/{t.tS}/{t.u}/{t.no}",
                        MobInfo m => $"mob/{m.ID}",
                        NpcInfo n => $"npc/{n.ID}",
                        ReactorInfo r => $"reactor/{r.ID}",
                        _ => item.GetType().Name
                    }
                };
                string key = FormattableString.Invariant($"{asset}|{item.X}|{item.Y}|{(item as IContainsLayerInfo)?.LayerNumber}|{(item as IContainsLayerInfo)?.PlatformNumber}");
                int occurrence = counts.GetValueOrDefault(key);
                result.Add(key + "|" + occurrence, item);
                counts[key] = occurrence + 1;
            }
            return result;
        }

        internal static string Serialize(Board board, string sourceKey = null)
        {
            var members = board.Groups.Roots.SelectMany(g => g.Members).ToHashSet();
            var entries = Index(board).Where(pair => members.Contains(pair.Value)).ToArray();
            var indices = entries.Select((pair, i) => (pair.Value, i)).ToDictionary(p => p.Value, p => p.i);
            return JsonConvert.SerializeObject(new Metadata(1, sourceKey, board.MapInfo.id, entries.Select(pair => pair.Key).ToArray(),
                FolderData.Capture(board.Groups.Roots, indices)), Formatting.Indented);
        }

        internal static void Restore(Board board, string json, string sourceKey = null)
        {
            var data = JsonConvert.DeserializeObject<Metadata>(json);
            if (data?.Version != 1 || data.Keys == null || data.Groups == null || data.SourceKey != sourceKey ||
                data.MapId != board.MapInfo.id || data.Keys.Distinct().Count() != data.Keys.Length)
                throw new InvalidDataException("Unsupported map metadata.");
            var index = Index(board);
            var lookup = data.Keys.Select(k => index.GetValueOrDefault(k)).ToArray();
            var claimed = new HashSet<int>();
            var roots = data.Groups.Select(g => g.Resolve(lookup, claimed)).Where(g => g.Members.Any()).ToArray();
            if (claimed.Count != lookup.Length || lookup.Any(item => item == null))
                throw new InvalidDataException("The group membership no longer matches this map. Your existing sidecar is preserved.");
            board.Groups.Restore(roots);
        }

        internal static string FileName(string home, string key, int id)
            => Path.Combine(home, "Groups", key, FormattableString.Invariant($"{id}.meta.json"));

        internal static void LoadFile(Board board, string home, string source)
        {
            string key = SourceKey(source);
            string path = FileName(home, key, board.MapInfo.id);
            board.Groups.Metadata = new Snapshot(key, path, null);
            if (!File.Exists(path)) return;
            string json = File.ReadAllText(path);
            Restore(board, json, key);
            board.Groups.Metadata = new Snapshot(key, path, Hash(json));
        }

        internal static void SaveFile(Board board, string home, string source)
        {
            string key = SourceKey(source);
            string path = FileName(home, key, board.MapInfo.id);
            var previous = board.Groups.Metadata;
            if (previous != null && previous.SourceKey != key)
                throw new InvalidDataException("The active source changed. Reopen the map before saving its groups.");
            bool exists = File.Exists(path);
            if (exists && (previous?.Path != path || previous.Digest == null || previous.Digest != Hash(File.ReadAllText(path))))
                throw new InvalidDataException($"The sidecar was not loaded or changed on disk. No groups were overwritten. Check {path}");
            if (!exists && board.Groups.Roots.Length == 0) return;
            string json = Serialize(board, key);
            Write(path, json, overwrite: exists);
            board.Groups.Metadata = new Snapshot(key, path, Hash(json));
        }

        internal static void Load(Board board)
        {
            if (board.IsNewMapDesign || board.MapInfo.id < 0) return;
            try
            {
                LoadFile(board, Home, SourceDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"The map opened without its groups. {ex.Message}", "Map hierarchy");
            }
        }

        internal static void Save(Board board, int id)
        {
            try
            {
                if (board.MapInfo.id != id) throw new InvalidDataException("Map ID changed during save.");
                lock (board.ParentControl) SaveFile(board, Home, SourceDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"The map was saved but its groups could not be saved. {ex.Message}", "Map hierarchy");
            }
        }

        internal static void Write(string path, string json, bool overwrite = true)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, path, overwrite);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
