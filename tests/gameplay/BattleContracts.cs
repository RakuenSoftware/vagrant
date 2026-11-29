// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Installation;
using Wol.Games.Vagrant.Runtime;

internal static class BattleContracts
{
    private sealed class SyntheticBattleRules : IBattleRules
    {
        public readonly Dictionary<int, ActionRecord> Actions = new();
        public readonly Dictionary<int, (int Weight, uint Clears, uint BlockedBy, int Period, uint Own, int Duration)> Statuses = new();
        public readonly uint[] Groups = new uint[5];
        public readonly int[] PhantomShares = new int[12];
        public readonly int[] CrippledBits = { 0, 1, 2, 3 };

        public ActionRecord Action(int id) => Actions.TryGetValue(id, out var r)
            ? r
            : new ActionRecord(id, 5, 0, 0, new[] { 3, 2, 3, 1 }, new[] { 0, 0, 0, 0 }, 0, 0, false, new[] { new ActionEffect(0), new ActionEffect(0) });

        public (int Weight, uint Clears, uint BlockedBy, int Period, uint Own, int Duration) Status(int bit) =>
            Statuses.TryGetValue(bit, out var s) ? s : (0, 0u, 0u, 10, 1u << bit, 30);

        public uint StatusGroup(int timer) => timer is >= 0 and < 5 ? Groups[timer] : 0u;
        public int PhantomShare(int category) => category is >= 0 and < 12 ? PhantomShares[category] : 0;
        public int CrippledBit(int limb) => limb is >= 0 and < 4 ? CrippledBits[limb] : -1;
    }

    private static ActionEffect Effect(int prerequisite, int effect, int hit, int reckoning, int factor = 0, int type = 0, int affinity = 0)
    {
        uint word = (uint)(effect & 0x7F)
            | ((uint)(prerequisite & 0x3F) << 7)
            | ((uint)(hit & 7) << 13)
            | ((uint)(reckoning & 0x3F) << 16)
            | ((uint)(factor & 0x1F) << 22)
            | ((uint)(type & 3) << 27)
            | ((uint)(affinity & 7) << 29);
        return new ActionEffect(word);
    }

    public static void Check()
    {
        CheckGear();
        CheckFighterStatusesAndCollision();
        CheckShapes();
        CheckOutcomeShowing();
        CheckResolver();
        Console.WriteLine("BATTLE_CONTRACTS_OK: gear wear/drift, fighter statuses/collision, shapes, outcome showing and BATTLE.PRG resolver without Godot");
    }

    private static void CheckGear()
    {
        int writtenDp = -1, writtenPp = -1;
        var baseClasses = new int[8];
        var gear = new BattleGear
        {
            Id = 3,
            Dp = 200,
            MaxDp = 200,
            Pp = 10,
            MaxPp = 100,
            OnDpChanged = v => writtenDp = v,
            OnPpChanged = v => writtenPp = v,
            ReadBaseValue = (_, i) => baseClasses[i],
            WriteBaseValue = (_, i, v) => baseClasses[i] = v,
        };
        gear.Wear(50);
        if (gear.Dp != 150 || writtenDp != 150 || gear.Worn != 25)
            throw new InvalidOperationException($"Unexpected gear wear state: DP={gear.Dp}, written={writtenDp}, worn={gear.Worn}.");
        gear.Mend(100);
        if (gear.Dp != 200 || writtenDp != 200) throw new InvalidOperationException("Mend did not clamp to MaxDp.");
        gear.Gain(200);
        if (gear.Pp != 100 || writtenPp != 100) throw new InvalidOperationException("Gain did not clamp to MaxPp.");
        gear.Lose(150);
        if (gear.Pp != 0 || writtenPp != 0) throw new InvalidOperationException("Lose did not clamp to 0.");

        var notices = new List<(int Index, bool Raised)>();
        gear.Drift(affinity: false, raised: 0, lowered: new[] { 1, 2 }, random: _ => 0, told: (idx, up) => notices.Add((idx, up)));
        if (gear.Classes[0] != 1 || gear.Classes[1] != -1 || gear.Classes[2] != -1 || baseClasses[0] != 1 || notices.Count != 3)
            throw new InvalidOperationException("Gear drift did not update class values, base store, or notices.");
    }

