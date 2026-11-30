// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Read-only retail tables needed by <see cref="BattlePlanner"/> (implemented directly by <see cref="FieldContent"/>).
/// </summary>
public interface IBattlePlannerRules : IBattleRules
{
    int[] NearRange(int id);
    bool Unheeded(int id);
    (int Horizon, int Keep)[] PlanPasses();
    int Relation(int faction, bool toPlayer);
    int Sin(int angle);
    int Cos(int angle);
    int Root(long value);
    int Angle(int dx, int dz);
    (int X, int Y, int Z) Normalise(int dx, int dy, int dz);
}

/// <summary>
/// A fighter snapshot as the BATTLE.PRG AI planner reckons it (24-byte snapshot, 0x800dc424):
/// HP/MP, weapon/shield DP (with maxima), and status bitmask.
/// </summary>
public struct FighterStanding
{
    public int Hp, MaxHp, Mp, MaxMp, BladeDp, BladeMaxDp, ShieldDp, ShieldMaxDp;
    public uint Statuses;
}

/// <summary>
/// Portable BATTLE.PRG enemy AI planner, reach/measure evaluator, faction relation table, and
/// token-telegraph coordinator (0x800dc284..0x800de3e4, 0x800d820c..0x800d85d8, 0x800e5568..0x800e7370).
/// </summary>
public sealed class BattlePlanner
{
    private readonly IBattlePlannerRules _field;
    private readonly Func<uint> _nextRandom;

    /// <summary>Frames since the fight was last planned (BATTLE.PRG clock at +0x18, 0x800d8ef4).</summary>
    public int PlanClock { get; set; }

    private readonly HashSet<(BattleFighter Target, int Action)> _planned = new();
    private readonly List<EnemyPlanEntry> _lastResorts = new();
    private int _lastResortSlots;

    public BattlePlanner(IBattlePlannerRules field, Func<uint> nextRandom)
    {
        _field = field;
        _nextRandom = nextRandom;
    }

    public void Reset()
    {
        PlanClock = 0;
        _planned.Clear();
        _lastResorts.Clear();
        _lastResortSlots = 0;
    }

    public void ResetRound()
    {
        PlanClock = 0;
        _planned.Clear();
    }

    public void TickClock()
    {
        if (PlanClock < 0xFFFE) PlanClock++;
    }

    /// <summary>How the AI currently regards another fighter: 1 neither, 2 ally, 3 foe; 0 without a relation.</summary>
    public static int Relation(BattleFighter from, BattleFighter to) =>
        from.Mind is { } mind && (uint)to.Index < 16 ? (int)(mind.Relations[to.Index] >> 6 & 3) : 0;

    /// <summary>
    /// Sets how an actor stands to every other (BATTLE.PRG 0x800e7370): 2 to itself, else by its faction and
    /// whether the other is another of factions 0 to 2; one with no relation to it yet is set in turn.
    /// </summary>
    public void Relate(BattleFighter s, IReadOnlyList<BattleFighter> fighters, BattleFighter? ashley)
    {
        var m = s.Mind!;
        foreach (var k in fighters)
        {
            if (k.Mind is not { } other) continue;
            int r = k == s ? 2 : _field.Relation(s.Faction, !(k != ashley && k.Faction < 3));
            m.Relations[k.Index] = m.Relations[k.Index] & ~0xC0u | (uint)r << 6;
            if ((other.Relations[s.Index] >> 6 & 3) == 0) Relate(k, fighters, ashley);
        }
    }

    /// <summary>
    /// How a room character stood to Ashley as she leaves (BATTLE.PRG 0x800e6694): bit 0 won over, bits 1-2 relation,
    /// 3-4 return relation, 5 not dormant, 6-12 override frames left; -1 without an AI.
    /// </summary>
    public static int Bearing(BattleFighter c)
    {
        if (c.Mind is not { } m) return -1;
        uint word = m.Relations[0];
        return (m.Converted ? 1 : 0)
            | (int)(word >> 6 & 3) << 1
            | (int)(word >> 28 & 3) << 3
            | (m.Dormant == 0 ? 1 : 0) << 5
            | (int)(word >> 20 & 0x7F) << 6;
    }

    /// <summary>
    /// Restores how a room character stood to Ashley (BATTLE.PRG 0x800e72d0) across all active fighters.
    /// </summary>
    public static void Restore(BattleFighter c, int standing, IReadOnlyList<BattleFighter> fighters, Action<BattleFighter> onConverted)
    {
        if (c.Mind != null) c.Mind.Saved = standing;
        if (c.Mind != null && standing >= 0 && (standing & 0x20) != 0) c.Mind.Dormant = 0;
        foreach (var a in fighters)
        {
            if (a.Mind is not { Saved: >= 0 } m) continue;
            int h = m.Saved;
            m.Relations[0] = m.Relations[0] & 0xC80FFF30u
                | (uint)(h >> 3 & 3) << 28
                | (uint)(h >> 1 & 3) << 6
                | (uint)(h >> 6 & 0x7F) << 20;
            if ((h & 1) != 0) onConverted(a);
        }
    }

    /// <summary>
    /// Sets the icon over an actor (BATTLE.PRG 0x800d820c): 0x80 adds won-over, 0x40 clears it, else replaces icon.
    /// </summary>
    public static void Show(BattleFighter c, int value)
    {
        if (c.Mind is not { } m || c.Index == 0) return;
        if ((value & 0x80) != 0) m.Shown |= 0x80;
        else if ((value & 0x40) != 0) m.Shown &= 0x7F;
        else m.Shown = m.Shown & 0x80 | value & 0x7F;
    }

    /// <summary>Holds an icon over an actor for <paramref name="frames"/> frames (BATTLE.PRG 0x800d8260).</summary>
    public static void Flash(BattleFighter c, int icon, int frames)
    {
        c.Mind!.Icon = icon;
        c.Mind.IconTimer = frames;
    }

    /// <summary>Takes a telegraph/action token (BATTLE.PRG 0x800d836c).</summary>
    public static bool AcquireToken<T>(T c, List<T> holders, int tokenLimit, bool launched) where T : BattleFighter
    {
        var m = c.Mind!;
        if (m.Token != 0) return true;
        if (tokenLimit < holders.Count || m.Refractory != 0 || launched) return false;
        m.Token = m.AfterRelease != 0 ? 32 : 1;
        holders.Insert(0, c);
        return true;
    }

    /// <summary>Releases a held token (BATTLE.PRG 0x800d82cc).</summary>
    public static void ReleaseToken<T>(T c, List<T> holders, int fighterCount) where T : BattleFighter
    {
        if (!holders.Remove(c)) return;
        var m = c.Mind!;
        m.Token = 0;
        m.Refractory = fighterCount == 2 ? 0 : 48;
        m.AfterRelease = 90;
        Show(c, 0);
    }

