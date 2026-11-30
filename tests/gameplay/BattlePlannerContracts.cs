// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Installation;
using Wol.Games.Vagrant.Runtime;

internal static class BattlePlannerContracts
{
    private sealed class SyntheticRules : IBattlePlannerRules
    {
        public readonly Dictionary<int, ActionRecord> Actions = new();

        public ActionRecord Action(int id) => Actions.TryGetValue(id, out var r)
            ? r
            : new ActionRecord(id, 0, 0, 0, new[] { 0, 0, 0, 0 }, new[] { 0, 0, 0, 0 }, 0, 0, false, Array.Empty<ActionEffect>());

        public (int Weight, uint Clears, uint BlockedBy, int Period, uint Own, int Duration) Status(int bit) =>
            bit == 12 ? (-20, 0u, 0u, 0, 0u, 30) : (0, 0u, 0u, 0, 0u, 30);

        public uint StatusGroup(int timer) => 0u;
        public int PhantomShare(int category) => 0;
        public int CrippledBit(int limb) => 0;
        public int[] NearRange(int id) => new[] { 2, 2, 2, 1 };
        public bool Unheeded(int id) => false;
        public (int Horizon, int Keep)[] PlanPasses() => new[] { (0, 10), (455, 3), (2900, 3) };
        public int Relation(int faction, bool toPlayer) => faction == 0 ? (toPlayer ? 3 : 2) : 2;
        public int Sin(int angle) => (int)MathF.Round(MathF.Sin(angle * (MathF.PI * 2f) / 4096f) * 4096f);
        public int Cos(int angle) => (int)MathF.Round(MathF.Cos(angle * (MathF.PI * 2f) / 4096f) * 4096f);
        public int Root(long value) => value <= 0 ? 0 : (int)Math.Sqrt(value);
        public int Angle(int dx, int dz) => (int)MathF.Round(MathF.Atan2(dx, dz) * 4096f / (MathF.PI * 2f)) & 0xFFF;
        public (int X, int Y, int Z) Normalise(int dx, int dy, int dz)
        {
            double len = Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
            return len == 0 ? (0, 0, 0) : ((int)Math.Round(dx * 4096 / len), (int)Math.Round(dy * 4096 / len), (int)Math.Round(dz * 4096 / len));
        }
    }

