using HaCreator.MapEditor;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Input;
using MapleLib.Img;
using MapleLib.WzLib.Serializer;
using MapleLib.WzLib.WzStructure;
using System.Reflection;
using Forms = System.Windows.Forms;
using HaCreator.Wz;
using MapleLib.WzLib;
using MapleLib.WzLib.WzProperties;
using MapleLib.WzLib.WzStructure.Data;
using Program = HaCreator.Program;
using HaCreator.MapEditor.Instance.Shapes;
using Point = Microsoft.Xna.Framework.Point;
using System.IO;
using Newtonsoft.Json.Linq;

namespace UnitTest_MapSimulator;

[Collection("AI placement dataset")]
public class PrefabTests
{
    private static FootholdAnchor Dot(Board board, int x, int y = 20)
    {
        var dot = new FootholdAnchor(board, x, y, 1, 7, true);
        dot.AddToBoard(null);
        dot.Selected = true;
        return dot;
    }

    [Fact]
    public void NestedGroupsTransformAndSurviveMetadataReload() => TerrainBoard.Run(board =>
    {
        var a = Dot(board, 10);
        var b = Dot(board, 100);
        var edge = new FootholdLine(board, a, b);
        edge.AddToBoard(null);
        board.Groups.GroupSelection("roof");
        var c = Dot(board, 170, 75);
        board.Groups.GroupSelection("building");
        var root = Assert.Single(board.Groups.Roots);
        Assert.Equal("roof", Assert.Single(root.Children).Name);
        board.Groups.Transform(root, 20, -40, false);
        Assert.Equal((30, -20, 190, 35), (a.X, a.Y, c.X, c.Y));
        board.Groups.Transform(root, 0, 0, true);
        Assert.Same(b, edge.FirstDot);
        Assert.Equal((190, 100, 30), (a.X, b.X, c.X));
        board.UndoRedoMan.Undo();
        Assert.Same(a, edge.FirstDot);
        Assert.Equal((30, 120, 190), (a.X, b.X, c.X));
        board.Groups.Edit(root, root with { Locked = true, Hidden = true });
        Assert.Empty(board.SelectedItems);
        string sidecar = GroupMetadata.Serialize(board);
        board.Groups.Restore([]);
        GroupMetadata.Restore(board, sidecar);
        Assert.True(board.Groups.IsBlocked(a));
        Assert.True(board.Groups.IsHidden(c));
        Assert.Equal(3, Assert.Single(board.Groups.Roots).Members.Count());
        b.Selected = true;
        Assert.Empty(board.SelectedItems);
    });

    [Fact]
    public void DropRebasesAndReusesConnectedAnchorsInOneUndo() => TerrainBoard.Run(board =>
    {
        var a = Dot(board, -90);
        var b = Dot(board, 0);
        var c = Dot(board, 90);
        var first = new FootholdLine(board, a, b) { num = 40, Force = 5 };
        var second = new FootholdLine(board, b, c) { num = 41 };
        first.nextOverride = second;
        second.prevOverride = first;
        first.AddToBoard(null);
        second.AddToBoard(null);
        board.SelectedLayerIndex = 3;
        var data = PrefabManager.Read(PrefabManager.Capture(board));
        Assert.NotEmpty(data.Thumbnail);
        Assert.Equal(-90, data.Items[0].Dx);
        Assert.False(data.Items[0].Properties.ContainsKey("x"));
        PrefabManager.Place(board, data, new Point(200, 50), "roof");
        Assert.Single(board.UndoRedoMan.UndoList);
        var left = board.BoardItems.FootholdLines.Single(l => l.num == 42);
        var right = board.BoardItems.FootholdLines.Single(l => l.num == 43);
        Assert.Equal((110, 50, 290), (left.FirstDot.X, left.FirstDot.Y, right.SecondDot.X));
        Assert.Equal(3, left.LayerNumber);
        Assert.Equal(7, left.PlatformNumber);
        Assert.Equal(5, left.Force);
        Assert.Same(left.SecondDot, right.FirstDot);
        Assert.Same(right, left.nextOverride);
        Assert.Equal(42, right.prev);
        Assert.Equal(43, left.next);
        board.UndoRedoMan.Undo();
        Assert.Equal(2, board.BoardItems.FootholdLines.Count);
        Assert.Equal(3, board.BoardItems.FHAnchors.Count);
        Assert.Empty(board.Groups.Roots);
        board.UndoRedoMan.Redo();
        Assert.Equal(4, board.BoardItems.FootholdLines.Count);
        Assert.Equal(6, board.BoardItems.FHAnchors.Count);
        Assert.Equal(2, right.FirstDot.connectedLines.Count);
        Assert.Single(board.Groups.Roots);
    });

