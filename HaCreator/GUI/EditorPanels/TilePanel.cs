using HaCreator.MapEditor;
using HaCreator.MapEditor.Info;
using HaCreator.MapEditor.Input;
using HaCreator.MapEditor.TilesDesign;
using HaCreator.MapEditor.UndoRedo;
using HaCreator.Wz;
using MapleLib.WzLib;
using MapleLib.WzLib.WzProperties;
using MapleLib.WzLib.WzStructure;
using MapleLib.WzLib.WzStructure.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace HaCreator.GUI.EditorPanels
{
    public partial class TilePanel : UserControl
    {
        private HaCreatorStateManager hcsm;
        private HotSwapRefreshService hotSwapService;
        private bool isSelectingTileSet;
        private bool brushRequested;

        public TilePanel()
        {
            InitializeComponent();
            EditorPanelLocalizer.Attach(this);
        }

        public event EventHandler SelectedIndexChanged;

        public void Initialize(HaCreatorStateManager stateManager)
        {
            hcsm = stateManager;
            hcsm.SetTilePanel(this);
            hcsm.MultiBoard.AutoBrushChanged += ShowBrushState;
            tileSetList.ItemsSource = Program.InfoManager.TileSets.Keys.OrderBy(name => name).ToList();

            string activeTileSet = hcsm.MultiBoard.SelectedBoard is { SelectedLayerIndex: >= 0 } board ? board.SelectedLayer.tS : null;
            if (activeTileSet != null)
                SetSelectedTileSet(activeTileSet);
        }

        public void SubscribeToHotSwap(HotSwapRefreshService refreshService)
        {
            if (hotSwapService != null)
                hotSwapService.TileSetChanged -= OnTileSetChanged;
            hotSwapService = refreshService;
            if (hotSwapService != null)
                hotSwapService.TileSetChanged += OnTileSetChanged;
        }

        private void OnTileSetChanged(object sender, TileSetChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => HandleTileSetChange(e));
                return;
            }
            HandleTileSetChange(e);
        }

        private void HandleTileSetChange(TileSetChangedEventArgs e)
        {
            string selected = tileSetList.SelectedItem as string;
            tileSetList.ItemsSource = Program.InfoManager.TileSets.Keys.OrderBy(name => name).ToList();

            if (e.ChangeType == AssetChangeType.Removed && selected == e.SetName)
            {
                tileImagesContainer.Clear();
                tileSetList.SelectedIndex = tileSetList.Items.Count > 0 ? 0 : -1;
            }
            else if (e.ChangeType == AssetChangeType.Modified && selected == e.SetName)
            {
                Program.InfoManager.RefreshTileSet(e.SetName);
                SetSelectedTileSet(e.SetName);
            }
            else if (selected != null && tileSetList.Items.Contains(selected))
            {
                tileSetList.SelectedItem = selected;
            }
        }

        private void TileBrowse_Click(object sender, RoutedEventArgs e)
        {
            lock (hcsm.MultiBoard)
            {
                // TileSetBrowser remains WinForms during the staged dialog migration.
                using TileSetBrowser browser = new(SetSelectedTileSet);
                browser.ShowDialog();
            }
        }

        public void SetSelectedTileSet(string tileSet)
        {
            if (!Program.InfoManager.TileSets.ContainsKey(tileSet))
                return;
            isSelectingTileSet = true;
            tileSetList.SelectedItem = tileSet;
            isSelectingTileSet = false;
            LoadTileSetList();
            if (brushRequested) ActivateBrush();
        }

        private void TileSetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SelectedIndexChanged?.Invoke(sender, EventArgs.Empty);
            if (!isSelectingTileSet)
            {
                LoadTileSetList();
                if (brushRequested) ActivateBrush();
            }
        }

        public void LoadTileSetList()
        {
            if (hcsm == null)
                return;

            lock (hcsm.MultiBoard)
            {
                if (tileSetList.SelectedItem is not string selectedSetName ||
                    !Program.InfoManager.TileSets.ContainsKey(selectedSetName))
                    return;

                WzImage tileSetImage = Program.InfoManager.GetTileSet(selectedSetName);
                if (tileSetImage == null)
                {
                    tileImagesContainer.Clear();
                    return;
                }
                int? mag = InfoTool.GetOptionalInt(tileSetImage["info"]["mag"]);

                using (tileImagesContainer.DeferUpdates())
                {
                    tileImagesContainer.Clear();
                    foreach (WzSubProperty category in tileSetImage.WzProperties.OfType<WzSubProperty>())
                    {
                        if (category.Name == "info")
                            continue;

                        if (ApplicationSettings.randomTiles)
                        {
                            WzCanvasProperty canvas = category["0"] as WzCanvasProperty;
                            if (canvas == null)
                                continue;
                            tileImagesContainer.AddLazy(category.Name, () =>
                            {
                                TileInfo[] randomInfos = category.WzProperties
                                    .Select(tile => TileInfo.Get(selectedSetName, category.Name, tile.Name, mag))
                                    .ToArray();
                                return (canvas.GetLinkedWzCanvasBitmap(), (object)randomInfos);
                            });
                        }
                        else
                        {
                            foreach (WzCanvasProperty tile in category.WzProperties.OfType<WzCanvasProperty>())
                            {
                                tileImagesContainer.AddLazy($"{category.Name}/{tile.Name}", () =>
                                {
                                    TileInfo info = TileInfo.Get(selectedSetName, category.Name, tile.Name, mag);
                                    return (tile.GetLinkedWzCanvasBitmap(), (object)info);
                                });
                            }
                        }
                    }
                }
            }
        }

        private void ShowBrushState(bool active)
        {
            brushRequested = active;
            brushToggle.IsChecked = active;
            brushHint.Text = active
                ? "Drag to paint · Right-drag to erase · Esc to exit"
                : "Choose a tile below for manual placement.";
        }

        internal void StopBrush()
        {
            if (hcsm?.MultiBoard.SelectedBoard is Board board && board.Mouse.AutoBrush != null)
            {
                board.Mouse.SelectionMode();
                hcsm.ExitEditMode();
            }
            ShowBrushState(false);
        }

        private void BrushToggle_Click(object sender, RoutedEventArgs e)
        {
            if (brushToggle.IsChecked == true) ActivateBrush();
            else StopBrush();
        }

        private void BrushOptions_Click(object sender, RoutedEventArgs e)
        {
            if (brushRequested) ActivateBrush();
        }

        internal void StartDefaultBrush()
        {
            if (hcsm?.MultiBoard.SelectedBoard is Board board)
            {
                if (board.Mouse.State != MouseState.Selection)
                {
                    board.Mouse.SelectionMode();
                    hcsm.ExitEditMode();
                }
                if (board.SelectedLayerIndex >= 0 && board.SelectedLayer.tS is string set &&
                    !Equals(tileSetList.SelectedItem, set))
                {
                    brushRequested = true;
                    RefreshBrushForLayer(set);
                    return;
                }
            }
            ActivateBrush();
        }

        internal void RefreshBrushForLayer(string tileSet)
        {
            if (tileSet != null && Program.InfoManager.TileSets.ContainsKey(tileSet))
                SetSelectedTileSet(tileSet);
            else if (brushRequested)
                ActivateBrush();
        }

        private void ActivateBrush()
        {
            if (hcsm == null) return;
            lock (hcsm.MultiBoard)
            {
                void WaitForSet(string hint)
                {
                    StopBrush();
                    brushRequested = true;
                    brushHint.Text = hint;
                }

                if (hcsm.MultiBoard.SelectedBoard is not Board { SelectedLayerIndex: >= 0 } board)
                {
                    WaitForSet("Select a map layer to start painting.");
                    return;
                }
                if (tileSetList.SelectedItem is not string set)
                {
                    WaitForSet("Choose a tile set to start painting automatically.");
                    return;
                }
                if (board.SelectedLayer.tS is string current && current != set)
                {
                    WaitForSet($"Choose {current} for this layer or switch to an empty layer.");
                    return;
                }
                var palette = TileAutoBrush.LoadPalette(set).ToArray();
                if (palette.Length == 0)
                {
                    WaitForSet("Choose a tile set with terrain sprites.");
                    return;
                }
                bool generate = brushFootholds.IsChecked == true;
                if (generate && TileFootholdGenerator.Locked(board.SelectedLayer))
                {
                    WaitForSet("Unlock this layer or turn off Auto-Generate Footholds.");
                    return;
                }
                hcsm.EnterEditMode(ItemTypes.Tiles);
                if (board.Mouse.AutoBrush != null && !generate)
                    board.VisibleTypes = ApplicationSettings.theoreticalVisibleTypes | ItemTypes.Tiles;
                if (generate) board.VisibleTypes |= ItemTypes.Footholds;
                board.Mouse.SetAutoBrush(new TileAutoBrush(board, palette, brushSlopes.IsChecked == true, generate));
                hcsm.MultiBoard.Focus();
            }
        }

        private void Bake_Click(object sender, RoutedEventArgs e)
        {
            if (hcsm?.MultiBoard.SelectedBoard is not Board board || !hcsm.MultiBoard.AssertLayerSelected()) return;
            lock (hcsm.MultiBoard)
            {
                if (!TileFootholdGenerator.Locked(board.SelectedLayer))
                {
                    TileFootholdGenerator.Bake(board);
                    board.VisibleTypes |= ItemTypes.Footholds;
                    if (brushRequested && brushFootholds.IsChecked == true) ActivateBrush();
                    if (TileFootholdGenerator.Locked(board.SelectedLayer)) return;
                    MessageBox.Show("No new surfaces to bake on the selected layer.", "Bake Footholds");
                    return;
                }
                MessageBox.Show("Unlock the layer before baking new footholds.", "Bake Footholds");
            }
        }

        private void Lock_Click(object sender, RoutedEventArgs e)
        {
            if (hcsm?.MultiBoard.SelectedBoard is not Board board || !hcsm.MultiBoard.AssertLayerSelected()) return;
            lock (hcsm.MultiBoard)
            {
                bool locked = TileFootholdGenerator.Locked(board.SelectedLayer);
                if (locked && MessageBox.Show("Allow the brush to replace generated footholds on this layer, including manual adjustments?",
                        "Unlock Footholds", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                List<UndoRedoAction> actions = new();
                TileFootholdGenerator.SetLocked(board, !locked, actions);
                board.UndoRedoMan.AddUndoBatch(actions);
                if (brushRequested) ActivateBrush();
                if (!locked) MessageBox.Show("Footholds on this layer are locked for manual editing.", "Lock Footholds");
            }
        }

        private void TileImagesContainer_ItemActivated(object sender, AssetGalleryItemEventArgs e)
        {
            if (hcsm?.MultiBoard.SelectedBoard == null ||
                e.Item.Tag is not TileInfo && e.Item.Tag is not TileInfo[])
                return;

            lock (hcsm.MultiBoard)
            {
                if (!hcsm.MultiBoard.AssertLayerSelected())
                    return;

                TileInfo selectedInfo = e.Item.Tag is TileInfo[] randomInfos ? randomInfos[0] : (TileInfo)e.Item.Tag;
                Layer layer = hcsm.MultiBoard.SelectedBoard.SelectedLayer;
                if (layer.tS != null && selectedInfo.tS != layer.tS)
                {
                    MessageBoxResult result = MessageBox.Show(
                        EditorPanelLocalizer.Text("Confirm_ChangeTileSet", "This will change the active layer's tile set. Continue?"),
                        EditorPanelLocalizer.Text("Title_ChangeTileSet", "Change tile set"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (result != MessageBoxResult.Yes)
                        return;

                    List<UndoRedoAction> actions = new()
                    {
                        UndoRedoManager.LayerTSChanged(layer, layer.tS, selectedInfo.tS)
                    };
                    layer.ReplaceTS(selectedInfo.tS);
                    hcsm.MultiBoard.SelectedBoard.UndoRedoMan.AddUndoBatch(actions);
                }

                StopBrush();
                hcsm.EnterEditMode(ItemTypes.Tiles);
                if (e.Item.Tag is TileInfo[] infos)
                    hcsm.MultiBoard.SelectedBoard.Mouse.SetRandomTilesMode(infos);
                else
                    hcsm.MultiBoard.SelectedBoard.Mouse.SetHeldInfo((TileInfo)e.Item.Tag);
                hcsm.MultiBoard.Focus();
            }
        }
    }
}