    private static void CheckFighterStatusesAndCollision()
    {
        var rules = new SyntheticBattleRules();
        rules.Groups[0] = (1u << 5) | (1u << 6) | (1u << 7) | (1u << 8) | (1u << 9) | (1u << 10);
        rules.Groups[2] = (1u << 19) | (1u << 20) | (1u << 21);
        rules.Statuses[5] = (0, 0u, 0u, 0, 1u << 5, 45);
        rules.Statuses[19] = (0, 0u, 0u, 0, 1u << 19, 60);
        rules.Statuses[14] = (0, 0u, 0u, 8, 1u << 14, 0);

        var fighter = new BattleFighter
        {
            Strength = 100,
            Intelligence = 100,
            Agility = 100,
            Drawn = true,
            Blade = new BattleGear { Id = 1, Strength = 40, Intelligence = 0, Affinities = new[] { 0, 0, 20, 0, 0, 0, 0, 0 } },
            Shield = new BattleGear { Id = 2, Strength = 20 },
        };
        fighter.Limbs.Add(new BattleLimb { MaxHp = 50, Hp = 50, Armour = new BattleGear { Id = 3, Strength = 30 } });

        if (fighter.Affinity != 2) throw new InvalidOperationException("Drawn blade strongest affinity should be Fire (2).");
        fighter.SetStatus(5, rules); // Degenerate (-10% STR)
        if (fighter.EffectiveStrength != 90 || fighter.Timers[0] != 45)
            throw new InvalidOperationException("Degenerate did not lower strength or load group 0 timer.");
        fighter.ClearStatus(5, rules);
        if (fighter.EffectiveStrength != 100 || fighter.Timers[0] != 0)
            throw new InvalidOperationException("Clearing Degenerate did not restore strength or stop timer.");

        fighter.SetStatus(20, rules); // Prostasia (+7% of 100 = +7 to gear strength)
        if (fighter.GearShift != 7 || fighter.Blade.Strength != 47 || fighter.Shield.Strength != 27 || fighter.Limbs[0].Armour.Strength != 37)
            throw new InvalidOperationException("Prostasia did not shift gear strength.");
        fighter.ClearStatus(20, rules);
        if (fighter.GearShift != 0 || fighter.Blade.Strength != 40 || fighter.Shield.Strength != 20 || fighter.Limbs[0].Armour.Strength != 30)
            throw new InvalidOperationException("Clearing Prostasia did not restore gear strength.");

        fighter.SetStatus(21, rules); // Luft Fusion (+50 air, -50 earth on blade)
        if (fighter.Blade.Affinities[1] != 50 || fighter.Blade.Affinities[3] != -50)
            throw new InvalidOperationException("Luft Fusion did not shift blade affinities.");
        fighter.ClearStatus(21, rules);
        if (fighter.Blade.Affinities[1] != 0 || fighter.Blade.Affinities[3] != 0)
            throw new InvalidOperationException("Clearing Luft Fusion did not restore blade affinities.");

        // Body collision: approaching an overlapping body blocks; receding does not; enemies ignore bodies 0 and 1.
        var ashley = new BattleFighter { CollisionRadius = 32, CollisionHeight = 128 };
        var goblin = new BattleFighter { CollisionRadius = 32, CollisionHeight = 128 };
        var others = new (BattleFighter, int, Vector3, bool)[]
        {
            (ashley, 0, new Vector3(0, 0, 0), true),
            (goblin, 2, new Vector3(40, 0, 0), true),
        };
        if (!BattleFighter.IsCrowded(ashley, isAshley: true, carrying: false, new Vector3(0, 0, 0), new Vector3(10, 0, 0), others))
            throw new InvalidOperationException("Approaching overlapping enemy should be crowded.");
        if (BattleFighter.IsCrowded(ashley, isAshley: true, carrying: false, new Vector3(0, 0, 0), new Vector3(-10, 0, 0), others))
            throw new InvalidOperationException("Receding from overlapping enemy should not be crowded.");
        if (BattleFighter.IsCrowded(goblin, isAshley: false, carrying: false, new Vector3(40, 0, 0), new Vector3(30, 0, 0), others))
            throw new InvalidOperationException("Enemy should not be crowded by body 0.");
    }

