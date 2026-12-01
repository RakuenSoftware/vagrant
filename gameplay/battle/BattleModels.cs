// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Games.Vagrant.Field;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Read-only retail battle rule tables (actions, status rules/groups, phantom shares, crippled limb bits),
/// implemented directly by <see cref="FieldContent"/>.
/// </summary>
public interface IBattleRules
{
    ActionRecord Action(int id);
    (int Weight, uint Clears, uint BlockedBy, int Period, uint Own, int Duration) Status(int bit);
    uint StatusGroup(int timer);
    int PhantomShare(int category);
    int CrippledBit(int limb);
}

/// <summary>
/// Retail status effect identifiers and bit mappings (SLUS_010.40 0x8004EECC, BATTLE.PRG 0x80086fa8).
/// </summary>
public static class BattleStatus
{
    public const int Degenerate = 1, Psychodrain = 2, Leadbones = 3, Slow = 5, Herakles = 6, Enlighten = 7, Invigorate = 8,
        Quicken = 10, Silence = 11, Regen = 13, Paralysis = 15, Poison = 16, Numbness = 17, Curse = 18;

    internal static readonly int[] Bits = { -1, 5, 7, 9, 19, 4, 6, 8, 10, 20, 11, 12, 18, 17, 29, 13, 14, 15, 16, 21, 22, 23, 24, 25, 26, 27, 28 };
    internal static readonly int[] GroupDurations = { 5, 11, 19, 13, 13 };

    /// <summary>The status bit an effect id sets, or -1.</summary>
    public static int Bit(int effect) => effect > 0 && effect < Bits.Length ? Bits[effect] : -1;
}

/// <summary>
/// Equipment as battle reads it: strength, intelligence, agility, DP/PP, type/class/affinity values, and gem effects.
/// Optional callbacks propagate DP, PP, and learnt class/affinity changes back to the owning inventory record.
/// </summary>
public sealed class BattleGear
{
    public int Id, Strength, Intelligence, Agility, Dp, MaxDp, Pp, MaxPp;
    public int[] Types = new int[4], Classes = new int[8], Affinities = new int[8];

    /// <summary>The special effects of the gems set in it (a gem record's byte 4).</summary>
    public readonly HashSet<int> Effects = new();

    /// <summary>Optional writeback when DP changes.</summary>
    public Action<int>? OnDpChanged;

    /// <summary>Optional writeback when PP changes.</summary>
    public Action<int>? OnPpChanged;

    /// <summary>Optional reader for the underlying inventory record's base class/affinity value (affinity, index).</summary>
    public Func<bool, int, int?>? ReadBaseValue;

    /// <summary>Optional writer for the underlying inventory record's base class/affinity value (affinity, index, newValue).</summary>
    public Action<bool, int, int>? WriteBaseValue;

    public bool Has(int effect) => Effects.Contains(effect);

    /// <summary>Wears it down by <paramref name="amount"/> DP, to no less than none.</summary>
    public void Wear(int amount)
    {
        if (MaxDp <= 0 || amount <= 0) return;
        Dp = Math.Max(0, Dp - amount);
        OnDpChanged?.Invoke(Dp);
    }

    /// <summary>Restores <paramref name="amount"/> DP, to no more than its most.</summary>
    public void Mend(int amount)
    {
        if (MaxDp <= 0 || amount <= 0) return;
        Dp = Math.Min(MaxDp, Dp + amount);
        OnDpChanged?.Invoke(Dp);
    }

    /// <summary>Spends <paramref name="amount"/> of its PP, to no less than none.</summary>
    public void Lose(int amount)
    {
        if (amount <= 0) return;
        Pp = Math.Max(0, Pp - amount);
        OnPpChanged?.Invoke(Pp);
    }

    /// <summary>Adds <paramref name="amount"/> PP, to no more than its most.</summary>
    public void Gain(int amount)
    {
        if (MaxPp <= 0 || amount <= 0) return;
        Pp = Math.Min(MaxPp, Pp + amount);
        OnPpChanged?.Invoke(Pp);
    }

    /// <summary>Worn-down DP as a percentage of the most.</summary>
    public int Worn => MaxDp > 0 ? (MaxDp - Dp) * 100 / MaxDp : 0;

    /// <summary>
    /// A class or affinity value learnt with use (BATTLE.PRG 0x80080a9c for classes, 0x80080534 and 0x800807e8 for
    /// affinities): one below 100 rises by 1 when a roll of 0 to 255 is no more than 70 less a quarter of it and 100;
    /// only then each of <paramref name="lowered"/> above -100 falls by 1 when a roll is no more than a quarter of it
    /// and 100, and 20.
    /// </summary>
    public void Drift(bool affinity, int raised, int[] lowered, Func<int, int> random, Action<int, bool>? told = null)
    {
        var values = affinity ? Affinities : Classes;
        int Base(int i) => ReadBaseValue?.Invoke(affinity, i) ?? values[i];
        void Move(int i, int by)
        {
            int next = Base(i) + by;
            WriteBaseValue?.Invoke(affinity, i, next);
            values[i] += by;
        }
        int value = Base(raised);
        if (value >= 100 || random(256) > 70 - (value + 100) / 4) return;
        Move(raised, 1);
        told?.Invoke(affinity ? raised + 6 : raised, true);
        foreach (int other in lowered)
        {
            int was = Base(other);
            if (was < -99 || random(256) > (was + 100) / 4 + 20) continue;
            Move(other, -1);
            told?.Invoke(affinity ? other + 6 : other, false);
        }
    }

