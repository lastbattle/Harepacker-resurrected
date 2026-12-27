using HaCreator.MapEditor;
using MapleLib.WzLib.WzStructure.Data;
using Point = Microsoft.Xna.Framework.Point;

namespace UnitTest_MapSimulator;

internal static class TerrainBoard
{
    internal static void Run(Action<Board> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var parent = new MultiBoard();
                var menu = new System.Windows.Controls.ContextMenu();
                for (int i = 0; i < 3; i++) menu.Items.Add(new System.Windows.Controls.MenuItem());
                var board = new Board(new Point(1200, 800), new Point(600, 400), parent, true, menu, ItemTypes.All, ItemTypes.All);
                board.CreateMapLayers();
                test(board);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "Terrain board timed out");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