    public static void Check()
    {
        var rules = new SyntheticRules();
        // Action 10: harmful limb attack (TargetKind 5 -> kind 2, Flags 0x8000 harm, weapon range 255).
        rules.Actions[10] = new ActionRecord(10, 5, 0, 0, new[] { 255, 0, 0, 0 }, new[] { 0, 0, 0, 0 }, 0, 0x8000, false, Array.Empty<ActionEffect>());
        // Action 20: helpful heal spell (TargetKind 1 -> kind 1, CostKind 1 MP=10, Flags 0x4800 help + weak trouble bit 11).
        rules.Actions[20] = new ActionRecord(20, 1, 1, 10, new[] { 4, 4, 4, 1 }, new[] { 0, 0, 0, 0 }, 0, 0x4800, false, Array.Empty<ActionEffect>());
        // Action 0x60: undead harm/help swap test.
        rules.Actions[0x60] = new ActionRecord(0x60, 1, 1, 5, new[] { 4, 4, 4, 1 }, new[] { 0, 0, 0, 0 }, 0, 0x4000, false, Array.Empty<ActionEffect>());

        uint rng = 1;
        var planner = new BattlePlanner(rules, () => rng = unchecked(rng * 1664525u + 1013904223u));

        var ashley = new BattleFighter { Index = 0, Hp = 200, MaxHp = 200, Mp = 50, MaxMp = 50, Faction = 3, Mind = new EnemyMind() };
        ashley.Limbs.Add(new BattleLimb { Hp = 100, MaxHp = 100 });

        var enemy = new BattleFighter { Index = 1, Hp = 120, MaxHp = 120, Mp = 30, MaxMp = 30, Faction = 0, Hostile = true, Mind = new EnemyMind() };
        enemy.SetWeaponRange(3, 3, 4, 0);
        enemy.Limbs.Add(new BattleLimb { Hp = 60, MaxHp = 60, Actions = new[] { 10, 20, 0, 0 } });

        var fighters = new List<BattleFighter> { ashley, enemy };
        planner.Relate(enemy, fighters, ashley);
        if (BattlePlanner.Relation(enemy, ashley) != 3 || BattlePlanner.Relation(enemy, enemy) != 2)
            throw new InvalidOperationException("Relate did not set enemy->Ashley=foe(3) and self=ally(2).");

        // Bearing & Restore roundtrip.
        enemy.Mind.Dormant = 0;
        enemy.Mind.Converted = true;
        int bearing = BattlePlanner.Bearing(enemy);
        enemy.Mind.Dormant = 1;
        enemy.Mind.Converted = false;
        enemy.Mind.Relations[0] = 0;
        bool convertedCalled = false;
        BattlePlanner.Restore(enemy, bearing, fighters, _ => convertedCalled = true);
        if (!convertedCalled || enemy.Mind.Dormant != 0 || BattlePlanner.Relation(enemy, ashley) != 3)
            throw new InvalidOperationException("Bearing/Restore roundtrip failed.");

        // Action 0x60 swaps harm and help on class 2 (undead).
        var undead = new BattleFighter { Class = 2 };
        var human = new BattleFighter { Class = 0 };
        if (!BattlePlanner.Harms(rules.Action(0x60), 0x60, human, help: true)
            || BattlePlanner.Harms(rules.Action(0x60), 0x60, undead, help: true)
            || !BattlePlanner.Harms(rules.Action(0x60), 0x60, undead, help: false))
            throw new InvalidOperationException("Action 0x60 class-2 harm/help swap failed.");

        // Usable / Allowed checks.
        if (!planner.Usable(enemy, 0, 10) || !planner.Usable(enemy, 0, 20))
            throw new InvalidOperationException("Healthy enemy actions should be usable.");
        if (!planner.Allowed(enemy, 10, ashley, ashley))
            throw new InvalidOperationException("Harm action should be allowed on foe.");
        if (planner.Allowed(enemy, 20, enemy, ashley))
            throw new InvalidOperationException("Heal action requiring weak ally should not be allowed at full HP.");
        enemy.Hp = 40;
        if (!planner.Allowed(enemy, 20, enemy, ashley))
            throw new InvalidOperationException("Heal action should be allowed when ally is below half HP.");
        enemy.Hp = 120;

        // Measure & Reach2: weapon range Z=4*32=128 -> reach-32=96 -> 96^2=9216.
        var samplePlan = new EnemyPlanEntry { Action = 10, Slot = 0, Index = 0, Target = ashley, Weight = 128 };
        var measured = planner.Measure(enemy, samplePlan);
        if (measured.Reach2 != 9216u || (measured.Flags & 16) == 0 || planner.Reach(enemy, samplePlan) != 96)
            throw new InvalidOperationException("Measure/Reach2/Reach mismatch for weapon-range attack.");

        // PlanMoves with a deterministic preview resolver that deals 40 HP to target.
        planner.PlanMoves(
            enemy,
            fighters,
            ashley,
            (_, _, target, limb) => new List<(BattleFighter, int)> { (target, limb) },
            (action, caster, targets) =>
            {
                var res = new BattleResolution();
                foreach (var (who, limb) in targets)
                    res.Targets.Add(new BattleOutcome { Who = who, Limb = limb, Chance = 100, Hp = 40, HpMode = 1 });
                return res;
            });
        if (enemy.Plans.Count == 0 || enemy.Plans[0].Action != 10 || enemy.Plans[0].Target != ashley)
            throw new InvalidOperationException("PlanMoves did not plan the damaging attack against Ashley.");

        // Recheck drops an action whose limb is crippled once PlanClock passes its horizon.
        enemy.Limbs[0].Hp = 1;
        planner.PlanClock = enemy.Plans[0].Horizon + 1;
        bool dropped = planner.Recheck(enemy, fighters, ashley);
        if (!dropped || enemy.Plans.Count != 0 || enemy.Mind.Phase != 2)
            throw new InvalidOperationException("Recheck did not drop unusable first move and set phase 2.");

        // Token lifecycle: acquire, dots 1..4, timeout at 121 -> remember + release + refractory + AfterRelease.
        var holders = new List<BattleFighter>();
        if (!BattlePlanner.AcquireToken(enemy, holders, tokenLimit: 0, launched: false) || enemy.Mind.Token != 1 || holders.Count != 1)
            throw new InvalidOperationException("AcquireToken failed on available slot.");
        bool remembered = false;
        for (int i = 0; i < 120; i++)
            BattlePlanner.StepToken(enemy, holders, fighterCount: 3, _ => remembered = true);
        if (!remembered || enemy.Mind.Token != 0 || enemy.Mind.Refractory != 47 || enemy.Mind.AfterRelease != 89 || holders.Count != 0)
            throw new InvalidOperationException("StepToken timeout/release state mismatch.");

        // Re-acquiring while AfterRelease > 0 (once Refractory == 0) jumps straight to token 32.
        enemy.Mind.Refractory = 0;
        if (!BattlePlanner.AcquireToken(enemy, holders, tokenLimit: 0, launched: false) || enemy.Mind.Token != 32)
            throw new InvalidOperationException("Re-acquire during AfterRelease did not start at 32.");

        // Show & Flash icons.
        BattlePlanner.Show(enemy, 0x80);
        BattlePlanner.Show(enemy, 6);
        if (enemy.Mind.Shown != (0x80 | 6))
            throw new InvalidOperationException("Show did not preserve won-over bit.");
        BattlePlanner.Show(enemy, 0x40);
        if (enemy.Mind.Shown != 6)
            throw new InvalidOperationException("Show 0x40 did not clear won-over bit.");

        // Convert, TakeSides, Heed/React, Calm, Antagonise, Voice.
        var ally = new BattleFighter { Index = 2, Hp = 100, MaxHp = 100, Faction = 0, Hostile = true, Mind = new EnemyMind { Behaviour = EnemyBehaviour.Fighter } };
        var trio = new List<BattleFighter> { ashley, enemy, ally };
        planner.Relate(ally, trio, ashley);
        enemy.Mind.Convertible = true;
        enemy.Mind.Behaviour = EnemyBehaviour.Fighter;
        planner.Convert(enemy, force: true);
        planner.TakeSides(enemy, trio, ashley);
        if (!enemy.Mind.Converted || enemy.Mind.Behaviour != EnemyBehaviour.Berserk
            || BattlePlanner.Relation(enemy, ashley) != 2 || BattlePlanner.Relation(enemy, ally) != 3)
            throw new InvalidOperationException("Convert + TakeSides did not align converted enemy with Ashley against hostile ally.");

        // Harm from Ashley calms a converted enemy and invokes onAshleyHurtTarget.
        bool hurtHook = false;
        enemy.Hp = 90;
        planner.React(ashley, 10, enemy, 120, trio, ashley, () => hurtHook = true);
        if (!hurtHook || enemy.Mind.Converted || enemy.Mind.Behaviour != EnemyBehaviour.Fighter || enemy.Mind.Cue != 2)
            throw new InvalidOperationException("React(harm from Ashley) did not calm converted enemy or fire hurt hook.");

        // FinalFormBoss: orbit, HP-stage swoop request + plan hiding, swoop traversal, dive & OnPlanned 4->5.
        var boss = new BattleFighter { Index = 3, Hp = 700, MaxHp = 1000, Mind = new EnemyMind() };
        for (int i = 0; i < 5; i++) boss.Limbs.Add(new BattleLimb { Hp = 100, MaxHp = 100, Actions = i == 4 ? new[] { 150, 0, 0, 0 } : new[] { 10, 0, 0, 0 } });
        boss.Plans.Add(new EnemyPlanEntry { Action = 10, Target = ashley, Weight = 128 });
        var bossAi = new FinalFormBoss(boss, new[] { (64, -10), (64, 10) }) { Cooldown = 1 };
        int diveAction = 0;
        int swoopVar = bossAi.Step(0, isActing: false, due: false, swoopEndBlocked: false,
            selfPos: (1984 + 1024, 160, 1984), playerPos: (1984, 1984), rules, () => 1u,
            () => { }, () => { }, () => { }, action => diveAction = action);
        if (swoopVar != 1 || bossAi.Stage != 1 || bossAi.Hidden == null || boss.Plans.Count != 0 || bossAi.Cooldown != 900)
            throw new InvalidOperationException("FinalFormBoss did not request swoop at <=75% HP and hide plans.");

        // Swoop phase (swoopVar == 4): 2 path steps then dive on step 3.
        for (int i = 0; i < 2; i++)
            swoopVar = bossAi.Step(4, false, false, false, (1984 + 500, 160, 1984), (1984, 1984), rules, () => 1u, () => { }, () => { }, () => { }, action => diveAction = action);
        if (!boss.Pitched || !bossAi.Swooping || diveAction != 0)
            throw new InvalidOperationException("FinalFormBoss mid-swoop pitch/state mismatch.");
        swoopVar = bossAi.Step(4, false, false, false, (1984 + 500, 160, 1984), (1984, 1984), rules, () => 1u, () => { }, () => { }, () => { }, action => diveAction = action);
        if (diveAction != 150 || !bossAi.Dived || bossAi.Swooping || boss.Plans.Count != 1)
            throw new InvalidOperationException("FinalFormBoss did not execute dive and reveal plans at swoop end.");
        if (bossAi.OnPlanned(boss, 4) != 5)
            throw new InvalidOperationException("FinalFormBoss.OnPlanned did not advance swoopVar 4 -> 5 after dive.");

        // Perception, 16-step nav.Clear, and NearestSpot.
        var nav = new BattleNavGrid();
        nav.Survey(8, 8, (_, _) => 0L, (_, _) => 0, (_, _) => 0, Array.Empty<(int, int, int, int, int)>(), false, null, null, 0);
        if (!nav.Clear(new Vector3(64, 0, 64), 128, new Vector3(320, 0, 64), 128))
            throw new InvalidOperationException("BattleNavGrid.Clear reported blocked across flat floor.");
        enemy.Mind.Tile = (1, 1);
        enemy.Mind.SightSquared = 0x100000;
        enemy.Mind.ConeCosine = -4096;
        enemy.Mind.Head = 128;
        enemy.Mind.Height = -64;
        var posMap = new Dictionary<BattleFighter, Vector3>
        {
            [enemy] = new Vector3(192, 0, 192),
            [ashley] = new Vector3(320, 0, 192),
        };
        planner.Perceive(enemy, ashley, new[] { ashley, enemy }, nav,
            f => posMap[f], f => posMap[f], _ => 0f, f => ((int)(posMap[f].X / 128), (int)(posMap[f].Z / 128)), (_, _) => false);
        if ((enemy.Mind.Relations[0] & 1) == 0 || (enemy.Mind.Relations[0] >> 31 & 1) == 0)
            throw new InvalidOperationException("Perceive did not mark visible target in sight/cone as seen and targetable.");

        // NearestSpot picks closer active spot (bit 15 set).
        int spotNear = 0x8000 | (2 << 5) | 2;
        int spotFar = 0x8000 | (7 << 5) | 7;
        BattlePlanner.NearestSpot(enemy.Mind, posMap[enemy], new[] { spotFar, spotNear }, nav);
        if (enemy.Mind.Spot != (2, 2))
            throw new InvalidOperationException($"NearestSpot picked {enemy.Mind.Spot} instead of (2, 2).");

        // BattlePlanner.Behave (Fighter retreating -> Flee/Wander, Patroller -> Patrol, Pursue Phase 0 -> RunState 1).
        var bh = new StubBehaviourHost { Ashley = ashley };
        enemy.Mind.Behaviour = EnemyBehaviour.Fighter;
        enemy.Mind.Retreating = true;
        planner.Behave(enemy, new[] { ashley, enemy }, bh);
        if (!bh.Fled || !bh.Wandered)
            throw new InvalidOperationException("Behave(Fighter, Retreating) did not try Flee then fall back to Wander.");
        enemy.Mind.Retreating = false;
        enemy.Mind.Behaviour = EnemyBehaviour.Patroller;
        enemy.Plans.Clear();
        enemy.Mind.Phase = 0;
        planner.Behave(enemy, new[] { ashley, enemy }, bh);
        if (!bh.Patrolled)
            throw new InvalidOperationException("Behave(Patroller) with no plans did not Patrol.");
        enemy.Mind.Behaviour = EnemyBehaviour.Fighter;
        enemy.Mind.State = 1;
        enemy.Mind.Phase = 0;
        enemy.Plans.Add(new EnemyPlanEntry { Action = 1, Target = ashley });
        planner.Behave(enemy, new[] { ashley, enemy }, bh);
        if (!bh.Chased || bh.Engagers != 1)
            throw new InvalidOperationException("Behave(Fighter, Phase 0, State 1) did not engage and Chase target.");

        Console.WriteLine("BATTLE_PLANNER_CONTRACTS_OK: relations, bearing/restore, harms, usability, measure, 3-pass planning, recheck, tokens, reactions, perception, behaviours and FinalFormBoss without Godot");
    }