    /// <summary>Builds a live <see cref="BattleGear"/> backed by a portable <see cref="JsonObject"/> inventory record.</summary>
    public static BattleGear FromJson(JsonObject? record)
    {
        if (record == null || record.Count == 0) return new BattleGear();
        int Int(string key) => record[key]?.GetValue<int>() ?? 0;
        var gear = new BattleGear
        {
            Id = Int("id"),
            Strength = Int("strength"),
            Intelligence = Int("intelligence"),
            Agility = Int("agility"),
            Dp = Int("dp"),
            MaxDp = Int("max_dp"),
            Pp = Int("pp"),
            MaxPp = Int("max_pp"),
            OnDpChanged = dp => record["dp"] = dp,
            OnPpChanged = pp => record["pp"] = pp,
            ReadBaseValue = (affinity, i) =>
            {
                string key = affinity ? "affinities" : "classes";
                return record[key] is JsonArray arr && i < arr.Count ? arr[i]?.GetValue<int>() : null;
            },
            WriteBaseValue = (affinity, i, next) =>
            {
                string key = affinity ? "affinities" : "classes";
                if (record[key] is JsonArray arr && i < arr.Count) arr[i] = next;
            },
        };
        if (record["types"] is JsonArray types)
            for (int i = 0; i < Math.Min(types.Count, gear.Types.Length); i++) gear.Types[i] = types[i]?.GetValue<int>() ?? 0;
        if (record["classes"] is JsonArray classes)
            for (int i = 0; i < Math.Min(classes.Count, gear.Classes.Length); i++) gear.Classes[i] = classes[i]?.GetValue<int>() ?? 0;
        if (record["affinities"] is JsonArray affinities)
            for (int i = 0; i < Math.Min(affinities.Count, gear.Affinities.Length); i++) gear.Affinities[i] = affinities[i]?.GetValue<int>() ?? 0;
        if (Int("special") is > 0 and var special) gear.Effects.Add(special);
        return gear;
    }
}

/// <summary>A limb: its hit points, agility bonus, type and affinity defences, armour, damage split and bone.</summary>
public sealed class BattleLimb
{
    public int Hp, MaxHp, Agility, Bone = -1;
    /// <summary>How it evades chain abilities (its data's +0x39f, the limb record's byte 3; hit function 7, 0x8007f1a4).</summary>
    public int ChainEvasion;

    /// <summary>The model part the limb is (its first bone's body part: 1 HEAD, 2 R.ARM, 3 L.ARM, 4 LEGS, 6 BODY...), or 0 when the rig does not say.</summary>
    public int Part;
    public int[] Types = new int[4], Affinities = new int[8], Split = new int[6];
    /// <summary>The four actions the limb lists (0 is none), from which an enemy plans its moves.</summary>
    public int[] Actions = new int[4];
    public BattleGear Armour = new();
}

/// <summary>How an enemy moves (BATTLE.PRG 0x800e6828): walking, hopping or flying.</summary>
public enum Gait { Walk, Hop, Fly }

/// <summary>
/// Engine-agnostic combatant statistics, equipment, status flags/timers, and body collision rules.
/// </summary>
public class BattleFighter
{
    /// <summary>The limb a spell or blow on the whole character lands on: its record's (byte 0x32), else its first.</summary>
    public int DefaultLimb = -1;
    public int Struck => DefaultLimb >= 0 && DefaultLimb < Limbs.Count && Limbs[DefaultLimb].MaxHp > 0 ? DefaultLimb : Limbs.FindIndex(l => l.MaxHp > 0);

    /// <summary>How high its middle stands above its feet (y down), where its attack sphere is centred.</summary>
    public float Centre;
    /// <summary>Its weapon's range angle (the range record's fourth byte, its low three bits cleared), which pitches the sphere.</summary>
    public int Tilt;
    /// <summary>Its weapon's range record as it stands (its data's +0x38 to +0x3b: x, y and z radii and the angle and shape).</summary>
    public readonly int[] WeaponRange = new int[4];
    /// <summary>Its attack sphere radii in field units: (WeaponRange[0..2] + Reach) * 32.</summary>
    public Vector3 AttackRange;

    public void SetWeaponRange(int rx, int ry, int rz, int angle)
    {
        WeaponRange[0] = rx;
        WeaponRange[1] = ry;
        WeaponRange[2] = rz;
        WeaponRange[3] = angle;
        AttackRange = new Vector3(rx + Reach, ry + Reach, rz + Reach) * 32f;
        Tilt = angle & 0xF8;
    }

