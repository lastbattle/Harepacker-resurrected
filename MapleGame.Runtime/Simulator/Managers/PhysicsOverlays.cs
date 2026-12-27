using System;
using HaCreator.MapSimulator.Contracts;
using HaCreator.MapSimulator.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace HaCreator.MapSimulator.Managers;

[Flags]
internal enum DebugLayers
{
    Footholds = 1,
    Ropes = 2,
    Portals = 4,
    Mobs = 8,
    Camera = 16,
    Profiler = 32,
    All = Footholds | Ropes | Portals | Mobs | Camera | Profiler
}

public partial class RenderingManager
{
    private DebugLayers _layers = DebugLayers.All;
    internal bool Enabled(DebugLayers layer) => (_layers & layer) != 0;

    internal void ToggleDebugLayers(KeyboardState current, KeyboardState previous)
    {
        for (int i = 0; i < 6; i++)
        {
            var key = (Keys)((int)Keys.NumPad1 + i);
            if (current.IsKeyUp(key) && previous.IsKeyDown(key))
                _layers ^= (DebugLayers)(1 << i);
        }
    }

    internal static Rectangle ToScreen(Rectangle world, Vector2 shift)
    {
        world.Offset(-(int)shift.X, -(int)shift.Y);
        return world;
    }

    internal static Rectangle PortalBounds(RuntimePortal portal, Vector2 shift)
    {
        // PortalPool.FindPortalCollision tests the player's body against this rectangle.
        int dx = portal.HorizontalRange ?? 40;
        int dy = portal.VerticalRange ?? 30;
        return ToScreen(new Rectangle(portal.X - dx, portal.Y - dy, dx * 2, dy * 2), shift);
    }

    internal static Rectangle GrabBounds(RuntimeRopeDefinition rope, Vector2 shift)
    {
        // PlayerCharacter.TryGrabLadder first searches +/- 50 and retries 10px above the feet.
        int top = Math.Min(rope.Y1, rope.Y2);
        return ToScreen(new Rectangle(rope.X - 50, top, 100, Math.Max(rope.Y1, rope.Y2) - top + 10), shift);
    }

    private void DrawMapPhysics(in RenderContext context, RuntimeMapDefinition map)
    {
        var viewport = new Rectangle(0, 0, context.RenderWidth, context.RenderHeight);
        var shift = context.ShiftCenter;
        var batch = context.SpriteBatch;
        if (Enabled(DebugLayers.Footholds))
        {
            foreach (var fh in map.Footholds)
            {
                var a = new Vector2(fh.X1, fh.Y1) - shift;
                var b = new Vector2(fh.X2, fh.Y2) - shift;
                if (Math.Max(a.X, b.X) < 0 || Math.Min(a.X, b.X) >= viewport.Width ||
                    Math.Max(a.Y, b.Y) < 0 || Math.Min(a.Y, b.Y) >= viewport.Height)
                    continue;
                Segment(in context, a, b, Color.SpringGreen);
                _debugStringBuilder.Clear().Append("id ").Append(fh.Number).Append(" chain ")
                    .Append(fh.Previous).Append('>').Append(fh.Number).Append('>').Append(fh.Next);
                batch.DrawString(_fontDebugValues, _debugStringBuilder, (a + b) / 2, Color.SpringGreen);
            }
        }

        if (Enabled(DebugLayers.Ropes))
        {
            foreach (var rope in map.Ropes)
            {
                Rectangle bounds = GrabBounds(rope, shift);
                if (!bounds.Intersects(viewport)) continue;
                Color color = rope.IsLadder ? Color.Gold : Color.Orchid;
                DrawBorder(batch, bounds, 1, color, null, context.DebugTexture);
                Segment(in context, new Vector2(rope.X, rope.Y1) - shift, new Vector2(rope.X, rope.Y2) - shift, color);
                batch.DrawString(_fontDebugValues, rope.IsLadder ? "Ladder" : "Rope", bounds.Location.ToVector2(), color);
            }
        }

        if (Enabled(DebugLayers.Camera))
        {
            var vr = map.VirtualBounds ?? new Rectangle(-map.CenterPoint.X, -map.CenterPoint.Y, map.MapSize.X, map.MapSize.Y);
            Rectangle bounds = ToScreen(vr, shift);
            DrawBorder(batch, bounds, 2, Color.DeepSkyBlue, null, context.DebugTexture);
            int x = Math.Max(2, bounds.Left + 2);
            int y = Math.Max(2, bounds.Top + 2);
            if (bounds.Top >= 0 && bounds.Top < viewport.Height)
                batch.DrawString(_fontDebugValues, $"VRTop {vr.Top}", new Vector2(x + 8, y), Color.DeepSkyBlue);
            if (bounds.Bottom >= 0 && bounds.Bottom <= viewport.Height)
                batch.DrawString(_fontDebugValues, $"VRBottom {vr.Bottom}", new Vector2(x + 8, bounds.Bottom - _fontDebugValues.LineSpacing), Color.DeepSkyBlue);
            if (bounds.Left >= 0 && bounds.Left < viewport.Width)
                batch.DrawString(_fontDebugValues, $"VRLeft {vr.Left}", new Vector2(x, y + 24), Color.DeepSkyBlue);
            if (bounds.Right >= 0 && bounds.Right <= viewport.Width)
                batch.DrawString(_fontDebugValues, $"VRRight {vr.Right}", new Vector2(bounds.Right - 130, y + 24), Color.DeepSkyBlue);
        }
    }

    private void DrawMobRanges(in RenderContext context, MobItem mob, int x, int y)
    {
        Vector2 center = new Vector2(x, y) - context.ShiftCenter;
        if (mob.MovementInfo is { } movement)
        {
            var a = new Vector2(movement.RX0 - context.ShiftCenter.X, center.Y);
            var b = new Vector2(movement.RX1 - context.ShiftCenter.X, center.Y);
            Segment(in context, a, b, Color.Orange);
            Segment(in context, a, a - Vector2.UnitY * 12, Color.Orange);
            Segment(in context, b, b - Vector2.UnitY * 12, Color.Orange);
        }

        int radius = mob.AI?.AggroRange ?? 0;
        if (radius <= 0 || center.X + radius < 0 || center.Y + radius < 0 ||
            center.X - radius >= context.RenderWidth || center.Y - radius >= context.RenderHeight)
            return;
        Vector2 last = center + Vector2.UnitX * radius;
        for (int i = 1; i <= 48; i++)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / 48);
            Vector2 next = center + new Vector2(cos, sin) * radius;
            Segment(in context, last, next, Color.Tomato * 0.55f);
            last = next;
        }
    }

    private static void Segment(in RenderContext context, Vector2 a, Vector2 b, Color color)
    {
        Vector2 delta = b - a;
        context.SpriteBatch.Draw(context.DebugTexture, a, new Rectangle(0, 0, 1, 1), color,
            MathF.Atan2(delta.Y, delta.X), Vector2.Zero, new Vector2(delta.Length(), 2), SpriteEffects.None, 0);
    }
}