    /// <summary>Advances a fighter's token/telegraph timers by one frame (BATTLE.PRG 0x800dbfe4).</summary>
    public static void StepToken<T>(T c, List<T> holders, int fighterCount, Action<T> onRemember) where T : BattleFighter
    {
        var m = c.Mind!;
        if (m.Token != 0)
        {
            m.Token = (m.Token + 1) & 0xFFFF;
            if (m.Token != 0)
            {
                if (m.Token < 121) { Show(c, (m.Token < 8 ? 0 : m.Token < 16 ? 1 : m.Token < 24 ? 2 : 3) + 1); return; }
                onRemember(c);
                ReleaseToken(c, holders, fighterCount);
            }
        }
        if (m.AfterRelease != 0) Show(c, --m.AfterRelease == 0 ? 0 : 4);
        if (m.Refractory != 0) m.Refractory--;
    }

    /// <summary>Whether an enemy may close to its move's reach (BATTLE.PRG 0x800db8ac).</summary>
    public static bool MayEngage<T>(T c, EnemyPlanEntry e, List<T> holders, int tokenLimit, int engagers) where T : BattleFighter
    {
        var m = c.Mind!;
        if (m.Token != 0) return true;
        if (m.Refractory != 0 || (m.Relations[e.Target.Index] & 1) == 0 || tokenLimit < engagers) return false;
        return holders.Contains(c) || tokenLimit >= holders.Count;
    }

    /// <summary>How an action picks its target (BATTLE.PRG 0x800e5710): 1 target, 2 limbs, 3 area, 0 none.</summary>
    public static (int Kind, bool NotSelf) Targeting(ActionRecord record)
    {
        int bit = 1 << record.TargetKind;
        return ((bit & 0xA) != 0 ? 1 : (bit & 0x40A0) != 0 ? 2 : (bit & 0x1954) != 0 ? 3 : 0, (bit & 0x4198) != 0);
    }

    /// <summary>
    /// Whether an action is harm (bit 15) or help (bit 14) to a target (BATTLE.PRG 0x800dc484/0x800dc48c):
    /// action 0x60 swaps harm and help on a target of class 2.
    /// </summary>
    public static bool Harms(ActionRecord record, int action, BattleFighter target, bool help)
    {
        bool set = (record.Flags >> (help ? 14 : 15) & 1) != 0;
        return action == 0x60 && (target.Class & 7) == 2 ? !set : set;
    }

    /// <summary>Largest magic cost among an actor's actions (0x800e5710); 1 for Ashley.</summary>
    public int MostMagic(BattleFighter c, BattleFighter? ashley)
    {
        if (c == ashley) return 1;
        int most = 0;
        foreach (var limb in c.Limbs)
            foreach (int action in limb.Actions)
                if (action != 0 && _field.Action(action) is { CostKind: 1 } record) most = Math.Max(most, record.Cost);
        return most;
    }

    /// <summary>A fighter's well-being as the planner reckons it (BATTLE.PRG 0x800dcc94 / 0x800dc284).</summary>
    public int WellBeing(BattleFighter c, FighterStanding s, BattleFighter? ashley)
    {
        int standing = 0;
        bool silenceCounts = MostMagic(c, ashley) != 0;
        for (int bit = 0; bit < 32; bit++)
            if ((s.Statuses >> bit & 1) != 0 && (bit != 12 || silenceCounts)) standing += _field.Status(bit).Weight;
        if (s.Hp == 0) standing -= 128;
        if (s.Hp * 128 < s.MaxHp * 44) standing -= 84;
        int life = s.MaxHp != 0 ? s.Hp * 128 / s.MaxHp : 0, magic = s.MaxMp != 0 ? s.Mp * 128 / s.MaxMp : 0;
        int gear = (s.BladeMaxDp != 0 ? s.BladeDp * 128 / s.BladeMaxDp : 0) + (s.ShieldMaxDp != 0 ? s.ShieldDp * 128 / s.ShieldMaxDp : 0);
        return 6 * standing + 4 * life + magic + 2 * gear;
    }

    /// <summary>Whether an enemy can make the action in <paramref name="slot"/> (BATTLE.PRG 0x800e4df8).</summary>
    public bool Usable(BattleFighter enemy, int slot, int action)
    {
        if (slot >= enemy.Limbs.Count || enemy.Limbs[slot].Hp < 2) return false;
        var record = _field.Action(action);
        if (enemy.Has(BattleStatus.Paralysis) && record.CostKind is not (1 or 2)) return false;
        return record.CostKind switch
        {
            1 => enemy.Mp >= record.Cost && !enemy.Has(BattleStatus.Silence),
            3 => enemy.Hp >= record.Cost + enemy.MaxHp / 2,
            4 => enemy.Blade.Dp >= record.Cost,
            _ => true,
        };
    }

    /// <summary>Whether an enemy may make <paramref name="action"/> on <paramref name="target"/> (BATTLE.PRG 0x800e4cf4).</summary>
    public bool Allowed(BattleFighter enemy, int action, BattleFighter target, BattleFighter? ashley)
    {
        int relation = Relation(enemy, target);
        if (relation < 2) return false;
        var record = _field.Action(action);
        if (Harms(record, action, target, help: true))
        {
            if (relation >= 3) return false;
            int most = MostMagic(target, ashley);
            bool unable = (target.Status & 0x9E2B0) != 0 || most != 0 && target.Has(BattleStatus.Silence);
            bool shortMp = most != 0 && (target.Mp < most || target.Mp * 2 < target.MaxMp);
            bool weak = target.Hp * 2 < target.MaxHp;
            int troubles = (unable ? 1 : 0) | (shortMp ? 2 : 0) | (weak ? 4 : 0);
            if ((record.Flags & 0x100) == 0 && (record.Flags >> 9 & troubles) == 0) return false;
        }
        if (Harms(record, action, target, help: false) && relation < 3) return false;
        return !(target == enemy && Targeting(record).NotSelf);
    }

    /// <summary>How far a range record reaches (BATTLE.PRG 0x800e5568).</summary>
    public int RangeReach(int[] range)
    {
        int shape = range[3] & 7, angle = (range[3] >> 3) * 128;
        if ((1 << shape & 0x16) != 0) return range[2] * 32 * Math.Abs(_field.Cos(angle)) >> 12;
        return range[1] * 32 * Math.Abs((1 << shape & 8) != 0 ? _field.Cos(angle) : _field.Sin(angle)) >> 12;
    }

    /// <summary>An action's reach squared for its user (BATTLE.PRG 0x800e5698).</summary>
    public uint Reach2(BattleFighter c, int action)
    {
        var record = _field.Action(action);
        int reach = record.Range[0] == 255 ? (int)c.AttackRange.Z * Math.Abs(_field.Cos((c.Tilt >> 3) * 128)) >> 12 : RangeReach(record.Range);
        return reach > 32 ? (uint)((reach - 32) * (reach - 32)) : (uint)(reach * reach);
    }