    /// <summary>Equips a weapon from portable blade, grip, and optional gem <see cref="JsonObject"/> records.</summary>
    public void EquipWeapon(JsonObject blade, JsonObject grip, JsonArray? gems = null)
    {
        static int Int(JsonObject obj, string key) => obj[key]?.GetValue<int>() ?? 0;
        Category = Int(blade, "category");
        WeaponStrength = Int(blade, "strength") + Int(grip, "strength");
        WeaponAgility = Int(blade, "agility") + Int(grip, "agility");
        int intelligence = Int(blade, "intelligence") + Int(grip, "intelligence");
        DamageType = Math.Clamp(Int(blade, "damage_type"), 1, 3);
        Cost = Int(blade, "cost");
        CostKind = Int(blade, "cost_kind");
        if (blade["range"] is JsonArray range && range.Count >= 3)
            SetWeaponRange(range[0]?.GetValue<int>() ?? 3, range[1]?.GetValue<int>() ?? 2, range[2]?.GetValue<int>() ?? 3, range.Count > 3 ? range[3]?.GetValue<int>() ?? 0 : 0);
        else
            SetWeaponRange(3, 2, 3, 0);
        var gear = BattleGear.FromJson(blade);
        gear.Types = BattleGear.FromJson(grip).Types;
        gear.Strength = WeaponStrength;
        gear.Agility = WeaponAgility;
        gear.Intelligence = intelligence;
        if (gems != null)
        {
            foreach (var node in gems)
            {
                if (node is not JsonObject record) continue;
                var gem = BattleGear.FromJson(record);
                for (int i = 0; i < 8; i++) { gear.Classes[i] += gem.Classes[i]; gear.Affinities[i] += gem.Affinities[i]; }
                if ((record["special"]?.GetValue<int>() ?? 0) is > 0 and var special) gear.Effects.Add(special);
            }
        }
        Blade = gear;
    }

    /// <summary>Equips a piece of armour on a limb, shield (limb -3), or accessory (limb -1) from a portable <see cref="JsonObject"/>.</summary>
    public void EquipArmour(int limb, JsonObject? record)
    {
        var gear = BattleGear.FromJson(record);
        if (limb == -3)
        {
            if (record?["gems"] is JsonArray gems)
            {
                foreach (var node in gems)
                {
                    if (node is not JsonObject gemRecord) continue;
                    var gem = BattleGear.FromJson(gemRecord);
                    for (int i = 0; i < 8; i++) { gear.Classes[i] += gem.Classes[i]; gear.Affinities[i] += gem.Affinities[i]; }
                    if ((gemRecord["special"]?.GetValue<int>() ?? 0) is > 0 and var special) gear.Effects.Add(special);
                }
            }
            Shield = gear;
            return;
        }
        if (limb < 0) { Accessory = gear; return; }
        if (limb < Limbs.Count) Limbs[limb].Armour = gear;
    }

    /// <summary>Populates a fighter's stats, gait/speed, model bounds, immunities, limbs, side, and index from portable JSON records.</summary>
    public (uint Ai, bool ShouldAwaken) PopulateFromStats(
        JsonObject stats,
        JsonObject? characterDef,
        string actorId,
        bool hostile,
        bool marked,
        bool drawn,
        IReadOnlyList<int>? limbBones,
        IReadOnlyList<int>? limbParts,
        int stance,
        float modelScale)
    {
        static int Int(JsonObject? o, string k, int fallback = 0) => o?[k]?.GetValue<int>() ?? fallback;
        static long Long(JsonObject? o, string k, long fallback = 0) => o?[k]?.GetValue<long>() ?? fallback;
        static string Str(JsonObject? o, string k, string fallback = "") => o?[k]?.GetValue<string>() ?? fallback;
        static bool Bool(JsonObject? o, string k, bool fallback = false) => o?[k]?.GetValue<bool>() ?? fallback;

        var weapon = stats["weapon"] as JsonObject ?? new JsonObject();
        Name = Str(stats, "name");
        Hp = MaxHp = Int(stats, "hp");
        Mp = MaxMp = Int(stats, "mp");
        Strength = Int(stats, "strength");
        Intelligence = Int(stats, "intelligence");
        Agility = Int(stats, "agility");
        Class = Int(stats, "class");
        WeaponStrength = Int(weapon, "strength");
        WeaponAgility = Int(weapon, "agility");
        DamageType = Math.Clamp(Int(weapon, "damage_type", 1), 1, 3);
        Cost = Int(weapon, "cost");
        CostKind = Int(weapon, "cost_kind");
        Blade = BattleGear.FromJson(weapon);
        Shield = BattleGear.FromJson(stats["shield"] as JsonObject);
        Accessory = BattleGear.FromJson(stats["accessory"] as JsonObject);
        Reach = Int(stats, "reach");
        Hostile = hostile;
        Marked = marked;
        Drawn = drawn;
        Category = Int(weapon, "category");
        DefaultLimb = Int(stats, "default_limb", -1);

        if (weapon["range"] is JsonArray range && range.Count >= 3)
            SetWeaponRange(range[0]?.GetValue<int>() ?? 0, range[1]?.GetValue<int>() ?? 0, range[2]?.GetValue<int>() ?? 0, range.Count > 3 ? range[3]?.GetValue<int>() ?? 0 : 0);

        if (actorId != "slot:0")
        {
            var profiles = new List<(int Flags, int Speed)>();
            if (stats["moves"] is JsonArray moves)
                foreach (var node in moves)
                    if (node is JsonArray pair && pair.Count >= 2)
                        profiles.Add((pair[0]?.GetValue<int>() ?? 0, (pair[1]?.GetValue<int>() ?? 0) * 9 / 10));
            int flags = 0;
            foreach (var (f, _) in profiles) flags |= f;
            Gait = (flags & 0x30) != 0 ? Gait.Fly : (flags & 0x08) != 0 ? Gait.Hop : Gait.Walk;
            foreach (int mask in Gait switch { Gait.Fly => new[] { 0x30 }, Gait.Hop => new[] { 0x08 }, _ => new[] { 0x84, 0x42 } })
            {
                foreach (var (f, speed) in profiles)
                    if ((f & mask) != 0) { Speed = Gait == Gait.Hop ? speed * 128 : speed; Runs = mask == 0x84; break; }
                if (Speed > 0) break;
            }
        }

        Centre = Int(characterDef, "centre", -200) * modelScale;
        Girth = Int(characterDef, "girth", 63);
        Height = Int(characterDef, "height", 128);
        CollisionRadius = Int(characterDef, "collision_radius");
        CollisionHeight = Int(characterDef, "collision_height");

        Immunity = (uint)Long(stats, "immunity");
        if ((Immunity & 0x80000000) != 0) Status = 0x80000000;
        long ai = Long(stats, "ai");
        LastResorts = Bool(stats, "last_resorts");
        WeighsLightly = Bool(stats, "weighs_lightly");
        RecoveryBonus = Int(stats, "recovery");
        if (stats["slowing_limbs"] is JsonArray slowing && slowing.Count == 2)
            SlowingLimbs = (slowing[0]?.GetValue<int>() ?? 0, slowing[1]?.GetValue<int>() ?? 0);
        Routes = (ai & 1 << 14) != 0;

        if (stats["limbs"] is JsonArray limbs)
        {
            for (int i = 0; i < limbs.Count; i++)
            {
                if (limbs[i] is not JsonObject record) continue;
                int hp = Int(record, "hp");
                if (hp == 0) continue;
                var limb = new BattleLimb
                {
                    Hp = hp,
                    MaxHp = hp,
                    Agility = Int(record, "agility"),
                    Armour = BattleGear.FromJson(record["armour"] as JsonObject),
                    ChainEvasion = Int(record, "chain_evasion"),
                    Bone = limbBones != null && i < limbBones.Count ? limbBones[i] : -1,
                    Part = limbParts != null && i < limbParts.Count ? limbParts[i] : 0,
                };
                if (record["types"] is JsonArray types) for (int k = 0; k < Math.Min(4, types.Count); k++) limb.Types[k] = types[k]?.GetValue<int>() ?? 0;
                if (record["affinities"] is JsonArray affs) for (int k = 0; k < Math.Min(8, affs.Count); k++) limb.Affinities[k] = affs[k]?.GetValue<int>() ?? 0;
                if (record["split"] is JsonArray split) for (int k = 0; k < Math.Min(6, split.Count); k++) limb.Split[k] = split[k]?.GetValue<int>() ?? 0;
                if (record["actions"] is JsonArray acts) for (int k = 0; k < Math.Min(4, acts.Count); k++) limb.Actions[k] = acts[k]?.GetValue<int>() ?? 0;
                while (Limbs.Count < i) Limbs.Add(new BattleLimb());
                Limbs.Add(limb);
            }
        }

        Side = actorId == "slot:0" ? 1 : actorId == "slot:1" ? 2 : stance switch { 1 => 2, 2 => 4, _ => 8 };
        Index = actorId.StartsWith("slot:", StringComparison.Ordinal) && int.TryParse(actorId[5..], out int slot) && slot is >= 0 and < 16 ? slot : 16;
        return ((uint)ai, Side is 1 or 4);
    }