    private static void CheckShapes()
    {
        var ellipsoid = new BattleShape(1, 2, 2, 2, 0, 0, Vector3.Zero);
        if (!ellipsoid.Holds(new Vector3(32, 0, 0)) || ellipsoid.Holds(new Vector3(80, 0, 0)))
            throw new InvalidOperationException("Ellipsoid containment failed.");

        var cylinder = new BattleShape(3, 2, 2, 2, 0, 0, Vector3.Zero);
        if (!cylinder.Holds(new Vector3(30, -32, 0)) || cylinder.Holds(new Vector3(30, 10, 0)))
            throw new InvalidOperationException("Upright cylinder containment failed.");

        var box = new BattleShape(6, 2, 2, 2, 0, 0, Vector3.Zero);
        if (!box.Holds(new Vector3(64, -64, 64)) || box.Holds(new Vector3(65, -64, 0)))
            throw new InvalidOperationException("Box containment failed.");

        var diamond = new BattleShape(7, 2, 2, 2, 0, 0, Vector3.Zero);
        if (!diamond.Holds(new Vector3(32, -32, 32)) || diamond.Holds(new Vector3(64, -32, 64)))
            throw new InvalidOperationException("Diamond containment failed.");

        var cone = new BattleShape(4, 2, 2, 2, 0, 0, Vector3.Zero);
        if (!cone.Holds(new Vector3(30, -10, 0)) || cone.Holds(new Vector3(30, -60, 0)))
            throw new InvalidOperationException("Cone narrowing containment failed.");

        var empty = new BattleShape(0, 4, 4, 4, 0, 0, Vector3.Zero);
        if (empty.Holds(Vector3.Zero)) throw new InvalidOperationException("Kind 0 shape should hold nothing.");
    }

    private static void CheckOutcomeShowing()
    {
        var dummy = new BattleFighter();
        var cases = new (Action<BattleOutcome> Setup, int ExpectedKind)[]
        {
            (o => { o.MpMode = 2; o.ClassMode = 1; }, 5),
            (o => o.ClassMode = 1, 0),
            (o => o.ClassMode = 2, 5),
            (o => { o.RiskMode = 3; o.HpMode = 1; }, 0),
            (o => o.HpMode = 3, 1),
            (o => o.BladeDpMode = 2, 6),
            (o => o.Set = 0x20, 6),
            (_ => { }, 4),
        };
        foreach (var (setup, expected) in cases)
        {
            var outcome = new BattleOutcome { Who = dummy };
            setup(outcome);
            outcome.Showing();
            if (outcome.Kind != expected)
                throw new InvalidOperationException($"BattleOutcome.Showing produced {outcome.Kind}, expected {expected}.");
        }
    }