    [Fact]
    public void BuildingKeepsDoorAndBoundRoofOnAnotherMap() => TerrainBoard.Run(board =>
    {
        var prior = Program.InfoManager;
        using var bitmap = new Bitmap(64, 48);
        try
        {
            Program.InfoManager = new WzInformationManager();
            var image = new WzImage("town.img") { Parsed = true };
            var l0 = new WzSubProperty("houses");
            var l1 = new WzSubProperty("brick");
            var l2 = new WzSubProperty("0");
            image.AddProperty(l0);
            l0.AddProperty(l1);
            l1.AddProperty(l2);
            var info = new ObjectInfo(bitmap, new System.Drawing.Point(8, 12), "town", "houses", "brick", "0", l2);
            l2.HCTag = info;
            Program.InfoManager.ObjectSets["town"] = image;
            var portal = new PortalInfo(PortalType.Visible, bitmap, default, null);
            Program.InfoManager.Portals[PortalType.Visible] = portal;
            var building = info.CreateInstance(board.Layers[1], board, 10, 40, 2, false);
            var door = (PortalInstance)portal.CreateInstance(board.Layers[1], board, 30, 80, 0, false);
            door.pn = "door";
            door.tn = "inside";
            door.tm = 123456789;
            board.BoardItems.Add(building, false);
            board.BoardItems.Add(door, false);
            var a = Dot(board, 10);
            var b = Dot(board, 90);
            building.BindItem(a, new Point(0, -20));
            building.BindItem(b, new Point(80, -20));
            new FootholdLine(board, a, b).AddToBoard(null);
            a.Selected = b.Selected = false;
            building.Selected = door.Selected = true;
            board.Groups.GroupSelection("house");
            var data = PrefabManager.Read(PrefabManager.Capture(board));
            var target = new Board(new Point(1000, 500), default, board.ParentControl, true, null, ItemTypes.All, ItemTypes.All);
            target.CreateMapLayers();
            target.SelectedLayerIndex = 2;
            PrefabManager.Place(target, data, new Point(300, 200), "instance");
            var placed = Assert.Single(target.BoardItems.TileObjs);
            var entrance = Assert.Single(target.BoardItems.Portals);
            var roof = Assert.Single(target.BoardItems.FootholdLines);
            Assert.Equal(("door", "inside", 123456789), (entrance.pn, entrance.tn, entrance.tm));
            Assert.Equal((260, 190, 280, 230), (placed.X, placed.Y, entrance.X, entrance.Y));
            Assert.Equal(2, placed.LayerNumber);
            Assert.Same(placed, roof.FirstDot.Parent);
            Assert.Equal(2, placed.BoundItems.Count);
            var group = Assert.Single(target.Groups.Roots);
            target.Groups.Transform(group, 40, 20, false);
            Assert.Equal((300, 190, 380), (roof.FirstDot.X, roof.FirstDot.Y, roof.SecondDot.X));
            target.Groups.Transform(group, 0, 0, true);
            Assert.Equal((300, 380), (roof.FirstDot.X, roof.SecondDot.X));
            target.UndoRedoMan.Undo();
            target.UndoRedoMan.Undo();
            target.UndoRedoMan.Undo();
            Assert.Empty(target.BoardItems.Items);
            target.UndoRedoMan.Redo();
            Assert.Equal(2, Assert.Single(target.BoardItems.TileObjs).BoundItems.Count);
            Assert.Same(placed, Assert.Single(target.Layers[2].Items));
        }
        finally { Program.InfoManager = prior; }
    });