    public string Name = "";
    public int Category, Hp, MaxHp, Mp, MaxMp, Strength, Intelligence, Agility, WeaponStrength, WeaponAgility, Class, Risk, DamageType = 1, Cost;
    /// <summary>The kind of its weapon's cost (its data's +0x14b, the blade record's byte 0x11; 2 is RISK), which its attack pays (0x8008574c).</summary>
    public int CostKind;
    /// <summary>Its side bits (1 Ashley, 2 second actor / stance 0, 4 stance 2 or drawn, 8 stance 3 or sheathed; 0x8000 out of battle).</summary>
    public int Side;
    /// <summary>Its model's girth and height (the header's 0x54 and 0x56, its actor's +0x63c and +0x63e).</summary>
    public int Girth = 63, Height = 128;
    /// <summary>SHP body contact bounds (actor +0x640/+0x642), separate from line-of-fire bounds.</summary>
    public int CollisionRadius, CollisionHeight;
    /// <summary>Whether Ashley's kill tally has counted it (its actor's +0x29, 0x8008554c).</summary>
    public bool Tallied;
    /// <summary>Whether Analyze has been cast on it (its data's +0x954 bit 17, 0x80083d7c).</summary>
    public bool Analyzed;
    public BattleGear Blade = new(), Shield = new(), Accessory = new();

    /// <summary>
    /// The affinity its blows strike with (BATTLE.PRG 0x80085d30): with its weapon drawn, the first of the weapon's
    /// seven affinities with the highest value above 0, else physical (0).
    /// </summary>
    public int Affinity
    {
        get
        {
            int affinity = 0, most = 0;
            if (Drawn) for (int i = 0; i < 7; i++) if (Blade.Affinities[i] > most) (affinity, most) = (i, Blade.Affinities[i]);
            return affinity;
        }
    }

    public readonly List<BattleLimb> Limbs = new();
    public readonly List<EnemyPlanEntry> Plans = new();
    public EnemyMind? Mind;
    public int Index = 16;
    public bool PassingThrough;
    public bool Pitched;
    public bool Engaged;
    public int Faction, Cooldown, Recovery, RecoveryBonus;
    public bool LastResorts, WeighsLightly;
    public (int A, int B)? SlowingLimbs;

