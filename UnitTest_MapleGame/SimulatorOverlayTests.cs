using System.Diagnostics;
using HaCreator.MapSimulator.AI;
using HaCreator.MapSimulator.Animation;
using HaCreator.MapSimulator.Character;
using HaCreator.MapSimulator.Combat;
using HaCreator.MapSimulator.Contracts;
using HaCreator.MapSimulator.Entities;
using HaCreator.MapSimulator.Managers;
using HaSharedLibrary.Render;
using HaSharedLibrary.Render.DX;
using MapleLib.WzLib.WzStructure.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Moq;
using Xunit.Abstractions;
using Rectangle = Microsoft.Xna.Framework.Rectangle;
using Keys = Microsoft.Xna.Framework.Input.Keys;

namespace UnitTest_MapleGame;

public sealed class SimulatorOverlayTests(ITestOutputHelper output)
{
    [Fact]
    public void CameraShiftMovesRopePortalAndVrTogether()
    {
        var portal = new RuntimePortal(new RuntimePortalDefinition { X = -20, Y = 70 });
        var rope = new RuntimeRopeDefinition(-20, 100, 40, 1, true, true, false);
        var context = new RenderContext(null, null, null, 40, 30, 170, 50, default, 0);
        Assert.Equal(new Rectangle(70, 60, 80, 60), RenderingManager.PortalBounds(portal, context.ShiftCenter));
        Assert.Equal(new Rectangle(60, 60, 100, 70), RenderingManager.GrabBounds(rope, context.ShiftCenter));
        Assert.Equal(new Rectangle(0, 0, 320, 240),
            RenderingManager.ToScreen(new Rectangle(-130, -20, 320, 240), context.ShiftCenter));
        var custom = new RuntimePortal(new RuntimePortalDefinition { X = 10, Y = 25, HorizontalRange = 6, VerticalRange = 12 });
        Assert.Equal(new Rectangle(-8, 4, 12, 24), RenderingManager.PortalBounds(custom, new Vector2(12, 9)));
    }

    [Fact]
    public void LayersToggleIndependentlyOnRelease()
    {
        var manager = new RenderingManager(() => default, () => 800, () => 600);
        var keys = new KeyboardState(Keys.NumPad3, Keys.NumPad6);
        manager.ToggleDebugLayers(keys, default);
        Assert.True(manager.Enabled(DebugLayers.Portals));
        manager.ToggleDebugLayers(default, keys);
        Assert.False(manager.Enabled(DebugLayers.Portals));
        Assert.False(manager.Enabled(DebugLayers.Profiler));
        Assert.True(manager.Enabled(DebugLayers.Mobs));
        manager.ToggleDebugLayers(default, keys);
        Assert.True(manager.Enabled(DebugLayers.Profiler));
    }

    [Fact]
    public void AggroIsOptInAndSeparateFromBodyBoxes()
    {
        var manager = new RenderingManager(() => default, () => 800, () => 600);
        Assert.False(manager.Enabled(DebugLayers.Aggro));
        manager.ToggleDebugLayers(default, new KeyboardState(Keys.NumPad7));
        Assert.True(manager.Enabled(DebugLayers.Aggro));
        Assert.True(manager.Enabled(DebugLayers.Mobs));
    }

