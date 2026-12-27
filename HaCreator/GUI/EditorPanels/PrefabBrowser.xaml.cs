using HaCreator.MapEditor;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace HaCreator.GUI.EditorPanels
{
    public partial class PrefabBrowser : UserControl
    {
        private sealed record Entry(string Path, string Name, string Summary, BitmapImage Preview);
        private static string folder = PrefabManager.Library;
        private Point start;
        private Entry source;
        private Window floating;
        public Func<Board> ActiveBoard { get; set; }

        public PrefabBrowser() => InitializeComponent();

        private void ToggleDock(object sender, RoutedEventArgs e)
        {
            if (floating != null)
            {
                floating.Close();
                return;
            }
            var window = Detach();
            try { window.Show(); }
            catch { window.Close(); throw; }
        }

        internal Window Detach()
        {
            if (floating != null) return floating;
            var window = new Window
            {
                Title = "Prefab library", Owner = Window.GetWindow(this), WindowStyle = WindowStyle.ToolWindow,
                Width = 410, Height = 610, MinWidth = 280, MinHeight = 260, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/HaSharedLibrary;component/GUI/Themes/HarepackerTheme.xaml", UriKind.Relative)
            });
            window.SetResourceReference(BackgroundProperty, "HareCanvasBrush");
            window.SetResourceReference(ForegroundProperty, "HareTextBrush");
            floating = window;
            dockHost.Children.Remove(panel);
            window.Content = panel;
            toggleDock.Content = "Dock";
            returnToDock.Visibility = Visibility.Visible;
            window.Closed += (_, _) =>
            {
                window.Content = null;
                dockHost.Children.Add(panel);
                returnToDock.Visibility = Visibility.Collapsed;
                toggleDock.Content = "Undock";
                floating = null;
            };
            return window;
        }

        internal static void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, "Groups and prefabs", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        internal static void Group(Board board) => Run(() =>
        {
            string name = Microsoft.VisualBasic.Interaction.InputBox("Name the folder for the selected items.", "Group selection", "Group").Trim();
            if (name.Length == 0) return;
            lock (board.ParentControl) board.Groups.GroupSelection(name);
        });

        internal static void Save(Board board) => Run(() =>
        {
            if (board == null || board.SelectedItems.Count == 0) throw new InvalidOperationException("Select items on an open map first.");
            Directory.CreateDirectory(folder);
            var dialog = new SaveFileDialog { Filter = "Map prefab (*.prefab.json)|*.prefab.json", DefaultExt = ".prefab.json",
                InitialDirectory = folder, AddExtension = true, OverwritePrompt = true };
            if (dialog.ShowDialog() != true) return;
            if (!dialog.FileName.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The file name must end in .prefab.json.");
            string json;
            lock (board.ParentControl) json = PrefabManager.Capture(board);
            GroupMetadata.Write(dialog.FileName, json);
            folder = Path.GetDirectoryName(dialog.FileName);
        });

        internal static void Place(Board board, string path, Microsoft.Xna.Framework.Point pivot) => Run(() =>
        {
            var prefab = Read(path);
            PrefabManager.Place(board, prefab, pivot, Path.GetFileName(path)[..^".prefab.json".Length]);
        });

        private static Prefab Read(string path)
        {
            if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("Prefab exceeds 32 MB.");
            return PrefabManager.Read(File.ReadAllText(path));
        }

        private void SaveSelection(object sender, RoutedEventArgs e)
        {
            Save(ActiveBoard?.Invoke());
            Refresh(sender, e);
        }

        private void ChooseFolder(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { InitialDirectory = folder };
            if (dialog.ShowDialog() != true) return;
            folder = dialog.FolderName;
            Refresh(sender, e);
        }

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && IsLoaded) Refresh(sender, null);
        }

        private void Refresh(object sender, RoutedEventArgs e)
        {
            location.Text = folder;
            location.ToolTip = folder;
            var entries = new List<Entry>();
            var errors = new List<string>();
            try
            {
                if (Directory.Exists(folder))
                    foreach (string file in Directory.EnumerateFiles(folder, "*.prefab.json").OrderBy(f => f))
                    {
                        try
                        {
                            var data = Read(file);
                            BitmapImage image = null;
                            if (data.Thumbnail is { Length: > 0 and < 200000 })
                            {
                                using var stream = new MemoryStream(Convert.FromBase64String(data.Thumbnail));
                                image = new BitmapImage();
                                image.BeginInit();
                                image.CacheOption = BitmapCacheOption.OnLoad;
                                image.DecodePixelWidth = 160;
                                image.StreamSource = stream;
                                image.EndInit();
                                image.Freeze();
                            }
                            entries.Add(new Entry(file, Path.GetFileName(file)[..^".prefab.json".Length],
                                $"{data.Items.Length} items · {data.Footholds.Length} footholds", image));
                        }
                        catch (Exception ex) { errors.Add($"{Path.GetFileName(file)} — {ex.Message}"); }
                    }
            }
            catch (Exception ex) { errors.Add(ex.Message); }
            library.ItemsSource = entries;
            status.Text = errors.Count > 0 ? string.Join(Environment.NewLine, errors.Take(3)) :
                entries.Count == 0 ? "Save a selection or choose a folder containing .prefab.json files." : $"{entries.Count} prefabs";
        }

        private void StartDrag(object sender, MouseButtonEventArgs e)
        {
            start = e.GetPosition(library);
            source = (ItemsControl.ContainerFromElement(library, e.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext as Entry;
        }

        private void Drag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || source == null) return;
            var delta = e.GetPosition(library) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var data = new DataObject(DataFormats.FileDrop, new[] { source.Path });
            source = null;
            DragDrop.DoDragDrop(library, data, DragDropEffects.Copy);
        }
    }
}