    /// <summary>Its statuses, a bit each as BATTLE.PRG keeps them (its data's +0x948; their rules at SLUS_010.40 0x8004EECC).</summary>
    public uint Status;
    /// <summary>The statuses it cannot take (its data's +0x944, its character record's word at 0x28).</summary>
    public uint Immunity;
    /// <summary>Its six status timers in status ticks: five status groups, then the turn of poison or regeneration.</summary>
    public readonly int[] Timers = new int[6];
    /// <summary>What its Tarnish or Prostasia moved its gear's strength by, and its fusion's or guard's two affinities and amount.</summary>
    public int GearShift;
    public (int Raised, int Lowered, int By, bool Armour) AffinityShift;
    /// <summary>A thing rather than a fighter (crate): every action hits it, every amount is 999, and it takes no status.</summary>
    public bool Object => Cube;
    /// <summary>The action of Ashley's whose blow left it at no hit points, which its kill counts for (-1 none).</summary>
    public int FelledBy = -1;

    public int Reach;
    public bool Hostile, Marked, Drawn, Dead;
    /// <summary>A crate taken as a target: 1 of 1 HP.</summary>
    public bool Cube;
    /// <summary>A crate's kind: 2 and 4 take blows, the rest none.</summary>
    public int CubeKind;
    public int Timer;
    public int BalloonSide;
    public float Speed;
    public bool Runs;
    public int HopCount;
    public int HopState;
    public float Altitude;
    public bool Routes;
    public string Set = "base";
    public string BattleSet = "battle";
    public string OwnWeapon = "";
    public bool Suspended;
    public Gait Gait;
    public IEnemyActorBody? Body;
    public FieldPlayer? Mover;
    public Vector3 HopTo;
    public int Telegraph => Mind?.Token ?? 0;
    public int Alert => Mind?.AfterRelease ?? 0;
    public Vector3 Origin => Cube ? Body!.Position + new Vector3(0, 64 - 150, 0) : Body!.Position;
    public bool BodyBusy => Mover is { Busy: true } || HopState != 0 || Mind is { Settling: not 0 } or { Settled: true } or { Jump: not 0 };

    /// <summary>Restores up to <paramref name="amount"/> hit points, never past its most; returns what it restored.</summary>
    public int Heal(int amount) { int healed = Math.Clamp(amount, 0, MaxHp - Hp); Hp += healed; return healed; }

    /// <summary>Restores up to <paramref name="amount"/> magic points, never past its most; returns what it restored.</summary>
    public int Restore(int amount) { int restored = Math.Clamp(amount, 0, MaxMp - Mp); Mp += restored; return restored; }

    public bool Has(int status) => status > 0 && status < BattleStatus.Bits.Length && BattleStatus.Bits[status] >= 0 && (Status >> BattleStatus.Bits[status] & 1) != 0;

    /// <summary>Status effects shown as icons on the STATUS screen (0x800C9FF4).</summary>
    public List<int> StatusIcons()
    {
        var icons = new List<int>();
        ReadOnlySpan<(int Status, int Icon)> table = stackalloc (int, int)[]
        {
            (BattleStatus.Degenerate, 0), (BattleStatus.Herakles, 1), (BattleStatus.Psychodrain, 2), (BattleStatus.Enlighten, 3),
            (BattleStatus.Leadbones, 4), (BattleStatus.Invigorate, 5), (BattleStatus.Quicken, 6), (BattleStatus.Silence, 7),
            (BattleStatus.Paralysis, 8), (BattleStatus.Poison, 9), (BattleStatus.Numbness, 10), (BattleStatus.Curse, 11),
            (BattleStatus.Regen, 12),
        };
        foreach (var (status, icon) in table)
            if (Has(status)) icons.Add(icon);
        return icons;
    }

    /// <summary>Where among the shown limbs (MaxHp &gt; 0) a limb record index stands, or -1.</summary>
    public int ShownLimb(int record)
    {
        for (int i = 0, n = 0; i < Limbs.Count; i++)
        {
            if (Limbs[i].MaxHp == 0) continue;
            if (i == record) return n;
            n++;
        }
        return -1;
    }

    private static readonly int[] DefaultPartNames = { 1, 2, 0, 5, 3, 5 };

    /// <summary>The 0-based part text-table index naming a limb (model part less one, or humanoid record fallback).</summary>
    public int PartNameIndex(int limb) =>
        limb < 0 || limb >= Limbs.Count ? -1 : Limbs[limb].Part > 0 ? Limbs[limb].Part - 1 : limb < DefaultPartNames.Length ? DefaultPartNames[limb] : -1;

    /// <summary>The limb record index of the <paramref name="shown"/>th limb with MaxHp &gt; 0, or -1.</summary>
    public int IndexOfLimb(int shown)
    {
        for (int i = 0, n = 0; i < Limbs.Count; i++)
            if (Limbs[i].MaxHp > 0 && n++ == shown) return i;
        return -1;
    }