    /// <summary>Measures a planned move's reach squared, minimum margin, and planner flags (0x800dd918).</summary>
    public (uint Reach2, int Margin, int Flags) Measure(BattleFighter c, EnemyPlanEntry e)
    {
        var record = _field.Action(e.Action);
        uint reach2 = Reach2(c, e.Action);
        if (e == c.Mind?.Fallback) return (reach2, 0, (record.Flags & 0x1000) != 0 ? 4 : 0);
        int root = _field.Root(reach2), margin = 0;
        if ((record.Flags & 0x2000) != 0) margin = _field.NearRange(e.Action)[1] * 32;
        else if ((record.Flags & 0x80) != 0 && RangeReach(_field.NearRange(e.Action)) is var near && near < root) margin = near;
        bool harms = Harms(record, e.Action, e.Target, help: false);
        int flags = ((record.Flags & 0x2080) != 0 ? 2 : 0) | ((record.Flags & 0x1000) != 0 ? 4 : 0) | ((1 << record.TargetKind & 0x154) != 0 ? 8 : 0)
            | (harms ? 16 : 0) | (Harms(record, e.Action, e.Target, help: true) ? 32 : 0)
            | (harms && reach2 > 0x51000 && (record.Flags & 0x2000) == 0 ? 1 : 0);
        return (reach2, margin, flags);
    }

    public int Reach(BattleFighter c, EnemyPlanEntry e) => _field.Root(Measure(c, e).Reach2);

    /// <summary>Whether a move cools (BATTLE.PRG 0x800dbc60): any for one won over; else harm not on a crate.</summary>
    public bool Cooled(BattleFighter c, EnemyPlanEntry e) => c.Mind!.Converted || (Measure(c, e).Flags & 16) != 0 && !e.Target.Cube;

    /// <summary>Whether an enemy is ready to make a move (BATTLE.PRG 0x800dbcb4).</summary>
    public bool Ready(BattleFighter c, EnemyPlanEntry e) => c.Recovery == 0 && (!Cooled(c, e) || c.Cooldown == 0);

    /// <summary>Sorts plan entries by score, best first (BATTLE.PRG 0x800e6958 quicksort pivoting on middle).</summary>
    public static void SortPlans(List<EnemyPlanEntry> plans, int first, int last)
    {
        if (first >= last) return;
        int middle = (first + last) >> 1;
        (plans[first], plans[middle]) = (plans[middle], plans[first]);
        int kept = first;
        for (int i = first + 1; i <= last; i++)
            if (plans[first].Score < plans[i].Score) { kept++; (plans[kept], plans[i]) = (plans[i], plans[kept]); }
        (plans[first], plans[kept]) = (plans[kept], plans[first]);
        SortPlans(plans, first, kept - 1);
        SortPlans(plans, kept + 1, last);
    }

    /// <summary>Scores a candidate move (BATTLE.PRG 0x800dcc94).</summary>
    public int Score(
        BattleFighter enemy,
        int action,
        BattleFighter? target,
        int limb,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Func<ActionRecord, BattleFighter, BattleFighter, int, List<(BattleFighter Who, int Limb)>> gatherTargets,
        Func<int, BattleFighter, List<(BattleFighter Who, int Limb)>, BattleResolution> resolvePreview,
        out int weight)
    {
        weight = 128;
        var record = action != 0 ? _field.Action(action) : default;
        if ((record.Flags & 0x20) != 0 && (_nextRandom() & 0x7F) < 115) return int.MinValue;
        var standings = new Dictionary<BattleFighter, FighterStanding>();
        foreach (var f in fighters)
            standings[f] = new FighterStanding
            {
                Hp = f.Hp, MaxHp = f.MaxHp, Mp = f.Mp, MaxMp = f.MaxMp, BladeDp = f.Blade.Dp, BladeMaxDp = f.Blade.MaxDp,
                ShieldDp = f.Shield.Dp, ShieldMaxDp = f.Shield.MaxDp, Statuses = f.Status,
            };
        int bonus = 0;
        if (enemy.WeighsLightly && (record.Flags & 0x10) != 0) { bonus = 1; weight = 40; }
        else if (action != 0 && target != null)
        {
            var result = resolvePreview(action, enemy, gatherTargets(record, enemy, target, limb));
            static int Moved(int value, int most, int by, int mode) => Math.Clamp(mode == 2 ? value + by : value - by, 0, most);
            var user = standings[enemy];
            switch (record.CostKind)
            {
                case 1: user.Mp = Moved(user.Mp, user.MaxMp, record.Cost, 1); break;
                case 3: user.Hp = Moved(user.Hp, user.MaxHp, record.Cost, 1); break;
                case 6: user.BladeDp = Moved(user.BladeDp, user.BladeMaxDp, record.Cost, 1); break;
            }
            standings[enemy] = user;
            foreach (var entry in result.Self != null ? new List<BattleOutcome>(result.Targets) { result.Self } : result.Targets)
            {
                if (entry.Void || !standings.TryGetValue(entry.Who, out var standing)) continue;
                standing.Hp = Moved(standing.Hp, standing.MaxHp, entry.Hp, entry.HpMode);
                standing.Mp = Moved(standing.Mp, standing.MaxMp, entry.Mp, entry.MpMode);
                standing.BladeDp = Moved(standing.BladeDp, standing.BladeMaxDp, entry.BladeDp, entry.BladeDpMode);
                standing.ShieldDp = Moved(standing.ShieldDp, standing.ShieldMaxDp, entry.Wear, entry.WearMode);
                standing.Statuses = (standing.Statuses | entry.Set) & ~entry.Clear;
                standings[entry.Who] = standing;
            }
            var mine = result.Targets.Find(entry => entry.Who == target && !entry.Void);
            int chance = mine?.Chance ?? 0;
            weight = (chance + chance / 4 + chance / 32) & 0xFF;
        }
        int total = 0;
        foreach (var f in fighters)
        {
            int relation = Relation(enemy, f);
            if (relation == 1) continue;
            int wellBeing = WellBeing(f, standings[f], ashley);
            total += relation == 2 ? wellBeing : -wellBeing;
        }
        return (total + bonus) * 128 + weight;
    }

    private void ProposeEntry(BattleFighter enemy, EnemyPlanEntry entry)
    {
        if (enemy.Plans.Count >= 16 || entry.Weight == 0) return;
        _planned.Add((entry.Target, entry.Action));
        enemy.Plans.Add(entry.Copy());
    }

    private void KeepLastResort(EnemyPlanEntry entry)
    {
        if ((_field.Action(entry.Action).Flags & 0x40) == 0) return;
        int bit = 1 << (entry.Slot * 4 + entry.Index);
        if ((_lastResortSlots & bit) != 0 || _lastResorts.Count >= 16) return;
        _lastResortSlots |= bit;
        _lastResorts.Add(entry.Copy());
    }

