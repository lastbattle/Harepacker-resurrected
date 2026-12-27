using System;
using System.Collections.Generic;
using System.Globalization;
using HaCreator.MapSimulator.AI;
using HaCreator.MapSimulator.Animation;
using HaCreator.MapSimulator.Character;
using HaCreator.MapSimulator.Entities;
using HaSharedLibrary.Render.DX;
using MapleLib.WzLib.WzStructure.Data.MobStructure;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace HaCreator.MapSimulator.Combat
{
    /// <summary>
    /// Handles delayed mob projectiles and grounded boss attack visuals after AI picks an action.
    /// </summary>
    public sealed class MobAttackSystem
    {
        internal const int ClientAnimationDisplayerMobBulletLoadAction = 1;
        private const string AnimationDisplayerMobCategoryPrefix = "Mob";
        internal const string AnimationDisplayerMobBulletOwnerActionName = "attack1";
        internal const int ClientProcessAttackMaxSummonRectHits = 2;
        internal const int ClientProcessAttackMaxMobRectHits = 15;

        public readonly record struct AnimationDisplayerProjectileRegistrationRequest(
            int MobId,
            string AttackAction,
            string BallUol,
            int AttackAfterMs,
            int AttackType,
            bool IsRangedAttack,
            bool HasClientMobActionFrames,
            bool HasCanvasFrames,
            Func<Vector2> GetPosition,
            Func<bool> GetFacingRight,
            int CurrentTime);

        internal readonly record struct MobImpactEffectScheduling(
            bool ScheduleAttackEffect,
            bool ScheduleAttackHit,
            bool ScheduleExtraEffects);

        private sealed class ActiveMobProjectile
        {
            public MobItem SourceMob { get; set; }
            public MobAttackEntry Attack { get; set; }
            public MobTargetInfo TargetInfo { get; set; }
            public List<IDXObject> Frames { get; set; }
            public Vector2 LaunchPoint { get; set; }
            public Vector2 PreviousPosition { get; set; }
            public Vector2 Position { get; set; }
            public Vector2 Velocity { get; set; }
            public Vector2 Target { get; set; }
            public Vector2 ImpactPoint { get; set; }
            public int SpawnTime { get; set; }
            public int LaunchTime { get; set; }
            public int ExpireTime { get; set; }
            public bool CreatesGroundHazard { get; set; }
            public bool Flip { get; set; }
            public int LaneIndex { get; set; }
            public int LaneCount { get; set; }
            public bool AnimationDisplayerRegistered { get; set; }

            public Rectangle GetHitbox(int currentTime)
            {
                if (!HasClientTickReached(currentTime, LaunchTime))
                {
                    return Rectangle.Empty;
                }

                IDXObject frame = Frames != null && Frames.Count > 0
                    ? Frames[ResolveFrameIndex(Frames, currentTime, LaunchTime)]
                    : null;
                return CreateProjectileTransitHitbox(frame, PreviousPosition, Position, Flip, 16);
            }
        }

        private sealed class ActiveMobGroundAttack
        {
            public MobItem SourceMob { get; set; }
            public MobAttackEntry Attack { get; set; }
            public MobTargetInfo TargetInfo { get; set; }
            public List<IDXObject> WarningFrames { get; set; }
            public Rectangle Area { get; set; }
            public Vector2 EffectPosition { get; set; }
            public int WarningStartTime { get; set; }
            public int TriggerTime { get; set; }
            public int ExpireTime { get; set; }
            public bool Triggered { get; set; }
        }

        private sealed class ActiveMobDirectAttack
        {
            public MobItem SourceMob { get; set; }
            public MobAttackEntry Attack { get; set; }
            public MobTargetInfo TargetInfo { get; set; }
            public bool SourceFacesRight { get; set; }
            public Rectangle ResolvedArea { get; set; }
            public int TriggerTime { get; set; }
            public int ExpireTime { get; set; }
            public bool Triggered { get; set; }
        }

        private sealed class ProjectileLaneCandidate
        {
            public int Order { get; set; }
            public Vector2 LanePosition { get; set; }
            public MobTargetInfo TargetInfo { get; set; }
            public float ResolutionScore { get; set; }
        }

        private sealed class ProjectileLaneAssignment
        {
            public Vector2 LanePoint { get; set; }
            public MobTargetInfo TargetInfo { get; set; }
        }

        private sealed class PendingAttackPacketOverrides
        {
            public int AttackId { get; set; }
            public MobTargetInfo LockedTarget { get; set; }
            public List<Point> MultiTargetForBall { get; set; }
            public List<int> RandTimeForAreaAttack { get; set; }
            public int AreaTargetMask { get; set; }
            public bool? SourceFacesRight { get; set; }
            public int ExpireTime { get; set; }
        }

        private sealed class GroundTargetGroup
        {
            public List<Vector2> Targets { get; } = new List<Vector2>();
        }

        private sealed class ScheduledMobVisualEffect
        {
            public List<IDXObject> Frames { get; set; }
            public Vector2 Position { get; set; }
            public int TriggerTime { get; set; }
            public bool Flip { get; set; }
            public string SourceUol { get; set; }
            public bool IsAttackHit { get; set; }
        }

        private sealed class ScheduledMobAttachedVisualEffect
        {
            public List<IDXObject> Frames { get; set; }
            public Func<Vector2> GetPosition { get; set; }
            public Func<bool> GetFlip { get; set; }
            public Vector2 FallbackPosition { get; set; }
            public bool FallbackFlip { get; set; }
            public int TriggerTime { get; set; }
            public string SourceUol { get; set; }
        }

        private sealed class ScheduledMobFallingEffect
        {
            public List<IDXObject> Frames { get; set; }
            public string SourceUol { get; set; }
            public Vector2 StartPosition { get; set; }
            public float EndY { get; set; }
            public float FallSpeed { get; set; }
            public float HorizontalDrift { get; set; }
            public int TriggerTime { get; set; }
            public bool Rotation { get; set; }
        }

        private readonly Random _random = new Random();
        private readonly List<ActiveMobProjectile> _activeMobProjectiles = new List<ActiveMobProjectile>();
        private readonly List<ActiveMobGroundAttack> _activeMobGroundAttacks = new List<ActiveMobGroundAttack>();
        private readonly List<ActiveMobDirectAttack> _activeMobDirectAttacks = new List<ActiveMobDirectAttack>();
        private readonly List<ScheduledMobVisualEffect> _scheduledMobVisualEffects = new List<ScheduledMobVisualEffect>();
        private readonly List<ScheduledMobAttachedVisualEffect> _scheduledMobAttachedVisualEffects = new List<ScheduledMobAttachedVisualEffect>();
        private readonly List<ScheduledMobFallingEffect> _scheduledMobFallingEffects = new List<ScheduledMobFallingEffect>();
        private readonly Dictionary<long, int> _scheduledMobActions = new Dictionary<long, int>();
        private readonly Dictionary<int, PendingAttackPacketOverrides> _pendingAttackPacketOverrides = new Dictionary<int, PendingAttackPacketOverrides>();
        private readonly List<long> _expiredScheduledActionKeys = new List<long>();
        private readonly List<PuppetInfo> _puppetIterationBuffer = new List<PuppetInfo>();
        private readonly List<MobItem> _mobIterationBuffer = new List<MobItem>();
        private readonly Dictionary<List<IDXObject>, int> _frameCycleDurationCache = new Dictionary<List<IDXObject>, int>();
        private Func<float, float, float?> _groundResolver;
        private Func<float, float, float, IReadOnlyList<float>> _groundColumnResolver;
        private Func<IReadOnlyList<PuppetInfo>> _puppetAccessor;
        private Func<int, MobItem> _mobAccessor;
        private Func<IReadOnlyList<MobItem>> _mobListAccessor;
        private Func<bool> _playerGroundedAccessor;
        private Func<Rectangle> _playerHitboxAccessor;
        private Action<PuppetInfo, MobItem, MobAttackEntry, int> _onPuppetHit;
        private Action<AnimationDisplayerProjectileRegistrationRequest> _onAnimationDisplayerProjectileRegistration;
        private int _currentUpdateTime;

        public void SetGroundResolver(Func<float, float, float?> groundResolver)
        {
            _groundResolver = groundResolver;
        }

        public void SetGroundColumnResolver(Func<float, float, float, IReadOnlyList<float>> groundColumnResolver)
        {
            _groundColumnResolver = groundColumnResolver;
        }

        public void SetPuppetTargeting(
            Func<IReadOnlyList<PuppetInfo>> puppetAccessor,
            Action<PuppetInfo, MobItem, MobAttackEntry, int> onPuppetHit)
        {
            _puppetAccessor = puppetAccessor;
            _onPuppetHit = onPuppetHit;
        }

        public void SetMobTargeting(Func<int, MobItem> mobAccessor, Func<IReadOnlyList<MobItem>> mobListAccessor = null)
        {
            _mobAccessor = mobAccessor;
            _mobListAccessor = mobListAccessor;
        }

        public void SetPlayerGroundedAccessor(Func<bool> playerGroundedAccessor)
        {
            _playerGroundedAccessor = playerGroundedAccessor;
        }

        public void SetPlayerHitboxAccessor(Func<Rectangle> playerHitboxAccessor)
        {
            _playerHitboxAccessor = playerHitboxAccessor;
        }

        public void SetAnimationDisplayerProjectileRegistration(
            Action<AnimationDisplayerProjectileRegistrationRequest> onProjectileRegistration)
        {
            _onAnimationDisplayerProjectileRegistration = onProjectileRegistration;
        }

        public void SetNextAttackPacketOverrides(
            int mobPoolId,
            int attackId,
            int currentTime,
            MobTargetInfo lockedTarget = null,
            IReadOnlyList<Point> multiTargetForBall = null,
            IReadOnlyList<int> randTimeForAreaAttack = null,
            bool? sourceFacesRight = null,
            int areaTargetMask = 0,
            int lifetimeMs = 5000)
        {
            if (mobPoolId <= 0)
            {
                return;
            }

            bool hasLockedTarget = lockedTarget?.IsValid == true;
            bool hasMultiTargetOverrides = multiTargetForBall != null && multiTargetForBall.Count > 0;
            bool hasAreaDelayOverrides = randTimeForAreaAttack != null && randTimeForAreaAttack.Count > 0;
            bool hasFacingOverride = sourceFacesRight.HasValue;
            bool hasAreaTargetMask = areaTargetMask != 0;
            if (!hasLockedTarget && !hasMultiTargetOverrides && !hasAreaDelayOverrides && !hasFacingOverride && !hasAreaTargetMask)
            {
                _pendingAttackPacketOverrides.Remove(mobPoolId);
                return;
            }

            _pendingAttackPacketOverrides[mobPoolId] = new PendingAttackPacketOverrides
            {
                AttackId = attackId,
                LockedTarget = hasLockedTarget ? lockedTarget.Clone() : null,
                MultiTargetForBall = hasMultiTargetOverrides ? new List<Point>(multiTargetForBall) : null,
                RandTimeForAreaAttack = hasAreaDelayOverrides ? new List<int>(randTimeForAreaAttack) : null,
                AreaTargetMask = hasAreaTargetMask ? areaTargetMask : 0,
                SourceFacesRight = sourceFacesRight,
                ExpireTime = lifetimeMs > 0 ? currentTime + lifetimeMs : 0
            };
        }

        public int? PeekPacketOwnedLockedMobTargetId(int mobPoolId, int currentTime)
        {
            if (mobPoolId <= 0 ||
                !_pendingAttackPacketOverrides.TryGetValue(mobPoolId, out PendingAttackPacketOverrides packetOverrides))
            {
                return null;
            }

            if (HasClientTickReachedOptional(currentTime, packetOverrides?.ExpireTime ?? 0))
            {
                _pendingAttackPacketOverrides.Remove(mobPoolId);
                return null;
            }

            MobTargetInfo lockedTarget = packetOverrides?.LockedTarget;
            if (lockedTarget?.IsValid != true ||
                lockedTarget.TargetType != MobTargetType.Mob ||
                lockedTarget.TargetId <= 0)
            {
                return null;
            }

            return lockedTarget.TargetId;
        }

        // Snapshot short-lived player strikes at resolution, so the box never follows the player.
        private (Rectangle Bounds, int Tick) _lastBasicAttack;
        private (Rectangle Bounds, int Tick) _lastSkill;

        internal void RecordPlayerArea(Rectangle world, int tick, bool basic)
        {
            if (world.Width <= 0 || world.Height <= 0) return;
            if (basic) _lastBasicAttack = (world, tick);
            else _lastSkill = (world, tick);
        }

        internal Rectangle RecentPlayerArea(int tick, bool basic)
        {
            var area = basic ? _lastBasicAttack : _lastSkill;
            return unchecked(tick - area.Tick) is >= 0 and < 300 ? area.Bounds : Rectangle.Empty;
        }

        internal IEnumerable<Rectangle> GetAttackAreas(int tick)
        {
            foreach (var attack in _activeMobDirectAttacks)
            {
                if (!ShouldProcessAttackOwner(attack.SourceMob)) continue;
                if (!attack.Triggered)
                    yield return BuildDirectAttackArea(attack.SourceMob, attack.Attack, attack.SourceFacesRight);
                else if (unchecked(tick - attack.TriggerTime) < 300)
                    yield return attack.ResolvedArea;
            }
            foreach (var ground in _activeMobGroundAttacks)
                if (ShouldProcessAttackOwner(ground.SourceMob) &&
                    (ground.Triggered || ShouldDrawGroundWarning(tick, ground.WarningStartTime)))
                    yield return ground.Area;
            foreach (var projectile in _activeMobProjectiles)
                if (ShouldProcessAttackOwner(projectile.SourceMob) && HasClientTickReached(tick, projectile.LaunchTime))
                    yield return projectile.GetHitbox(tick);
        }

        public void Clear()
        {
            _lastBasicAttack = _lastSkill = default;
            _activeMobProjectiles.Clear();
            _activeMobGroundAttacks.Clear();
            _activeMobDirectAttacks.Clear();
            _scheduledMobVisualEffects.Clear();
            _scheduledMobAttachedVisualEffects.Clear();
            _scheduledMobFallingEffects.Clear();
            _scheduledMobActions.Clear();
            _pendingAttackPacketOverrides.Clear();
            _expiredScheduledActionKeys.Clear();
            _puppetIterationBuffer.Clear();
            _mobIterationBuffer.Clear();
            _frameCycleDurationCache.Clear();
        }

        public void QueueMobAttackActions(MobItem mobItem, int currentTime, float? playerX, float? playerY)
        {
            if (mobItem?.AI == null || mobItem.AI.IsDead || mobItem.AI.State != MobAIState.Attack)
            {
                return;
            }

            if (!ShouldQueueDoAttackOwner(
                    mobItem.AI.StatusEffects,
                    mobItem.PacketOwnedExpiryClientSuspended))
            {
                return;
            }

            MobAttackEntry attack = mobItem.AI.GetCurrentAttack();
            if (attack == null)
            {
                return;
            }

            long actionKey = GetMobActionKey(mobItem, currentTime, 1);
            if (_scheduledMobActions.ContainsKey(actionKey))
            {
                return;
            }

            _scheduledMobActions[actionKey] = currentTime + Math.Max(attack.Cooldown, 2500);
            PendingAttackPacketOverrides packetOverrides = TryConsumeAttackPacketOverrides(mobItem, attack, currentTime);
            MobTargetInfo targetInfo = ResolveAttackTarget(
                mobItem,
                playerX,
                playerY,
                currentTime,
                packetOverrides?.LockedTarget);
            bool sourceFacesRight = ResolveSourceFacesRight(mobItem, packetOverrides);
            if (UsesLockedTargetResolution(attack, targetInfo) &&
                !CanQueueLockedTargetAttack(mobItem, attack, targetInfo, currentTime, sourceFacesRight))
            {
                targetInfo = null;
            }

            float? targetX = targetInfo?.TargetX;
            float? targetY = targetInfo?.TargetY;

            ScheduleSourceAttackEffects(mobItem, attack, currentTime, targetX);

            if (attack.IsAreaOfEffect)
            {
                QueueGroundAttack(mobItem, attack, targetInfo, targetX, targetY, currentTime, packetOverrides);
                return;
            }

            if (!attack.IsRanged)
            {
                QueueDirectAttack(mobItem, attack, targetInfo, currentTime, sourceFacesRight);
                return;
            }

            QueueProjectileAttack(mobItem, attack, targetInfo, targetX, targetY, currentTime, packetOverrides);
        }

        public void Update(int currentTime, float deltaSeconds, PlayerManager playerManager, AnimationEffects animationEffects, Action<int> onBossGroundImpact)
        {
            _currentUpdateTime = currentTime;
            UpdateScheduledMobFallingEffects(currentTime, animationEffects);
            UpdateScheduledMobVisualEffects(currentTime, animationEffects);
            UpdateScheduledMobAttachedVisualEffects(currentTime, animationEffects);
            UpdateMobProjectiles(currentTime, deltaSeconds, playerManager, animationEffects);
            UpdateMobGroundAttacks(currentTime, playerManager, animationEffects, onBossGroundImpact);
            UpdateMobDirectAttacks(currentTime, playerManager, animationEffects, onBossGroundImpact);
            CleanupScheduledMobActions(currentTime);
        }

        public void Draw(SpriteBatch spriteBatch, Texture2D debugTexture, int mapShiftX, int mapShiftY, int centerX, int centerY, int currentTime)
        {
            if (spriteBatch == null)
            {
                return;
            }

            int drawShiftX = mapShiftX - centerX;
            int drawShiftY = mapShiftY - centerY;

            foreach (var projectile in _activeMobProjectiles)
            {
                IDXObject frame = GetProjectileFrame(projectile, currentTime);
                if (frame != null)
                {
                    frame.DrawObject(
                        spriteBatch,
                        null,
                        null,
                        drawShiftX - (int)projectile.Position.X,
                        drawShiftY - (int)projectile.Position.Y,
                        projectile.Flip,
                        null);
                    continue;
                }

                if (debugTexture != null)
                {
                    Rectangle hitbox = projectile.GetHitbox(currentTime);
                    Rectangle screenRect = new Rectangle(
                        hitbox.X - mapShiftX + centerX,
                        hitbox.Y - mapShiftY + centerY,
                        hitbox.Width,
                        hitbox.Height);

                    spriteBatch.Draw(debugTexture, screenRect, Color.OrangeRed * 0.9f);
                }
            }

            foreach (var groundAttack in _activeMobGroundAttacks)
            {
                if (!groundAttack.Triggered &&
                    !ShouldDrawGroundWarning(currentTime, groundAttack.WarningStartTime))
                {
                    continue;
                }

                IDXObject warningFrame = !groundAttack.Triggered
                    ? GetLoopingFrame(groundAttack.WarningFrames, currentTime, groundAttack.WarningStartTime)
                    : null;
                if (warningFrame != null)
                {
                    warningFrame.DrawObject(
                        spriteBatch,
                        null,
                        null,
                        drawShiftX - (int)groundAttack.EffectPosition.X,
                        drawShiftY - (int)groundAttack.EffectPosition.Y,
                        false,
                        null);
                    continue;
                }

                if (debugTexture == null)
                {
                    continue;
                }

                Color color = groundAttack.Triggered
                    ? Color.OrangeRed * 0.45f
                    : Color.Gold * 0.25f;

                Rectangle screenRect = new Rectangle(
                    groundAttack.Area.X - mapShiftX + centerX,
                    groundAttack.Area.Y - mapShiftY + centerY,
                    groundAttack.Area.Width,
                    groundAttack.Area.Height);

                spriteBatch.Draw(debugTexture, screenRect, color);
            }
        }

        private void QueueProjectileAttack(
            MobItem mobItem,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            float? targetX,
            float? targetY,
            int currentTime,
            PendingAttackPacketOverrides packetOverrides)
        {
            bool sourceFacesRight = ResolveSourceFacesRight(mobItem, packetOverrides);
            Vector2 spawn = ResolveProjectileSpawnPoint(mobItem, attack, sourceFacesRight);
            List<ProjectileLaneAssignment> projectileLanes =
                BuildProjectileLaneAssignments(
                    mobItem,
                    attack,
                    targetInfo,
                    targetX,
                    targetY,
                    spawn,
                    currentTime,
                    packetOverrides?.MultiTargetForBall,
                    sourceFacesRight);
            int laneCount = Math.Max(1, projectileLanes.Count);
            for (int i = 0; i < projectileLanes.Count; i++)
            {
                ProjectileLaneAssignment laneAssignment = projectileLanes[i];
                Vector2 projectileDestination = ResolveProjectileTravelDestination(
                    spawn,
                    laneAssignment.LanePoint,
                    sourceFacesRight,
                    attack?.RangeRadius ?? 0);
                Vector2 direction = projectileDestination - spawn;
                if (direction.LengthSquared() < 1f)
                {
                    direction = new Vector2(sourceFacesRight ? 1f : -1f, 0f);
                }
                else
                {
                    direction.Normalize();
                }

                float speed = Math.Max(220f, attack.BulletSpeed > 0 ? attack.BulletSpeed : 320f);
                int launchTime = currentTime + Math.Max(0, attack?.AttackAfter ?? 0);
                int travelTime = ResolveProjectileTravelTimeMs(
                    spawn,
                    projectileDestination,
                    attack?.RangeRadius ?? 0,
                    attack?.BulletSpeed ?? 0);

                var projectile = new ActiveMobProjectile
                {
                    SourceMob = mobItem,
                    Attack = attack,
                    TargetInfo = laneAssignment.TargetInfo?.Clone(),
                    Frames = mobItem.GetAttackProjectileFrames(attack.AnimationName),
                    LaunchPoint = spawn,
                    PreviousPosition = spawn,
                    Position = spawn,
                    Velocity = direction * speed,
                    Target = projectileDestination,
                    ImpactPoint = laneAssignment.LanePoint,
                    SpawnTime = currentTime,
                    LaunchTime = launchTime,
                    ExpireTime = launchTime + travelTime,
                    CreatesGroundHazard = mobItem.AI.IsBoss && (attack.IsAreaOfEffect || attack.Range >= 180),
                    Flip = direction.X < 0f,
                    LaneIndex = i,
                    LaneCount = laneCount
                };
                _activeMobProjectiles.Add(projectile);
            }
        }

        private void QueueDirectAttack(
            MobItem mobItem,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            int currentTime,
            bool sourceFacesRight)
        {
            Rectangle attackArea = BuildDirectAttackArea(mobItem, attack, sourceFacesRight);
            if (attackArea.IsEmpty)
            {
                return;
            }

            _activeMobDirectAttacks.Add(new ActiveMobDirectAttack
            {
                SourceMob = mobItem,
                Attack = attack,
                TargetInfo = targetInfo?.Clone(),
                SourceFacesRight = sourceFacesRight,
                TriggerTime = currentTime + GetDirectAttackTriggerDelay(attack),
                ExpireTime = currentTime + Math.Max(attack.Cooldown, 350),
            });
        }

        private void QueueGroundAttack(
            MobItem mobItem,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            float? targetX,
            float? targetY,
            int currentTime,
            PendingAttackPacketOverrides packetOverrides = null)
        {
            bool sourceFacesRight = ResolveSourceFacesRight(mobItem, packetOverrides);
            List<GroundTargetGroup> targetGroups = BuildGroundTargetGroups(
                mobItem,
                attack,
                targetX,
                targetY,
                packetOverrides?.AreaTargetMask ?? 0,
                sourceFacesRight);
            if (targetGroups.Count == 0)
            {
                return;
            }

            List<IDXObject> warningFrames = mobItem.GetAttackWarningFrames(attack.AnimationName);
            int triggerDelay = ResolveAnimationDisplayerApplyStartDelayMs(attack);
            IReadOnlyList<int> groupTargetCounts = targetGroups.ConvertAll(group => group?.Targets.Count ?? 0);
            List<int> randomDelays = packetOverrides?.RandTimeForAreaAttack != null && packetOverrides.RandTimeForAreaAttack.Count > 0
                ? BuildAreaAttackDelaySequenceFromSlotDelays(groupTargetCounts, packetOverrides.RandTimeForAreaAttack)
                : BuildAreaAttackRandomDelaySequence(groupTargetCounts, attack.RandomDelayWindow, _random);
            int delayIndex = 0;

            foreach (GroundTargetGroup group in targetGroups)
            {
                if (group == null || group.Targets.Count == 0)
                {
                    continue;
                }

                int randomDelay = delayIndex < randomDelays.Count ? randomDelays[delayIndex] : 0;
                delayIndex += group.Targets.Count;
                int areaWidth = DetermineGroundAreaWidth(mobItem, attack, warningFrames);
                int areaHeight = DetermineGroundAreaHeight(attack);

                for (int i = 0; i < group.Targets.Count; i++)
                {
                    Vector2 target = group.Targets[i];
                    _activeMobGroundAttacks.Add(new ActiveMobGroundAttack
                    {
                        SourceMob = mobItem,
                        Attack = attack,
                        TargetInfo = targetInfo?.Clone(),
                        WarningFrames = warningFrames,
                        Area = CreateGroundArea(target, areaWidth, areaHeight),
                        EffectPosition = target,
                        WarningStartTime = ResolveGroundWarningStartTime(currentTime, randomDelay),
                        TriggerTime = currentTime + triggerDelay + randomDelay,
                        ExpireTime = currentTime + triggerDelay + randomDelay + 350
                    });
                }
            }
        }

        private void QueueGroundAttack(
            MobItem mobItem,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            float targetX,
            float targetY,
            int currentTime,
            bool immediate)
        {
            Vector2 groundedTarget = ResolveGroundPoint(targetX, targetY);
            List<IDXObject> warningFrames = mobItem.GetAttackWarningFrames(attack.AnimationName);
            int areaWidth = DetermineGroundAreaWidth(mobItem, attack, warningFrames);
            int areaHeight = DetermineGroundAreaHeight(attack);
            int triggerDelay = immediate ? 40 : ResolveAnimationDisplayerApplyStartDelayMs(attack);

            _activeMobGroundAttacks.Add(new ActiveMobGroundAttack
            {
                SourceMob = mobItem,
                Attack = attack,
                TargetInfo = targetInfo?.Clone(),
                WarningFrames = warningFrames,
                Area = CreateGroundArea(groundedTarget, areaWidth, areaHeight),
                EffectPosition = groundedTarget,
                WarningStartTime = currentTime,
                TriggerTime = currentTime + triggerDelay,
                ExpireTime = currentTime + triggerDelay + 300
            });
        }

        private void UpdateScheduledMobVisualEffects(int currentTime, AnimationEffects animationEffects)
        {
            for (int i = _scheduledMobVisualEffects.Count - 1; i >= 0; i--)
            {
                ScheduledMobVisualEffect effect = _scheduledMobVisualEffects[i];
                if (!HasClientTickReached(currentTime, effect.TriggerTime))
                {
                    continue;
                }

                if (effect.IsAttackHit)
                {
                    animationEffects?.AddMobOwnedAttackHit(
                        effect.Frames,
                        effect.SourceUol,
                        effect.Position.X,
                        effect.Position.Y,
                        effect.Flip,
                        currentTime);
                }
                else
                {
                    animationEffects?.AddMobOwnedAttackEffect(
                        effect.Frames,
                        effect.SourceUol,
                        effect.Position.X,
                        effect.Position.Y,
                        effect.Flip,
                        currentTime);
                }
                _scheduledMobVisualEffects.RemoveAt(i);
            }
        }

        private void UpdateScheduledMobAttachedVisualEffects(int currentTime, AnimationEffects animationEffects)
        {
            for (int i = _scheduledMobAttachedVisualEffects.Count - 1; i >= 0; i--)
            {
                ScheduledMobAttachedVisualEffect effect = _scheduledMobAttachedVisualEffects[i];
                if (!HasClientTickReached(currentTime, effect.TriggerTime))
                {
                    continue;
                }

                animationEffects?.AddMobOwnedAttachedAttackHit(
                    effect.Frames,
                    effect.SourceUol,
                    effect.GetPosition,
                    effect.GetFlip,
                    effect.FallbackPosition.X,
                    effect.FallbackPosition.Y,
                    effect.FallbackFlip,
                    currentTime);
                _scheduledMobAttachedVisualEffects.RemoveAt(i);
            }
        }

        private void UpdateScheduledMobFallingEffects(int currentTime, AnimationEffects animationEffects)
        {
            for (int i = _scheduledMobFallingEffects.Count - 1; i >= 0; i--)
            {
                ScheduledMobFallingEffect effect = _scheduledMobFallingEffects[i];
                if (!HasClientTickReached(currentTime, effect.TriggerTime))
                {
                    continue;
                }

                animationEffects?.AddMobOwnedAttackFalling(
                    effect.Frames,
                    effect.SourceUol,
                    effect.StartPosition.X,
                    effect.StartPosition.Y,
                    effect.EndY,
                    effect.FallSpeed,
                    effect.HorizontalDrift,
                    effect.Rotation,
                    currentTime);
                _scheduledMobFallingEffects.RemoveAt(i);
            }
        }

        private void UpdateMobProjectiles(int currentTime, float deltaSeconds, PlayerManager playerManager, AnimationEffects animationEffects)
        {
            for (int i = _activeMobProjectiles.Count - 1; i >= 0; i--)
            {
                ActiveMobProjectile projectile = _activeMobProjectiles[i];
                if (projectile.SourceMob?.AI == null)
                {
                    _activeMobProjectiles.RemoveAt(i);
                    continue;
                }

                if (projectile.SourceMob.AI.IsDead)
                {
                    _activeMobProjectiles.RemoveAt(i);
                    continue;
                }

                if (!ShouldProcessAttackOwner(projectile.SourceMob))
                {
                    continue;
                }

                if (!HasClientTickReached(currentTime, projectile.LaunchTime))
                {
                    continue;
                }

                RegisterAnimationDisplayerProjectileAtLaunch(projectile, currentTime);

                projectile.PreviousPosition = projectile.Position;
                projectile.Position = ResolveProjectilePositionAtTime(
                    projectile.LaunchPoint,
                    projectile.Target,
                    projectile.LaunchTime,
                    projectile.ExpireTime,
                    currentTime);

                bool targetedSummoned = projectile.TargetInfo?.TargetType == MobTargetType.Summoned;
                Rectangle projectileHitbox = projectile.GetHitbox(currentTime);
                if (TryApplyPuppetHit(projectile.SourceMob, projectile.Attack, projectile.TargetInfo, projectileHitbox, currentTime, requireGroundedForJumpAttack: false) ||
                    TryApplyTargetMobHit(projectile.SourceMob, projectile.Attack, projectile.TargetInfo, projectileHitbox, currentTime) ||
                    (!targetedSummoned &&
                     projectile.TargetInfo?.TargetType != MobTargetType.Mob &&
                     playerManager?.Combat != null &&
                     playerManager.IsPlayerActive &&
                     playerManager.Combat.TryApplyMobHit(projectile.SourceMob, projectileHitbox, currentTime, projectile.Attack)))
                {
                    SpawnMobWorldEffects(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.Position,
                        currentTime,
                        animationEffects,
                        projectile.TargetInfo);
                    _activeMobProjectiles.RemoveAt(i);
                    continue;
                }

                if (!HasClientTickReached(currentTime, projectile.ExpireTime))
                {
                    continue;
                }

                if (TryApplyLockedTargetImpact(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.TargetInfo,
                        currentTime,
                        ResolveProjectileLockedImpactPlayerManager(projectile.TargetInfo, playerManager),
                        suppressNotEnemyMobLocalPlayerHit: false))
                {
                    SpawnMobWorldEffects(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.Target,
                        currentTime,
                        animationEffects,
                        projectile.TargetInfo);
                    _activeMobProjectiles.RemoveAt(i);
                    continue;
                }

                Rectangle impactHitbox = CreateProjectileImpactHitbox(
                    projectile.SourceMob,
                    projectile.Attack,
                    projectile.Target,
                    projectile.Flip);
                if (!projectile.CreatesGroundHazard)
                {
                    ApplyProjectileImpactHits(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.TargetInfo,
                        impactHitbox,
                        currentTime,
                        playerManager);
                }

                if (projectile.CreatesGroundHazard)
                {
                    QueueGroundAttack(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.TargetInfo,
                        projectile.Target.X,
                        projectile.Target.Y,
                        currentTime,
                        immediate: true);
                }
                else
                {
                    SpawnMobWorldEffects(
                        projectile.SourceMob,
                        projectile.Attack,
                        projectile.Target,
                        currentTime,
                        animationEffects,
                        projectile.TargetInfo);
                }

                _activeMobProjectiles.RemoveAt(i);
            }
        }

        private void RegisterAnimationDisplayerProjectileAtLaunch(ActiveMobProjectile projectile, int currentTime)
        {
            if (projectile == null ||
                projectile.AnimationDisplayerRegistered ||
                projectile.SourceMob == null ||
                projectile.Attack == null)
            {
                return;
            }

            projectile.AnimationDisplayerRegistered = true;
            if (_onAnimationDisplayerProjectileRegistration == null)
            {
                return;
            }

            MobItem mobItem = projectile.SourceMob;
            MobAttackEntry attack = projectile.Attack;
            string ballUol = BuildAnimationDisplayerMobBulletEffectUol(mobItem.MobId, attack.AnimationName);
            bool hasClientMobActionFrames = mobItem.HasActionAnimation(
                ResolveAnimationDisplayerMobBulletOwnerActionName(attack.AnimationName));
            bool hasCanvasFrames = projectile.Frames?.Count > 0;
            _onAnimationDisplayerProjectileRegistration.Invoke(new AnimationDisplayerProjectileRegistrationRequest(
                mobItem.MobId,
                attack.AnimationName,
                ballUol,
                0,
                attack.AttackType,
                attack.IsRanged,
                hasClientMobActionFrames,
                hasCanvasFrames,
                () => projectile.Position,
                () => !projectile.Flip,
                currentTime));
        }

        private void UpdateMobGroundAttacks(int currentTime, PlayerManager playerManager, AnimationEffects animationEffects, Action<int> onBossGroundImpact)
        {
            for (int i = _activeMobGroundAttacks.Count - 1; i >= 0; i--)
            {
                ActiveMobGroundAttack groundAttack = _activeMobGroundAttacks[i];
                if (groundAttack.SourceMob?.AI == null)
                {
                    _activeMobGroundAttacks.RemoveAt(i);
                    continue;
                }

                if (groundAttack.SourceMob.AI.IsDead)
                {
                    _activeMobGroundAttacks.RemoveAt(i);
                    continue;
                }

                if (!ShouldProcessAttackOwner(groundAttack.SourceMob))
                {
                    continue;
                }

                if (!groundAttack.Triggered && HasClientTickReached(currentTime, groundAttack.TriggerTime))
                {
                    groundAttack.Triggered = true;
                    bool usesLockedTarget = UsesLockedTargetResolution(groundAttack.Attack, groundAttack.TargetInfo);

                    if (usesLockedTarget)
                    {
                        TryApplyLockedTargetImpact(
                            groundAttack.SourceMob,
                            groundAttack.Attack,
                            groundAttack.TargetInfo,
                            currentTime,
                            playerManager);
                    }
                    else
                    {
                        bool targetedSummoned = groundAttack.TargetInfo?.TargetType == MobTargetType.Summoned;
                        bool targetedMob = groundAttack.TargetInfo?.TargetType == MobTargetType.Mob;
                        TryApplyPuppetHit(
                            groundAttack.SourceMob,
                            groundAttack.Attack,
                            groundAttack.TargetInfo,
                            groundAttack.Area,
                            currentTime,
                            requireGroundedForJumpAttack: false);
                        TryApplyTargetMobHit(groundAttack.SourceMob, groundAttack.Attack, groundAttack.TargetInfo, groundAttack.Area, currentTime);

                        if (!targetedSummoned &&
                            !targetedMob &&
                            CanApplyLocalPlayerDelayedAttackHit(groundAttack.SourceMob) &&
                            playerManager?.Combat != null &&
                            playerManager.IsPlayerActive &&
                            CanHitPlayerTarget(groundAttack.Attack, requireGroundedForJumpAttack: false))
                        {
                            playerManager.Combat.TryApplyMobHit(
                                groundAttack.SourceMob,
                                groundAttack.Area,
                                currentTime,
                                groundAttack.Attack);
                        }

                        if (!targetedSummoned && !targetedMob)
                        {
                            ApplyAreaPuppetHits(
                                groundAttack.SourceMob,
                                groundAttack.Attack,
                                groundAttack.Area,
                                groundAttack.TargetInfo,
                                currentTime,
                                requireGroundedForJumpAttack: false);
                            ApplyAreaMobHits(groundAttack.SourceMob, groundAttack.Attack, groundAttack.Area, groundAttack.TargetInfo, currentTime);
                        }
                    }

                    SpawnMobWorldEffects(
                        groundAttack.SourceMob,
                        groundAttack.Attack,
                        groundAttack.EffectPosition,
                        currentTime,
                        animationEffects,
                        groundAttack.TargetInfo);

                    if (groundAttack.SourceMob.AI.IsBoss || groundAttack.Attack?.Tremble == true)
                    {
                        onBossGroundImpact?.Invoke(currentTime);
                    }
                }

                if (HasClientTickReached(currentTime, groundAttack.ExpireTime))
                {
                    _activeMobGroundAttacks.RemoveAt(i);
                }
            }
        }

        private void UpdateMobDirectAttacks(int currentTime, PlayerManager playerManager, AnimationEffects animationEffects, Action<int> onBossGroundImpact)
        {
            for (int i = _activeMobDirectAttacks.Count - 1; i >= 0; i--)
            {
                ActiveMobDirectAttack directAttack = _activeMobDirectAttacks[i];
                if (directAttack.SourceMob?.AI == null)
                {
                    _activeMobDirectAttacks.RemoveAt(i);
                    continue;
                }

                if (directAttack.SourceMob.AI.IsDead)
                {
                    _activeMobDirectAttacks.RemoveAt(i);
                    continue;
                }

                if (!ShouldProcessAttackOwner(directAttack.SourceMob))
                {
                    continue;
                }

                if (!directAttack.Triggered && HasClientTickReached(currentTime, directAttack.TriggerTime))
                {
                    directAttack.Triggered = true;
                    Rectangle attackArea = BuildDirectAttackArea(
                        directAttack.SourceMob,
                        directAttack.Attack,
                        directAttack.SourceFacesRight);
                    directAttack.ResolvedArea = attackArea;
                    Vector2 effectPosition = new Vector2(
                        attackArea.X + attackArea.Width / 2f,
                        attackArea.Y + attackArea.Height);
                    bool usesLockedTarget = UsesLockedTargetResolution(directAttack.Attack, directAttack.TargetInfo);

                    if (usesLockedTarget)
                    {
                        TryApplyLockedTargetImpact(
                            directAttack.SourceMob,
                            directAttack.Attack,
                            directAttack.TargetInfo,
                            currentTime,
                            playerManager);
                    }
                    else
                    {
                        bool targetedSummoned = directAttack.TargetInfo?.TargetType == MobTargetType.Summoned;
                        bool targetedMob = directAttack.TargetInfo?.TargetType == MobTargetType.Mob;
                        TryApplyPuppetHit(
                            directAttack.SourceMob,
                            directAttack.Attack,
                            directAttack.TargetInfo,
                            attackArea,
                            currentTime,
                            requireGroundedForJumpAttack: true);
                        TryApplyTargetMobHit(directAttack.SourceMob, directAttack.Attack, directAttack.TargetInfo, attackArea, currentTime);

                        if (!targetedSummoned &&
                            !targetedMob &&
                            CanApplyLocalPlayerDelayedAttackHit(directAttack.SourceMob) &&
                            playerManager?.Combat != null &&
                            playerManager.IsPlayerActive &&
                            CanHitPlayerTarget(directAttack.Attack, requireGroundedForJumpAttack: true) &&
                            !attackArea.IsEmpty)
                        {
                            playerManager.Combat.TryApplyMobHit(
                                directAttack.SourceMob,
                                attackArea,
                                currentTime,
                                directAttack.Attack);
                        }

                        if (!targetedSummoned && !targetedMob && !attackArea.IsEmpty)
                        {
                            ApplyAreaPuppetHits(
                                directAttack.SourceMob,
                                directAttack.Attack,
                                attackArea,
                                directAttack.TargetInfo,
                                currentTime,
                                requireGroundedForJumpAttack: true);
                            ApplyAreaMobHits(directAttack.SourceMob, directAttack.Attack, attackArea, directAttack.TargetInfo, currentTime);
                        }
                    }

                    SpawnMobWorldEffects(
                        directAttack.SourceMob,
                        directAttack.Attack,
                        effectPosition,
                        currentTime,
                        animationEffects,
                        directAttack.TargetInfo);

                    if (directAttack.Attack?.Tremble == true)
                    {
                        onBossGroundImpact?.Invoke(currentTime);
                    }
                }

                if (HasClientTickReached(currentTime, directAttack.ExpireTime))
                {
                    _activeMobDirectAttacks.RemoveAt(i);
                }
            }
        }

        private void SpawnMobWorldEffects(
            MobItem mobItem,
            MobAttackEntry attack,
            Vector2 position,
            int currentTime,
            AnimationEffects animationEffects,
            MobTargetInfo targetInfo = null)
        {
            bool useSourceAnchoredEffects = ShouldUseSourceAnchoredEffects(mobItem, attack);
            bool effectFlip = mobItem?.MovementInfo?.FlipX ?? false;

            List<IDXObject> effectFrames = mobItem.GetAttackEffectFrames(attack.AnimationName);
            bool usedEffectAsProjectile = attack.IsRanged && !attack.IsAreaOfEffect && mobItem.GetAttackProjectileFrames(attack.AnimationName) == null;
            MobAnimationSet.AttackHitEffectEntry hitEntry = mobItem.GetAttackHitEffectEntry(attack.AnimationName);
            IReadOnlyList<MobAnimationSet.AttackEffectNode> extraEffects = mobItem.GetAttackExtraEffects(attack.AnimationName);
            MobImpactEffectScheduling scheduling = ResolveImpactEffectScheduling(
                useSourceAnchoredEffects,
                effectFrames != null && effectFrames.Count > 0,
                usedEffectAsProjectile,
                attack.IsAreaOfEffect,
                hitEntry?.Frames != null && hitEntry.Frames.Count > 0,
                extraEffects != null && extraEffects.Count > 0);

            if (scheduling.ScheduleAttackEffect)
            {
                Vector2 groundedPosition = attack.IsAreaOfEffect ? ResolveGroundPoint(position.X, position.Y) : position;
                animationEffects?.AddMobOwnedAttackEffect(
                    effectFrames,
                    mobItem.GetAttackEffectSourceUol(attack.AnimationName) ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName),
                    groundedPosition.X,
                    groundedPosition.Y,
                    effectFlip,
                    currentTime);
            }

            if (scheduling.ScheduleAttackHit)
            {
                MobAnimationSet.AttackInfoMetadata attackInfo = mobItem.GetAttackInfo(attack.AnimationName);
                int hitEffectTriggerTime = ResolveMobAttackHitEffectTriggerTime(currentTime, attackInfo);
                bool attachHitEffect = ShouldAttachMobHitEffect(attackInfo, hitEntry.SourceFrameIndex);
                bool facingAttach = attackInfo?.ResolveFacingAttachForHitAnimationFrame(hitEntry.SourceFrameIndex) == true;
                Func<Vector2> getPosition = null;
                Func<bool> getFlip = null;
                Vector2 fallbackPosition = Vector2.Zero;
                bool fallbackFlip = false;
                bool attached = attachHitEffect &&
                    TryResolveAttachedHitEffectTarget(
                        targetInfo,
                        currentTime,
                        out getPosition,
                        out getFlip,
                        out fallbackPosition,
                        out fallbackFlip);

                if (attached)
                {
                    ScheduleMobHitEffect(
                        hitEntry.Frames,
                        hitEntry.SourceUol ?? BuildMobAttackHitSourceUol(mobItem, attack.AnimationName, hitEntry),
                        getPosition,
                        getFlip,
                        fallbackPosition,
                        fallbackFlip,
                        hitEffectTriggerTime,
                        animationEffects,
                        currentTime);
                }
                else
                {
                    bool hitFlip = facingAttach ? effectFlip : false;
                    ScheduleMobHitEffect(
                        hitEntry.Frames,
                        hitEntry.SourceUol ?? BuildMobAttackHitSourceUol(mobItem, attack.AnimationName, hitEntry),
                        position,
                        hitFlip,
                        hitEffectTriggerTime,
                        animationEffects,
                        currentTime);
                }
            }

            if (!scheduling.ScheduleExtraEffects)
            {
                return;
            }

            foreach (MobAnimationSet.AttackEffectNode extraEffect in extraEffects)
            {
                ScheduleAttackEffectNode(mobItem, attack, extraEffect, position, currentTime, effectFlip);
            }
        }

        private void ScheduleSourceAttackEffects(MobItem mobItem, MobAttackEntry attack, int currentTime, float? playerX)
        {
            if (!ShouldUseSourceAnchoredEffects(mobItem, attack))
            {
                return;
            }

            int triggerTime = currentTime + ResolveAnimationDisplayerApplyStartDelayMs(attack);
            bool faceLeft = DetermineSourceAttackFacesLeft(mobItem, attack, playerX);
            Vector2 sourcePosition = GetSourceEffectPosition(mobItem, attack, currentTime, faceLeft);
            bool flip = !faceLeft;

            List<IDXObject> effectFrames = mobItem.GetAttackEffectFrames(attack.AnimationName);
            if (effectFrames != null && effectFrames.Count > 0)
            {
                _scheduledMobVisualEffects.Add(new ScheduledMobVisualEffect
                {
                    Frames = effectFrames,
                    Position = sourcePosition,
                    TriggerTime = triggerTime,
                    Flip = flip,
                    SourceUol = mobItem.GetAttackEffectSourceUol(attack.AnimationName) ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName)
                });
            }

            IReadOnlyList<MobAnimationSet.AttackEffectNode> extraEffects = mobItem.GetAttackExtraEffects(attack.AnimationName);
            if (extraEffects == null)
            {
                return;
            }

            foreach (MobAnimationSet.AttackEffectNode extraEffect in extraEffects)
            {
                ScheduleAttackEffectNode(mobItem, attack, extraEffect, sourcePosition, triggerTime, flip);
            }
        }

        private void ScheduleAttackEffectNode(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int baseTime,
            bool flip)
        {
            if (effectNode == null || effectNode.Sequences.Count == 0)
            {
                return;
            }

            if (TryScheduleGroupedRangeEffectNode(mobItem, attack, effectNode, impactPosition, baseTime, flip))
            {
                return;
            }

            if (IsFallingEffectNode(effectNode))
            {
                ScheduleFallingEffectNode(mobItem, attack, effectNode, impactPosition, baseTime, flip);
                return;
            }

            if (effectNode.EffectType == 2)
            {
                ScheduleTimedRangeEffectNode(mobItem, attack, effectNode, impactPosition, baseTime, flip);
                return;
            }

            int triggerTime = baseTime + Math.Max(0, effectNode.Delay) + Math.Max(0, effectNode.Start);
            List<Vector2> positions = BuildEffectNodePositions(mobItem, attack, effectNode, impactPosition);
            int interval = ResolveEffectNodeInterval(effectNode, positions.Count);

            for (int i = 0; i < positions.Count; i++)
            {
                List<IDXObject> frames = ResolveEffectNodeSequence(effectNode, i);
                if (frames == null || frames.Count == 0)
                {
                    continue;
                }

                _scheduledMobVisualEffects.Add(new ScheduledMobVisualEffect
                {
                    Frames = frames,
                    Position = ResolveEffectNodePosition(positions[i], effectNode, flip),
                    TriggerTime = triggerTime + (interval * i),
                    Flip = flip,
                    SourceUol = effectNode.SourceUol ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName, effectNode.Name)
                });
            }
        }

        private bool TryScheduleGroupedRangeEffectNode(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int baseTime,
            bool flip)
        {
            if (effectNode?.UseRangeGroupPlacement != true || effectNode.Sequences.Count == 0)
            {
                return false;
            }

            int groupCount = Math.Max(1, effectNode.RangeGroupCount);
            int groupIndex = Math.Clamp(effectNode.RangeGroupIndex, 0, groupCount - 1);
            List<Vector2> positions = BuildGroupedRangeEffectPositions(mobItem, attack, effectNode, impactPosition, groupCount);
            if (positions.Count == 0)
            {
                return false;
            }

            List<IDXObject> frames = effectNode.Sequences[0];
            if (frames == null || frames.Count == 0)
            {
                return false;
            }

            int clampedIndex = Math.Min(groupIndex, positions.Count - 1);
            _scheduledMobVisualEffects.Add(new ScheduledMobVisualEffect
            {
                Frames = frames,
                Position = ResolveEffectNodePosition(positions[clampedIndex], effectNode, flip),
                TriggerTime = baseTime + Math.Max(0, effectNode.Delay) + Math.Max(0, effectNode.Start),
                Flip = flip,
                SourceUol = effectNode.SourceUol ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName, effectNode.Name)
            });
            return true;
        }

        private void ScheduleTimedRangeEffectNode(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int baseTime,
            bool flip)
        {
            int spawnCount = ResolveTimedRangeSpawnCount(effectNode);
            if (spawnCount <= 0)
            {
                return;
            }

            int interval = ResolveTimedRangeInterval(effectNode, spawnCount);
            int triggerTime = baseTime + Math.Max(0, effectNode.Delay) + Math.Max(0, effectNode.Start);
            List<Vector2> positions = BuildTimedRangeEffectPositions(mobItem, attack, effectNode, impactPosition, spawnCount);
            if (positions.Count == 0)
            {
                return;
            }

            for (int i = 0; i < spawnCount; i++)
            {
                List<IDXObject> frames = effectNode.Sequences[i % effectNode.Sequences.Count];
                if (frames == null || frames.Count == 0)
                {
                    continue;
                }

                _scheduledMobVisualEffects.Add(new ScheduledMobVisualEffect
                {
                    Frames = frames,
                    Position = ResolveEffectNodePosition(positions[Math.Min(i, positions.Count - 1)], effectNode, flip),
                    TriggerTime = triggerTime + (interval * i),
                    Flip = flip,
                    SourceUol = effectNode.SourceUol ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName, effectNode.Name)
                });
            }
        }

        private void ScheduleFallingEffectNode(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int baseTime,
            bool flip)
        {
            int spawnCount = effectNode.EffectType == 2
                ? ResolveTimedRangeSpawnCount(effectNode)
                : Math.Max(1, effectNode.Sequences.Count);
            if (spawnCount <= 0)
            {
                return;
            }

            List<Vector2> positions = effectNode.EffectType == 2
                ? BuildTimedRangeEffectPositions(mobItem, attack, effectNode, impactPosition, spawnCount)
                : BuildEffectNodePositions(mobItem, attack, effectNode, impactPosition);
            if (positions.Count == 0)
            {
                return;
            }

            int interval = effectNode.EffectType == 2
                ? ResolveTimedRangeInterval(effectNode, spawnCount)
                : 0;
            int triggerTime = baseTime + Math.Max(0, effectNode.Delay) + Math.Max(0, effectNode.Start);

            for (int i = 0; i < spawnCount; i++)
            {
                List<IDXObject> frames = effectNode.Sequences[i % effectNode.Sequences.Count];
                if (frames == null || frames.Count == 0)
                {
                    continue;
                }

                Vector2 basePosition = positions[Math.Min(i, positions.Count - 1)];
                float endY = basePosition.Y - effectNode.OffsetY;
                float fallDistance = Math.Max(1f, effectNode.Fall > 0 ? effectNode.Fall : 120f);
                float startY = endY - fallDistance;
                float horizontalOffset = ResolveEffectNodeHorizontalOffset(effectNode, flip);
                float startX = basePosition.X + horizontalOffset;
                float durationMs = Math.Max(120, GetCachedSequenceDuration(frames));
                float fallSpeed = fallDistance * 1000f / durationMs;
                float horizontalDrift = horizontalOffset == 0f
                    ? 0f
                    : Math.Clamp((-2f * horizontalOffset) / Math.Max(fallDistance, 1f), -1f, 1f);

                _scheduledMobFallingEffects.Add(new ScheduledMobFallingEffect
                {
                    Frames = frames,
                    SourceUol = effectNode.SourceUol ?? BuildMobAttackEffectSourceUol(mobItem, attack.AnimationName, effectNode.Name),
                    StartPosition = new Vector2(startX, startY),
                    EndY = endY,
                    FallSpeed = Math.Max(120f, fallSpeed),
                    HorizontalDrift = horizontalDrift,
                    TriggerTime = triggerTime + (interval * i),
                    Rotation = true
                });
            }
        }

        private List<GroundTargetGroup> BuildGroundTargetGroups(
            MobItem mobItem,
            MobAttackEntry attack,
            float? playerX,
            float? playerY,
            int packetAreaTargetMask = 0,
            bool sourceFacesRight = true)
        {
            var targetGroups = new List<GroundTargetGroup>();
            int areaCount = Math.Max(1, attack.AreaCount);
            int attackCount = attack.AttackCount > 0 ? Math.Min(attack.AttackCount, areaCount) : 1;

            if (attack.AreaCount > 0 || attack.AttackCount > 0)
            {
                List<Vector2> slotPositions = BuildRangeSlotPositions(
                    mobItem,
                    attack,
                    areaCount,
                    playerX,
                    playerY,
                    sourceFacesRight);
                if (slotPositions.Count == 0)
                {
                    return targetGroups;
                }

                List<Vector2> selectedSlots = ShouldUsePacketAreaTargetMask(attack, packetAreaTargetMask)
                    ? SelectGroundTargetSlotsByPacketMask(slotPositions, attackCount, packetAreaTargetMask)
                    : SelectGroundTargetSlots(slotPositions, attackCount, attack.StartOffset, _random);
                for (int i = 0; i < selectedSlots.Count; i++)
                {
                    var group = new GroundTargetGroup();
                    AppendGroundAttackTargets(group.Targets, mobItem, attack, selectedSlots[i]);
                    if (group.Targets.Count > 0)
                    {
                        targetGroups.Add(group);
                    }
                }

                return targetGroups;
            }

            float fallbackX = playerX ?? GetRangeCenterX(mobItem, attack, sourceFacesRight);
            float fallbackY = playerY ?? GetRangeBottomY(mobItem, attack);
            var fallbackGroup = new GroundTargetGroup();
            AppendGroundAttackTargets(fallbackGroup.Targets, mobItem, attack, new Vector2(fallbackX, fallbackY));
            if (fallbackGroup.Targets.Count > 0)
            {
                targetGroups.Add(fallbackGroup);
            }

            return targetGroups;
        }

        private void AppendGroundAttackTargets(List<Vector2> targets, MobItem mobItem, MobAttackEntry attack, Vector2 slotPosition)
        {
            if (targets == null || mobItem == null || attack == null)
            {
                return;
            }

            if (attack.AttackType == 4)
            {
                targets.Add(new Vector2(slotPosition.X, mobItem.CurrentY));
                return;
            }

            if (attack.AttackType == 3 && attack.HasRangeBounds)
            {
                float minY = mobItem.CurrentY + attack.RangeTop;
                float maxY = mobItem.CurrentY + attack.RangeBottom;
                if (minY > maxY)
                {
                    (minY, maxY) = (maxY, minY);
                }

                IReadOnlyList<float> columnYs = _groundColumnResolver?.Invoke(slotPosition.X, minY, maxY);
                if (columnYs != null)
                {
                    for (int i = 0; i < columnYs.Count; i++)
                    {
                        targets.Add(new Vector2(slotPosition.X, columnYs[i]));
                    }

                    if (columnYs.Count > 0)
                    {
                        return;
                    }
                }
            }

            targets.Add(ResolveGroundPoint(slotPosition.X, slotPosition.Y));
        }

        internal static List<Vector2> SelectGroundTargetSlots(
            IReadOnlyList<Vector2> slotPositions,
            int attackCount,
            int startOffset,
            Random random = null)
        {
            var selected = new List<Vector2>();
            if (slotPositions == null || slotPositions.Count == 0 || attackCount <= 0)
            {
                return selected;
            }

            int clampedCount = Math.Min(attackCount, slotPositions.Count);
            if (clampedCount == slotPositions.Count)
            {
                for (int i = 0; i < slotPositions.Count; i++)
                {
                    selected.Add(slotPositions[i]);
                }

                return selected;
            }

            var shuffled = new List<Vector2>(slotPositions);
            Random resolvedRandom = random ?? Random.Shared;
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int swapIndex = resolvedRandom.Next(i + 1);
                (shuffled[i], shuffled[swapIndex]) = (shuffled[swapIndex], shuffled[i]);
            }

            for (int i = 0; i < clampedCount; i++)
            {
                selected.Add(shuffled[i]);
            }

            selected.Sort((left, right) => left.X.CompareTo(right.X));
            return selected;
        }

        internal static List<Vector2> SelectGroundTargetSlotsByPacketMask(
            IReadOnlyList<Vector2> slotPositions,
            int attackCount,
            int areaTargetMask)
        {
            var selected = new List<Vector2>();
            if (slotPositions == null || slotPositions.Count == 0 || attackCount <= 0 || areaTargetMask == 0)
            {
                return selected;
            }

            int clampedCount = Math.Min(attackCount, slotPositions.Count);
            uint mask = unchecked((uint)areaTargetMask);
            for (int slotIndex = 0; slotIndex < slotPositions.Count && selected.Count < clampedCount && slotIndex < 32; slotIndex++)
            {
                if ((mask & (1u << slotIndex)) == 0)
                {
                    continue;
                }

                selected.Add(slotPositions[slotIndex]);
            }

            return selected;
        }

        internal static bool ShouldUsePacketAreaTargetMask(MobAttackEntry attack, int areaTargetMask)
        {
            return areaTargetMask != 0 && (attack?.AttackType == 3 || attack?.AttackType == 4);
        }

        private List<Vector2> BuildEffectNodePositions(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition)
        {
            if (effectNode.EffectType == 1)
            {
                int spawnCount = ResolveStructuredRangeEffectSpawnCount(effectNode);
                if (!effectNode.HasRangeBounds)
                {
                    return new List<Vector2> { ResolveGroundPoint(impactPosition.X, impactPosition.Y) };
                }

                float width = Math.Abs(effectNode.RangeBounds.Right - effectNode.RangeBounds.Left);
                int effectDistanceSpawnCount = 0;
                if (effectNode.EffectDistance > 0 && width > 0f)
                {
                    effectDistanceSpawnCount = Math.Max(2, (int)Math.Floor(width / effectNode.EffectDistance) + 1);
                    spawnCount = Math.Max(spawnCount, effectDistanceSpawnCount);
                }

                float baseY = GetRelativeBottom(mobItem, effectNode.HasRangeBounds, effectNode.RangeBounds.Bottom, impactPosition.Y);
                if (!effectNode.RandomPos &&
                    effectDistanceSpawnCount > 1 &&
                    spawnCount == effectDistanceSpawnCount)
                {
                    return BuildRelativeRangePositionsWithSpacing(
                        mobItem,
                        effectNode.RangeBounds.Left,
                        effectNode.RangeBounds.Right,
                        spawnCount,
                        effectNode.EffectDistance,
                        baseY);
                }

                return BuildRelativeRangePositions(
                    mobItem,
                    effectNode.RangeBounds.Left,
                    effectNode.RangeBounds.Right,
                    spawnCount,
                    effectNode.RandomPos,
                    baseY);
            }

            return new List<Vector2> { ResolveGroundPoint(impactPosition.X, impactPosition.Y) };
        }

        private List<Vector2> BuildTimedRangeEffectPositions(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int spawnCount)
        {
            if (!effectNode.HasRangeBounds)
            {
                return new List<Vector2> { ResolveGroundPoint(impactPosition.X, impactPosition.Y) };
            }

            float baseY = GetRelativeBottom(mobItem, true, effectNode.RangeBounds.Bottom, impactPosition.Y);
            return BuildRelativeRangePositions(
                mobItem,
                effectNode.RangeBounds.Left,
                effectNode.RangeBounds.Right,
                spawnCount,
                effectNode.RandomPos,
                baseY);
        }

        private List<Vector2> BuildGroupedRangeEffectPositions(
            MobItem mobItem,
            MobAttackEntry attack,
            MobAnimationSet.AttackEffectNode effectNode,
            Vector2 impactPosition,
            int groupCount)
        {
            groupCount = Math.Max(1, groupCount);
            if (effectNode?.HasRangeBounds == true)
            {
                float nodeBottom = GetRelativeBottom(mobItem, true, effectNode.RangeBounds.Bottom, impactPosition.Y);
                return BuildRelativeRangePositions(
                    mobItem,
                    effectNode.RangeBounds.Left,
                    effectNode.RangeBounds.Right,
                    groupCount,
                    randomPos: false,
                    nodeBottom);
            }

            if (attack?.HasRangeBounds == true)
            {
                float attackBottom = GetRangeBottomY(mobItem, attack);
                return BuildRelativeRangePositions(
                    mobItem,
                    attack.RangeLeft,
                    attack.RangeRight,
                    groupCount,
                    randomPos: false,
                    attackBottom);
            }

            float span = Math.Max(attack?.AreaWidth ?? 0, attack?.Range ?? 0);
            if (span <= 0f)
            {
                span = 80f * Math.Max(1, groupCount - 1);
            }

            float halfSpan = span * 0.5f;
            return BuildRangePositions(impactPosition.X - halfSpan, impactPosition.X + halfSpan, groupCount, false, impactPosition.Y);
        }

        private static int ResolveTimedRangeSpawnCount(MobAnimationSet.AttackEffectNode effectNode)
        {
            if (effectNode == null)
            {
                return 0;
            }

            if (effectNode.Count > 0)
            {
                return effectNode.Count;
            }

            if (effectNode.Duration > 0 && effectNode.Interval > 0)
            {
                return Math.Max(1, (effectNode.Duration / effectNode.Interval) + 1);
            }

            return Math.Max(1, effectNode.Sequences.Count);
        }

        internal static int ResolveStructuredRangeEffectSpawnCount(MobAnimationSet.AttackEffectNode effectNode)
        {
            if (effectNode == null)
            {
                return 0;
            }

            int spawnCount = effectNode.Count > 0
                ? effectNode.Count
                : Math.Max(1, effectNode.Sequences.Count);

            if (effectNode.Duration > 0 && effectNode.Interval > 0)
            {
                spawnCount = Math.Max(spawnCount, (effectNode.Duration / effectNode.Interval) + 1);
            }

            return Math.Max(1, spawnCount);
        }

        private static int ResolveTimedRangeInterval(MobAnimationSet.AttackEffectNode effectNode, int spawnCount)
        {
            if (effectNode == null)
            {
                return 0;
            }

            if (effectNode.Interval > 0)
            {
                return effectNode.Interval;
            }

            if (effectNode.Duration > 0 && spawnCount > 1)
            {
                return Math.Max(1, effectNode.Duration / (spawnCount - 1));
            }

            return 0;
        }

        internal static List<float> BuildRangeSlotOffsets(MobAttackEntry attack, int slotCount)
        {
            var offsets = new List<float>();
            if (attack == null || slotCount <= 0)
            {
                return offsets;
            }

            float spacing = ResolveRangeSlotSpacing(attack, slotCount);
            for (int i = 0; i < slotCount; i++)
            {
                offsets.Add((attack.StartOffset + i) * spacing);
            }

            return offsets;
        }

        internal static List<float> BuildRangePositionXs(float left, float right, int count, bool randomPos, Random random = null)
        {
            count = Math.Max(1, count);
            if (count == 1)
            {
                return new List<float> { (left + right) * 0.5f };
            }

            var positions = new List<float>(count);
            float minX = Math.Min(left, right);
            float maxX = Math.Max(left, right);
            if (randomPos)
            {
                Random resolvedRandom = random ?? Random.Shared;
                float width = Math.Max(1f, maxX - minX);
                for (int i = 0; i < count; i++)
                {
                    positions.Add(minX + (float)resolvedRandom.NextDouble() * width);
                }

                return positions;
            }

            float step = (right - left) / (count - 1);
            for (int i = 0; i < count; i++)
            {
                positions.Add(left + step * i);
            }

            return positions;
        }

        internal static List<float> BuildRangePositionXsWithSpacing(float left, float right, int count, float spacing)
        {
            count = Math.Max(1, count);
            if (count == 1)
            {
                return new List<float> { (left + right) * 0.5f };
            }

            if (spacing <= 0f)
            {
                return BuildRangePositionXs(left, right, count, randomPos: false);
            }

            var positions = new List<float>(count);
            float direction = right >= left ? 1f : -1f;
            for (int i = 0; i < count; i++)
            {
                positions.Add(left + (spacing * i * direction));
            }

            return positions;
        }

        private List<Vector2> BuildRangeSlotPositions(
            MobItem mobItem,
            MobAttackEntry attack,
            int slotCount,
            float? playerX,
            float? playerY,
            bool sourceFacesRight)
        {
            if (slotCount <= 0)
            {
                return new List<Vector2>();
            }

            float left;
            float right;
            float baseY;

            if (attack.HasRangeBounds)
            {
                left = GetRelativeLeft(mobItem, true, attack.RangeLeft, attack.RangeRight, sourceFacesRight);
                right = GetRelativeRight(mobItem, true, attack.RangeLeft, attack.RangeRight, sourceFacesRight);
                baseY = GetRangeBottomY(mobItem, attack);
            }
            else
            {
                float centerX = playerX ?? GetRangeCenterX(mobItem, attack, sourceFacesRight);
                float halfWidth = Math.Max(attack.AreaWidth, attack.Range) / 2f;
                left = centerX - halfWidth;
                right = centerX + halfWidth;
                baseY = playerY ?? mobItem.CurrentY;
            }

            float center = (left + right) * 0.5f;
            List<float> offsets = BuildRangeSlotOffsets(attack, slotCount);
            if (offsets.Count == 0)
            {
                offsets.Add(0f);
            }

            var positions = new List<Vector2>(offsets.Count);
            for (int i = 0; i < offsets.Count; i++)
            {
                float x = center + offsets[i];
                positions.Add(ResolveGroundPoint(x, baseY));
            }

            return positions;
        }

        private static float ResolveRangeSlotSpacing(MobAttackEntry attack, int slotCount)
        {
            if (attack == null)
            {
                return 0f;
            }

            if (attack.HasRangeBounds)
            {
                float laneWidth = Math.Max(Math.Abs(attack.RangeRight - attack.RangeLeft), 1);
                if (attack.AreaWidth > 0)
                {
                    laneWidth = Math.Max(laneWidth, attack.AreaWidth);
                }

                return laneWidth;
            }

            if (slotCount <= 1)
            {
                return 0f;
            }

            float spanWidth = Math.Max(Math.Max(attack.AreaWidth, attack.Range), 1);
            float spacing = spanWidth / Math.Max(1, slotCount - 1);
            if (spacing <= 0f)
            {
                spacing = Math.Max(40f, attack.EffectAfter > 0 ? attack.EffectAfter / 10f : 60f);
            }

            return spacing;
        }

        private List<Vector2> BuildRangePositions(float left, float right, int count, bool randomPos, float baseY)
        {
            List<float> xs = BuildRangePositionXs(left, right, count, randomPos, _random);
            var positions = new List<Vector2>(xs.Count);
            for (int i = 0; i < xs.Count; i++)
            {
                positions.Add(ResolveGroundPoint(xs[i], baseY));
            }

            return positions;
        }

        private List<Vector2> BuildRangePositionsWithSpacing(float left, float right, int count, float spacing, float baseY)
        {
            List<float> xs = BuildRangePositionXsWithSpacing(left, right, count, spacing);
            var positions = new List<Vector2>(xs.Count);
            for (int i = 0; i < xs.Count; i++)
            {
                positions.Add(ResolveGroundPoint(xs[i], baseY));
            }

            return positions;
        }

        private List<Vector2> BuildRelativeRangePositions(
            MobItem mobItem,
            float startRelativeX,
            float endRelativeX,
            int count,
            bool randomPos,
            float baseY)
        {
            List<float> localXs = BuildRangePositionXs(startRelativeX, endRelativeX, count, randomPos, _random);
            var positions = new List<Vector2>(localXs.Count);
            for (int i = 0; i < localXs.Count; i++)
            {
                positions.Add(ResolveGroundPoint(ResolveRelativeX(mobItem, localXs[i]), baseY));
            }

            return positions;
        }

        private List<Vector2> BuildRelativeRangePositionsWithSpacing(
            MobItem mobItem,
            float startRelativeX,
            float endRelativeX,
            int count,
            float spacing,
            float baseY)
        {
            List<float> localXs = BuildRangePositionXsWithSpacing(startRelativeX, endRelativeX, count, spacing);
            var positions = new List<Vector2>(localXs.Count);
            for (int i = 0; i < localXs.Count; i++)
            {
                positions.Add(ResolveGroundPoint(ResolveRelativeX(mobItem, localXs[i]), baseY));
            }

            return positions;
        }

        internal static float ResolveRelativeX(MobItem mobItem, float relativeX)
        {
            if (mobItem == null)
            {
                return relativeX;
            }

            bool flipX = mobItem.MovementInfo?.FlipX ?? false;
            return mobItem.CurrentX + (flipX ? -relativeX : relativeX);
        }

        private static bool IsFallingEffectNode(MobAnimationSet.AttackEffectNode effectNode)
        {
            return effectNode != null && effectNode.Fall > 0;
        }

        internal static bool ShouldRegisterAnimationDisplayerMobBullet(bool hasClientMobActionFrames, string ballUol)
        {
            return hasClientMobActionFrames && !string.IsNullOrWhiteSpace(ballUol);
        }

        internal static string ResolveAnimationDisplayerMobBulletOwnerActionName(string attackAction)
        {
            // Client evidence (`CAnimationDisplayer::RegisterMobBulletAnimation`):
            // the action layer is loaded with action index 1 even when the ball UOL
            // points at the concrete attack branch that launched the projectile.
            return AnimationDisplayerMobBulletOwnerActionName;
        }

        internal static bool ShouldRegisterAnimationDisplayerMobSwallowBullet(
            bool hasCanvasFrames,
            bool hasResolvedAnimationDisplayerFrames,
            bool hasClientMobActionFrames,
            int attackType,
            bool isRangedAttack)
        {
            // WZ-backed ranged ball branches used by this row's sampled mobs
            // (for example 3220000/attack2, 3230200/attack1, 8140512/attack3)
            // resolve as info/attack/<slot>/type=2. Keep swallow-owner fallback
            // narrow: only for ranged-like ball attacks that still have no client
            // action frames in the simulator.
            bool hasAnyProjectileFrames = hasCanvasFrames || hasResolvedAnimationDisplayerFrames;
            return hasAnyProjectileFrames
                && !hasClientMobActionFrames
                && (isRangedAttack || attackType == 2);
        }

        internal static int ResolveAnimationDisplayerApplyStartDelayMs(MobAttackEntry attack)
        {
            return ResolveAnimationDisplayerApplyStartDelayMs(
                attack?.EffectAfter ?? 0,
                attack?.Delay ?? 0);
        }

        internal static int ResolveAnimationDisplayerApplyStartDelayMs(int effectAfterMs, int delayMs)
        {
            return Math.Max(0, Math.Max(effectAfterMs, delayMs));
        }

        internal static string BuildAnimationDisplayerMobBulletEffectUol(int mobId, string attackAction)
        {
            foreach (string candidate in EnumerateAnimationDisplayerMobBulletEffectUolCandidates(mobId, attackAction))
            {
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        internal static IReadOnlyList<string> EnumerateAnimationDisplayerMobBulletEffectUolCandidates(int mobId, string attackAction)
        {
            string normalizedAction = attackAction?.Trim();
            if (mobId <= 0 || string.IsNullOrWhiteSpace(normalizedAction))
            {
                return Array.Empty<string>();
            }

            string imageName = mobId.ToString("D7", CultureInfo.InvariantCulture);
            return new[]
            {
                $"{AnimationDisplayerMobCategoryPrefix}/{imageName}.img/{normalizedAction}/info/ball",
                $"{AnimationDisplayerMobCategoryPrefix}/{imageName}.img/{normalizedAction}/ball"
            };
        }

        private static Vector2 ResolveEffectNodePosition(Vector2 basePosition, MobAnimationSet.AttackEffectNode effectNode, bool flip)
        {
            if (effectNode == null)
            {
                return basePosition;
            }

            return new Vector2(
                basePosition.X + ResolveEffectNodeHorizontalOffset(effectNode, flip),
                basePosition.Y - effectNode.OffsetY);
        }

        private static float ResolveEffectNodeHorizontalOffset(MobAnimationSet.AttackEffectNode effectNode, bool flip)
        {
            if (effectNode == null || effectNode.OffsetX == 0)
            {
                return 0f;
            }

            return flip ? -effectNode.OffsetX : effectNode.OffsetX;
        }

        private static int ResolveSequenceDuration(List<IDXObject> frames)
        {
            if (frames == null || frames.Count == 0)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                total += Math.Max(frames[i].Delay, 1);
            }

            return total;
        }

        private static int ResolveEffectNodeInterval(MobAnimationSet.AttackEffectNode effectNode, int spawnCount)
        {
            if (effectNode == null || spawnCount <= 1)
            {
                return 0;
            }

            if (effectNode.Interval > 0)
            {
                return effectNode.Interval;
            }

            if (effectNode.Duration <= 0)
            {
                return 0;
            }

            return Math.Max(1, effectNode.Duration / (spawnCount - 1));
        }

        private static List<IDXObject> ResolveEffectNodeSequence(MobAnimationSet.AttackEffectNode effectNode, int index)
        {
            if (effectNode?.Sequences == null || effectNode.Sequences.Count == 0)
            {
                return null;
            }

            int sequenceIndex = index % effectNode.Sequences.Count;
            if (sequenceIndex < 0)
            {
                sequenceIndex += effectNode.Sequences.Count;
            }

            return effectNode.Sequences[sequenceIndex];
        }

        private Rectangle CreateGroundArea(Vector2 target, int width, int height)
        {
            return new Rectangle(
                (int)(target.X - width / 2f),
                (int)(target.Y - height),
                width,
                height);
        }

        private int DetermineGroundAreaWidth(MobItem mobItem, MobAttackEntry attack, List<IDXObject> warningFrames)
        {
            int warningWidth = warningFrames != null && warningFrames.Count > 0
                ? Math.Max(warningFrames[0].Width, 1)
                : 0;
            int effectWidth = mobItem.GetAttackEffectFrames(attack.AnimationName) is List<IDXObject> effectFrames && effectFrames.Count > 0
                ? Math.Max(effectFrames[0].Width / 2, 1)
                : 0;

            return Math.Max(48, Math.Max(Math.Max(attack.AreaWidth, warningWidth), effectWidth));
        }

        private static int DetermineGroundAreaHeight(MobAttackEntry attack)
        {
            return Math.Max(60, attack.AreaHeight);
        }

        private static Rectangle BuildDirectAttackArea(MobItem mobItem, MobAttackEntry attack)
        {
            return BuildDirectAttackArea(mobItem, attack, ResolveLiveMobSourceFacingRight(mobItem));
        }

        private static Rectangle BuildDirectAttackArea(MobItem mobItem, MobAttackEntry attack, bool sourceFacesRight)
        {
            if (mobItem?.MovementInfo == null || attack == null)
            {
                return Rectangle.Empty;
            }

            float mobX = mobItem.MovementInfo.X;
            float mobY = mobItem.MovementInfo.Y;

            if (attack.HasRangeBounds)
            {
                int left = attack.RangeLeft;
                int right = attack.RangeRight;
                if (sourceFacesRight)
                {
                    left = -attack.RangeRight;
                    right = -attack.RangeLeft;
                }

                int top = attack.RangeTop;
                int bottom = attack.RangeBottom;
                return new Rectangle(
                    (int)mobX + left,
                    (int)mobY + top,
                    Math.Max(1, right - left),
                    Math.Max(1, bottom - top));
            }

            int width = Math.Max(50, attack.Range);
            int height = Math.Max(60, attack.AreaHeight);
            return new Rectangle(
                (int)mobX + (sourceFacesRight ? 0 : -width),
                (int)mobY - height + 20,
                width,
                height);
        }

        private static int GetDirectAttackTriggerDelay(MobAttackEntry attack)
        {
            if (attack == null)
            {
                return 0;
            }

            if (attack.AttackAfter > 0)
            {
                return attack.AttackAfter;
            }

            if (attack.Delay > 0)
            {
                return attack.Delay;
            }

            if (attack.EffectAfter > 0)
            {
                return attack.EffectAfter;
            }

            return 200;
        }

        private List<ProjectileLaneAssignment> BuildProjectileLaneAssignments(
            MobItem mobItem,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            float? targetX,
            float? targetY,
            Vector2 spawn,
            int currentTime,
            IReadOnlyList<Point> packetMultiTargetForBall,
            bool sourceFacesRight)
        {
            int laneCount = ResolveProjectileLaneCount(
                attack,
                packetMultiTargetForBall,
                hasPrimaryProjectileLane: targetInfo?.IsValid == true || targetX.HasValue || targetY.HasValue);
            var assignments = new List<ProjectileLaneAssignment>(laneCount);
            float preferredLaneX = targetX
                ?? targetInfo?.TargetX
                ?? spawn.X;

            List<Vector2> lanePositions = BuildProjectileLanePositions(
                mobItem,
                attack,
                targetX ?? targetInfo?.TargetX,
                targetY ?? targetInfo?.TargetY,
                laneCount,
                sourceFacesRight);

            if (targetInfo?.IsValid == true)
            {
                assignments.Add(new ProjectileLaneAssignment
                {
                    LanePoint = ResolvePrimaryProjectileLanePoint(
                        lanePositions,
                        new Vector2(targetInfo.TargetX, targetInfo.TargetY)),
                    TargetInfo = targetInfo.Clone()
                });
            }

            int requestedAdditionalLanes = Math.Max(0, laneCount - assignments.Count);
            List<Vector2> packetLanePoints = ExtractPacketProjectileLanePoints(packetMultiTargetForBall, requestedAdditionalLanes);
            for (int i = 0; i < packetLanePoints.Count && assignments.Count < laneCount; i++)
            {
                Vector2 packetLanePoint = packetLanePoints[i];
                ProjectileLaneAssignment assignment = new ProjectileLaneAssignment
                {
                    LanePoint = packetLanePoint
                };

                if (TryResolveProjectileLaneTarget(
                        mobItem,
                        attack,
                        packetLanePoint,
                        targetInfo,
                        currentTime,
                        sourceFacesRight,
                        out MobTargetInfo laneTargetInfo,
                        out Vector2 resolvedLaneTarget))
                {
                    assignment.TargetInfo = laneTargetInfo?.Clone();
                }

                assignment.LanePoint = ResolvePacketProjectileLanePoint(packetLanePoint);
                assignments.Add(assignment);
            }

            requestedAdditionalLanes = Math.Max(0, laneCount - assignments.Count);
            var laneCandidates = new List<ProjectileLaneCandidate>(lanePositions.Count);
            for (int i = 0; i < lanePositions.Count; i++)
            {
                Vector2 lanePosition = lanePositions[i];
                MobTargetInfo laneTargetInfo = null;
                Vector2 resolvedLaneTarget = lanePosition;

                if (TryResolveProjectileLaneTarget(
                        mobItem,
                        attack,
                        lanePosition,
                        targetInfo,
                        currentTime,
                        sourceFacesRight,
                        out laneTargetInfo,
                        out resolvedLaneTarget))
                {
                }

                laneCandidates.Add(new ProjectileLaneCandidate
                {
                    Order = i,
                    LanePosition = lanePosition,
                    TargetInfo = laneTargetInfo,
                    ResolutionScore = laneTargetInfo != null
                        ? ScoreLaneTarget(lanePosition, resolvedLaneTarget)
                        : float.MaxValue
                });
            }

            if (requestedAdditionalLanes > 0 && laneCandidates.Count > 0)
            {
                var laneXs = new float[laneCandidates.Count];
                var hasResolvedTarget = new bool[laneCandidates.Count];
                var resolutionScores = new float[laneCandidates.Count];
                for (int i = 0; i < laneCandidates.Count; i++)
                {
                    ProjectileLaneCandidate candidate = laneCandidates[i];
                    laneXs[i] = candidate.LanePosition.X;
                    hasResolvedTarget[i] = candidate.TargetInfo != null;
                    resolutionScores[i] = candidate.ResolutionScore;
                }

                List<int> selectedCandidateIndices = SelectProjectileLaneIndices(
                    laneXs,
                    hasResolvedTarget,
                    resolutionScores,
                    requestedAdditionalLanes,
                    preferredLaneX);
                for (int i = 0; i < selectedCandidateIndices.Count; i++)
                {
                    ProjectileLaneCandidate candidate = laneCandidates[selectedCandidateIndices[i]];
                    assignments.Add(new ProjectileLaneAssignment
                    {
                        LanePoint = candidate.LanePosition,
                        TargetInfo = candidate.TargetInfo?.Clone()
                    });
                }
            }

            while (assignments.Count < laneCount)
            {
                assignments.Add(new ProjectileLaneAssignment
                {
                    LanePoint = ResolveFallbackProjectileTarget(mobItem, attack, targetX, targetY, assignments.Count, laneCount, sourceFacesRight)
                });
            }

            return assignments;
        }

        internal static Vector2 ResolvePrimaryProjectileLanePoint(
            IReadOnlyList<Vector2> lanePositions,
            Vector2 targetPoint)
        {
            if (lanePositions == null || lanePositions.Count == 0)
            {
                return targetPoint;
            }

            int bestIndex = 0;
            float bestScore = ScoreLaneTarget(lanePositions[0], targetPoint);
            for (int i = 1; i < lanePositions.Count; i++)
            {
                float score = ScoreLaneTarget(lanePositions[i], targetPoint);
                if (score >= bestScore)
                {
                    continue;
                }

                bestScore = score;
                bestIndex = i;
            }

            return lanePositions[bestIndex];
        }

        private static int ResolveProjectileLaneCount(MobAttackEntry attack)
        {
            return ResolveProjectileLaneCount(attack, packetMultiTargetForBall: null, hasPrimaryProjectileLane: false);
        }

        internal static int ResolveProjectileLaneCount(
            MobAttackEntry attack,
            IReadOnlyList<Point> packetMultiTargetForBall,
            bool hasPrimaryProjectileLane)
        {
            int authoredCount = attack != null
                ? Math.Max(attack.ProjectileCount, attack.AttackCount)
                : 0;
            int packetExtraCount = packetMultiTargetForBall?.Count ?? 0;
            int packetOwnedCount = packetExtraCount > 0
                ? packetExtraCount + (hasPrimaryProjectileLane ? 1 : 0)
                : 0;
            return Math.Max(1, Math.Max(authoredCount, packetOwnedCount));
        }

        private List<Vector2> BuildProjectileLanePositions(
            MobItem mobItem,
            MobAttackEntry attack,
            float? targetX,
            float? targetY,
            int laneCount,
            bool sourceFacesRight)
        {
            var lanePositions = new List<Vector2>(Math.Max(0, laneCount));
            if (mobItem == null || attack == null || laneCount <= 0)
            {
                return lanePositions;
            }

            if (attack.HasRangeBounds)
            {
                float left = GetRelativeLeft(mobItem, true, attack.RangeLeft, attack.RangeRight, sourceFacesRight);
                float right = GetRelativeRight(mobItem, true, attack.RangeLeft, attack.RangeRight, sourceFacesRight);
                float y = targetY ?? (mobItem.CurrentY + ((attack.RangeTop + attack.RangeBottom) * 0.5f));
                int slotCount = Math.Max(Math.Max(1, attack.AreaCount), laneCount);
                if (slotCount == 1)
                {
                    lanePositions.Add(new Vector2((left + right) * 0.5f, y));
                    return lanePositions;
                }

                List<float> slotOffsets = BuildRangeSlotOffsets(attack, slotCount);
                if (slotOffsets.Count == 0)
                {
                    slotOffsets.Add(0f);
                }

                float center = (left + right) * 0.5f;
                for (int i = 0; i < slotOffsets.Count; i++)
                {
                    lanePositions.Add(new Vector2(center + slotOffsets[i], y));
                }

                return lanePositions;
            }

            for (int i = 0; i < laneCount; i++)
            {
                lanePositions.Add(ResolveFallbackProjectileTarget(mobItem, attack, targetX, targetY, i, laneCount, sourceFacesRight));
            }

            return lanePositions;
        }

        private static Vector2 ResolveFallbackProjectileTarget(
            MobItem mobItem,
            MobAttackEntry attack,
            float? targetX,
            float? targetY,
            int laneIndex,
            int laneCount,
            bool sourceFacesRight)
        {
            float spread = laneCount <= 1 ? 0f : (laneIndex - (laneCount - 1) / 2f) * 45f;
            float resolvedTargetX = targetX ?? (mobItem.CurrentX + (sourceFacesRight ? attack.Range : -attack.Range));
            float resolvedTargetY = targetY ?? mobItem.CurrentY - 20f;
            return new Vector2(resolvedTargetX + spread, resolvedTargetY);
        }

        private Vector2 ResolveGroundPoint(float x, float preferredY)
        {
            float groundedY = _groundResolver?.Invoke(x, preferredY) ?? preferredY;
            return new Vector2(x, groundedY);
        }

        private static Vector2 ResolveProjectileSpawnPoint(MobItem mobItem, MobAttackEntry attack, bool sourceFacesRight)
        {
            if (mobItem == null)
            {
                return Vector2.Zero;
            }

            if (attack?.HasRangeOrigin == true)
            {
                float originX = sourceFacesRight
                    ? mobItem.CurrentX + attack.RangeOriginX
                    : mobItem.CurrentX - attack.RangeOriginX;
                float originY = mobItem.CurrentY + attack.RangeOriginY;
                return new Vector2(originX, originY);
            }

            return new Vector2(
                mobItem.CurrentX,
                mobItem.CurrentY - Math.Max(20, mobItem.GetVisualHeight(60) / 2f));
        }

        private bool TryResolveProjectileLaneTarget(
            MobItem sourceMob,
            MobAttackEntry attack,
            Vector2 lanePosition,
            MobTargetInfo primaryTargetInfo,
            int currentTime,
            bool sourceFacesRight,
            out MobTargetInfo resolvedTargetInfo,
            out Vector2 resolvedTargetPoint)
        {
            resolvedTargetInfo = null;
            resolvedTargetPoint = lanePosition;

            float bestScore = float.MaxValue;
            Rectangle laneSearch = new Rectangle(
                (int)MathF.Round(lanePosition.X) - 90,
                (int)MathF.Round(lanePosition.Y) - 110,
                180,
                220);

            TryConsiderProjectileLanePlayerTarget(
                attack,
                lanePosition,
                laneSearch,
                sourceFacesRight,
                ref bestScore,
                ref resolvedTargetInfo,
                ref resolvedTargetPoint);
            TryConsiderProjectileLanePuppetTarget(
                attack,
                primaryTargetInfo,
                lanePosition,
                laneSearch,
                sourceFacesRight,
                ref bestScore,
                ref resolvedTargetInfo,
                ref resolvedTargetPoint);
            TryConsiderProjectileLaneMobTarget(
                sourceMob,
                primaryTargetInfo,
                lanePosition,
                laneSearch,
                currentTime,
                sourceFacesRight,
                ref bestScore,
                ref resolvedTargetInfo,
                ref resolvedTargetPoint);

            return resolvedTargetInfo != null;
        }

        private void TryConsiderProjectileLanePlayerTarget(
            MobAttackEntry attack,
            Vector2 lanePosition,
            Rectangle laneSearch,
            bool sourceFacesRight,
            ref float bestScore,
            ref MobTargetInfo resolvedTargetInfo,
            ref Vector2 resolvedTargetPoint)
        {
            if (_playerHitboxAccessor == null)
            {
                return;
            }

            Rectangle playerHitbox = _playerHitboxAccessor();
            if (playerHitbox.IsEmpty || !IntersectsOrNear(laneSearch, playerHitbox, 50f))
            {
                return;
            }

            var playerTarget = new MobTargetInfo
            {
                TargetType = MobTargetType.Player,
                IsValid = true
            };

            Vector2 candidatePoint = ResolveProjectileDestinationPoint(playerHitbox, lanePosition.Y, sourceFacesRight);
            float candidateScore = ScoreLaneTarget(lanePosition, candidatePoint);
            if (candidateScore >= bestScore)
            {
                return;
            }

            playerTarget.TargetX = candidatePoint.X;
            playerTarget.TargetY = candidatePoint.Y;
            bestScore = candidateScore;
            resolvedTargetInfo = playerTarget;
            resolvedTargetPoint = candidatePoint;
        }

        private void TryConsiderProjectileLanePuppetTarget(
            MobAttackEntry attack,
            MobTargetInfo primaryTargetInfo,
            Vector2 lanePosition,
            Rectangle laneSearch,
            bool sourceFacesRight,
            ref float bestScore,
            ref MobTargetInfo resolvedTargetInfo,
            ref Vector2 resolvedTargetPoint)
        {
            IReadOnlyList<PuppetInfo> puppets = _puppetAccessor?.Invoke();
            if (puppets == null)
            {
                return;
            }

            for (int i = 0; i < puppets.Count; i++)
            {
                PuppetInfo puppet = puppets[i];
                if (puppet == null ||
                    !puppet.IsActive ||
                    !CanHitPuppetTarget(attack, puppet, requireGroundedForJumpAttack: false))
                {
                    continue;
                }

                Rectangle puppetHitbox = CreatePuppetHitbox(puppet);
                if (puppetHitbox.IsEmpty || !IntersectsOrNear(laneSearch, puppetHitbox, 50f))
                {
                    continue;
                }

                var candidateTargetInfo = new MobTargetInfo
                {
                    TargetId = puppet.ObjectId,
                    TargetSlotIndex = puppet.SummonSlotIndex,
                    TargetType = MobTargetType.Summoned,
                    IsValid = true
                };

                Vector2 candidatePoint = ResolveProjectileDestinationPoint(puppetHitbox, lanePosition.Y, sourceFacesRight);
                float candidateScore = ScoreLaneTarget(lanePosition, candidatePoint);
                if (candidateScore >= bestScore)
                {
                    continue;
                }

                candidateTargetInfo.TargetX = candidatePoint.X;
                candidateTargetInfo.TargetY = candidatePoint.Y;
                bestScore = candidateScore;
                resolvedTargetInfo = candidateTargetInfo;
                resolvedTargetPoint = candidatePoint;
            }
        }

        private void TryConsiderProjectileLaneMobTarget(
            MobItem sourceMob,
            MobTargetInfo primaryTargetInfo,
            Vector2 lanePosition,
            Rectangle laneSearch,
            int currentTime,
            bool sourceFacesRight,
            ref float bestScore,
            ref MobTargetInfo resolvedTargetInfo,
            ref Vector2 resolvedTargetPoint)
        {
            IReadOnlyList<MobItem> mobs = _mobListAccessor?.Invoke();
            if (mobs == null)
            {
                return;
            }

            for (int i = 0; i < mobs.Count; i++)
            {
                MobItem mob = mobs[i];
                if (mob?.AI == null || mob.AI.IsDead || ReferenceEquals(mob, sourceMob))
                {
                    continue;
                }

                if (!CanApplyMobVsMobDamage(sourceMob, mob))
                {
                    continue;
                }

                Rectangle mobHitbox = SelectBestProjectileLaneBodyHitbox(
                    mob.GetBodyHitboxes(currentTime),
                    laneSearch,
                    lanePosition,
                    sourceFacesRight);
                if (mobHitbox.IsEmpty)
                {
                    continue;
                }

                var candidateTargetInfo = new MobTargetInfo
                {
                    TargetId = mob.PoolId,
                    TargetType = MobTargetType.Mob,
                    IsValid = true
                };

                Vector2 candidatePoint = ResolveProjectileDestinationPoint(mobHitbox, lanePosition.Y, sourceFacesRight);
                float candidateScore = ScoreLaneTarget(lanePosition, candidatePoint);
                if (candidateScore >= bestScore)
                {
                    continue;
                }

                candidateTargetInfo.TargetX = candidatePoint.X;
                candidateTargetInfo.TargetY = candidatePoint.Y;
                bestScore = candidateScore;
                resolvedTargetInfo = candidateTargetInfo;
                resolvedTargetPoint = candidatePoint;
            }
        }

        private Vector2 ResolveProjectileDestination(
            MobItem sourceMob,
            MobTargetInfo targetInfo,
            Vector2 spawn,
            int currentTime)
        {
            Rectangle targetHitbox = GetTargetHitbox(targetInfo, currentTime);
            if (!targetHitbox.IsEmpty)
            {
                bool sourceFacesRight = ResolveLiveMobSourceFacingRight(sourceMob);
                return ResolveProjectileDestinationPoint(targetHitbox, spawn.Y, sourceFacesRight);
            }

            return new Vector2(targetInfo?.TargetX ?? spawn.X, targetInfo?.TargetY ?? spawn.Y);
        }

        private static Vector2 ResolveProjectileDestinationPoint(Rectangle targetHitbox, float sourceY, bool sourceFacesRight)
        {
            return ResolveLockedTargetAdmissionPoint(targetHitbox, sourceY, sourceFacesRight);
        }

        internal static Vector2 ResolveProjectileTravelDestination(
            Vector2 spawn,
            Vector2 target,
            bool sourceFacesRight,
            int rangeRadius)
        {
            if (rangeRadius <= 0)
            {
                return target;
            }

            return ResolveClientSetBallDestPoint(spawn, target, sourceFacesRight, rangeRadius);
        }

        internal static Vector2 ResolveClientSetBallDestPoint(
            Vector2 start,
            Vector2 target,
            bool sourceFacesRight,
            int rangeRadius)
        {
            if (rangeRadius <= 0)
            {
                return target;
            }

            float signedForwardDelta = sourceFacesRight
                ? target.X - start.X
                : start.X - target.X;
            float adjustedTargetX = target.X;
            float adjustedTargetY = target.Y;
            float verticalDelta = adjustedTargetY - start.Y;

            if (signedForwardDelta <= 0f)
            {
                signedForwardDelta = 1f;
                adjustedTargetX = start.X + (sourceFacesRight ? 1f : -1f);
                adjustedTargetY = start.Y;
                verticalDelta = 0f;
            }
            else
            {
                float maxVerticalDelta = signedForwardDelta * 0.6f;
                if (Math.Abs(verticalDelta) > maxVerticalDelta)
                {
                    verticalDelta = Math.Sign(verticalDelta) * maxVerticalDelta;
                    adjustedTargetY = start.Y + verticalDelta;
                }
            }

            float horizontalDelta = adjustedTargetX - start.X;
            float distance = MathF.Sqrt((horizontalDelta * horizontalDelta) + (verticalDelta * verticalDelta));
            if (distance <= 0.0001f)
            {
                return new Vector2((int)start.X, (int)start.Y);
            }

            float scale = rangeRadius / distance;
            return new Vector2(
                (int)(start.X + (horizontalDelta * scale)),
                (int)(start.Y + (verticalDelta * scale)));
        }

        internal static int ResolveProjectileTravelTimeMs(
            Vector2 spawn,
            Vector2 target,
            int rangeRadius,
            int bulletSpeed)
        {
            if (rangeRadius > 0 && bulletSpeed > 0)
            {
                // CMob::DoAttack seeds MobBullet end time from range/r * 600 / nBulletSpeed
                // instead of the raw clamped destination distance.
                return Math.Max(0, (int)(rangeRadius * 600f / bulletSpeed));
            }

            float resolvedSpeed = Math.Max(220f, bulletSpeed > 0 ? bulletSpeed : 320f);
            float travelDistance = Vector2.Distance(spawn, target);
            return Math.Max(250, (int)MathF.Round(travelDistance / resolvedSpeed * 1000f));
        }

        internal static Vector2 ResolveProjectilePositionAtTime(
            Vector2 launchPoint,
            Vector2 targetPoint,
            int launchTime,
            int expireTime,
            int currentTime)
        {
            if (!HasClientTickReached(currentTime, launchTime))
            {
                return launchPoint;
            }

            if (!HasClientTickReached(expireTime, launchTime))
            {
                return targetPoint;
            }

            int elapsedMs = ResolveClientTickElapsed(currentTime, launchTime);
            int durationMs = ResolveClientTickElapsed(expireTime, launchTime);
            if (durationMs <= 0)
            {
                return targetPoint;
            }

            float progress = MathHelper.Clamp(
                elapsedMs / (float)durationMs,
                0f,
                1f);
            return Vector2.Lerp(launchPoint, targetPoint, progress);
        }

        internal static List<int> BuildAreaAttackRandomDelaySequence(
            IReadOnlyList<int> groupTargetCounts,
            int randomDelayWindow,
            Random random = null)
        {
            var randomDelays = new List<int>();
            if (groupTargetCounts == null || groupTargetCounts.Count == 0)
            {
                return randomDelays;
            }

            Random resolvedRandom = random ?? Random.Shared;
            for (int i = 0; i < groupTargetCounts.Count; i++)
            {
                int targetCount = Math.Max(0, groupTargetCounts[i]);
                if (targetCount == 0)
                {
                    continue;
                }

                int slotDelay = randomDelayWindow > 0 ? resolvedRandom.Next(randomDelayWindow) : 0;
                for (int targetIndex = 0; targetIndex < targetCount; targetIndex++)
                {
                    randomDelays.Add(slotDelay);
                }
            }

            return randomDelays;
        }

        internal static List<int> BuildAreaAttackDelaySequenceFromSlotDelays(
            IReadOnlyList<int> groupTargetCounts,
            IReadOnlyList<int> slotDelays)
        {
            var expandedDelays = new List<int>();
            if (groupTargetCounts == null || groupTargetCounts.Count == 0)
            {
                return expandedDelays;
            }

            for (int i = 0; i < groupTargetCounts.Count; i++)
            {
                int targetCount = Math.Max(0, groupTargetCounts[i]);
                if (targetCount == 0)
                {
                    continue;
                }

                int slotDelay = slotDelays != null && i < slotDelays.Count
                    ? Math.Max(0, slotDelays[i])
                    : 0;
                for (int targetIndex = 0; targetIndex < targetCount; targetIndex++)
                {
                    expandedDelays.Add(slotDelay);
                }
            }

            return expandedDelays;
        }

        internal static int ResolveGroundWarningStartTime(int currentTime, int areaStartDelay)
        {
            return currentTime + Math.Max(0, areaStartDelay);
        }

        internal static bool ShouldDrawGroundWarning(int currentTime, int warningStartTime)
        {
            return HasClientTickReached(currentTime, warningStartTime);
        }

        internal static List<Vector2> ExtractPacketProjectileLanePoints(
            IReadOnlyList<Point> packetMultiTargetForBall,
            int requestedCount)
        {
            var packetLanePoints = new List<Vector2>();
            if (packetMultiTargetForBall == null || requestedCount <= 0)
            {
                return packetLanePoints;
            }

            int count = Math.Min(requestedCount, packetMultiTargetForBall.Count);
            for (int i = 0; i < count; i++)
            {
                Point point = packetMultiTargetForBall[i];
                packetLanePoints.Add(new Vector2(point.X, point.Y));
            }

            return packetLanePoints;
        }

        internal static Vector2 ResolvePacketProjectileLanePoint(Vector2 packetLanePoint)
        {
            // Packet-owned m_aMultiTargetForBall points are already client-selected
            // ball destinations. Live body resolution may attach impact ownership,
            // but it must not move the authored lane away from the packet point.
            return packetLanePoint;
        }

        private PendingAttackPacketOverrides TryConsumeAttackPacketOverrides(MobItem mobItem, MobAttackEntry attack, int currentTime)
        {
            if (mobItem == null || attack == null || mobItem.PoolId <= 0)
            {
                return null;
            }

            if (!_pendingAttackPacketOverrides.TryGetValue(mobItem.PoolId, out PendingAttackPacketOverrides packetOverrides))
            {
                return null;
            }

            if (HasClientTickReachedOptional(currentTime, packetOverrides.ExpireTime))
            {
                _pendingAttackPacketOverrides.Remove(mobItem.PoolId);
                return null;
            }

            if (!ShouldApplyPacketOverrideToCurrentAttack(packetOverrides.AttackId, attack.AttackId))
            {
                _pendingAttackPacketOverrides.Remove(mobItem.PoolId);
                return null;
            }

            _pendingAttackPacketOverrides.Remove(mobItem.PoolId);
            return packetOverrides;
        }

        internal static bool ShouldApplyPacketOverrideToCurrentAttack(int packetAttackId, int currentAttackId)
        {
            return packetAttackId > 0 && packetAttackId == currentAttackId;
        }

        private static float ScoreLaneTarget(Vector2 lanePosition, Vector2 candidatePoint)
        {
            return Vector2.DistanceSquared(lanePosition, candidatePoint);
        }

        internal static List<int> SelectProjectileLaneIndices(
            IReadOnlyList<float> laneXs,
            IReadOnlyList<bool> hasResolvedTarget,
            IReadOnlyList<float> resolutionScores,
            int requestedCount,
            float preferredX)
        {
            var selected = new List<int>();
            if (laneXs == null || requestedCount <= 0)
            {
                return selected;
            }

            int candidateCount = laneXs.Count;
            if (candidateCount == 0)
            {
                return selected;
            }

            requestedCount = Math.Min(requestedCount, candidateCount);
            var available = new List<int>(candidateCount);
            for (int i = 0; i < candidateCount; i++)
            {
                available.Add(i);
            }

            available.Sort((leftIndex, rightIndex) =>
            {
                bool leftResolved = hasResolvedTarget != null &&
                    leftIndex < hasResolvedTarget.Count &&
                    hasResolvedTarget[leftIndex];
                bool rightResolved = hasResolvedTarget != null &&
                    rightIndex < hasResolvedTarget.Count &&
                    hasResolvedTarget[rightIndex];
                if (leftResolved != rightResolved)
                {
                    return leftResolved ? -1 : 1;
                }

                float leftResolutionScore = resolutionScores != null &&
                    leftIndex < resolutionScores.Count
                    ? resolutionScores[leftIndex]
                    : float.MaxValue;
                float rightResolutionScore = resolutionScores != null &&
                    rightIndex < resolutionScores.Count
                    ? resolutionScores[rightIndex]
                    : float.MaxValue;
                int resolutionComparison = leftResolutionScore.CompareTo(rightResolutionScore);
                if (resolutionComparison != 0)
                {
                    return resolutionComparison;
                }

                float leftPreferredScore = Math.Abs(laneXs[leftIndex] - preferredX);
                float rightPreferredScore = Math.Abs(laneXs[rightIndex] - preferredX);
                int preferredComparison = leftPreferredScore.CompareTo(rightPreferredScore);
                if (preferredComparison != 0)
                {
                    return preferredComparison;
                }

                return leftIndex.CompareTo(rightIndex);
            });

            for (int i = 0; i < requestedCount; i++)
            {
                selected.Add(available[i]);
            }

            selected.Sort();
            return selected;
        }

        private static bool IntersectsOrNear(Rectangle searchRect, Rectangle targetRect, float padding)
        {
            if (searchRect.Intersects(targetRect))
            {
                return true;
            }

            int roundedPadding = (int)MathF.Round(padding);
            Rectangle paddedRect = new Rectangle(
                targetRect.X - roundedPadding,
                targetRect.Y - roundedPadding,
                targetRect.Width + (roundedPadding * 2),
                targetRect.Height + (roundedPadding * 2));
            return searchRect.Intersects(paddedRect);
        }

        private MobTargetInfo ResolveAttackTarget(
            MobItem mobItem,
            float? playerX,
            float? playerY,
            int currentTime,
            MobTargetInfo packetTargetOverride = null)
        {
            MobTargetInfo packetTarget = ResolveLiveTarget(packetTargetOverride, currentTime, playerX, playerY);
            if (packetTarget?.IsValid == true)
            {
                return packetTarget;
            }

            MobTargetInfo target = mobItem?.AI?.Target;
            MobTargetInfo liveTarget = ResolveLiveTarget(target, currentTime, playerX, playerY);
            if (liveTarget?.IsValid == true)
            {
                return liveTarget;
            }

            if (playerX.HasValue && playerY.HasValue)
            {
                return new MobTargetInfo
                {
                    TargetType = MobTargetType.Player,
                    TargetX = playerX.Value,
                    TargetY = playerY.Value,
                    IsValid = true
                };
            }

            return null;
        }

        private MobTargetInfo ResolveLiveTarget(
            MobTargetInfo targetInfo,
            int currentTime,
            float? fallbackPlayerX,
            float? fallbackPlayerY)
        {
            if (targetInfo?.IsValid != true)
            {
                return null;
            }

            MobTargetInfo resolvedTarget = targetInfo.Clone();
            switch (resolvedTarget.TargetType)
            {
                case MobTargetType.Player:
                    Rectangle playerHitbox = _playerHitboxAccessor?.Invoke() ?? Rectangle.Empty;
                    if (!playerHitbox.IsEmpty)
                    {
                        resolvedTarget.TargetX = (playerHitbox.Left + playerHitbox.Right) * 0.5f;
                        resolvedTarget.TargetY = playerHitbox.Bottom;
                        return resolvedTarget;
                    }

                    if (fallbackPlayerX.HasValue && fallbackPlayerY.HasValue)
                    {
                        resolvedTarget.TargetX = fallbackPlayerX.Value;
                        resolvedTarget.TargetY = fallbackPlayerY.Value;
                        return resolvedTarget;
                    }

                    return null;

                case MobTargetType.Summoned:
                    PuppetInfo puppet = FindTargetPuppet(resolvedTarget);
                    if (puppet == null)
                    {
                        return null;
                    }

                    resolvedTarget.TargetId = puppet.ObjectId;
                    resolvedTarget.TargetSlotIndex = puppet.SummonSlotIndex;
                    resolvedTarget.TargetX = puppet.X;
                    resolvedTarget.TargetY = puppet.Y;
                    return resolvedTarget;

                case MobTargetType.Mob:
                    MobItem targetMob = _mobAccessor?.Invoke(resolvedTarget.TargetId);
                    if (targetMob?.AI == null || targetMob.AI.IsDead)
                    {
                        return null;
                    }

                    Rectangle targetHitbox = targetMob.GetBodyHitbox(currentTime);
                    if (!targetHitbox.IsEmpty)
                    {
                        resolvedTarget.TargetX = (targetHitbox.Left + targetHitbox.Right) * 0.5f;
                        resolvedTarget.TargetY = targetHitbox.Bottom;
                    }
                    else
                    {
                        resolvedTarget.TargetX = targetMob.CurrentX;
                        resolvedTarget.TargetY = targetMob.CurrentY;
                    }

                    return resolvedTarget;

                default:
                    return null;
            }
        }

        private void ScheduleMobHitEffect(
            List<IDXObject> frames,
            string sourceUol,
            Vector2 position,
            bool flip,
            int triggerTime,
            AnimationEffects animationEffects,
            int currentTime)
        {
            if (frames == null || frames.Count == 0)
            {
                return;
            }

            if (HasClientTickReached(currentTime, triggerTime))
            {
                animationEffects?.AddMobOwnedAttackHit(frames, sourceUol, position.X, position.Y, flip, currentTime);
                return;
            }

            _scheduledMobVisualEffects.Add(new ScheduledMobVisualEffect
            {
                Frames = frames,
                Position = position,
                TriggerTime = triggerTime,
                Flip = flip,
                SourceUol = sourceUol,
                IsAttackHit = true
            });
        }

        private void ScheduleMobHitEffect(
            List<IDXObject> frames,
            string sourceUol,
            Func<Vector2> getPosition,
            Func<bool> getFlip,
            Vector2 fallbackPosition,
            bool fallbackFlip,
            int triggerTime,
            AnimationEffects animationEffects,
            int currentTime)
        {
            if (frames == null || frames.Count == 0)
            {
                return;
            }

            if (HasClientTickReached(currentTime, triggerTime))
            {
                animationEffects?.AddMobOwnedAttachedAttackHit(
                    frames,
                    sourceUol,
                    getPosition,
                    getFlip,
                    fallbackPosition.X,
                    fallbackPosition.Y,
                    fallbackFlip,
                    currentTime);
                return;
            }

            _scheduledMobAttachedVisualEffects.Add(new ScheduledMobAttachedVisualEffect
            {
                Frames = frames,
                GetPosition = getPosition,
                GetFlip = getFlip,
                FallbackPosition = fallbackPosition,
                FallbackFlip = fallbackFlip,
                TriggerTime = triggerTime,
                SourceUol = sourceUol
            });
        }

        internal static bool ShouldAttachMobHitEffect(MobAnimationSet.AttackInfoMetadata attackInfo, int sourceFrameIndex)
        {
            return attackInfo?.ResolveHitAttachForHitAnimationFrame(sourceFrameIndex) == true;
        }

        internal static string BuildMobAttackEffectSourceUol(MobItem mobItem, string attackAction, string effectNodeName = "effect")
        {
            return BuildMobAttackEffectSourceUol(mobItem?.MobId ?? 0, attackAction, effectNodeName);
        }

        internal static string BuildMobAttackEffectSourceUol(int mobId, string attackAction, string effectNodeName = "effect")
        {
            mobId = Math.Max(0, mobId);
            string imageName = mobId.ToString("D7", CultureInfo.InvariantCulture);
            string actionName = string.IsNullOrWhiteSpace(attackAction)
                ? "attack1"
                : attackAction.Trim();
            string nodeName = string.IsNullOrWhiteSpace(effectNodeName)
                ? "effect"
                : effectNodeName.Trim();
            return $"Mob/{imageName}.img/{actionName}/info/{nodeName}";
        }

        internal static string BuildMobAttackHitSourceUol(
            MobItem mobItem,
            string attackAction,
            MobAnimationSet.AttackHitEffectEntry hitEntry)
        {
            return BuildMobAttackHitSourceUol(mobItem?.MobId ?? 0, attackAction, hitEntry);
        }

        internal static string BuildMobAttackHitSourceUol(
            int mobId,
            string attackAction,
            MobAnimationSet.AttackHitEffectEntry hitEntry)
        {
            mobId = Math.Max(0, mobId);
            string imageName = mobId.ToString("D7", CultureInfo.InvariantCulture);
            string actionName = string.IsNullOrWhiteSpace(attackAction)
                ? "attack1"
                : attackAction.Trim();
            if (hitEntry?.IsAttackFrameOwned == true)
            {
                return $"Mob/{imageName}.img/{actionName}/{Math.Max(0, hitEntry.SourceFrameIndex).ToString(CultureInfo.InvariantCulture)}/hit";
            }

            return $"Mob/{imageName}.img/{actionName}/info/hit";
        }

        internal static int ResolveMobAttackHitEffectTriggerTime(int currentTime, MobAnimationSet.AttackInfoMetadata attackInfo)
        {
            return unchecked(currentTime + Math.Max(0, attackInfo?.HitAfterMs ?? 0));
        }

        private bool TryResolveAttachedHitEffectTarget(
            MobTargetInfo targetInfo,
            int currentTime,
            out Func<Vector2> getPosition,
            out Func<bool> getFlip,
            out Vector2 fallbackPosition,
            out bool fallbackFlip)
        {
            getPosition = null;
            getFlip = null;
            fallbackPosition = Vector2.Zero;
            fallbackFlip = false;

            if (targetInfo == null)
            {
                return false;
            }

            if (targetInfo.TargetType == MobTargetType.Player)
            {
                Rectangle playerHitbox = _playerHitboxAccessor?.Invoke() ?? Rectangle.Empty;
                if (playerHitbox.IsEmpty)
                {
                    return false;
                }

                Vector2 resolvedFallbackPosition = GetHitboxCenter(playerHitbox);
                fallbackPosition = resolvedFallbackPosition;
                getPosition = () => GetHitboxCenter(_playerHitboxAccessor?.Invoke() ?? playerHitbox);
                getFlip = () => false;
                return true;
            }

            if (targetInfo.TargetType == MobTargetType.Summoned)
            {
                PuppetInfo puppet = FindTargetPuppet(targetInfo);
                if (puppet == null)
                {
                    return false;
                }

                Vector2 resolvedFallbackPosition = GetHitboxCenter(CreatePuppetHitbox(puppet));
                fallbackPosition = resolvedFallbackPosition;
                getPosition = () =>
                {
                    PuppetInfo livePuppet = FindTargetPuppet(targetInfo);
                    return livePuppet != null
                        ? GetHitboxCenter(CreatePuppetHitbox(livePuppet))
                        : resolvedFallbackPosition;
                };
                getFlip = () => false;
                return true;
            }

            if (targetInfo.TargetType != MobTargetType.Mob)
            {
                return false;
            }

            MobItem targetMob = _mobAccessor?.Invoke(targetInfo.TargetId);
            Rectangle targetHitbox = targetMob?.AI != null && !targetMob.AI.IsDead
                ? targetMob.GetBodyHitbox(currentTime)
                : Rectangle.Empty;
            if (targetHitbox.IsEmpty)
            {
                return false;
            }

            Vector2 resolvedMobFallbackPosition = GetHitboxCenter(targetHitbox);
            bool resolvedMobFallbackFlip = targetMob?.MovementInfo?.FlipX ?? false;
            fallbackPosition = resolvedMobFallbackPosition;
            fallbackFlip = resolvedMobFallbackFlip;
            getPosition = () =>
            {
                MobItem liveMob = _mobAccessor?.Invoke(targetInfo.TargetId);
                int liveTime = _currentUpdateTime > 0 ? _currentUpdateTime : currentTime;
                Rectangle liveHitbox = liveMob?.AI != null && !liveMob.AI.IsDead
                    ? liveMob.GetBodyHitbox(liveTime)
                    : Rectangle.Empty;
                return liveHitbox.IsEmpty ? resolvedMobFallbackPosition : GetHitboxCenter(liveHitbox);
            };
            getFlip = () => _mobAccessor?.Invoke(targetInfo.TargetId)?.MovementInfo?.FlipX ?? resolvedMobFallbackFlip;
            return true;
        }

        private static Vector2 GetHitboxCenter(Rectangle hitbox)
        {
            return new Vector2(
                hitbox.Left + hitbox.Width / 2f,
                hitbox.Top + hitbox.Height / 2f);
        }

        private bool TryApplyPuppetHit(
            MobItem sourceMob,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            Rectangle hitbox,
            int currentTime,
            bool requireGroundedForJumpAttack)
        {
            if (hitbox.IsEmpty || targetInfo?.TargetType != MobTargetType.Summoned)
            {
                return false;
            }

            PuppetInfo puppet = FindTargetPuppet(targetInfo);
            if (puppet == null ||
                !CanHitPuppetTarget(attack, puppet, requireGroundedForJumpAttack) ||
                !CreatePuppetHitbox(puppet).Intersects(hitbox))
            {
                return false;
            }

            _onPuppetHit?.Invoke(puppet, sourceMob, attack, currentTime);
            return true;
        }

        private bool TryApplyLockedTargetImpact(
            MobItem sourceMob,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            int currentTime,
            PlayerManager playerManager = null,
            bool suppressNotEnemyMobLocalPlayerHit = true)
        {
            if (targetInfo == null)
            {
                return false;
            }

            if (targetInfo.TargetType == MobTargetType.Player)
            {
                if (playerManager?.Combat == null || !playerManager.IsPlayerActive)
                {
                    return false;
                }

                if (suppressNotEnemyMobLocalPlayerHit && !CanApplyLocalPlayerDelayedAttackHit(sourceMob))
                {
                    return false;
                }

                Rectangle playerHitbox = _playerHitboxAccessor?.Invoke() ?? playerManager.Player.GetHitbox();
                if (playerHitbox.IsEmpty)
                {
                    return false;
                }

                return playerManager.Combat.TryApplyMobHit(
                    sourceMob,
                    playerHitbox,
                    currentTime,
                    attack);
            }

            if (targetInfo.TargetType == MobTargetType.Summoned)
            {
                PuppetInfo puppet = FindTargetPuppet(targetInfo);
                if (puppet == null || !CanHitPuppetTarget(attack, puppet, requireGroundedForJumpAttack: false))
                {
                    return false;
                }

                _onPuppetHit?.Invoke(puppet, sourceMob, attack, currentTime);
                return true;
            }

            if (targetInfo.TargetType != MobTargetType.Mob)
            {
                return false;
            }

            MobItem targetMob = _mobAccessor?.Invoke(targetInfo.TargetId);
            if (targetMob?.AI == null || targetMob.AI.IsDead || ReferenceEquals(targetMob, sourceMob))
            {
                return false;
            }

            if (!CanApplyMobVsMobDamage(sourceMob, targetMob))
            {
                return false;
            }

            return ApplyMobDamage(sourceMob, attack, targetMob, currentTime);
        }

        private bool CanQueueLockedTargetAttack(MobItem sourceMob, MobAttackEntry attack, MobTargetInfo targetInfo, int currentTime, bool sourceFacesRight)
        {
            if (sourceMob == null || attack == null || targetInfo?.IsValid != true)
            {
                return false;
            }

            if (!TryGetLockedTargetAdmissionSource(sourceMob, attack, sourceFacesRight, out Vector2 sourcePoint))
            {
                Rectangle fallbackAdmissionArea = BuildAttackAdmissionArea(sourceMob, attack, sourceFacesRight);
                if (fallbackAdmissionArea.IsEmpty)
                {
                    return true;
                }

                Rectangle fallbackTargetHitbox = GetTargetHitbox(targetInfo, currentTime);
                if (!fallbackTargetHitbox.IsEmpty)
                {
                    return fallbackAdmissionArea.Intersects(fallbackTargetHitbox);
                }

                Point fallbackTargetPoint = new Point(
                    (int)MathF.Round(targetInfo.TargetX),
                    (int)MathF.Round(targetInfo.TargetY));
                return fallbackAdmissionArea.Contains(fallbackTargetPoint);
            }

            Rectangle targetHitbox = GetTargetHitbox(targetInfo, currentTime);
            if (!targetHitbox.IsEmpty)
            {
                Vector2 targetPoint = ResolveLockedTargetAdmissionPoint(
                    targetHitbox,
                    sourcePoint.Y,
                    sourceFacesRight);

                float distanceSquared = Vector2.DistanceSquared(sourcePoint, targetPoint);
                float maxDistance = ResolveLockedTargetAdmissionDistanceLimit(attack, targetInfo);
                if (maxDistance < 0f)
                {
                    return false;
                }

                return distanceSquared <= (maxDistance * maxDistance);
            }

            Vector2 fallbackPoint = new Vector2(targetInfo.TargetX, targetInfo.TargetY);
            float fallbackDistanceSquared = Vector2.DistanceSquared(sourcePoint, fallbackPoint);
            float fallbackMaxDistance = ResolveLockedTargetAdmissionDistanceLimit(attack, targetInfo);
            if (fallbackMaxDistance < 0f)
            {
                return false;
            }

            return fallbackDistanceSquared <= (fallbackMaxDistance * fallbackMaxDistance);
        }

        internal static float ResolveLockedTargetAdmissionDistanceLimit(MobAttackEntry attack, MobTargetInfo targetInfo)
        {
            if (attack == null)
            {
                return -1f;
            }

            int authoredRange = attack.RangeRadius != 0 ? attack.RangeRadius : attack.Range;
            if (targetInfo?.TargetType != MobTargetType.Summoned)
            {
                authoredRange = Math.Abs(authoredRange);
            }

            return authoredRange + 10f;
        }

        private static bool UsesLockedTargetResolution(MobAttackEntry attack, MobTargetInfo targetInfo)
        {
            return attack?.AttackType == 1 && targetInfo != null && targetInfo.IsValid;
        }

        internal bool CanHitPlayerTarget(MobAttackEntry attack, bool requireGroundedForJumpAttack)
        {
            return CanHitPlayerTarget(
                attack,
                requireGroundedForJumpAttack,
                _playerGroundedAccessor?.Invoke() ?? true);
        }

        internal static bool CanHitPlayerTarget(MobAttackEntry attack, bool requireGroundedForJumpAttack, bool isGrounded)
        {
            return !ShouldGateJumpAttackOnGroundedTarget(attack, requireGroundedForJumpAttack) || isGrounded;
        }

        internal static bool CanHitPuppetTarget(MobAttackEntry attack, PuppetInfo puppet, bool requireGroundedForJumpAttack)
        {
            return !ShouldGateJumpAttackOnGroundedTarget(attack, requireGroundedForJumpAttack) || puppet?.IsGrounded == true;
        }

        internal static bool ShouldGateJumpAttackOnGroundedTarget(MobAttackEntry attack, bool requireGroundedForJumpAttack)
        {
            // CMob::ProcessAttack only applies the jumpAttack grounded check in the
            // untargeted direct-rect branch. Locked-target, projectile, and area
            // impact paths still hit airborne player or summoned bodies on overlap.
            return requireGroundedForJumpAttack && attack?.IsJumpAttack == true;
        }

        private bool TryApplyTargetMobHit(
            MobItem sourceMob,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            Rectangle hitbox,
            int currentTime)
        {
            if (hitbox.IsEmpty || targetInfo?.TargetType != MobTargetType.Mob)
            {
                return false;
            }

            MobItem targetMob = _mobAccessor?.Invoke(targetInfo.TargetId);
            if (targetMob?.AI == null || targetMob.AI.IsDead || ReferenceEquals(targetMob, sourceMob))
            {
                return false;
            }

            if (!IntersectsAnyBodyHitbox(targetMob.GetBodyHitboxes(currentTime), hitbox))
            {
                return false;
            }

            if (!CanApplyMobVsMobDamage(sourceMob, targetMob))
            {
                return false;
            }

            return ApplyMobDamage(sourceMob, attack, targetMob, currentTime);
        }

        private bool ApplyAreaPuppetHits(
            MobItem sourceMob,
            MobAttackEntry attack,
            Rectangle hitbox,
            MobTargetInfo targetInfo,
            int currentTime,
            bool requireGroundedForJumpAttack)
        {
            if (hitbox.IsEmpty)
            {
                return false;
            }

            IReadOnlyList<PuppetInfo> puppets = _puppetAccessor?.Invoke();
            if (puppets == null)
            {
                return false;
            }

            int excludedTargetId = targetInfo?.TargetType == MobTargetType.Summoned ? targetInfo.TargetId : 0;
            bool hitAny = false;
            int hitCount = 0;
            CopyItems(puppets, _puppetIterationBuffer);
            for (int i = 0; i < _puppetIterationBuffer.Count; i++)
            {
                PuppetInfo puppet = _puppetIterationBuffer[i];
                if (puppet == null || !puppet.IsActive || puppet.ObjectId == excludedTargetId)
                {
                    continue;
                }

                if (!CanHitPuppetTarget(attack, puppet, requireGroundedForJumpAttack) ||
                    !CreatePuppetHitbox(puppet).Intersects(hitbox))
                {
                    continue;
                }

                _onPuppetHit?.Invoke(puppet, sourceMob, attack, currentTime);
                hitAny = true;
                hitCount++;
                if (hitCount >= ClientProcessAttackMaxSummonRectHits)
                {
                    break;
                }
            }

            _puppetIterationBuffer.Clear();
            return hitAny;
        }

        private bool ApplyAreaMobHits(
            MobItem sourceMob,
            MobAttackEntry attack,
            Rectangle hitbox,
            MobTargetInfo targetInfo,
            int currentTime)
        {
            if (hitbox.IsEmpty)
            {
                return false;
            }

            IReadOnlyList<MobItem> mobs = _mobListAccessor?.Invoke();
            if (mobs == null)
            {
                return false;
            }

            int excludedTargetId = targetInfo?.TargetType == MobTargetType.Mob ? targetInfo.TargetId : 0;
            bool hitAny = false;
            int hitCount = 0;
            CopyItems(mobs, _mobIterationBuffer);
            for (int i = 0; i < _mobIterationBuffer.Count; i++)
            {
                MobItem mob = _mobIterationBuffer[i];
                if (mob?.AI == null || mob.AI.IsDead || ReferenceEquals(mob, sourceMob) || mob.PoolId == excludedTargetId)
                {
                    continue;
                }

                if (!IntersectsAnyBodyHitbox(mob.GetBodyHitboxes(currentTime), hitbox))
                {
                    continue;
                }

                if (!CanApplyMobVsMobDamage(sourceMob, mob))
                {
                    continue;
                }

                hitAny |= ApplyMobDamage(sourceMob, attack, mob, currentTime);
                hitCount++;
                if (hitCount >= ClientProcessAttackMaxMobRectHits)
                {
                    break;
                }
            }

            _mobIterationBuffer.Clear();
            return hitAny;
        }

        private bool ApplyProjectileImpactHits(
            MobItem sourceMob,
            MobAttackEntry attack,
            MobTargetInfo targetInfo,
            Rectangle hitbox,
            int currentTime,
            PlayerManager playerManager)
        {
            if (hitbox.IsEmpty)
            {
                return false;
            }

            bool targetedSummoned = targetInfo?.TargetType == MobTargetType.Summoned;
            bool targetedMob = targetInfo?.TargetType == MobTargetType.Mob;
            bool hitAny =
                TryApplyPuppetHit(sourceMob, attack, targetInfo, hitbox, currentTime, requireGroundedForJumpAttack: false) ||
                TryApplyTargetMobHit(sourceMob, attack, targetInfo, hitbox, currentTime);

            if (ShouldSweepProjectileImpactCollateralTargets(targetedSummoned, targetedMob))
            {
                if (playerManager?.Combat != null &&
                    playerManager.IsPlayerActive &&
                    CanHitPlayerTarget(attack, requireGroundedForJumpAttack: false))
                {
                    hitAny |= playerManager.Combat.TryApplyMobHit(sourceMob, hitbox, currentTime, attack);
                }

                hitAny |= ApplyAreaPuppetHits(sourceMob, attack, hitbox, targetInfo, currentTime, requireGroundedForJumpAttack: false);
                hitAny |= ApplyAreaMobHits(sourceMob, attack, hitbox, targetInfo, currentTime);
            }

            return hitAny;
        }

        internal static bool ShouldSweepProjectileImpactCollateralTargets(bool targetedSummoned, bool targetedMob)
        {
            return !targetedSummoned && !targetedMob;
        }

        internal static bool CanApplyLocalPlayerDelayedAttackHit(MobItem sourceMob)
        {
            return sourceMob?.IsNotEnemyMob != true;
        }

        private static bool ShouldProcessAttackOwner(MobItem sourceMob)
        {
            return ShouldProcessAttackOwner(
                sourceMob?.IsNotAttack == true,
                sourceMob?.AI?.IsDead == true,
                sourceMob?.AI?.IsStunned == true,
                sourceMob?.AI?.IsFrozen == true);
        }

        internal static bool ShouldProcessAttackOwner(bool isNotAttack, bool isDead, bool isStunned, bool isFrozen)
        {
            // CMob::ProcessAttack gates bullet updates and delayed ATTACKENTRY
            // processing for WZ info/notAttack templates and while m_stat.bDisable
            // is set. Stun and freeze are the simulator's explicit client-disable
            // states on the mob status seam.
            return !isNotAttack && !isDead && !isStunned && !isFrozen;
        }

        internal static bool ShouldQueueDoAttackOwner(MobStatusEffect statusEffects, bool isSuspendedState4)
        {
            // CMob::DoAttack returns before resolving AttackInfo when the mob is
            // doomed or under stun/freeze/web/seal, and also when suspended == 4.
            if (isSuspendedState4)
            {
                return false;
            }

            const MobStatusEffect blockingStatus =
                MobStatusEffect.Doom |
                MobStatusEffect.Stun |
                MobStatusEffect.Freeze |
                MobStatusEffect.Web |
                MobStatusEffect.Seal;
            return (statusEffects & blockingStatus) == 0;
        }

        internal static PlayerManager ResolveProjectileLockedImpactPlayerManager(
            MobTargetInfo targetInfo,
            PlayerManager playerManager)
        {
            return targetInfo?.TargetType == MobTargetType.Player ? playerManager : null;
        }

        internal static bool IsEncounterParticipant(bool usesMobCombatLane, bool isTargetingMob)
        {
            return usesMobCombatLane || isTargetingMob;
        }

        internal static bool CanApplyMobVsMobDamage(
            bool sourceUsesMobCombatLane,
            bool sourceIsTargetingMob,
            bool targetUsesMobCombatLane,
            bool targetIsTargetingMob)
        {
            return IsEncounterParticipant(sourceUsesMobCombatLane, sourceIsTargetingMob) &&
                   IsEncounterParticipant(targetUsesMobCombatLane, targetIsTargetingMob);
        }

        private static bool CanApplyMobVsMobDamage(MobItem sourceMob, MobItem targetMob)
        {
            if (sourceMob == null || targetMob == null || ReferenceEquals(sourceMob, targetMob))
            {
                return false;
            }

            return CanApplyMobVsMobDamage(
                sourceMob.UsesMobCombatLane,
                sourceMob.AI?.IsTargetingMob == true,
                targetMob.UsesMobCombatLane,
                targetMob.AI?.IsTargetingMob == true);
        }

        private static Rectangle CreateProjectileImpactHitbox(MobItem sourceMob, MobAttackEntry attack, Vector2 target, bool flip)
        {
            List<IDXObject> hitFrames = sourceMob?.GetAttackHitFrames(attack?.AnimationName);
            IDXObject impactFrame = hitFrames != null && hitFrames.Count > 0 ? hitFrames[0] : null;

            List<IDXObject> projectileFrames = sourceMob?.GetAttackProjectileFrames(attack?.AnimationName);
            IDXObject projectileFrame = projectileFrames != null && projectileFrames.Count > 0 ? projectileFrames[0] : null;
            return CreateProjectileImpactHitbox(impactFrame, projectileFrame, target, flip);
        }

        internal static Rectangle CreateProjectileImpactHitbox(
            IDXObject hitFrame,
            IDXObject projectileFrame,
            Vector2 target,
            bool flip)
        {
            return CreateFrameAnchoredHitbox(hitFrame ?? projectileFrame, target, flip, 16);
        }

        internal static Rectangle CreateFrameAnchoredHitbox(IDXObject frame, Vector2 anchor, bool flip, int minimumSize = 16)
        {
            if (frame == null)
            {
                int fallbackSize = Math.Max(1, minimumSize);
                int fallbackRadius = fallbackSize / 2;
                return new Rectangle(
                    (int)MathF.Round(anchor.X) - fallbackRadius,
                    (int)MathF.Round(anchor.Y) - fallbackRadius,
                    fallbackSize,
                    fallbackSize);
            }

            int width = Math.Max(frame.Width, minimumSize);
            int height = Math.Max(frame.Height, minimumSize);
            int originX = flip
                ? width - Math.Clamp(frame.X, 0, width)
                : Math.Clamp(frame.X, 0, width);
            int originY = Math.Clamp(frame.Y, 0, height);
            return new Rectangle(
                (int)MathF.Round(anchor.X) - originX,
                (int)MathF.Round(anchor.Y) - originY,
                width,
                height);
        }

        internal static Rectangle CreateProjectileTransitHitbox(
            IDXObject frame,
            Vector2 previousAnchor,
            Vector2 currentAnchor,
            bool flip,
            int minimumSize = 16)
        {
            Rectangle previousHitbox = CreateFrameAnchoredHitbox(frame, previousAnchor, flip, minimumSize);
            Rectangle currentHitbox = CreateFrameAnchoredHitbox(frame, currentAnchor, flip, minimumSize);
            return UnionRectangles(previousHitbox, currentHitbox);
        }

        private static Rectangle UnionRectangles(Rectangle left, Rectangle right)
        {
            if (left.IsEmpty)
            {
                return right;
            }

            if (right.IsEmpty)
            {
                return left;
            }

            int unionLeft = Math.Min(left.Left, right.Left);
            int unionTop = Math.Min(left.Top, right.Top);
            int unionRight = Math.Max(left.Right, right.Right);
            int unionBottom = Math.Max(left.Bottom, right.Bottom);
            return new Rectangle(
                unionLeft,
                unionTop,
                Math.Max(1, unionRight - unionLeft),
                Math.Max(1, unionBottom - unionTop));
        }

        private static int ResolveFrameIndex(List<IDXObject> frames, int currentTime, int startTime)
        {
            if (frames == null || frames.Count == 0)
            {
                return 0;
            }

            int elapsed = ResolveClientTickElapsed(currentTime, startTime);
            for (int i = 0; i < frames.Count; i++)
            {
                int delay = Math.Max(1, frames[i]?.Delay ?? 1);
                if (elapsed < delay)
                {
                    return i;
                }

                elapsed -= delay;
            }

            return frames.Count - 1;
        }

        private static bool ApplyMobDamage(MobItem sourceMob, MobAttackEntry attack, MobItem targetMob, int currentTime)
        {
            if (!ShouldAllowDamagedBySelectedMob(sourceMob, targetMob))
            {
                return false;
            }

            if (ShouldMobAttackMissTarget(sourceMob?.AI, targetMob?.AI, Random.Shared.NextDouble()))
            {
                return false;
            }

            int baseDamage = attack?.Damage ?? 0;
            MobDamageType damageType = PlayerCombat.ResolveMobAttackDamageType(attack, isSkillAttack: false);
            int damage = sourceMob?.AI?.CalculateOutgoingDamage(baseDamage, damageType) ?? Math.Max(1, baseDamage);
            damage = Math.Max(1, damage);

            bool died = targetMob.ApplyDamage(
                damage,
                currentTime,
                false,
                sourceMob?.CurrentX,
                sourceMob?.CurrentY,
                originatedFromPlayer: false,
                damageType: damageType,
                attackerId: sourceMob?.PoolId ?? 0,
                attackerTargetType: MobTargetType.Mob,
                attackerExternalTargetSource: MobExternalTargetSource.Encounter);

            int reflectedDamage = ResolveMobReflectDamage(targetMob?.AI, targetMob?.AI?.LastDamageTaken ?? 0, damageType);
            if (reflectedDamage > 0 && sourceMob?.AI != null && !sourceMob.AI.IsDead)
            {
                sourceMob.ApplyDamage(
                    reflectedDamage,
                    currentTime,
                    false,
                    targetMob?.CurrentX,
                    targetMob?.CurrentY,
                    originatedFromPlayer: false,
                    damageType: MobDamageType.Physical,
                    attackerId: targetMob?.PoolId ?? 0,
                    attackerTargetType: MobTargetType.Mob,
                    attackerExternalTargetSource: MobExternalTargetSource.Encounter);
            }

            if (!died &&
                PlayerCombat.ShouldApplyMobAttackKnockback(attack, isSkillAttack: false) &&
                targetMob.MovementInfo != null &&
                sourceMob != null)
            {
                bool knockbackRight = targetMob.CurrentX >= sourceMob.CurrentX;
                float knockbackForce = Math.Max(18f, Math.Min(attack?.Range ?? 18, 48));
                targetMob.MovementInfo.ApplyKnockback(knockbackForce, knockbackRight);
            }

            return true;
        }

        internal static bool ShouldAllowDamagedBySelectedMob(MobItem sourceMob, MobItem targetMob)
        {
            return ShouldAllowDamagedBySelectedMob(sourceMob?.MobId ?? 0, targetMob?.MobData);
        }

        internal static bool ShouldAllowDamagedBySelectedMob(int sourceMobId, MobData targetMobData)
        {
            IReadOnlyList<int> selectedMobIds = targetMobData?.DamagedBySelectedMob;
            if (selectedMobIds == null || selectedMobIds.Count == 0)
            {
                return true;
            }

            if (sourceMobId <= 0)
            {
                return false;
            }

            for (int i = 0; i < selectedMobIds.Count; i++)
            {
                if (selectedMobIds[i] == sourceMobId)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool ShouldMobAttackMissTarget(MobAI sourceMobAI, MobAI targetMobAI, double roll)
        {
            float hitChance = ResolveMobHitChanceAgainstMob(sourceMobAI, targetMobAI);
            return roll > hitChance;
        }

        internal static float ResolveMobHitChanceAgainstMob(MobAI sourceMobAI, MobAI targetMobAI)
        {
            if (sourceMobAI == null)
            {
                return 0.95f;
            }

            if (sourceMobAI.HasStatusEffect(MobStatusEffect.Blind))
            {
                return 0f;
            }

            float hitChance = 0.95f;
            hitChance += Math.Clamp(sourceMobAI.GetStatusEffectValue(MobStatusEffect.ACC) / 100f, -0.35f, 0.35f);

            if (sourceMobAI.HasStatusEffect(MobStatusEffect.Darkness))
            {
                int darknessPenalty = sourceMobAI.GetStatusEffectValue(MobStatusEffect.Darkness);
                if (darknessPenalty <= 0)
                {
                    darknessPenalty = 20;
                }

                hitChance -= Math.Min(0.85f, darknessPenalty / 100f);
            }

            if (targetMobAI != null)
            {
                hitChance -= Math.Clamp(targetMobAI.GetStatusEffectValue(MobStatusEffect.EVA) / 100f, -0.2f, 0.3f);
            }

            return Math.Clamp(hitChance, 0.05f, 0.99f);
        }

        internal static int ResolveMobReflectDamage(MobAI targetMobAI, int inflictedDamage, MobDamageType damageType)
        {
            return targetMobAI?.CalculateReflectedDamageToAttacker(inflictedDamage, damageType) ?? 0;
        }

        private PuppetInfo FindTargetPuppet(MobTargetInfo targetInfo)
        {
            IReadOnlyList<PuppetInfo> puppets = _puppetAccessor?.Invoke();
            if (puppets == null || targetInfo == null)
            {
                return null;
            }

            foreach (PuppetInfo puppet in puppets)
            {
                if (puppet != null && puppet.IsActive && puppet.ObjectId == targetInfo.TargetId)
                {
                    return puppet;
                }
            }

            int slotIndex = targetInfo.TargetSlotIndex >= 0 ? targetInfo.TargetSlotIndex : targetInfo.TargetId;
            if (slotIndex < 0)
            {
                return null;
            }

            foreach (PuppetInfo puppet in puppets)
            {
                if (puppet != null && puppet.IsActive && puppet.SummonSlotIndex == slotIndex)
                {
                    return puppet;
                }
            }

            return null;
        }

        private Rectangle GetTargetHitbox(MobTargetInfo targetInfo, int currentTime)
        {
            if (targetInfo == null)
            {
                return Rectangle.Empty;
            }

            if (targetInfo.TargetType == MobTargetType.Player)
            {
                return _playerHitboxAccessor?.Invoke() ?? Rectangle.Empty;
            }

            if (targetInfo.TargetType == MobTargetType.Summoned)
            {
                PuppetInfo puppet = FindTargetPuppet(targetInfo);
                return puppet != null ? CreatePuppetHitbox(puppet) : Rectangle.Empty;
            }

            if (targetInfo.TargetType != MobTargetType.Mob)
            {
                return Rectangle.Empty;
            }

            MobItem targetMob = _mobAccessor?.Invoke(targetInfo.TargetId);
            return targetMob?.AI != null && !targetMob.AI.IsDead
                ? targetMob.GetBodyHitbox(currentTime)
                : Rectangle.Empty;
        }

        internal static bool IntersectsAnyBodyHitbox(IReadOnlyList<Rectangle> bodyHitboxes, Rectangle hitbox)
        {
            if (bodyHitboxes == null || hitbox.IsEmpty)
            {
                return false;
            }

            for (int i = 0; i < bodyHitboxes.Count; i++)
            {
                if (!bodyHitboxes[i].IsEmpty && bodyHitboxes[i].Intersects(hitbox))
                {
                    return true;
                }
            }

            return false;
        }

        internal static Rectangle SelectBestProjectileLaneBodyHitbox(
            IReadOnlyList<Rectangle> bodyHitboxes,
            Rectangle laneSearch,
            Vector2 lanePosition,
            bool sourceFacesRight)
        {
            if (bodyHitboxes == null)
            {
                return Rectangle.Empty;
            }

            Rectangle bestHitbox = Rectangle.Empty;
            float bestScore = float.MaxValue;
            for (int i = 0; i < bodyHitboxes.Count; i++)
            {
                Rectangle bodyHitbox = bodyHitboxes[i];
                if (bodyHitbox.IsEmpty || !IntersectsOrNear(laneSearch, bodyHitbox, 50f))
                {
                    continue;
                }

                Vector2 candidatePoint = ResolveProjectileDestinationPoint(bodyHitbox, lanePosition.Y, sourceFacesRight);
                float candidateScore = ScoreLaneTarget(lanePosition, candidatePoint);
                if (candidateScore >= bestScore)
                {
                    continue;
                }

                bestScore = candidateScore;
                bestHitbox = bodyHitbox;
            }

            return bestHitbox;
        }

        private static bool TryGetLockedTargetAdmissionSource(MobItem sourceMob, MobAttackEntry attack, bool sourceFacesRight, out Vector2 sourcePoint)
        {
            sourcePoint = Vector2.Zero;
            if (sourceMob == null || attack == null)
            {
                return false;
            }

            if (attack.HasRangeOrigin)
            {
                float originX = sourceFacesRight
                    ? sourceMob.CurrentX + attack.RangeOriginX
                    : sourceMob.CurrentX - attack.RangeOriginX;
                float originY = sourceMob.CurrentY + attack.RangeOriginY;
                sourcePoint = new Vector2(originX, originY);
                return true;
            }

            if (attack.HasRangeBounds)
            {
                float originX = sourceFacesRight
                    ? sourceMob.CurrentX + attack.RangeLeft
                    : sourceMob.CurrentX - attack.RangeLeft;
                float originY = sourceMob.CurrentY + attack.RangeTop;
                sourcePoint = new Vector2(originX, originY);
                return true;
            }

            float fallbackOffsetX = Math.Max(Math.Abs(attack.Range) * 0.5f, 12f);
            float fallbackX = sourceMob.CurrentX + (sourceFacesRight ? fallbackOffsetX : -fallbackOffsetX);
            float fallbackY = sourceMob.CurrentY - Math.Max(attack.AreaHeight * 0.5f, 20f);
            sourcePoint = new Vector2(fallbackX, fallbackY);
            return true;
        }

        private static Vector2 ResolveLockedTargetAdmissionPoint(Rectangle targetHitbox, float sourceY, bool sourceFacesRight)
        {
            float centerX = (targetHitbox.Left + targetHitbox.Right) * 0.5f;
            float anchorX = sourceFacesRight
                ? Math.Min(centerX, targetHitbox.Left + 10f)
                : Math.Max(centerX, targetHitbox.Right - 10f);
            float anchorY = MathHelper.Clamp(sourceY, targetHitbox.Top, targetHitbox.Bottom);
            return new Vector2(anchorX, anchorY);
        }

        private static Rectangle BuildAttackAdmissionArea(MobItem mobItem, MobAttackEntry attack, bool sourceFacesRight)
        {
            if (mobItem == null || attack == null)
            {
                return Rectangle.Empty;
            }

            if (attack.HasRangeBounds)
            {
                return BuildDirectAttackArea(mobItem, attack, sourceFacesRight);
            }

            if (attack.Range <= 0)
            {
                return Rectangle.Empty;
            }

            int width = Math.Max(attack.Range, 40);
            int height = Math.Max(attack.AreaHeight, 100);
            int left = sourceFacesRight
                ? (int)MathF.Round(mobItem.CurrentX)
                : (int)MathF.Round(mobItem.CurrentX - width);

            return new Rectangle(
                left,
                (int)MathF.Round(mobItem.CurrentY - height),
                width,
                height);
        }

        private static Rectangle CreatePuppetHitbox(PuppetInfo puppet)
        {
            if (puppet != null && !puppet.Hitbox.IsEmpty)
            {
                return puppet.Hitbox;
            }

            const int width = 48;
            const int height = 60;
            return new Rectangle(
                (int)(puppet.X - width / 2f),
                (int)(puppet.Y - height),
                width,
                height);
        }

        private static float GetRangeCenterX(MobItem mobItem, MobAttackEntry attack)
        {
            return GetRangeCenterX(mobItem, attack, ResolveLiveMobSourceFacingRight(mobItem));
        }

        private static float GetRangeCenterX(MobItem mobItem, MobAttackEntry attack, bool sourceFacesRight)
        {
            return ResolveRangeCenterX(mobItem.CurrentX, attack, sourceFacesRight);
        }

        internal static float ResolveRangeCenterX(float sourceX, MobAttackEntry attack, bool sourceFacesRight)
        {
            if (attack == null)
            {
                return sourceX;
            }

            if (!attack.HasRangeBounds)
            {
                return sourceX + (sourceFacesRight ? attack.Range / 2f : -attack.Range / 2f);
            }

            int rangeLeft = attack.RangeLeft;
            int rangeRight = attack.RangeRight;
            if (sourceFacesRight)
            {
                rangeLeft = -attack.RangeRight;
                rangeRight = -attack.RangeLeft;
            }

            return sourceX + ((Math.Min(rangeLeft, rangeRight) + Math.Max(rangeLeft, rangeRight)) * 0.5f);
        }

        private static float GetRangeBottomY(MobItem mobItem, MobAttackEntry attack)
        {
            if (!attack.HasRangeBounds)
            {
                return mobItem.CurrentY;
            }

            return mobItem.CurrentY + attack.RangeBottom;
        }

        private static float GetRelativeLeft(MobItem mobItem, bool hasRangeBounds, int left, int right)
        {
            return GetRelativeLeft(mobItem, hasRangeBounds, left, right, ResolveLiveMobSourceFacingRight(mobItem));
        }

        private static float GetRelativeLeft(MobItem mobItem, bool hasRangeBounds, int left, int right, bool sourceFacesRight)
        {
            if (!hasRangeBounds)
            {
                return mobItem.CurrentX;
            }

            int rangeLeft = left;
            int rangeRight = right;
            if (sourceFacesRight)
            {
                rangeLeft = -right;
                rangeRight = -left;
            }

            return mobItem.CurrentX + Math.Min(rangeLeft, rangeRight);
        }

        private static float GetRelativeRight(MobItem mobItem, bool hasRangeBounds, int left, int right)
        {
            return GetRelativeRight(mobItem, hasRangeBounds, left, right, ResolveLiveMobSourceFacingRight(mobItem));
        }

        private static float GetRelativeRight(MobItem mobItem, bool hasRangeBounds, int left, int right, bool sourceFacesRight)
        {
            if (!hasRangeBounds)
            {
                return mobItem.CurrentX;
            }

            int rangeLeft = left;
            int rangeRight = right;
            if (sourceFacesRight)
            {
                rangeLeft = -right;
                rangeRight = -left;
            }

            return mobItem.CurrentX + Math.Max(rangeLeft, rangeRight);
        }

        private static float GetRelativeBottom(MobItem mobItem, bool hasRangeBounds, int bottom, float fallbackY)
        {
            return hasRangeBounds ? mobItem.CurrentY + bottom : fallbackY;
        }

        private static bool ResolveSourceFacesRight(MobItem mobItem, PendingAttackPacketOverrides packetOverrides)
        {
            return ResolvePacketOwnedSourceFacing(
                packetOverrides?.SourceFacesRight,
                ResolveLiveMobSourceFacingRight(mobItem));
        }

        internal static bool ResolvePacketOwnedSourceFacing(bool? packetFacingRightOverride, bool fallbackFacingRight)
        {
            return packetFacingRightOverride ?? fallbackFacingRight;
        }

        internal static bool ResolveLiveMobSourceFacingRight(MobItem mobItem)
        {
            // BaseDXDrawableItem/MobItem render ownership: FlipX=false draws the
            // default right-facing WZ sprite, FlipX=true mirrors it to face left.
            return ResolveLiveMobSourceFacingRight(mobItem?.MovementInfo?.FlipX ?? false);
        }

        internal static bool ResolveLiveMobSourceFacingRight(bool flipX)
        {
            return !flipX;
        }

        private bool ShouldUseSourceAnchoredEffects(MobItem mobItem, MobAttackEntry attack)
        {
            List<IDXObject> effectFrames = mobItem.GetAttackEffectFrames(attack.AnimationName);
            return ShouldUseSourceAnchoredEffects(
                attack,
                mobItem.GetAttackProjectileFrames(attack?.AnimationName)?.Count > 0,
                effectFrames?.Count ?? 0,
                effectFrames != null && effectFrames.Count > 0 ? effectFrames[0].Width : 0,
                mobItem.GetAttackExtraEffects(attack?.AnimationName)?.Count ?? 0);
        }

        internal static bool ShouldUseSourceAnchoredEffects(
            MobAttackEntry attack,
            bool hasProjectileFrames,
            int effectFrameCount,
            int effectFrameWidth,
            int extraEffectCount)
        {
            if (attack == null || (effectFrameCount <= 0 && extraEffectCount <= 0))
            {
                return false;
            }

            // CMob::DoAttack records AttackInfo::sEffect on m_effectAttack before
            // branching on nType. ProcessAttack later loads that effect from the
            // mob/action layer at tEffectAfter for direct, projectile, and area
            // attacks alike; it is not an impact-time hit effect.
            return true;
        }

        internal static MobImpactEffectScheduling ResolveImpactEffectScheduling(
            bool useSourceAnchoredEffects,
            bool hasImpactEffectFrames,
            bool usedEffectAsProjectile,
            bool isAreaAttack,
            bool hasImpactHitFrames,
            bool hasExtraEffects)
        {
            bool scheduleAttackEffect =
                !useSourceAnchoredEffects &&
                hasImpactEffectFrames &&
                (!usedEffectAsProjectile || isAreaAttack);

            return new MobImpactEffectScheduling(
                scheduleAttackEffect,
                hasImpactHitFrames,
                !useSourceAnchoredEffects && hasExtraEffects);
        }

        private Vector2 GetSourceEffectPosition(MobItem mobItem, MobAttackEntry attack, int currentTime, bool faceLeft)
        {
            // For source-anchored mob beams like 8510000 attack3/info/effect, the effect frame's
            // WZ origin is the attach point. Place that origin directly at the mob's world x/y.
            return new Vector2(mobItem.CurrentX, mobItem.CurrentY);
        }

        private bool DetermineSourceAttackFacesLeft(MobItem mobItem, MobAttackEntry attack, float? playerX)
        {
            // Source-anchored mob effects should follow the mob's own facing, not the player's position.
            if (mobItem.MovementInfo != null)
            {
                return mobItem.MovementInfo.FlipX;
            }

            if (attack.HasRangeBounds)
            {
                float rawCenter = (attack.RangeLeft + attack.RangeRight) * 0.5f;
                return rawCenter <= 0f;
            }

            return false;
        }

        private static void GetDirectedRangeEdges(MobItem mobItem, MobAttackEntry attack, bool faceLeft, out float left, out float right)
        {
            int rangeLeft = attack.RangeLeft;
            int rangeRight = attack.RangeRight;
            if (!faceLeft)
            {
                rangeLeft = -attack.RangeRight;
                rangeRight = -attack.RangeLeft;
            }

            left = mobItem.CurrentX + Math.Min(rangeLeft, rangeRight);
            right = mobItem.CurrentX + Math.Max(rangeLeft, rangeRight);
        }

        private void Shuffle<T>(List<T> items)
        {
            for (int i = items.Count - 1; i > 0; i--)
            {
                int swapIndex = _random.Next(i + 1);
                (items[i], items[swapIndex]) = (items[swapIndex], items[i]);
            }
        }

        private void CleanupScheduledMobActions(int currentTime)
        {
            if (_scheduledMobActions.Count == 0 && _pendingAttackPacketOverrides.Count == 0)
            {
                return;
            }

            _expiredScheduledActionKeys.Clear();
            foreach (var pair in _scheduledMobActions)
            {
                if (HasClientTickReached(currentTime, pair.Value))
                {
                    _expiredScheduledActionKeys.Add(pair.Key);
                }
            }

            for (int i = 0; i < _expiredScheduledActionKeys.Count; i++)
            {
                _scheduledMobActions.Remove(_expiredScheduledActionKeys[i]);
            }

            if (_pendingAttackPacketOverrides.Count == 0)
            {
                return;
            }

            var expiredOverrideMobIds = new List<int>();
            foreach (var pair in _pendingAttackPacketOverrides)
            {
                if (HasClientTickReachedOptional(currentTime, pair.Value?.ExpireTime ?? 0))
                {
                    expiredOverrideMobIds.Add(pair.Key);
                }
            }

            for (int i = 0; i < expiredOverrideMobIds.Count; i++)
            {
                _pendingAttackPacketOverrides.Remove(expiredOverrideMobIds[i]);
            }
        }

        private static long GetMobActionKey(MobItem mobItem, int currentTime, int actionType)
        {
            int stateStartTime = currentTime - mobItem.AI.StateElapsed(currentTime);
            return ((long)actionType << 56) | ((long)(mobItem.PoolId & 0xFFFFFF) << 24) | (uint)stateStartTime;
        }

        private IDXObject GetProjectileFrame(ActiveMobProjectile projectile, int currentTime)
        {
            if (projectile?.Frames == null || projectile.Frames.Count == 0)
            {
                return null;
            }

            if (!HasClientTickReached(currentTime, projectile.LaunchTime))
            {
                return null;
            }

            if (projectile.Frames.Count == 1)
            {
                return projectile.Frames[0];
            }

            int relativeTime = ResolveClientTickElapsed(currentTime, projectile.LaunchTime);
            return GetFrameAtTime(projectile.Frames, relativeTime, loop: true);
        }

        private IDXObject GetLoopingFrame(List<IDXObject> frames, int currentTime, int startTime)
        {
            if (frames == null || frames.Count == 0)
            {
                return null;
            }

            if (frames.Count == 1)
            {
                return frames[0];
            }

            int relativeTime = ResolveClientTickElapsed(currentTime, startTime);
            return GetFrameAtTime(frames, relativeTime, loop: true);
        }

        private IDXObject GetFrameAtTime(List<IDXObject> frames, int relativeTime, bool loop)
        {
            int cycleDuration = GetCachedSequenceDuration(frames);
            if (cycleDuration <= 0)
            {
                return frames[0];
            }

            if (loop)
            {
                relativeTime %= cycleDuration;
            }
            else if (relativeTime >= cycleDuration)
            {
                return frames[frames.Count - 1];
            }

            int total = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                IDXObject frame = frames[i];
                total += Math.Max(frame.Delay, 1);
                if (relativeTime < total)
                {
                    return frame;
                }
            }

            return frames[frames.Count - 1];
        }

        private int GetCachedSequenceDuration(List<IDXObject> frames)
        {
            if (frames == null || frames.Count == 0)
            {
                return 0;
            }

            if (_frameCycleDurationCache.TryGetValue(frames, out int duration))
            {
                return duration;
            }

            duration = ResolveSequenceDuration(frames);
            _frameCycleDurationCache[frames] = duration;
            return duration;
        }

        internal static bool HasClientTickReached(int currentTime, int targetTime)
        {
            return ClientOwnedAvatarEffectParity.HasUnsignedTickReached(currentTime, targetTime);
        }

        internal static bool HasClientTickReachedOptional(int currentTime, int targetTime)
        {
            return targetTime != 0 && HasClientTickReached(currentTime, targetTime);
        }

        internal static int ResolveClientTickElapsed(int currentTime, int startTime)
        {
            return ClientOwnedAvatarEffectParity.ResolveUnsignedTickElapsedMs(currentTime, startTime);
        }

        private static void CopyItems<T>(IReadOnlyList<T> source, List<T> destination)
        {
            destination.Clear();
            if (source == null || source.Count == 0)
            {
                return;
            }

            if (destination.Capacity < source.Count)
            {
                destination.Capacity = source.Count;
            }

            for (int i = 0; i < source.Count; i++)
            {
                destination.Add(source[i]);
            }
        }
    }
}