    /// <summary>
    /// Sets a status bit (BATTLE.PRG 0x80086fa8): the timer of each group it is in is loaded, poison and regeneration
    /// start their turns, Tarnish and Prostasia move its gear's strength by 7% of its intelligence and its weapon's,
    /// and a fusion or guard moves its weapon's, or its shield's and armour's, affinities by half of it.
    /// </summary>
    public void SetStatus(int bit, IBattleRules rules)
    {
        if ((Status >> bit & 1) != 0) return;
        Status |= 1u << bit;
        for (int group = 0; group < 5; group++)
            if ((rules.StatusGroup(group) >> bit & 1) != 0) Timers[group] = rules.Status(BattleStatus.GroupDurations[group]).Duration;
        if (bit is 14 or 17) Timers[5] = rules.Status(bit).Period;
        int mind = EffectiveIntelligence + Blade.Intelligence;
        if (bit is 19 or 20)
        {
            GearShift = Math.Max(0, mind * 7 / 100) * (bit == 19 ? -1 : 1);
            Blade.Strength += GearShift;
            Shield.Strength += GearShift;
            foreach (var limb in Limbs) if (limb.Armour.Id != 0) limb.Armour.Strength += GearShift;
        }
        if (bit is >= 21 and <= 28)
        {
            var (raised, lowered) = ((bit - 21) % 4) switch { 0 => (1, 3), 1 => (2, 4), 2 => (3, 1), _ => (4, 2) };
            AffinityShift = (raised, lowered, Math.Max(0, mind / 2), bit >= 25);
            Shift(AffinityShift.By);
        }
    }

    /// <summary>
    /// Clears a status bit (BATTLE.PRG 0x80086754): a group's timer stops once none of its statuses is left, and what
    /// the status moved is put back.
    /// </summary>
    public void ClearStatus(int bit, IBattleRules rules)
    {
        if ((Status >> bit & 1) == 0) return;
        Status &= ~(1u << bit);
        for (int group = 0; group < 5; group++)
            if ((Status & rules.StatusGroup(group)) == 0) Timers[group] = 0;
        if ((Status & (1u << 14 | 1u << 17)) == 0) Timers[5] = 0;
        if (bit is 19 or 20)
        {
            Blade.Strength -= GearShift;
            Shield.Strength -= GearShift;
            foreach (var limb in Limbs) if (limb.Armour.Id != 0) limb.Armour.Strength -= GearShift;
            GearShift = 0;
        }
        if (bit is >= 21 and <= 28)
        {
            Shift(-AffinityShift.By);
            AffinityShift = default;
        }
    }

    private void Shift(int by)
    {
        var (raised, lowered, _, armour) = AffinityShift;
        var gears = new List<BattleGear>();
        if (armour) { foreach (var limb in Limbs) gears.Add(limb.Armour); gears.Add(Shield); }
        else gears.Add(Blade);
        foreach (var gear in gears)
        {
            gear.Affinities[raised] += by;
            gear.Affinities[lowered] -= by;
        }
    }

    private int Changed(int value, int lower, int raise) =>
        (Status & (1u << lower | 1u << 16)) != 0 ? value - value / 10 : (Status >> raise & 1) != 0 ? value + value / 10 : value;

    public int EffectiveStrength => Changed(Strength, 5, 6);
    public int EffectiveIntelligence => Changed(Intelligence, 7, 8);
    public int EffectiveAgility => Changed(Agility, 9, 10);

    /// <summary>
    /// Runs one recovery &amp; status tick at <paramref name="clock"/> (0..719, every 30 frames, BATTLE.PRG 0x800889d4):
    /// RISK, MP, blade/shield PP, HP/limb mending, and every 60 frames <see cref="TickStatus"/> plus death check.
    /// </summary>
    public void StepRecovery(
        int clock,
        int mending,
        bool drawn,
        bool isAshley,
        IBattleRules rules,
        Func<int, int> random,
        Func<int, int> bell,
        out int poisonHarm,
        out bool died)
    {
        poisonHarm = 0;
        died = false;
        if (clock % 30 != 0 || Dead || Cube) return;
        if (Hp != 0)
        {
            var limb = mending >= 0 && mending < Limbs.Count ? Limbs[mending] : null;
            if (drawn)
            {
                if (clock % 120 == 0) Risk = Math.Max(0, Risk - 1);
                if (clock % 180 == 0)
                {
                    Restore(1);
                    Blade.Lose(1);
                    Shield.Lose(1);
                }
                if (clock % 240 == 0)
                {
                    Heal(1);
                    if (limb != null) limb.Hp = Math.Min(limb.MaxHp, limb.Hp + 1);
                }
            }
            else
            {
                if ((Status & 8) == 0 || clock % 120 == 0) Risk = Math.Max(0, Risk - 1);
                if (clock % 60 == 0) Restore(1);
                if (clock % 120 == 0)
                {
                    Heal(1);
                    if (limb != null) limb.Hp = Math.Min(limb.MaxHp, limb.Hp + 1);
                }
            }
            if (clock % 60 == 0) poisonHarm = TickStatus(isAshley, rules, random, bell);
        }
        if (clock % 60 == 0 && Hp == 0) died = true;
    }