    private void ProposeHorizon(
        BattleFighter enemy,
        int horizon,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Func<ActionRecord, BattleFighter, BattleFighter, int, List<(BattleFighter Who, int Limb)>> gatherTargets,
        Func<int, BattleFighter, List<(BattleFighter Who, int Limb)>, BattleResolution> resolvePreview)
    {
        int standStill = Score(enemy, 0, null, 0, fighters, ashley, gatherTargets, resolvePreview, out _);
        for (int slot = 0; slot < 6 && slot < enemy.Limbs.Count; slot++)
            for (int index = 0; index < 4; index++)
            {
                int action = enemy.Limbs[slot].Actions[index];
                if (action == 0 || !Usable(enemy, slot, action)) continue;
                var (kind, _) = Targeting(_field.Action(action));
                foreach (var target in fighters)
                {
                    if (target.Hp == 0 || !Allowed(enemy, action, target, ashley) || _planned.Contains((target, action))) continue;
                    var candidate = new EnemyPlanEntry { Action = action, Slot = slot, Index = index, Target = target, Horizon = horizon };
                    if (kind == 1)
                    {
                        candidate.Score = Score(enemy, action, target, 0, fighters, ashley, gatherTargets, resolvePreview, out candidate.Weight);
                        KeepLastResort(candidate);
                        if (candidate.Score > standStill) ProposeEntry(enemy, candidate);
                        continue;
                    }
                    if (kind is not (2 or 3)) continue;
                    EnemyPlanEntry? chosen = null, best = null;
                    int last = -1;
                    for (int limb = 0; limb < (kind == 2 ? 6 : 1); limb++)
                    {
                        if (kind == 2 && (limb >= target.Limbs.Count || target.Limbs[limb].MaxHp == 0)) continue;
                        last = limb;
                        candidate.Limb = kind == 2 ? limb : 0;
                        candidate.Score = Score(enemy, action, target, candidate.Limb, fighters, ashley, gatherTargets, resolvePreview, out candidate.Weight);
                        if ((_nextRandom() & 0x7F) < candidate.Weight && (chosen == null || chosen.Score < candidate.Score)) chosen = candidate.Copy();
                        if (best == null || best.Score < candidate.Score) best = candidate.Copy();
                    }
                    if (kind == 2)
                    {
                        int roll = (int)(_nextRandom() & 0xF), pick = (roll & 3) + (roll >> 2 & 1) + (roll >> 3 & 1);
                        candidate.Limb = pick < target.Limbs.Count && target.Limbs[pick].MaxHp != 0 || last < 0 ? pick : last;
                    }
                    KeepLastResort(candidate);
                    if (chosen != null && chosen.Score > standStill) ProposeEntry(enemy, chosen);
                    else if (best != null && best.Score > standStill) ProposeEntry(enemy, best);
                }
            }
    }

    /// <summary>Plans an enemy's moves across the three BATTLE.PRG look-ahead horizons (0x800de3e4).</summary>
    public void PlanMoves(
        BattleFighter enemy,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Func<ActionRecord, BattleFighter, BattleFighter, int, List<(BattleFighter Who, int Limb)>> gatherTargets,
        Func<int, BattleFighter, List<(BattleFighter Who, int Limb)>, BattleResolution> resolvePreview,
        Action<BattleFighter>? onFirstDropped = null)
    {
        enemy.Plans.Clear();
        _lastResorts.Clear();
        _lastResortSlots = 0;
        foreach (var limb in enemy.Limbs) foreach (int action in limb.Actions) _planned.RemoveWhere(mark => mark.Action == action);
        var kept = new List<(BattleFighter C, int Hp, int Mp, uint Status, int[] Limbs)>();
        foreach (var f in fighters) kept.Add((f, f.Hp, f.Mp, f.Status, f.Limbs.ConvertAll(l => l.Hp).ToArray()));
        int wait = Math.Max(enemy.Cooldown, enemy.Recovery / 35), clock = 0;
        var passes = _field.PlanPasses();
        var keep = new int[3];
        var chosen = new List<EnemyPlanEntry>[3];
        for (int pass = 0; pass < 3; pass++)
        {
            int horizon = Math.Max(passes[pass].Horizon, wait);
            clock += horizon;
            foreach (var f in fighters) f.ProjectForward(horizon, clock, _field);
            ProposeHorizon(enemy, horizon, fighters, ashley, gatherTargets, resolvePreview);
            SortPlans(enemy.Plans, 0, enemy.Plans.Count - 1);
            keep[pass] = Math.Min(enemy.Plans.Count, pass == 1 ? Math.Max(0, 16 - passes[2].Keep - keep[0]) : passes[pass].Keep);
            chosen[pass] = enemy.Plans.GetRange(0, keep[pass]);
            for (int i = keep[pass]; i < enemy.Plans.Count; i++) _planned.Remove((enemy.Plans[i].Target, enemy.Plans[i].Action));
            enemy.Plans.Clear();
        }
        foreach (var list in chosen) foreach (var entry in list) if (enemy.Plans.Count < 16) enemy.Plans.Add(entry);
        if (enemy.Plans.Count == 0 && enemy.LastResorts)
        {
            foreach (var entry in _lastResorts) { entry.Weight = 128; enemy.Plans.Add(entry); }
            SortPlans(enemy.Plans, 0, enemy.Plans.Count - 1);
        }
        foreach (var (c, hp, mp, status, limbs) in kept)
        {
            c.Hp = hp;
            c.Mp = mp;
            c.Status = status;
            for (int i = 0; i < limbs.Length; i++) c.Limbs[i].Hp = limbs[i];
        }
        if (enemy.Plans.Count >= 2)
            for (int pass = 0; pass < 3; pass++)
            {
                if (keep[pass] == 0) continue;
                for (int i = 0; i < keep[pass]; i++)
                {
                    long roll = _nextRandom() & 0x7F;
                    if (enemy.Plans[i].Action == 0 || roll >= Math.Min(enemy.Plans[i].Weight, 76)) continue;
                    (enemy.Plans[0], enemy.Plans[i]) = (enemy.Plans[i], enemy.Plans[0]);
                    SortPlans(enemy.Plans, 1, keep[pass] - 1);
                    break;
                }
                break;
            }
        for (int i = 0; i < enemy.Plans.Count; i++)
        {
            if (i > 0 && enemy.Plans[i].Horizon - enemy.Plans[0].Horizon < 80) enemy.Plans[i].Horizon = enemy.Plans[0].Horizon + 80;
            enemy.Plans[i].Horizon += (int)(_nextRandom() & 7);
        }
        Recheck(enemy, fighters, ashley, onFirstDropped);
    }