    [Fact]
    public void InvalidGraphDoesNotMutateMap() => TerrainBoard.Run(board =>
    {
        Dot(board, 100);
        var data = PrefabManager.Read(PrefabManager.Capture(board, false));
        var malformed = data with { Footholds = [new PrefabEdge(0, 99, null, null, new())] };
        Assert.Throws<InvalidDataException>(() => PrefabManager.Place(board, malformed, default, "invalid"));
        Assert.Single(board.BoardItems.FHAnchors);
        Assert.Empty(board.BoardItems.FootholdLines);
        Assert.Empty(board.UndoRedoMan.UndoList);
    });

    [Fact]
    public void PrefabLibraryReusesOnePanelAcrossDockCloseAndShutdown() => TerrainBoard.Run(board =>
    {
        var browser = new HaCreator.GUI.EditorPanels.PrefabBrowser { ActiveBoard = () => board };
        var owner = new System.Windows.Window { Content = browser, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        owner.Show();
        try
        {
            var panel = browser.panel;
            System.Windows.Window Float()
            {
                var window = browser.Detach();
                window.Opacity = 0;
                window.ShowActivated = false;
                window.Show();
                Assert.Same(window, browser.Detach());
                Assert.Same(owner, window.Owner);
                Assert.Same(panel, window.Content);
                Assert.Same(board, browser.ActiveBoard());
                Assert.False(browser.dockHost.Children.Contains(panel));
                Assert.Equal("Dock", browser.toggleDock.Content);
                return window;
            }
            void CheckDocked(System.Windows.Window window)
            {
                Assert.False(window.IsVisible);
                Assert.Null(window.Content);
                Assert.True(browser.dockHost.Children.Contains(panel));
                Assert.Equal("Undock", browser.toggleDock.Content);
                Assert.Equal(System.Windows.Visibility.Collapsed, browser.returnToDock.Visibility);
            }
            var first = Float();
            browser.toggleDock.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckDocked(first);
            var second = Float();
            second.Close();
            CheckDocked(second);
            var third = Float();
            browser.returnToDock.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckDocked(third);
            var last = Float();
            owner.Close();
            CheckDocked(last);
        }
        finally { if (owner.IsVisible) owner.Close(); }
    });

    [Fact]
    public void CanvasHandlersDropAndDragThroughZoomAndScroll() => TerrainBoard.Run(board =>
    {
        var temp = Directory.CreateTempSubdirectory("HaCreator-Prefab-");
        try
        {
            var parent = board.ParentControl;
            parent.Measure(new System.Windows.Size(800, 600));
            parent.Arrange(new System.Windows.Rect(0, 0, 800, 600));
            parent.SelectedBoard = board;
            board.SelectedLayerIndex = 2;
            board.SelectedAllPlatforms = true;
            board.Zoom = 2f;
            board.hScroll = 450;
            board.vScroll = 280;
            _ = new InputHandler(parent);
            board.Mouse.SelectionMode();
            var a = Dot(board, -50);
            var b = Dot(board, 50);
            new FootholdLine(board, a, b).AddToBoard(null);
            string path = Path.Combine(temp.FullName, "bridge.prefab.json");
            GroupMetadata.Write(path, PrefabManager.Capture(board));
            var canvas = parent.DxContainer;
            Assert.True(canvas.AllowDrop);
            var pos = canvas.PointToScreen(new System.Drawing.Point(400, 300));
            var fileDrop = new Forms.DataObject(Forms.DataFormats.FileDrop, new[] { path });
            var drag = new Forms.DragEventArgs(fileDrop, 0, pos.X, pos.Y, Forms.DragDropEffects.Copy, Forms.DragDropEffects.None);
            void Raise(string name, EventArgs e) => typeof(Forms.Control)
                .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(canvas, [e]);
            Raise("OnDragEnter", drag);
            Assert.Equal(Forms.DragDropEffects.Copy, drag.Effect);
            Raise("OnDragDrop", drag);
            Assert.True(board.Dirty);
            var placed = board.BoardItems.FootholdLines.Single(line => line.LayerNumber == 2);
            Assert.Equal((0, 30, 100), (placed.FirstDot.X, placed.FirstDot.Y, placed.SecondDot.X));
            InputHandler.ClearSelectedItems(board);
            void Mouse(string name, int x, int y) => Raise(name, new Forms.MouseEventArgs(Forms.MouseButtons.Left, 1, x, y, 0));
            Mouse("OnMouseDown", 300, 300);
            Assert.Equal(2, board.SelectedItems.Count);
            Mouse("OnMouseMove", 340, 320);
            Mouse("OnMouseMove", 380, 340);
            Mouse("OnMouseUp", 380, 340);
            Assert.Equal((40, 50, 140), (placed.FirstDot.X, placed.FirstDot.Y, placed.SecondDot.X));
            Assert.Equal(2, board.UndoRedoMan.UndoList.Count);
            board.UndoRedoMan.Undo();
            Assert.Equal((0, 30, 100), (placed.FirstDot.X, placed.FirstDot.Y, placed.SecondDot.X));
            board.Dirty = false;
            board.UndoRedoMan.Undo();
            Assert.True(board.Dirty);
            Assert.Single(board.BoardItems.FootholdLines);
        }
        finally { temp.Delete(true); }
    });

    [Fact]
    public void RegularMapAndSidecarReopenFromDisk() => TerrainBoard.Run(board =>
    {
        var temp = Directory.CreateTempSubdirectory("HaCreator-Map-");
        var previous = (Program.DataSource, Program.WzManager, Program.InfoManager);
        try
        {
            string home = Path.Combine(temp.FullName, "editor");
            string source = Path.Combine(temp.FullName, "game");
            Directory.CreateDirectory(Path.Combine(source, "String"));
            Directory.CreateDirectory(Path.Combine(source, "Map", "Map", "Map1"));
            using var strings = new WzImage("Map.img") { Parsed = true, Changed = true };
            strings.AddProperty(new WzSubProperty("HaCreator"));
            WzImgSerializer.CreateForImgExtraction().SerializeImage(strings, Path.Combine(source, "String", "Map.img"));
            Program.InfoManager = new WzInformationManager();
            Program.WzManager = null;
            using var data = new ImgFileSystemDataSource(source);
            Program.DataSource = data;
            board.MapInfo.id = 100000001;
            board.MapInfo.mapType = MapType.RegularMap;
            board.MapInfo.strMapName = "Bridge";
            board.MapInfo.strStreetName = "Road";
            board.VRRectangle = new VRRectangle(board, new Microsoft.Xna.Framework.Rectangle(-600, -400, 1200, 800));
            var a = Dot(board, 10);
            var b = Dot(board, 100);
            var c = Dot(board, 190);
            new FootholdLine(board, a, b).AddToBoard(null);
            new FootholdLine(board, b, c).AddToBoard(null);
            board.Groups.GroupSelection("bridge");
            Assert.True(board.Dirty);
            var root = Assert.Single(board.Groups.Roots);
            board.Dirty = false;
            board.Groups.Edit(root, root with { Hidden = true, Locked = true });
            Assert.True(board.Dirty);
            new MapSaver(board).SaveMapImage();
            GroupMetadata.SaveFile(board, home, source);
            string mapPath = Path.Combine(source, "Map", "Map", "Map1", "100000001.img");
            Assert.True(File.Exists(mapPath));
            using var image = new WzImgDeserializer(true).WzImageFromIMGBytes(
                File.ReadAllBytes(mapPath), WzMapleVersion.BMS, "100000001.img", true);
            Assert.Null(image["groups"]);
            Assert.Null(image["prefab"]);
            var reopened = new Board(board.MapSize, board.CenterPoint, board.ParentControl, false, null, ItemTypes.All, ItemTypes.All);
            reopened.CreateMapLayers();
            reopened.MapInfo = new MapInfo(image, "Bridge", "Road", "HaCreator") { id = board.MapInfo.id };
            MapLoader.LoadLayers(image, reopened);
            MapLoader.LoadFootholds(image, reopened);
            MapLoader.GenerateDefaultZms(reopened);
            GroupMetadata.LoadFile(reopened, home, source);
            Assert.False(reopened.Dirty);
            Assert.Equal(3, Assert.Single(reopened.Groups.Roots).Members.Count());
            Assert.All(reopened.BoardItems.FHAnchors, i => Assert.True(reopened.Groups.IsHidden(i) && reopened.Groups.IsBlocked(i)));
            var lines = reopened.BoardItems.FootholdLines.OrderBy(line => line.FirstDot.X).ToArray();
            Assert.Equal(2, lines.Length);
            Assert.Equal(lines[0].num, lines[1].prev);
            Assert.Equal(lines[1].num, lines[0].next);
            Assert.Same(lines[0].SecondDot, lines[1].FirstDot);
        }
        finally
        {
            (Program.DataSource, Program.WzManager, Program.InfoManager) = previous;
            temp.Delete(true);
        }
    });

    [Fact]
    public void InvalidOrChangedSidecarsAreNeverReplaced() => TerrainBoard.Run(board =>
    {
        var temp = Directory.CreateTempSubdirectory("HaCreator-Metadata-");
        try
        {
            string home = temp.FullName;
            string one = Path.Combine(home, "one");
            string two = Path.Combine(home, "two");
            Dot(board, 10);
            board.Groups.GroupSelection("bridge");
            GroupMetadata.SaveFile(board, home, one);
            string path = GroupMetadata.FileName(home, GroupMetadata.SourceKey(one), board.MapInfo.id);
            string original = File.ReadAllText(path);
            Assert.Throws<InvalidDataException>(() => GroupMetadata.SaveFile(board, home, two));
            Assert.Throws<InvalidDataException>(() => GroupMetadata.SaveFile(board, home, ""));
            Assert.Equal(original, File.ReadAllText(path));
            File.WriteAllText(path, "malformed");
            Assert.Throws<InvalidDataException>(() => GroupMetadata.SaveFile(board, home, one));
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => GroupMetadata.LoadFile(board, home, one));
            Assert.Throws<InvalidDataException>(() => GroupMetadata.SaveFile(board, home, one));
            Assert.Equal("malformed", File.ReadAllText(path));
            string wrong = original.Replace(GroupMetadata.SourceKey(one), GroupMetadata.SourceKey(two));
            File.WriteAllText(path, wrong);
            Assert.Throws<InvalidDataException>(() => GroupMetadata.LoadFile(board, home, one));
            Assert.Throws<InvalidDataException>(() => GroupMetadata.SaveFile(board, home, one));
            Assert.Equal(wrong, File.ReadAllText(path));
        }
        finally { temp.Delete(true); }
    });

    [Fact]
    public void LayerPlacementPreservesSpacingAndRejectsConflictingSets()
    {
        var tile = new PrefabItem("tile", 0, 0, 0, null, new JObject { ["ts"] = "wood" });
        var roof = tile with { LayerOffset = 2 };
        Assert.Equal(1, PrefabManager.ChooseLayer([tile, roof], 0, ["rock", "wood", "snow", "wood"]));
        Assert.Throws<InvalidOperationException>(() => PrefabManager.ChooseLayer([tile, roof], 0, ["rock", "wood", "snow"]));
    }
}