    /// <summary>
    /// The status tick (BATTLE.PRG 0x80087ef4): decrements group timers, runs poison/regeneration periods,
    /// clears Slow when a slowing limb recovers above 1 HP, and clears Ashley's crippled-limb bits.
    /// Returns poison damage dealt this tick (0 if none).
    /// </summary>
    public int TickStatus(bool isAshley, IBattleRules rules, Func<int, int> random, Func<int, int> bell)
    {
        int poisonHarm = 0;
        for (int group = 0; group < 5; group++)
        {
            if (Timers[group] == 0 || --Timers[group] != 0) continue;
            uint mask = rules.StatusGroup(group);
            for (int bit = 0; bit < 32; bit++) if ((mask >> bit & 1) != 0) ClearStatus(bit, rules);
        }
        if (Timers[5] != 0 && --Timers[5] == 0)
        {
            if ((Status & 0x4000) != 0)
            {
                Timers[5] = rules.Status(14).Period;
                int harm = Hp / 20 + random(6);
                if (harm <= 0) harm = 1;
                Hp = Hp < harm ? 0 : Hp - harm;
                poisonHarm = harm;
            }
            else if ((Status & 0x20000) != 0)
            {
                Timers[5] = rules.Status(17).Period;
                int amount = MaxHp / 20 - 2 + bell(5);
                Hp = Math.Clamp(Hp + amount, 0, MaxHp);
                foreach (var limb in Limbs) if (limb.MaxHp != 0) limb.Hp = Math.Clamp(limb.Hp + amount / 8, 0, limb.MaxHp);
            }
        }
        int LimbHp(int limb) => limb >= 0 && limb < Limbs.Count ? Limbs[limb].Hp : 0;
        if ((Status & 0x10) != 0 && SlowingLimbs is { } slowing && (LimbHp(slowing.A) >= 2 || LimbHp(slowing.B) >= 2)) ClearStatus(4, rules);
        if (!isAshley || SlowingLimbs is not { A: not 0 }) return poisonHarm;
        for (int limb = 0; limb < 4; limb++)
            if (LimbHp(limb) >= 2) ClearStatus(rules.CrippledBit(limb), rules);
        return poisonHarm;
    }

    /// <summary>
    /// Projects this fighter's HP, MP, limbs, poison/regen and status timers forward by <paramref name="frames"/>
    /// at total elapsed <paramref name="clock"/> frames, as the enemy AI planner does (BATTLE.PRG 0x800de2f4).
    /// </summary>
    public void ProjectForward(int frames, int clock, IBattleRules rules)
    {
        int seconds = frames / 32 + frames / 512;
        if (clock >= 2881) foreach (var limb in Limbs) limb.Hp = Math.Min(limb.Hp + 2, limb.MaxHp);
        if (SlowingLimbs is { } pair && (pair.A < Limbs.Count && Limbs[pair.A].Hp >= 2 || pair.B < Limbs.Count && Limbs[pair.B].Hp >= 2)) Status &= ~0x10u;
        if (frames / 120 > 0) Hp = Math.Min(Hp - 1 + frames / 120, MaxHp);
        if (frames / 180 > 0) Mp = Math.Min(Mp - 1 + frames / 180, MaxMp);
        if (Has(BattleStatus.Poison)) Hp = Math.Max(0, Hp - seconds / rules.Status(BattleStatus.Bit(BattleStatus.Poison)).Period * (MaxHp * 5) / 100);
        if (Has(BattleStatus.Regen)) Hp = Math.Max(0, Hp + seconds / rules.Status(BattleStatus.Bit(BattleStatus.Regen)).Period * (MaxHp * 5) / 100);
        for (int group = 0; group < 5; group++)
        {
            uint mask = rules.StatusGroup(group);
            if ((Status & mask) != 0 && Timers[group] * 30 <= clock) Status &= ~mask;
        }
    }

    /// <summary>
    /// Native body boxes must already overlap and the proposed move must bring their centres closer (BATTLE.PRG 0x800a8fd4).
    /// </summary>
    public static bool IsCrowded(
        BattleFighter moving,
        bool isAshley,
        bool carrying,
        Vector3 from,
        Vector3 next,
        IEnumerable<(BattleFighter Fighter, int Index, Vector3 Position, bool Visible)> others)
    {
        float top = from.Y - moving.CollisionHeight - (isAshley && carrying ? 128 : 0);
        foreach (var (other, otherIndex, at, visible) in others)
        {
            if (ReferenceEquals(other, moving) || other.Dead || !visible) continue;
            // An enemy's body is never stopped by bodies 0 and 1 (BATTLE.PRG 0x800a8fd4 tests bodies 2 to 16 only).
            if (!isAshley && otherIndex is 0 or 1) continue;
            int radius = moving.CollisionRadius + other.CollisionRadius;
            if (Math.Abs(from.X - at.X) > radius || Math.Abs(from.Z - at.Z) > radius
                || at.Y < top || from.Y < at.Y - other.CollisionHeight) continue;
            var after = new Vector2(next.X - at.X, next.Z - at.Z);
            var before = new Vector2(from.X - at.X, from.Z - at.Z);
            if (after.LengthSquared() < before.LengthSquared()) return true;
        }
        return false;
    }
}