    /// <summary>Checks an enemy's standing plan (BATTLE.PRG 0x800d85d8); returns whether its first move was dropped.</summary>
    public bool Recheck(
        BattleFighter enemy,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Action<BattleFighter>? onFirstDropped = null)
    {
        var mind = enemy.Mind!;
        bool dropped = false;
        foreach (var entry in enemy.Plans)
            if (entry.Weight != 0 && entry.Horizon <= PlanClock && (!Allowed(enemy, entry.Action, entry.Target, ashley) || !Usable(enemy, entry.Slot, entry.Action)))
                entry.Weight = 0;
        if (enemy.Plans.Count > 0 && enemy.Plans[0].Weight == 0)
        {
            dropped = true;
            int next = enemy.Plans.FindIndex(1, entry => entry.Weight != 0);
            if (next < 0) enemy.Plans.Clear();
            else
            {
                enemy.Plans[0] = enemy.Plans[next];
                onFirstDropped?.Invoke(enemy);
            }
        }
        if (enemy.Plans.Count == 0)
        {
            mind.Phase = 3;
            foreach (var other in fighters) if (Relation(enemy, other) == 3) { mind.Phase = 2; break; }
        }
        else mind.Phase = PlanClock + 30 < enemy.Plans[0].Horizon ? 1 : 0;
        return dropped;
    }

    /// <summary>Voices an AI reaction cue (BATTLE.PRG 0x800e48a8): 1 alert, 2 calm.</summary>
    public void Voice(BattleFighter c, int cue, int odds)
    {
        if (c.Mind is not { } m) return;
        int roll = (int)(_nextRandom() & (uint)(odds - 1));
        if (m.Held || m.VoiceLockout != 0 || roll >= odds) return;
        m.VoiceLockout = 30;
        m.Cue = cue;
    }

    /// <summary>Turns an actor hostile toward another (BATTLE.PRG 0x800dc784).</summary>
    public void Antagonise(BattleFighter s, BattleFighter c)
    {
        var m = s.Mind!;
        if ((m.Relations[c.Index] >> 6 & 3) < 3)
        {
            m.Lost = true;
            Flash(s, 6, 40);
            Voice(s, 2, 128);
        }
        m.Relations[c.Index] = m.Relations[c.Index] & 0xFFFF803Fu | 0xC0;
    }

    /// <summary>Wins an actor over to Ashley's side (BATTLE.PRG 0x800dc210).</summary>
    public void Convert(BattleFighter s, bool force)
    {
        var m = s.Mind!;
        if (!force)
        {
            if ((_nextRandom() & 0x7F) >= 76) return;
            if (++m.Conversions < 2) return;
        }
        m.Converted = true;
        m.Calmed = m.Behaviour;
        m.Behaviour = EnemyBehaviour.Berserk;
        Show(s, 0x80);
    }

    /// <summary>Calms a converted actor back to its faction relations and behaviour (BATTLE.PRG 0x800dc19c).</summary>
    public void Calm(BattleFighter s, IReadOnlyList<BattleFighter> fighters, BattleFighter? ashley)
    {
        var m = s.Mind!;
        m.Conversions = 0;
        if (!m.Converted) return;
        m.Converted = false;
        Show(s, 0x40);
        Relate(s, fighters, ashley);
        if (m.Calmed is { } own) { m.Behaviour = own; m.Calmed = null; }
        if (!m.Retaliates)
        {
            Flash(s, 6, 40);
            Voice(s, 2, 128);
        }
    }

    /// <summary>Updates faction alliances for converted actors and defenders (BATTLE.PRG 0x800dd344).</summary>
    public void TakeSides(BattleFighter s, IReadOnlyList<BattleFighter> fighters, BattleFighter? ashley)
    {
        var m = s.Mind!;
        if (m.Converted)
        {
            foreach (var k in fighters)
            {
                if (k.Mind is not { } oa) continue;
                int r = k == s || k == ashley || k.Faction == 3 ? 2 : oa.Converted ? 1 : (oa.Relations[0] >> 6 & 3) == 3 ? 3 : 1;
                if (r == 3) m.Relations[k.Index] &= ~(0x7Fu << 20);
                m.Relations[k.Index] = m.Relations[k.Index] & ~0xC0u | (uint)r << 6;
            }
            return;
        }
        if (!m.Defends) return;
        bool Mutual(BattleFighter k) => k.Mind is { } km && (m.Relations[k.Index] >> 6 & 3) == 2 && (km.Relations[s.Index] >> 6 & 3) == 2;
        foreach (var k in fighters)
        {
            if (!Mutual(k)) continue;
            foreach (var j in fighters)
            {
                if (j.Index >= 16 || (m.Relations[j.Index] >> 6 & 3) != 1 || (m.Relations[j.Index] & 1) == 0 || (k.Mind!.Relations[j.Index] >> 6 & 3) != 3) continue;
                bool sided = false;
                foreach (var q in fighters)
                    if (Mutual(q) && ((q.Mind!.Relations[j.Index] >> 6 & 3) == 2 || (q.Mind.Relations[j.Index] >> 20 & 0x7F) != 0 && (q.Mind.Relations[j.Index] >> 28 & 3) == 2))
                    {
                        sided = true;
                        break;
                    }
                if (!sided) Antagonise(s, j);
            }
        }
    }

    /// <summary>Reacts to an action made on <paramref name="s"/> (BATTLE.PRG 0x800dd000).</summary>
    public void Heed(
        BattleFighter s,
        BattleFighter? caster,
        int action,
        BattleFighter? target,
        int targetHpBefore,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Action? onAshleyHurtTarget = null)
    {
        if (caster == null || s == ashley || target != s || caster == s || caster.Mind is not { } ca) return;
        if (_field.Unheeded(action)) return;
        var m = s.Mind!;
        var record = _field.Action(action);
        if (m.Dormant == 1) m.Dormant = 2;
        if (Harms(record, action, s, help: true))
        {
            if (caster == ashley && !m.Converted && m.Convertible) Convert(s, false);
            else if ((ca.Relations[s.Index] >> 6 & 3) == 3) Calm(s, fighters, ashley);
        }
        m.Relations[caster.Index] = m.Relations[caster.Index] & ~(0x1Fu << 15) | 28u << 15;
        if (!Harms(record, action, s, help: false)) return;
        if (caster == ashley && s.Hp < targetHpBefore) onAshleyHurtTarget?.Invoke();
        if (caster == ashley && m.Convertible) Calm(s, fighters, ashley);
        if (m.Retaliates && (!m.Avenges || caster == ashley)) { Antagonise(s, caster); return; }
        uint own = m.Relations[caster.Index];
        if ((own >> 6 & 3) == 3) return;
        uint theirs = ca.Relations[s.Index];
        if ((theirs >> 20 & 0x7F) != 0)
        {
            ca.Relations[s.Index] = theirs & ~(0x7Fu << 20) & ~0xC0u | (theirs >> 28 & 3) << 6;
            return;
        }
        m.Relations[caster.Index] = own & ~(3u << 28) | 127u << 20 | (own >> 6 & 3) << 28;
        if (m.Avenges) Antagonise(s, caster);
    }