    private static void CheckResolver()
    {
        var rules = new SyntheticBattleRules();
        rules.PhantomShares[1] = 100;
        // Action 1: physical attack (target kind 5, cost kind 6 weapon cost, hit 3 agility, reckoning 2 physical, effect 58 damage)
        rules.Actions[1] = new ActionRecord(
            Id: 1, TargetKind: 5, CostKind: 6, Cost: 0,
            Range: new[] { 3, 2, 3, 1 }, Area: new[] { 0, 0, 0, 0 }, Recovery: 0, Flags: 0, Projectile: false,
            Effects: new[] { Effect(prerequisite: 1, effect: 58, hit: 3, reckoning: 2, factor: 0), new ActionEffect(0) });
        // Action 60: magic spell (cost kind 1 MP cost 10, hit 2 sure, reckoning 3 magic, effect 58 damage)
        rules.Actions[60] = new ActionRecord(
            Id: 60, TargetKind: 5, CostKind: 1, Cost: 10,
            Range: new[] { 5, 5, 5, 1 }, Area: new[] { 0, 0, 0, 0 }, Recovery: 0, Flags: 0, Projectile: false,
            Effects: new[] { Effect(prerequisite: 1, effect: 58, hit: 2, reckoning: 3, factor: 5, affinity: 3), new ActionEffect(0) });
        // Action 22: chain ability (cost kind 2 RISK cost 4)
        rules.Actions[22] = new ActionRecord(
            Id: 22, TargetKind: 5, CostKind: 2, Cost: 4,
            Range: new[] { 3, 2, 3, 1 }, Area: new[] { 0, 0, 0, 0 }, Recovery: 0, Flags: 0, Projectile: false,
            Effects: new[] { Effect(prerequisite: 1, effect: 58, hit: 2, reckoning: 4, factor: 4), new ActionEffect(0) });

        int kills = 0;
        var resolver = new BattleResolver(rules, _ => 0) { OnKillCounted = () => kills++ };

        var ashley = new BattleFighter
        {
            Hp = 200, MaxHp = 200, Mp = 50, MaxMp = 50,
            Strength = 100, Intelligence = 100, Agility = 100,
            Category = 1, Drawn = true, CostKind = 2, Cost = 3,
            Blade = new BattleGear { Id = 1, Strength = 50, Intelligence = 20, Dp = 100, MaxDp = 100, Pp = 50, MaxPp = 100 },
        };
        var enemy = new BattleFighter
        {
            Hp = 20, MaxHp = 100, Strength = 40, Intelligence = 40, Agility = 80,
            Limbs = { new BattleLimb { Hp = 50, MaxHp = 50, Split = new[] { 100, 0, 0, 0, 0, 0 }, Armour = new BattleGear { Id = 10, Strength = 10, Dp = 100, MaxDp = 100 } } },
        };

        // Preview does not mutate DP/RISK/tally.
        var preview = resolver.Resolve(1, ashley, ashley, new[] { (enemy, 0) }, live: false);
        if (preview.Targets[0].Chance != 100 || preview.Targets[0].Hp <= 0 || ashley.Risk != 0 || ashley.Blade.Dp != 100 || kills != 0)
            throw new InvalidOperationException("Preview attack mutated live state or computed invalid damage.");

        // Live blow with random==0 triggers critical (0 < 10), wears blade/armour, charges RISK, tallies kill.
        var live = resolver.Resolve(1, ashley, ashley, new[] { (enemy, 0) }, live: true);
        if (live.Targets[0].HpMode != 3 || live.Targets[0].Kind != 1 || ashley.Risk != 3 || ashley.Blade.Dp >= 100 || kills != 1 || !enemy.Tallied)
            throw new InvalidOperationException("Live critical attack did not apply expected mode, cost, wear, or kill tally.");

        // Magic spell against Magic Ward (bit 18) deals 0 damage and clears Magic Ward.
        enemy.Status |= 1u << 18;
        var warded = resolver.Resolve(60, ashley, ashley, new[] { (enemy, 0) }, live: true);
        if (warded.Targets[0].Hp != 0 || (warded.Targets[0].Clear & (1u << 18)) == 0 || ashley.Mp != 40)
            throw new InvalidOperationException("Magic Ward did not suppress spell damage, clear itself, or spend MP.");

        // Crate (kind 2) takes 999 HP; non-breakable crate (kind 1) resets to miss (Kind 4).
        var breakableCrate = new BattleFighter { Cube = true, CubeKind = 2, Hp = 1, MaxHp = 1 };
        var solidCrate = new BattleFighter { Cube = true, CubeKind = 1, Hp = 1, MaxHp = 1 };
        var crateHit = resolver.Resolve(1, ashley, ashley, new[] { (breakableCrate, -1), (solidCrate, -1) }, live: true);
        if (crateHit.Targets[0].Hp != 999 || crateHit.Targets[1].Kind != 4 || crateHit.Targets[1].Hp != 0)
            throw new InvalidOperationException("Crate hit/reset rules did not match retail.");

        // 10th-link chain surcharge: base cost 4 + 10*10/10 = 14 RISK.
        ashley.Risk = 0;
        resolver.Exchanges = 10;
        if (!resolver.Pay(rules.Action(22), ashley, apply: true) || ashley.Risk != 14)
            throw new InvalidOperationException($"10th-link chain surcharge expected RISK=14, got {ashley.Risk}.");

        // Trap damage caps at Hp - 1 when cap:true.
        resolver.TrapLevel = 5;
        var trapVictim = new BattleFighter { Hp = 10, MaxHp = 200, Strength = 20 };
        var trapEffect = Effect(1, 58, 2, 12, factor: 5);
        int capped = resolver.Trapped(trapEffect, trapVictim, -1, live: false, cap: true);
        int uncapped = resolver.Trapped(trapEffect, trapVictim, -1, live: false, cap: false);
        if (capped != 9 || uncapped <= 9)
            throw new InvalidOperationException($"Trap damage cap failed: capped={capped}, uncapped={uncapped}.");

        // Ability timing grading narrows with chain count (min margin 2).
        var (m0, g0) = BattleResolver.GradeAbilityTiming(5, 0);
        var (m30, g30) = BattleResolver.GradeAbilityTiming(5, 30);
        if (m0 != 10 || g0 != 2 || m30 != 2 || g30 != 4)
            throw new InvalidOperationException($"Unexpected ability timing grade: ({m0},{g0}) / ({m30},{g30}).");

        // Recovery tick: sheathed lowers RISK every 30 frames, restores MP every 60, heals HP/limb every 120, ticks poison/regen every 60.
        var recRules = new SyntheticBattleRules();
        recRules.Statuses[14] = (0, 0u, 0u, 1, 1u << 14, 0);
        var rec = new BattleFighter
        {
            Hp = 5, MaxHp = 100, Mp = 10, MaxMp = 50, Risk = 10,
            Limbs = { new BattleLimb { Hp = 10, MaxHp = 20 } },
        };
        rec.SetStatus(14, recRules); // Poison, period 1
        rec.StepRecovery(clock: 120, mending: 0, drawn: false, isAshley: true, recRules, _ => 5, _ => 0, out int poisonHarm, out bool died);
        // Heal(+1) -> 6, then poison takes 6/20 + 5 = 5 -> HP=1; RISK 10->9; MP 10->11; limb 10->11
        if (rec.Risk != 9 || rec.Mp != 11 || rec.Limbs[0].Hp != 11 || poisonHarm != 5 || rec.Hp != 1 || died)
            throw new InvalidOperationException($"Unexpected recovery state: HP={rec.Hp}, MP={rec.Mp}, RISK={rec.Risk}, poison={poisonHarm}, died={died}.");

        // Unseal succeeds when roll=0.
        if (!resolver.Unseals(ashley)) throw new InvalidOperationException("Unseal should succeed on roll 0.");

        // BattleTargeting: Scan + LineOfFire fighter interception and floor voiding.
        var caster = new BattleFighter { Side = 1, Hp = 100, MaxHp = 100, Girth = 40, Height = 128 };
        var blocker = new BattleFighter { Side = 4, Hp = 100, MaxHp = 100, Girth = 60, Height = 128, DefaultLimb = 0, Limbs = { new BattleLimb { Hp = 50, MaxHp = 50 } } };
        var farTarget = new BattleFighter { Side = 4, Hp = 100, MaxHp = 100, Girth = 60, Height = 128, DefaultLimb = 0, Limbs = { new BattleLimb { Hp = 50, MaxHp = 50 } } };
        var positions = new Dictionary<BattleFighter, Vector3>
        {
            [caster] = new Vector3(0, 0, 0),
            [blocker] = new Vector3(0, 0, 128),
            [farTarget] = new Vector3(0, 0, 256),
        };
        var sphere = BattleShape.Of(new[] { 10, 10, 10, 1 }, 0, new Vector3(0, -64, 0));
        var scanned = BattleTargeting.Scan(caster, sphere, (Area: false, Self: false, Limbs: false, Sides: 4),
            positions.Keys, _ => true, f => positions[f] + new Vector3(0, -64, 0), (f, _) => positions[f] + new Vector3(0, -64, 0));
        if (scanned.Count != 2) throw new InvalidOperationException("BattleTargeting.Scan did not find both enemies in sphere.");

        var lofRes = new BattleResolution { Caster = caster };
        var lofEntry = new BattleOutcome { Who = farTarget, Limb = 0 };
        BattleTargeting.LineOfFire(lofRes, lofEntry, positions.Keys, _ => true,
            f => positions[f], f => positions[f] + new Vector3(0, -64, 0), (f, _) => positions[f] + new Vector3(0, -64, 0),
            Array.Empty<(string, int, int, float)>(), _ => null, Array.Empty<Vector3>(), _ => null);
        if (!ReferenceEquals(lofEntry.Who, blocker))
            throw new InvalidOperationException("BattleTargeting.LineOfFire did not redirect missile to intervening fighter.");

        var floorEntry = new BattleOutcome { Who = farTarget, Limb = 0 };
        BattleTargeting.LineOfFire(lofRes, floorEntry, new[] { caster, farTarget }, _ => true,
            f => positions[f], f => positions[f] + new Vector3(0, -64, 0), (f, _) => positions[f] + new Vector3(0, -64, 0),
            Array.Empty<(string, int, int, float)>(), _ => null, Array.Empty<Vector3>(), _ => -100f);
        if (!floorEntry.Void)
            throw new InvalidOperationException("BattleTargeting.LineOfFire did not void missile hitting floor.");

        // BattleSession: draw -> free -> open sphere -> dying -> over, and AshleyWeaponVisible thresholds.
        var session = new BattleSession();
        var sh = new StubBattleHost { Ashley = ashley, TargetableHostileCount = 1 };
        session.Step(a => a == "ps_circle", sh);
        if (sh.LastBegin != BattlePhase.Drawing)
            throw new InvalidOperationException("BattleSession Circle while sheathed did not begin Drawing.");
        session.Phase = BattlePhase.Drawing;
        session.Frames = 45;
        if (session.AshleyWeaponVisible) throw new InvalidOperationException("Weapon should be hidden at 45 frames of Drawing.");
        session.Frames = 1;
        if (!session.AshleyWeaponVisible) throw new InvalidOperationException("Weapon should be visible below 40 frames of Drawing.");
        session.Step(_ => false, sh);
        if (!session.Drawn || session.Phase != BattlePhase.Free || sh.LastSet != ashley.BattleSet || sh.Replans != 1)
            throw new InvalidOperationException("BattleSession did not finish Drawing and switch to BattleSet.");
        session.Step(a => a == "ps_circle", sh);
        if (!sh.OpenedSphere) throw new InvalidOperationException("BattleSession Circle while drawn did not open sphere.");
        session.Phase = BattlePhase.Dying;
        session.Frames = 1;
        session.Step(_ => false, sh);
        if (!session.GameOver) throw new InvalidOperationException("BattleSession Dying did not transition to Over.");
    }

    private sealed class StubBattleHost : IBattleHost
    {
        public BattlePhase? LastBegin;
        public string? LastSet;
        public bool OpenedSphere;
        public int Replans;
        public BattleFighter? Ashley { get; set; }
        public bool AshleyAnimWaiting => false;
        public bool EnemyCastOrReleaseActive => false;
        public int TargetableHostileCount { get; set; }
        public void StepNumbers() { }
        public void StepClocks(bool openingSphere) { }
        public void ShowRange(bool shown) { }
        public void BeginDrawOrSheathe(BattlePhase phase) => LastBegin = phase;
        public void OpenSphere() => OpenedSphere = true;
        public void SetAshleyAnimationSet(string set) => LastSet = set;
        public void StepSphere() { }
        public void PulseHighlight() { }
        public void StepStrike() { }
        public void StepCast() { }
        public void EmbodyEnemies() { }
        public void OnActionEnded() { }
        public void Replan() => Replans++;
        public void StepBalloons(bool sphereOpen) { }
        public void StepEnemiesAndCast() { }
        public void StepEnemyRelease() { }
        public void StepRange() { }
        public void ShowWeapons() { }
        public void ShowStatus() { }
        public void StepActing() { }
    }
}