/// <summary>
/// A shape an action takes its targets in (BATTLE.PRG's descriptor, tested by 0x800c1564 through the table at
/// 0x80069844): its kind (1 ellipsoid, 2 centred cylinder, 3 upright cylinder, 4 upright cone, 5 inverted centred cone,
/// 6 box, 7 diamond, 0 empty), its x/y/z radii (32 units each), its pitch (16ths of a 4096th of a turn), yaw and centre.
/// </summary>
public readonly record struct BattleShape(int Kind, int X, int Y, int Z, int Pitch, float Yaw, Vector3 Centre)
{
    public static BattleShape Of(int[] bytes, float yaw, Vector3 centre) =>
        new(bytes[3] & 7, bytes[0], bytes[1], bytes[2], bytes[3] & 0xF8, yaw, centre);

    public bool Holds(Vector3 point)
    {
        int pitch = Kind == 5 ? Pitch + 128 : Pitch;
        var offset = point - Centre;
        float yawRad = -Yaw * (MathF.Tau / 4096f);
        float pitchRad = pitch * 16f * (MathF.Tau / 4096f);
        var yawed = Vector3.Transform(offset, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRad));
        var local = Vector3.Transform(yawed, Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRad));
        int x = (int)local.X, y = (int)local.Y, z = (int)local.Z;
        static long Unit(int d, int r) => r == 0 ? (d == 0 ? 0 : 0x10000) : (long)d * (0x8000 / r) >> 12;
        int rx = X, rz = Z;
        bool Ellipse(int dx, int dz) => Unit(dx, rx) * Unit(dx, rx) + Unit(dz, rz) * Unit(dz, rz) < 65536;
        int height = Y;
        if (Kind is 2 or 5) { y -= 32 * Y; height = 2 * Y; }
        bool upright = -32 * height <= y && y <= 0;
        return Kind switch
        {
            1 => Unit(x, X) * Unit(x, X) + Unit(y, Y) * Unit(y, Y) + Unit(z, Z) * Unit(z, Z) < 65536,
            2 or 3 => upright && Ellipse(x, z),
            4 or 5 => upright && height != 0 && (256 - -y * 8 / height) is int scale && scale > 0 && Ellipse(x * 256 / scale, z * 256 / scale),
            6 => upright && Math.Abs(x) <= 32 * X && Math.Abs(z) <= 32 * Z,
            7 => upright && (long)Math.Abs(x) * Z + (long)Math.Abs(z) * X <= 32L * X * Z,
            _ => false,
        };
    }
}

/// <summary>
/// What an action does to one fighter, as BATTLE.PRG's resolver (0x80085b10) works it out before anything is shown:
/// its 68-byte result entry. Each amount has a mode: 1 or 3 (critical) subtract, 2 adds; for RISK only 2 acts (lowers).
/// </summary>
public sealed class BattleOutcome
{
    public BattleFighter Who = null!;
    /// <summary>The limb it falls on (+1; -1 for none).</summary>
    public int Limb;
    /// <summary>The chance it was rolled at (+2), 255 while none was (made 0 as the resolve ends).</summary>
    public int Chance = 255;
    /// <summary>How it shows (+3): 6 not reached, 4 miss, 0 harm, 5 help, 1 critical.</summary>
    public int Kind = 6;
    /// <summary>A place rather than a fighter (+0x40): effects pass it by.</summary>
    public bool Void;
    public int Hp, Mp, Risk, Strength, Intelligence, Agility, MaxHp, MaxMp, BladeDp, BladePp, Wear, ShieldPp;
    public int HpMode, MpMode, RiskMode, StrengthMode, IntelligenceMode, AgilityMode, MaxHpMode, MaxMpMode, BladeDpMode, BladePpMode, WearMode, ShieldPpMode;
    /// <summary>Mode bits 16 and 17: a status effect's showing, 1 harmful, 2 helpful.</summary>
    public int ClassMode;
    /// <summary>The status bits it sets (+0x14) and clears (+0x18).</summary>
    public uint Set, Clear;
    /// <summary>The user's entry marked by Eureka, Fixate or Unlock (keeps it from showing as a miss).</summary>
    public bool Marked;
    /// <summary>Each limb's share of the hit points and the DP its armour loses with them.</summary>
    public readonly int[] LimbHp = new int[6], LimbWear = new int[6];

    public bool Nothing => HpMode == 0 && MpMode == 0 && RiskMode == 0 && StrengthMode == 0 && IntelligenceMode == 0 && AgilityMode == 0 && MaxHpMode == 0
        && MaxMpMode == 0 && ClassMode == 0 && BladeDpMode == 0 && BladePpMode == 0 && WearMode == 0 && ShieldPpMode == 0 && !Marked && Set == 0 && Clear == 0;

    /// <summary>Settles how the entry shows as the resolve ends (BATTLE.PRG 0x80085a34).</summary>
    public void Showing()
    {
        if (Void) return;
        if (Chance == 255) Chance = 0;
        if (Kind != 6) return;
        if (Nothing) { Kind = 4; Chance = 0; return; }
        foreach (int mode in new[] { HpMode, MpMode, RiskMode, StrengthMode, IntelligenceMode, AgilityMode, MaxHpMode, MaxMpMode, ClassMode })
            if (mode != 0) { Kind = mode switch { 1 => 0, 2 => 5, _ => 1 }; return; }
    }

    /// <summary>Clears what it holds except its fighter and limb (0x80085718), as for a crate that takes nothing.</summary>
    public void Reset()
    {
        Hp = Mp = Risk = Strength = Intelligence = Agility = MaxHp = MaxMp = BladeDp = BladePp = Wear = ShieldPp = 0;
        HpMode = MpMode = RiskMode = StrengthMode = IntelligenceMode = AgilityMode = MaxHpMode = MaxMpMode = ClassMode = BladeDpMode = BladePpMode = WearMode = ShieldPpMode = 0;
        Set = Clear = 0;
        Marked = false;
        Array.Clear(LimbHp);
        Array.Clear(LimbWear);
        Chance = 0;
        Kind = 4;
    }
}

/// <summary>An action resolved (BATTLE.PRG's 2124-byte result): its record, its user's entry and each target's.</summary>
public sealed class BattleResolution
{
    public ActionRecord Record;
    public BattleFighter? Caster;
    public BattleOutcome? Self;
    public readonly List<BattleOutcome> Targets = new();
    /// <summary>Whether its user could pay for it (0x8008574c), which a live resolve has charged.</summary>
    public bool Paid = true;
}