    /// <summary>Everyone heeds an action and takes sides (BATTLE.PRG 0x800dc810).</summary>
    public void React(
        BattleFighter? caster,
        int action,
        BattleFighter? target,
        int targetHpBefore,
        IReadOnlyList<BattleFighter> fighters,
        BattleFighter? ashley,
        Action? onAshleyHurtTarget = null)
    {
        foreach (var s in fighters)
            if (s.Mind != null) Heed(s, caster, action, target, targetHpBefore, fighters, ashley, onAshleyHurtTarget);
        foreach (var s in fighters)
            if (s.Mind != null) TakeSides(s, fighters, ashley);
    }

    /// <summary>Squared distance between two points with 16-bit signed deltas (BATTLE.PRG 0x800e4624).</summary>
    public static uint Distance(Vector3 a, int ha, Vector3 b, int hb)
    {
        long dx = (short)((int)a.X - (int)b.X);
        long dy = (short)((int)a.Y + ha - ((int)b.Y + hb));
        long dz = (short)((int)a.Z - (int)b.Z);
        return (uint)(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Cosine (-4096..4096) between an actor's facing+twist and the ground direction to <paramref name="point"/> (0x800e437c).</summary>
    public int Cone(Vector3 selfPos, float selfFacing, int selfTwist, Vector3 point, uint d2)
    {
        if (d2 == 0) return 4096;
        int a = (3072 - (short)((int)selfFacing + selfTwist)) & 0xFFF;
        int along = _field.Cos(a), across = _field.Sin(a);
        var (nx, _, nz) = _field.Normalise((short)(int)point.X - (short)(int)selfPos.X, 0, (short)(int)point.Z - (short)(int)selfPos.Z);
        return Math.Clamp((nx * along + nz * across) >> 12, -4096, 4096);
    }

    /// <summary>Updates how <paramref name="self"/> perceives <paramref name="other"/> (BATTLE.PRG 0x800d87e8).</summary>
    public void Perceive<T>(
        T self,
        T other,
        IReadOnlyList<T> fighters,
        BattleNavGrid nav,
        Func<T, Vector3> position,
        Func<T, Vector3> origin,
        Func<T, float> facing,
        Func<T, (int X, int Z)> tileOf,
        Func<int, int, bool> tilePerceived) where T : BattleFighter
    {
        var m = self.Mind!;
        var om = other.Mind;
        int o = other.Index;
        var me = position(self);
        var them = origin(other);
        uint d2 = Distance(me, m.Height, them, om?.Height ?? -64);
        m.Distances[o] = d2;
        uint rel = m.Relations[o];
        var theirs = tileOf(other);
        if (theirs == m.Tile || other.Cube) rel |= 0x40000004;
        else
        {
            m.Sightings = (m.Sightings + 1) & 0xFF;
            if ((m.Sightings & 1) != 0) rel = nav.Clear(them, om?.Head ?? 128, me, m.Head) ? rel | 1u << 30 : rel & ~(1u << 30);
            else rel = nav.Clear(them, om != null ? Math.Abs(om.Height) : 64, me, Math.Abs(m.Height)) ? rel | 4 : rel & ~4u;
            if ((rel & 4) != 0) rel |= 1u << 30;
        }
        rel = Cone(me, facing(self), m.Twist, them, d2) >= m.ConeCosine ? rel | 8 : rel & ~8u;
        if (ReferenceEquals(other, self)) rel = (rel | 0x21) & ~2u;
        else
        {
            bool sighted = d2 <= m.SightSquared && (rel & 8) != 0 && (m.BlindSight || (rel >> 30 & 1) != 0);
            uint memory = rel >> 15 & 0x1F;
            if (memory != 0) { rel = rel & ~(0x1Fu << 15) | (memory - 1) << 15; sighted = true; }
            bool was = (m.Relations[o] & 1) != 0;
            rel = sighted ? rel | 1 : rel & ~1u;
            rel = !sighted && was ? rel | 2 : rel & ~2u;
            rel = sighted || d2 < m.HearingSquared && (rel >> 30 & 1) != 0 ? rel | 0x20 : rel & ~0x20u;
        }
        rel = tilePerceived(theirs.X, theirs.Z) || (rel & 1) != 0 ? rel | 1u << 31 : rel & ~(1u << 31);
        int toward = _field.Angle((int)(them.X - me.X), (int)(them.Z - me.Z)), girth = om?.Radius ?? 63;
        bool occluded = false;
        foreach (var k in fighters)
        {
            if (ReferenceEquals(k, self) || ReferenceEquals(k, other) || k.Index >= 16 || d2 < m.Distances[k.Index]) continue;
            var at = position(k);
            int off = _field.Angle((int)(at.X - me.X), (int)(at.Z - me.Z)) - toward;
            if (_field.Cos(off) < 0) continue;
            if (Math.Abs((long)_field.Root(m.Distances[k.Index]) * _field.Sin(off) >> 12) < girth) { occluded = true; break; }
        }
        rel = occluded ? rel | 1u << 27 : rel & ~(1u << 27);
        m.Relations[o] = rel;
        if (ReferenceEquals(other, self) || om == null) return;
        uint timer = rel >> 20 & 0x7F;
        if (timer != 0)
        {
            rel = rel & ~(0x7Fu << 20) | --timer << 20;
            if (timer == 0) rel = rel & ~0xC0u | (rel >> 28 & 3) << 6;
        }
        if (m.Forgets && (rel >> 6 & 3) == 3)
        {
            if ((rel & 1) != 0) rel &= ~(0x7Fu << 8);
            else
            {
                uint unseen = ((rel >> 8) + 1) & 0x7F;
                rel = rel & ~(0x7Fu << 8) | unseen << 8;
                if (unseen > 120) rel = rel & ~0xC0u | 1u << 6;
            }
        }
        m.Relations[o] = rel;
    }

    /// <summary>Picks the nearest active special spot for an enemy (BATTLE.PRG 0x800dd7cc).</summary>
    public static void NearestSpot(EnemyMind m, Vector3 selfPos, int[] spots, BattleNavGrid nav)
    {
        uint least = uint.MaxValue;
        foreach (int spot in spots)
        {
            if ((spot & 0x8000) == 0) continue;
            int x = (spot & 31) * 128 + 64, z = (spot >> 5 & 31) * 128 + 64;
            uint d = Distance(selfPos, 0, new Vector3(x, nav.FloorOf((x >> 7, z >> 7)), z), 0);
            if (d >= least) continue;
            least = d;
            m.Spot = (spot & 31, spot >> 5 & 31);
        }
    }

    /// <summary>Chooses an enemy's state (1 approach, 2 special spot) for its first planned move (0x800d9dd8).</summary>
    public void Choose(BattleFighter c, Vector3 selfPos, int[] spots, BattleNavGrid nav)
    {
        var m = c.Mind!;
        if (m.Behaviour != EnemyBehaviour.Patroller && m.UsesSpots && c.Plans.Count > 0 && (Measure(c, c.Plans[0]).Flags & 1) != 0)
        {
            m.State = 2;
            NearestSpot(m, selfPos, spots, nav);
        }
        else m.State = 1;
    }

    /// <summary>Host operations invoked by <see cref="Behave"/> when executing an enemy's chosen behaviour.</summary>
    public interface IBehaviourHost
    {
        BattleFighter? Ashley { get; }
        BattleFighter? FighterAt(int index);
        (int X, int Z) TileOf(BattleFighter fighter);
        Vector3 PositionOf(BattleFighter fighter);
        Vector3 OriginOf(BattleFighter fighter);
        int FloorOf((int X, int Z) tile);
        bool Chase(BattleFighter self, BattleFighter target, int stop, bool backsOff);
        bool HoldRange(BattleFighter self, BattleFighter target);
        bool Flee(BattleFighter self, bool run, IReadOnlyList<BattleFighter> fighters);
        void Wander(BattleFighter self);
        void WanderAround(BattleFighter self, (int X, int Z) home, int radius);
        void GoTo(BattleFighter self, (int X, int Z) tile, int radius);
        void Patrol(BattleFighter self);
        void Face(BattleFighter self);
        bool FinalForm(BattleFighter self);
        bool MayEngage(BattleFighter self, EnemyPlanEntry entry);
        void AcquireToken(BattleFighter self);
        void ReleaseToken(BattleFighter self);
        void CountEngager();
    }

    /// <summary>The first actor other than itself to which it stands as <paramref name="relation"/> (BATTLE.PRG 0x800dbb2c).</summary>
    public static BattleFighter? FirstWith(BattleFighter c, int relation, IReadOnlyList<BattleFighter> fighters)
    {
        for (int i = 0; i < fighters.Count; i++)
        {
            var k = fighters[i];
            if (k != c && k.Index < 16 && (c.Mind!.Relations[k.Index] >> 6 & 3) == relation) return k;
        }
        return null;
    }

    /// <summary>Executes the enemy's BATTLE.PRG behaviour routine (0x800F1790).</summary>
    public bool Behave(BattleFighter c, IReadOnlyList<BattleFighter> fighters, IBehaviourHost host)
    {
        var m = c.Mind!;
        var first = c.Plans.Count > 0 ? c.Plans[0] : null;
        switch (m.Behaviour)
        {
            case EnemyBehaviour.Fighter:
                if (!m.Retreating) return Pursue(c, fighters, host);
                if (!host.Flee(c, true, fighters)) host.Wander(c);
                return true;
            case EnemyBehaviour.KeepsDistance:
            {
                if (m.Retreating) return host.Flee(c, true, fighters);
                if (m.Phase is not (0 or 1) || first == null) return Pursue(c, fighters, host);
                int stop = 256;
                if (m.Phase == 0) stop = Math.Min(stop, Reach(c, first));
                return host.Chase(c, first.Target, stop, false) || host.HoldRange(c, first.Target);
            }
            case EnemyBehaviour.FollowsAlly:
            {
                if (Pursue(c, fighters, host)) return true;
                if (FirstWith(c, 2, fighters) is not { } ally) return false;
                if (m.Distances[ally.Index] > 0x64000) host.GoTo(c, host.TileOf(ally), 0);
                else host.WanderAround(c, host.TileOf(ally), 5);
                return true;
            }
            case EnemyBehaviour.Escort:
                return Escort(c, 288, true, host);
            case EnemyBehaviour.PackHunter:
            {
                if (m.Retreating) return host.Flee(c, true, fighters);
                if (FirstWith(c, 3, fighters) is not { } foe || FirstWith(c, 2, fighters) == null) return Pursue(c, fighters, host);
                return host.Chase(c, foe, 1024, true) || Pursue(c, fighters, host);
            }
            case EnemyBehaviour.Bodyguard:
                return Guard(c, fighters, host);
            case EnemyBehaviour.Patroller:
                if (m.Retreating) { if (!host.Flee(c, true, fighters)) host.Wander(c); return true; }
                if (Pursue(c, fighters, host)) return true;
                host.Patrol(c);
                return true;
            case EnemyBehaviour.ScaredEscort:
            {
                if (Escort(c, 384, false, host)) return true;
                for (int i = 0; i < fighters.Count; i++)
                {
                    var k = fighters[i];
                    uint w = m.Relations[k.Index];
                    if ((w >> 6 & 3) == 3 || (w >> 20 & 0x7F) == 0) continue;
                    m.Relations[k.Index] = w | 0xC0;
                    bool fled = host.Flee(c, false, fighters);
                    m.Relations[k.Index] = m.Relations[k.Index] & ~0xC0u | (m.Relations[k.Index] >> 28 & 3) << 6;
                    if (fled) return true;
                }
                return false;
            }
            case EnemyBehaviour.Berserk:
                if (m.Token >= 32 && Pursue(c, fighters, host)) return true;
                return host.Ashley != null && (host.Chase(c, host.Ashley, 256, false) || host.HoldRange(c, host.Ashley));
            case EnemyBehaviour.FinalForm:
                return host.FinalForm(c);
            default:
                return false;
        }
    }

    private bool Escort(BattleFighter c, int distance, bool backsOff, IBehaviourHost host)
    {
        var m = c.Mind!;
        if (m.Phase == 0 && c.Plans.Count > 0 && Engage(c, c.Plans[0], host)) return true;
        if (m.Leader >= 16 || host.FighterAt(m.Leader) is not { } leader) return false;
        if (host.Chase(c, leader, distance, backsOff))
        {
            if (m.Band == 1 && m.State != 7 && c.Plans.Count > 0)
            {
                m.FaceTarget = c.Plans[0].Target.Index;
                host.Face(c);
            }
            return true;
        }
        return host.HoldRange(c, leader);
    }

    private bool Guard(BattleFighter c, IReadOnlyList<BattleFighter> fighters, IBehaviourHost host)
    {
        var m = c.Mind!;
        var foe = FirstWith(c, 3, fighters);
        var ward = m.Leader < 16 && m.Leader != c.Index ? host.FighterAt(m.Leader) : null;
        bool ok = ward?.Mind != null && (m.Relations[ward.Index] >> 6 & 3) == 2;
        bool was = m.Protecting;
        m.Protecting = ok;
        if (foe != null && ok && (m.Relations[ward!.Index] & 0x20) != 0)
        {
            var w = host.PositionOf(ward);
            var ft = host.TileOf(foe);
            var f = new Vector3(ft.X * 128 + 64, 0, ft.Z * 128 + 64);
            var selfPos = host.PositionOf(c);
            int a1 = _field.Angle((int)(f.X - (w.X - 64)), (int)(f.Z - (w.Z - 64)));
            int a2 = _field.Angle((int)(selfPos.X - w.X), (int)(selfPos.Z - w.Z));
            int cosine = (_field.Cos(a1) * _field.Cos(a2) + _field.Sin(a1) * _field.Sin(a2)) >> 12;
            if (m.Intercept != 0) m.Intercept--;
            if (cosine >= -1200 || m.Intercept != 0)
            {
                var wt = host.TileOf(ward);
                var from = new Vector3(wt.X * 128 + 64, w.Y, wt.Z * 128 + 64);
                var toward = new Vector3(f.X - from.X, 0, f.Z - from.Z);
                float lenSq = toward.LengthSquared();
                var spot = from + (lenSq > 0 ? Vector3.Normalize(toward) * 320 : Vector3.Zero);
                m.Goal = ((int)MathF.Floor(spot.X / 128), (int)MathF.Floor(spot.Z / 128));
                m.Run = true;
                m.Order = EnemyOrder.Path;
                if (m.Intercept == 0) m.Intercept = 10;
                return true;
            }
        }
        if (ok)
        {
            if (foe != null && ward!.Mind!.Distances[foe.Index] <= 0x23FFF)
            {
                m.FaceTarget = ward.Index;
                host.Face(c);
                return true;
            }
            if (host.Chase(c, ward!, 320, true) || host.HoldRange(c, ward!)) return true;
        }
        if (foe == null) return host.Flee(c, true, fighters);
        if (was)
        {
            m.Lost = true;
            Flash(c, 6, 0);
        }
        return host.Flee(c, true, fighters) || host.Flee(c, true, fighters);
    }

    private bool Pursue(BattleFighter c, IReadOnlyList<BattleFighter> fighters, IBehaviourHost host)
    {
        var m = c.Mind!;
        switch (m.Phase)
        {
            case 0:
                if (c.Plans.Count == 0) return false;
                if (RunState(c, c.Plans[0], host)) return true;
                for (int i = 1; i < c.Plans.Count; i++)
                    if (c.Plans[i].Horizon < PlanClock && c.Plans[i].Target != c.Plans[0].Target) return RunState(c, c.Plans[i], host);
                return false;
            case 1:
            {
                host.ReleaseToken(c);
                if (host.Ashley != null && Relation(c, host.Ashley) == 3 && (host.Chase(c, host.Ashley, 640, true) || host.HoldRange(c, host.Ashley))) return true;
                if (c.Plans.Count == 0) return false;
                var target = c.Plans[0].Target;
                int stop;
                bool flag;
                if (Relation(c, target) == 3) (stop, flag) = (640, true);
                else if (c.Plans.Count < 2) return false;
                else (stop, flag) = (Reach(c, c.Plans[1]), false);
                if (host.Chase(c, target, stop, flag) || host.HoldRange(c, target)) return true;
                return Nearest(c, fighters, host);
            }
            case 2:
                host.ReleaseToken(c);
                if (host.Ashley != null && Relation(c, host.Ashley) == 3 && (host.Chase(c, host.Ashley, 640, true) || host.HoldRange(c, host.Ashley))) return true;
                return Nearest(c, fighters, host);
            default:
                return false;
        }
    }

    private static bool Nearest(BattleFighter c, IReadOnlyList<BattleFighter> fighters, IBehaviourHost host)
    {
        var m = c.Mind!;
        BattleFighter? nearest = null;
        for (int i = 0; i < fighters.Count; i++)
        {
            var k = fighters[i];
            if (k.Index < 16 && (m.Relations[k.Index] >> 6 & 3) == 3 && (nearest == null || m.Distances[k.Index] < m.Distances[nearest.Index])) nearest = k;
        }
        return nearest != null && (host.Chase(c, nearest, 640, true) || host.HoldRange(c, nearest));
    }

    private bool RunState(BattleFighter c, EnemyPlanEntry e, IBehaviourHost host)
    {
        var m = c.Mind!;
        if (c.Plans.Count == 0 || e.Target.Mind == null) return false;
        var t = e.Target;
        switch (m.State)
        {
            case 2:
            {
                if (!Ready(c, e)) goto case 1;
                var (reach2, margin, flags) = Measure(c, e);
                var spot = new Vector3(m.Spot.X * 128 + 64, host.FloorOf(m.Spot), m.Spot.Z * 128 + 64);
                if ((flags & 2) != 0 && _field.Root(Distance(spot, m.Height, host.OriginOf(t), t.Mind!.Height)) < _field.Root(reach2) - margin) goto case 1;
                var goal = new Vector3(m.Goal.X * 128 + 64, host.FloorOf(m.Goal), m.Goal.Z * 128 + 64);
                if (Distance(host.PositionOf(c), 0, goal, 0) <= 0xFFFF)
                {
                    m.FaceTarget = t.Index;
                    host.WanderAround(c, m.Spot, 2);
                    return true;
                }
                m.Run = true;
                host.GoTo(c, m.Spot, 256);
                return true;
            }
            case 1:
            {
                int reach = Reach(c, e);
                long radius = (m.Moves & 8) != 0 ? 8064 : reach + 32 * m.ReachBonus;
                int stop;
                bool flag, engaging = true;
                if (Relation(c, t) == 2) (stop, flag) = (reach, false);
                else if (host.MayEngage(c, e)) (stop, flag) = (reach, true);
                else { (stop, flag) = (_field.Root(Math.Max(radius * radius, 0x64000)), true); engaging = false; }
                if (engaging)
                {
                    host.CountEngager();
                    if (m.Distances[t.Index] < radius * radius && (m.Relations[t.Index] & 1) != 0) host.AcquireToken(c);
                }
                return host.Chase(c, t, stop, flag) || host.HoldRange(c, t);
            }
            case 7:
                host.ReleaseToken(c);
                return host.Ashley != null && Relation(c, host.Ashley) == 3 && (host.Chase(c, host.Ashley, 640, true) || host.HoldRange(c, host.Ashley));
            default:
                return false;
        }
    }

    private bool Engage(BattleFighter c, EnemyPlanEntry e, IBehaviourHost host)
    {
        var m = c.Mind!;
        if (!host.MayEngage(c, e)) return false;
        int reach = Reach(c, e);
        long radius = reach + 32 * m.ReachBonus;
        host.CountEngager();
        if (m.Distances[e.Target.Index] < radius * radius && (m.Relations[e.Target.Index] & 1) != 0) host.AcquireToken(c);
        return host.Chase(c, e.Target, reach, true) || host.HoldRange(c, e.Target);
    }
}
