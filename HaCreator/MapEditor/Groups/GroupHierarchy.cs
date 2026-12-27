using HaCreator.MapEditor.Input;
using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using HaCreator.MapEditor.UndoRedo;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HaCreator.MapEditor
{
    internal sealed record GroupNode(string Name, BoardItem[] Items, GroupNode[] Children, bool Hidden = false, bool Locked = false)
    {
        internal IEnumerable<BoardItem> Members => Items.Concat(Children.SelectMany(child => child.Members));
    }

    // Immutable folder snapshots share the live map items. No game nodes are created for groups.
    internal sealed class GroupHierarchy(Board board)
    {
        private readonly HashSet<BoardItem> hidden = new();
        private readonly HashSet<BoardItem> locked = new();
        internal GroupNode[] Roots { get; private set; } = [];
        internal GroupMetadata.Snapshot Metadata { get; set; }
        internal event Action Changed;
        internal bool IsHidden(BoardItem item) => hidden.Contains(item);
        internal bool IsBlocked(BoardItem item) => hidden.Contains(item) || locked.Contains(item);

        internal void Restore(GroupNode[] roots)
        {
            Roots = roots;
            hidden.Clear();
            locked.Clear();
            void Visit(GroupNode group)
            {
                if (group.Hidden) hidden.UnionWith(group.Members);
                if (group.Locked) locked.UnionWith(group.Members);
                foreach (var child in group.Children) Visit(child);
            }
            foreach (var root in roots) Visit(root);
            foreach (var item in board.SelectedItems.Where(IsBlocked).ToArray()) item.Selected = false;
            board.InvalidatePortalPairCache();
            board.ParentControl.RequestRender();
            Changed?.Invoke();
        }

        private void Commit(GroupNode[] next)
        {
            var previous = Roots;
            void Apply(GroupNode[] groups)
            {
                Restore(groups);
                board.Dirty = true;
            }
            Apply(next);
            board.UndoRedoMan.AddUndoBatch([UndoRedoManager.ValueChanged(() => Apply(previous), () => Apply(next))]);
        }

        internal static BoardItem[] Expand(IEnumerable<BoardItem> selection)
        {
            var items = selection.Distinct().ToList();
            var seen = items.ToHashSet();
            for (int i = 0; i < items.Count; i++)
                foreach (var child in items[i].BoundItemsList)
                    if (seen.Add(child)) items.Add(child);
            return items.ToArray();
        }

        internal void GroupSelection(string name)
        {
            var members = Expand(board.SelectedItems).ToHashSet();
            if (members.Count == 0 || members.Any(item => !PrefabManager.Supports(item) || IsBlocked(item)))
                throw new InvalidOperationException("Select objects, tiles, footholds, portals, reactors, chairs or life first.");

            var live = board.BoardItems.Items.ToHashSet();
            var children = Roots.Where(g => g.Members.Any(members.Contains)).ToArray();
            if (children.Any(g => Depth(g) >= 24))
                throw new InvalidOperationException("A group may contain up to 24 nested levels.");
            if (children.Any(g => g.Members.Any(i => live.Contains(i) && !members.Contains(i))))
                throw new InvalidOperationException("Select the entire existing group or ungroup it first.");
            members.ExceptWith(children.SelectMany(g => g.Members));
            var group = new GroupNode(name, members.ToArray(), children);
            Commit([.. Roots.Except(children), group]);
        }

        private static int Depth(GroupNode group) => 1 + group.Children.Select(Depth).DefaultIfEmpty().Max();

        internal void Edit(GroupNode target, GroupNode replacement)
        {
            GroupNode[] Replace(GroupNode[] groups) => groups.SelectMany(g =>
            {
                if (g == target) return replacement == null ? g.Children : new[] { replacement };
                var items = replacement == null && g.Children.Contains(target) ? g.Items.Concat(target.Items).ToArray() : g.Items;
                return new[] { g with { Children = Replace(g.Children), Items = items } };
            }).ToArray();
            Commit(Replace(Roots));
        }

        internal BoardItem[] LiveMembers(GroupNode group)
        {
            var members = group.Members.ToHashSet();
            return board.BoardItems.Items.Where(members.Contains).ToArray();
        }

        internal void Select(GroupNode group, bool additive)
        {
            if (!additive) InputHandler.ClearSelectedItems(board);
            var members = LiveMembers(group);
            if (members.Any(IsBlocked)) return;
            var set = members.ToHashSet();
            foreach (var member in members)
                member.Selected = member.Parent == null || !set.Contains(member.Parent);
        }

        internal void ExpandClick(BoardItem item)
        {
            var group = Roots.FirstOrDefault(root => root.Members.Contains(item));
            if (group != null) Select(group, true);
        }

        internal bool FlipSelectedGroup()
        {
            if (Roots.Length == 0 || board.SelectedItems.Count == 0) return false;
            var selection = Expand(board.SelectedItems).ToHashSet();
            var match = Roots.FirstOrDefault(group => selection.SetEquals(group.Members));
            if (match == null || selection.Any(IsBlocked)) return false;
            Transform(match, 0, 0, true);
            return true;
        }

        internal void Transform(GroupNode group, int dx, int dy, bool flip)
        {
            var items = LiveMembers(group).OrderBy(i => i.Parent != null).ToArray();
            if (items.Length == 0 || items.Any(IsBlocked))
                throw new InvalidOperationException("Show and unlock all members before transforming a group.");
            var members = items.ToHashSet();
            var lines = board.BoardItems.FootholdLines.Where(l => members.Contains(l.FirstDot) && members.Contains(l.SecondDot)).ToArray();
            int PivotX(BoardItem i) => i is IFlippable f ? f.UnflippedX : i.X;
            long axis = (long)items.Min(PivotX) + items.Max(PivotX);
            var poses = items.Select(i => new
            {
                Item = i, X = i.X, Y = i.Y, Flip = i is IFlippable f && f.Flip,
                NewX = checked((int)(flip ? axis - i.X + (i is IFlippable ? 2 * i.Origin.X - i.Width : 0) : (long)i.X + dx)),
                NewY = checked(i.Y + dy)
            }).ToArray();
            void Apply(bool forward)
            {
                foreach (var pose in poses)
                {
                    if (flip && pose.Item is IFlippable f) f.Flip = pose.Flip ^ forward;
                    if (flip && pose.Item is LifeInstance life)
                        (life.rx0Shift, life.rx1Shift) = (life.rx1Shift, life.rx0Shift);
                    pose.Item.Move(forward ? pose.NewX : pose.X, forward ? pose.NewY : pose.Y);
                }
                if (flip)
                    foreach (var line in lines) line.ReverseDirection();
                board.Dirty = true;
                Changed?.Invoke();
            }
            Apply(true);
            board.UndoRedoMan.AddUndoBatch([UndoRedoManager.ValueChanged(() => Apply(false), () => Apply(true))]);
        }
    }
}
