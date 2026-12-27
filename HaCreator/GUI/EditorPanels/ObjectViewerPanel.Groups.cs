using HaCreator.MapEditor;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HaCreator.GUI.EditorPanels
{
    public partial class ObjectViewerPanel
    {
        private void ScheduleRefresh()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ScheduleRefresh)); return; }
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        private void GroupSelection_Click(object sender, RoutedEventArgs e)
        {
            if (currentBoard != null) PrefabBrowser.Group(currentBoard);
        }

        private void SavePrefab_Click(object sender, RoutedEventArgs e) => PrefabBrowser.Save(currentBoard);

        private void SelectGroup(GroupNode group)
        {
            suppressSelectionSync = true;
            try
            {
                lock (hcsm.MultiBoard) currentBoard.Groups.Select(group, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                UpdateStatistics();
                hcsm.MultiBoard.RequestRender();
            }
            finally { suppressSelectionSync = false; }
        }

        private void AddGroupCommands()
        {
            contextMenu.Items.Add(CreateMenuItem("Group selection...", GroupSelection_Click));
            contextMenu.Items.Add(CreateMenuItem("Save as Prefab...", SavePrefab_Click));
            var commands = new MenuItem { Header = "Group" };
            contextMenu.Items.Add(commands);
            contextMenu.Items.Add(new Separator());
            contextMenu.Opened += (_, _) => commands.Visibility = contextNode?.Tag is GroupNode ? Visibility.Visible : Visibility.Collapsed;

            void Command(string label, Action<GroupHierarchy, GroupNode> action) =>
                commands.Items.Add(CreateMenuItem(label, (_, _) =>
                {
                    if (contextNode?.Tag is GroupNode node)
                        PrefabBrowser.Run(() => { lock (hcsm.MultiBoard) action(currentBoard.Groups, node); });
                }));

            Command("Select members", (_, node) => SelectGroup(node));
            Command("Move by...", (groups, node) =>
            {
                string input = Microsoft.VisualBasic.Interaction.InputBox("Enter horizontal and vertical offsets in pixels (x, y).", "Move group", "0, 0");
                if (input.Length == 0) return;
                var values = input.Split(',');
                if (values.Length != 2 || !int.TryParse(values[0], out int dx) || !int.TryParse(values[1], out int dy))
                    throw new ArgumentException("Enter two whole numbers separated by a comma.");
                groups.Transform(node, dx, dy, false);
            });
            Command("Flip horizontally", (groups, node) => groups.Transform(node, 0, 0, true));
            Command("Hide / show", (groups, node) => groups.Edit(node, node with { Hidden = !node.Hidden }));
            Command("Lock / unlock", (groups, node) => groups.Edit(node, node with { Locked = !node.Locked }));
            Command("Rename...", (groups, node) =>
            {
                string name = Microsoft.VisualBasic.Interaction.InputBox("Folder name", "Rename group", node.Name).Trim();
                if (name.Length > 0) groups.Edit(node, node with { Name = name });
            });
            Command("Ungroup", (groups, node) => groups.Edit(node, null));
        }

        private void AddGroups(string filter)
        {
            if (currentBoard.Groups.Roots.Length == 0) return;
            var live = currentBoard.BoardItems.Items.ToHashSet();
            void Add(GroupNode group, ObjectHierarchyNode parent, string query)
            {
                string label = group.Name + (group.Hidden ? "  [hidden]" : "") + (group.Locked ? "  [locked]" : "");
                var node = new ObjectHierarchyNode(label, group, !group.Hidden, parent) { IsExpanded = filter.Length > 0 };
                if (label.Contains(query, StringComparison.OrdinalIgnoreCase)) query = "";
                foreach (var child in group.Children) Add(child, node, query);
                foreach (var item in group.Items.Where(live.Contains))
                {
                    var description = $"{GetShortDescription(item)}  ({item.X}, {item.Y})";
                    if (description.Contains(query, StringComparison.OrdinalIgnoreCase))
                        node.Children.Add(new ObjectHierarchyNode(description, item, !currentBoard.Groups.IsHidden(item), node));
                }
                if (node.Children.Count > 0) parent.Children.Add(node);
            }
            var root = new ObjectHierarchyNode("Groups", "Groups", true) { IsExpanded = true };
            foreach (var group in currentBoard.Groups.Roots) Add(group, root, filter);
            if (root.Children.Count > 0) RootNodes.Add(root);
        }
    }
}