    [Fact]
    public void PlayerAreasRemainInWorldSpaceAndExpireAcrossTickWrap()
    {
        var attacks = new MobAttackSystem();
        const int tick = int.MaxValue - 10;
        var basic = PlayerCombat.BasicAttackWorldBounds(-60.8f, 72.2f, new Rectangle(-70, -40, 70, 40));
        var skill = new Rectangle(1, 2, 300, 90);
        attacks.RecordPlayerArea(basic, tick, true);
        attacks.RecordPlayerArea(skill, tick, false);
        Assert.Equal(new Rectangle(-130, 32, 70, 40), attacks.RecentPlayerArea(unchecked(tick + 299), true));
        Assert.Equal(skill, attacks.RecentPlayerArea(tick, false));
        Assert.Equal(Rectangle.Empty, attacks.RecentPlayerArea(unchecked(tick + 300), false));
        attacks.Clear();
        Assert.Equal(Rectangle.Empty, attacks.RecentPlayerArea(tick, true));
        Assert.Equal(Rectangle.Empty, attacks.RecentPlayerArea(tick, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MobOverlayUsesIndividualCombatBodiesAndSkillFacing(bool flip)
    {
        var data = new RuntimeLife(new RuntimeLifeDefinition { Id = "100100", X = 140, Y = 260, Flip = flip });
        var set = new MobAnimationSet();
        set.AddAnimation("stand", new List<IDXObject> { new Mock<IDXObject>().Object });
        set.SetFrameMetadata("stand", new List<MobAnimationSet.FrameMetadata>
        {
            new() { MultiBodyBounds = new[] { new Rectangle(-20, -30, 10, 5), new Rectangle(1, -15, 8, 7) } }
        });
        var mob = new MobItem(data, set, null);
        var expected = mob.GetBodyHitboxes(100);
        var actual = mob.GetRenderedBodyHitboxes();
        Assert.Equal(2, actual.Count);
        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.Equal(new Rectangle(flip ? 150 : 120, 230, 10, 5), actual[0]);
        mob.MovementInfo.FlipX = flip;
        var skill = new MobSkillEntry { Range = 110 };
        Assert.Equal(new Rectangle(flip ? 140 : 30, 190, 110, 90), PlayerCombat.GetMobAttackHitbox(mob, skillOverride: skill));
        skill.Range = 200;
        Assert.Equal(new Rectangle(40, 170, 200, 90), PlayerCombat.GetMobAttackHitbox(mob, skillOverride: skill));
    }

    [Fact]
    public void HistoryWrapsAndDrawCallsAreFrameDeltas()
    {
        var p = new WorldProfiler();
        for (int i = 0; i <= WorldProfiler.Capacity; i++)
        {
            p.Begin(320, 200, i, 47);
            p.End(100);
        }
        Assert.Equal(WorldProfiler.Capacity, p.Count);
        Assert.Equal((float)WorldProfiler.Capacity, p.Sample(0));
        Assert.Equal(1f, p.Sample(p.Count - 1));
        Assert.Equal(53, p.DrawCalls);
    }

    [Fact]
    public void BackgroundCopiesClipToViewportAndCountOneAnimation()
    {
        var frame = new Mock<IDXObject>();
        frame.SetupGet(f => f.Width).Returns(100);
        frame.SetupGet(f => f.Height).Returns(50);
        var item = new BackgroundItem(0, 0, 0, 0, BackgroundType.Regular, 255, false, 0,
            new List<IDXObject> { frame.Object, frame.Object }, false, 0);
        var p = new WorldProfiler();
        p.Begin(100, 50, 16, 0);
        p.RecordBackground(item, frame.Object, 0, 0);
        p.RecordBackground(item, frame.Object, -50, 0);
        p.RecordBackground(item, frame.Object, 101, 0);
        p.End(3);
        Assert.Equal(2, p.Copies);
        Assert.Equal(1.5, p.BackgroundCoverage);
        Assert.Equal(1, p.Animations);
        p.Begin(100, 50, 16, 0);
        Assert.Equal(0, p.Copies);
        Assert.Equal(0, p.Animations);
    }

    [Fact]
    public void HiddenPassAvoidsMapAccessAndAllocations()
    {
        var manager = new RenderingManager(() => throw new InvalidOperationException(), () => 800, () => 600);
        manager.Initialize(null, new GameStateManager(), null, null, null);
        var context = default(RenderContext);
        for (int i = 0; i < 10000; i++)
            manager.DrawDebugOverlays(in context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        const int frames = 1000000;
        for (int i = 0; i < frames; i++)
            manager.DrawDebugOverlays(in context);
        long ticks = Stopwatch.GetTimestamp() - start;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"Hidden overlay guard: {ticks * 1e9 / Stopwatch.Frequency / frames:F2} ns/call, {allocated} B allocated");
        Assert.Equal(0, allocated);
        Assert.Null(manager.ActiveProfiler);
    }
}