    private sealed class StubBehaviourHost : BattlePlanner.IBehaviourHost
    {
        public bool Fled, Wandered, Patrolled, Chased;
        public int Engagers;
        public BattleFighter? Ashley { get; set; }
        public BattleFighter? FighterAt(int index) => null;
        public (int X, int Z) TileOf(BattleFighter fighter) => (0, 0);
        public Vector3 PositionOf(BattleFighter fighter) => Vector3.Zero;
        public Vector3 OriginOf(BattleFighter fighter) => Vector3.Zero;
        public int FloorOf((int X, int Z) tile) => 0;
        public bool Chase(BattleFighter self, BattleFighter target, int stop, bool backsOff) { Chased = true; return true; }
        public bool HoldRange(BattleFighter self, BattleFighter target) => false;
        public bool Flee(BattleFighter self, bool run, IReadOnlyList<BattleFighter> fighters) { Fled = true; return false; }
        public void Wander(BattleFighter self) => Wandered = true;
        public void WanderAround(BattleFighter self, (int X, int Z) home, int radius) => Wandered = true;
        public void GoTo(BattleFighter self, (int X, int Z) tile, int radius) { }
        public void Patrol(BattleFighter self) => Patrolled = true;
        public void Face(BattleFighter self) { }
        public bool FinalForm(BattleFighter self) => false;
        public bool MayEngage(BattleFighter self, EnemyPlanEntry entry) => true;
        public void AcquireToken(BattleFighter self) { }
        public void ReleaseToken(BattleFighter self) { }
        public void CountEngager() => Engagers++;
    }
}
