using System;
using System.Collections.Generic;
using System.Text;
using HaCreator.MapSimulator.Entities;
using HaSharedLibrary.Render;
using HaSharedLibrary.Render.DX;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace HaCreator.MapSimulator.Managers;

internal sealed class WorldProfiler
{
    internal const int Capacity = 90;
    private readonly float[] _history = new float[Capacity];
    private readonly HashSet<Texture2D> _textures = new();
    private readonly HashSet<BackgroundItem> _backgrounds = new();
    private int _next;
    private Rectangle _viewport;
    private long _pixels;
    internal int Count { get; private set; }
    internal int Animations { get; private set; }
    internal int Skeletons { get; private set; }
    internal int Bones { get; private set; }
    internal int Copies { get; private set; }
    internal long Bytes { get; private set; }
    internal long DrawCalls { get; private set; }
    internal double BackgroundCoverage => (double)_pixels / Math.Max(1L, (long)_viewport.Width * _viewport.Height);
    internal float Sample(int age) => _history[(_next + Capacity - 1 - age) % Capacity];

    internal void Begin(int width, int height, double elapsedMs, long calls)
    {
        _viewport = new Rectangle(0, 0, width, height);
        Animations = Skeletons = Bones = Copies = 0;
        Bytes = _pixels = 0;
        DrawCalls = -calls;
        _history[_next] = (float)Math.Max(0, elapsedMs);
        _next = (_next + 1) % Capacity;
        Count = Math.Min(Capacity, Count + 1);
    }

    internal void End(long calls)
    {
        DrawCalls += calls;
        // Do not retain map resources when the overlay is closed or the map changes.
        _textures.Clear();
        _backgrounds.Clear();
    }

    internal void RecordBackground(BackgroundItem item, IDXObject frame, int x, int y)
    {
        Rectangle clip = Rectangle.Intersect(_viewport, new Rectangle(x, y, frame.Width, frame.Height));
        if (clip.IsEmpty) return;
        Copies++;
        _pixels += (long)clip.Width * clip.Height;
        if (_backgrounds.Add(item))
            RecordFrame(frame, item.IsAnimationRunning);
    }

    internal void Record(BaseDXDrawableItem item)
    {
        if (item == null || !item.IsVisible) return;
        switch (item)
        {
            case MobItem mob:
                RecordFrame(mob.GetCurrentFrame() ?? mob.LastFrameDrawn, mob.HasAnimatedAction || mob.IsAnimationRunning);
                break;
            case NpcItem npc:
                RecordFrame(npc.GetCurrentFrame() ?? npc.LastFrameDrawn, npc.HasAnimatedAction || npc.IsAnimationRunning);
                break;
            default:
                RecordFrame(item.LastFrameDrawn, item.IsAnimationRunning);
                break;
        }
    }

    private void RecordFrame(IDXObject frame, bool animated)
    {
        if (frame == null) return;
        if (animated) Animations++;
        if (frame is DXSpineObject legacy)
        {
            Skeletons++;
            Bones += legacy.BoneCount;
        }
        else if (frame is DXSpine41Object modern)
        {
            Skeletons++;
            Bones += modern.BoneCount;
        }
        else if (frame.Texture is { IsDisposed: false } texture && _textures.Add(texture))
        {
            // Estimate the active base-level footprint in RGBA8 equivalents.
            Bytes += (long)texture.Width * texture.Height * 4;
        }
    }
}

public partial class RenderingManager
{
    private WorldProfiler _profiler;
    internal WorldProfiler ActiveProfiler { get; set; }

    internal void BeginProfile(in RenderContext context)
    {
        ActiveProfiler = _profiler ??= new WorldProfiler();
        _profiler.Begin(context.RenderWidth, context.RenderHeight, context.GameTime.ElapsedGameTime.TotalMilliseconds,
            context.SpriteBatch.GraphicsDevice.Metrics.DrawCount);
    }

    internal void EndProfile(in RenderContext context)
    {
        void Collect(BaseDXDrawableItem[] visible, int count, BaseDXDrawableItem[] all)
        {
            var items = visible ?? all;
            int length = visible == null ? all?.Length ?? 0 : count;
            for (int i = 0; i < length; i++)
                _profiler.Record(items[i]);
        }

        if (_visibleMapObjects != null)
            Collect(_visibleMapObjects, _visibleMapObjectsCount, null);
        else if (_mapObjectsArray != null)
            foreach (var layer in _mapObjectsArray)
                Collect(null, 0, layer);

        Collect(_visibleMobs, _visibleMobsCount, _mobsArray);
        Collect(_visibleNpcs, _visibleNpcsCount, _npcsArray);
        Collect(_visiblePortals, _visiblePortalsCount, _portalsArray);
        foreach (var reactor in _renderableReactorsBuffer)
            _profiler.Record(reactor);
        _profiler.End(context.SpriteBatch.GraphicsDevice.Metrics.DrawCount);
    }

    internal void DrawProfile(in RenderContext context, Vector2 worldCursor, StringBuilder text)
    {
        if (context.DebugTexture == null || _fontDebugValues == null) return;
        var p = _profiler;
        float ms = p.Sample(0);
        text.Clear();
        text.Append("FPS ").Append(ms > 0 ? (int)Math.Round(1000 / ms) : 0)
            .Append("   Frame ").Append(Math.Round(ms, 2)).Append(" ms   World draws ").Append(p.DrawCalls)
            .Append("\nAnimated ").Append(p.Animations).Append("   Spine ").Append(p.Skeletons).Append("   Bones ").Append(p.Bones)
            .Append("\nActive VRAM ~").Append(Math.Round(p.Bytes / 1048576d, 1)).Append(" MiB (RGBA8)")
            .Append("\nBackground ").Append(p.Copies).Append(" copies   ~").Append(Math.Round(p.BackgroundCoverage, 2)).Append("x overdraw")
            .Append("\nCursor ").Append((int)worldCursor.X).Append(", ").Append((int)worldCursor.Y)
            .Append("   Bars 0-50 ms | Blue 0-120 FPS")
            .Append("\nPad 1 FH  2 Ropes  3 Portals  4 Mobs  5 VR  6 HUD  7 Aggro");
        var size = _fontDebugValues.MeasureString(text);
        int width = Math.Max(280, (int)size.X + 16);
        int x = Math.Max(0, context.RenderWidth - width - 8);
        int bottom = (int)size.Y + 72;
        var batch = context.SpriteBatch;
        var pixel = context.DebugTexture;
        batch.Draw(pixel, new Rectangle(x, 8, width, bottom), Color.Black * 0.78f);
        batch.DrawString(_fontDebugValues, text, new Vector2(x + 8, 14), Color.White);
        for (int i = 0; i < p.Count; i++)
        {
            float sample = p.Sample(i);
            int height = (int)Math.Clamp(sample, 1, 50);
            batch.Draw(pixel, new Rectangle(x + width - 10 - i * 3, bottom - height, 2, height),
                sample > 33.34f ? Color.Tomato : sample > 16.67f ? Color.Gold : Color.Aquamarine);
            int fpsHeight = sample > 0 ? (int)Math.Min(50, 50000f / (120 * sample)) : 0;
            batch.Draw(pixel, new Rectangle(x + width - 10 - i * 3, bottom - fpsHeight, 3, 2), Color.DeepSkyBlue);
        }
    }
}
