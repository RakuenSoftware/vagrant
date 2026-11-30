// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.Vagrant.Installation;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Retail BATTLE.PRG action resolver (0x80085b10): hit rolls, physical/magic/healing/trap formulas, limb splits,
/// equipment wear and class/affinity drift, status infliction/curing/settling, and action cost payment.
/// </summary>
public sealed class BattleResolver
{
    private readonly IBattleRules _rules;
    private readonly Func<int, int> _random;

    // Passing state across an action's two effects (BATTLE.PRG globals 0x800F1A00..0x800F1A0C).
    private bool _prerequisite, _hitRolled, _critical;
    private int _previous;

    /// <summary>The chain links made in the current exchange (0 as an action starts, incremented per chain link).</summary>
    public int Links;

    /// <summary>The actions in the current exchange (1 as it starts, incremented per chain link or defense).</summary>
    public int Exchanges = 1;

    /// <summary>Whether the last blow landed, its action id, its affinity, and its damage (exchange state [0x800F19CC]).</summary>
    public bool Landed;
    public int BlowAction = 1;
    public int BlowAffinity;
    public int LastDamage;

    /// <summary>The room's trap level, as trap reckonings read it (0x8008e4c4).</summary>
    public int TrapLevel;

    /// <summary>Optional hook for projectile line-of-fire checks on live resolutions.</summary>
    public Action<BattleResolution, BattleOutcome>? OnLineOfFire;

    /// <summary>Optional hook called when Ashley's attack/chain/art reaches a fighter's HP for the first time.</summary>
    public Action? OnKillCounted;

    /// <summary>Optional hook for effects 37/38 (trap-clearing flags 64/32).</summary>
    public Action<int>? OnSetFlag;

    /// <summary>Optional hook for HUD weapon/armour drift notices (owner, pieceId -> callback(index, raised)).</summary>
    public Func<BattleFighter, int, Action<int, bool>?>? OnGearNotice;

    public BattleResolver(IBattleRules rules, Func<int, int> random)
    {
        _rules = rules;
        _random = random;
    }

    /// <summary>SLUS_010.40 0x800427a8: a roll of 0 to <paramref name="n"/> - 1.</summary>
    public int Random(int n) => n <= 0 ? 0 : _random(n);

    /// <summary>SLUS_010.40 0x80042860: the average of twelve rolls of <see cref="Random"/>, bunched about the middle.</summary>
    public int Bell(int n)
    {
        int sum = 0;
        for (int i = 0; i < 12; i++) sum += Random(n);
        return sum / 12;
    }

    /// <summary>
    /// Resolves an action (BATTLE.PRG 0x80085b10) by <paramref name="caster"/> (null for a trap) on its targets.
    /// </summary>
    public BattleResolution Resolve(
        int action,
        BattleFighter? caster,
        BattleFighter? ashley,
        IReadOnlyList<(BattleFighter Who, int Limb)> targets,
        bool live)
    {
        var record = _rules.Action(action);
        var r = new BattleResolution { Record = record, Caster = caster };
        if (caster != null) r.Self = new BattleOutcome { Who = caster, Limb = caster.Struck };
        foreach (var (who, limb) in targets) r.Targets.Add(new BattleOutcome { Who = who, Limb = limb });
        _previous = 0;
        _hitRolled = false;
        for (int index = 0; index < 2; index++)
        {
            var effect = record.Effects[index];
            switch (effect.Prerequisite)
            {
                case 0:
                    break;
                case 3:
                    if (r.Self == null) break;
                    _prerequisite = true;
                    if (!Hits(r, effect, index, r.Self, ashley, live) && live) break;
                    Step(r, effect, index, r.Self, ashley, live);
                    break;
                case 6 or 7 or 8:
                    if (r.Targets.Count > 0) Step(r, effect, index, r.Targets[0], ashley, live);
                    break;
                default:
                    foreach (var target in r.Targets)
                    {
                        if (live && record.Projectile && caster != null && !target.Who.Object) OnLineOfFire?.Invoke(r, target);
                        if (target.Void) continue;
                        _prerequisite = Prerequisite(effect, index, target);
                        if (!_prerequisite) { if (index == 0) target.Chance = 255; continue; }
                        if (!Hits(r, effect, index, target, ashley, live) && live) continue;
                        Step(r, effect, index, target, ashley, live);
                        // A crate of a kind that takes no blow (+0x954 bit 16) has its result cleared (0x80085f0c).
                        if (target.Who.Cube && target.Who.CubeKind is not (2 or 4)) target.Reset();
                    }
                    break;
            }
        }
        var entries = r.Self != null ? new List<BattleOutcome>(r.Targets) { r.Self } : r.Targets;
        foreach (var entry in entries)
        {
            Settle(entry, ashley);
            entry.Showing();
        }
        if (live && caster != null) r.Paid = Pay(record, caster, apply: true);
        return r;
    }

    /// <summary>Whether an effect's prerequisite holds for a target (BATTLE.PRG 0x8007fdd8).</summary>
    private bool Prerequisite(ActionEffect effect, int index, BattleOutcome target)
    {
        int p = effect.Prerequisite;
        if (index != 0 && p == 1 && target.Kind == 4) return false;
        var c = target.Who;
        bool weapon = c.Blade.Id != 0, armour = c.Shield.Id != 0;
        foreach (var limb in c.Limbs) armour |= limb.Armour.Id != 0;
        bool Takes(int bit)
        {
            var rule = _rules.Status(bit);
            return (rule.Own & c.Immunity) == 0 && (rule.BlockedBy & c.Status) == 0;
        }
        return p switch
        {
            1 or 2 or 3 => true,
            4 => (c.Class & 7) == 2,
            5 => (c.Class & 7) != 2,
            9 => Takes(5), 10 => Takes(7), 11 => Takes(9), 12 => Takes(19) && (weapon || armour), 13 => Takes(4),
            14 => Takes(6), 15 => Takes(8), 16 => Takes(10), 17 => Takes(20) && (weapon || armour), 18 => Takes(11),
            19 => Takes(12), 20 => Takes(18), 21 => Takes(17), 22 => Takes(13), 23 => Takes(14), 24 => Takes(15), 25 => Takes(16),
            >= 26 and <= 29 => Takes(p - 5) && weapon,
            >= 30 and <= 33 => Takes(p - 5) && armour,
            34 => Takes(29), 35 => Takes(30) && (c.Class & 7) == 2, 36 => Takes(30) && (c.Class & 7) != 2,
            37 or 38 or 39 => true,
            _ => false,
        };
    }

    /// <summary>Rolls an effect on a target (BATTLE.PRG 0x8007f230).</summary>
    private bool Hits(BattleResolution r, ActionEffect effect, int index, BattleOutcome target, BattleFighter? ashley, bool live)
    {
        int chance = !target.Void && target.Who.Object ? 100 : HitFunction(r, effect, target, live);
        if (r.Record.CostKind == 1 && (target.Who.Status & 0x80000000) != 0) chance = 0;
        if (!_prerequisite) chance = 255;
        if (chance != 255)
        {
            if (!target.Void && (target.Who.Status & 4) != 0) chance *= 2;
            if (chance > 100) chance = 100;
        }
        if (index == 0 || target.Chance == 255) target.Chance = chance & 0xFF;
        int roll = Random(100);
        if (chance == 255) return _hitRolled = false;
        if (r.Caster != null && ReferenceEquals(r.Caster, ashley)) chance += 10;
        return _hitRolled = roll < chance;
    }

    /// <summary>A hit function's chance (BATTLE.PRG 0x800E8234).</summary>
    private int HitFunction(BattleResolution r, ActionEffect effect, BattleOutcome target, bool live)
    {
        var caster = r.Caster;
        var t = target.Who;
        int bonus = target.Limb >= 0 && target.Limb < t.Limbs.Count ? t.Limbs[target.Limb].Agility : 0;
        int Vary(int c)
        {
            if (live) c += Bell(11) - 5;
            c += Gems(r, caster) - Guards(r, effect, t);
            return c < 0 ? 0 : c == 255 ? 254 : c;
        }
        static int Scaled(int value, BattleFighter c) => value * (100 - c.Risk) / 100;
        switch (effect.Hit)
        {
            case 0: return unchecked((int)0x8007e974);
            case 1: return _hitRolled ? 100 : 255;
            case 2: return 100 + Gems(r, caster) - Guards(r, effect, t);
            case 3: return Vary((caster != null ? Scaled(Agility(caster), caster) : 0) - Scaled(Agility(t) + bonus, t) + 100);
            case 4:
            {
                int defence = Scaled(Intelligence(t) + bonus, t);
                defence = t.MaxHp != 0 ? defence * t.Hp / t.MaxHp : 0;
                return Vary((caster != null ? Scaled(Intelligence(caster), caster) : 0) - defence);
            }
            case 5: return Vary((caster != null ? Scaled(Agility(caster), caster) : 0) - Scaled(Agility(t) + bonus, t) + 130 - r.Record.Cost);
            case 6: { int c = ((caster?.Risk ?? 0) + 150) * 100 / 256; return c == 255 ? 254 : c; }
            default:
            {
                int evasion = target.Limb >= 0 && target.Limb < t.Limbs.Count ? t.Limbs[target.Limb].ChainEvasion : 0;
                int c = (255 - evasion) * 100 / 255;
                return c == 255 ? 254 : c;
            }
        }
    }

    private static int Gems(BattleResolution r, BattleFighter? caster) =>
        caster != null && caster.Drawn && caster.Blade.Has(r.Record.CostKind == 1 ? 2 : 1) ? 20 : 0;

    private static int Guards(BattleResolution r, ActionEffect effect, BattleFighter target)
    {
        if (!target.Drawn) return 0;
        int guard = 0, id = r.Record.Id;
        if (r.Record.CostKind == 1 ? target.Shield.Has(6) : target.Shield.Has(5) && (id < 40 || id is >= 54 and <= 223)) guard += 20;
        int gem = effect.Effect switch { 1 => 11, 2 => 12, 3 => 13, 5 => 14, 11 => 16, 15 => 18, 16 => 19, 17 => 21, _ => 0 };
        if (gem != 0 && target.Shield.Has(gem)) guard += 20;
        return guard;
    }

    /// <summary>A fighter's agility with what it wears: accessory, every limb's armour, and its weapon and shield while drawn.</summary>
    public static int Agility(BattleFighter c)
    {
        int agility = c.EffectiveAgility + c.Accessory.Agility;
        foreach (var limb in c.Limbs) agility += limb.Armour.Agility;
        if (c.Drawn) agility += c.Blade.Agility + c.Shield.Agility;
        return agility;
    }

    /// <summary>A fighter's intelligence with what it wears, as hit function 4 sums it (0x8007eca8).</summary>
    public static int Intelligence(BattleFighter c)
    {
        int intelligence = c.EffectiveIntelligence + c.Accessory.Intelligence;
        foreach (var limb in c.Limbs) intelligence += limb.Armour.Intelligence;
        if (c.Drawn) intelligence += c.Blade.Intelligence + c.Shield.Intelligence;
        return intelligence;
    }

    private void Step(BattleResolution r, ActionEffect effect, int index, BattleOutcome target, BattleFighter? ashley, bool live)
    {
        var who = target.Who;
        if (!target.Void && who.Object) { target.HpMode = 1; target.Hp += 999; }
        else if (r.Record.CostKind != 1) Handle(r, effect, index, target, live);
        else
        {
            if (!target.Void && (who.Status & 0x80040000) != 0) _previous = 0;
            else Handle(r, effect, index, target, live);
            if (!target.Void) target.Clear |= who.Status & 0x61000;
        }
        if (live && ReferenceEquals(r.Caster, ashley) && r.Self != null && !target.Void && !who.Object && !ReferenceEquals(who, ashley)
            && r.Record.CostKind is 2 or 3 or 6 && target.Hp >= who.Hp && !who.Tallied)
        {
            who.Tallied = true;
            OnKillCounted?.Invoke();
        }
    }

    private bool Afflict(BattleOutcome target, int bit)
    {
        var c = target.Who;
        var rule = _rules.Status(bit);
        if (c.Object || (c.Status & rule.BlockedBy) != 0) return false;
        uint set = rule.Own & ~c.Immunity & (~c.Status | rule.Clears), clear = rule.Clears & c.Status;
        target.Set |= set;
        target.Clear |= clear;
        return (set | clear) != 0;
    }

    private bool Cure(BattleOutcome target, int bit)
    {
        if (target.Who.Object) return false;
        uint clear = _rules.Status(bit).Own & target.Who.Status;
        target.Clear |= clear;
        return clear != 0;
    }

    private void Handle(BattleResolution r, ActionEffect effect, int index, BattleOutcome t, bool live)
    {
        var who = t.Who;
        switch (effect.Effect)
        {
            case >= 1 and <= 26:
                if (Afflict(t, BattleStatus.Bits[effect.Effect]) && effect.Effect is not (12 or 14 or >= 19)) t.ClassMode = effect.Effect is >= 6 and <= 10 or 13 ? 2 : 1;
                if (effect.Effect == 14 && live) who.Analyzed = true;
                break;
            case 33 or 36 or 39:
                if (r.Self != null) r.Self.Marked = true;
                break;
            case >= 27 and <= 30:
                if (Cure(t, effect.Effect switch { 27 => 13, 28 => 14, 29 => 16, _ => 15 })) t.ClassMode = 2;
                break;
            case 31: t.Clear |= who.Status & 0x1ffe1fe0; break;
            case 32:
                t.Clear |= who.Status & 0xe000;
                if ((who.Status & 0xe000) != 0) t.ClassMode = 2;
                break;
            case 34:
                Cure(t, 30);
                t.HpMode = 1;
                t.Hp = who.Hp;
                break;
            case 35:
                t.Wear = 2 * t.Hp;
                if (t.Limb is >= 0 and < 6) t.LimbWear[t.Limb] = 2 * t.Hp;
                t.WearMode = 1;
                break;
            case 37: if (live) OnSetFlag?.Invoke(64); break;
            case 38: if (live) OnSetFlag?.Invoke(32); break;
            case >= 40 and <= 49:
            {
                var taken = _rules.Action(BlowAction);
                bool heals = effect.Effect switch
                {
                    40 => taken.CostKind == 1,
                    41 => taken.CostKind != 1,
                    49 => Landed,
                    _ => BlowAffinity == effect.Effect - 42,
                };
                if (!heals) break;
                int amount = Amount(r, effect, index, t, live);
                t.HpMode = 2;
                t.Hp += amount;
                if (!t.Void) HealLimbs(t, amount);
                break;
            }
            case >= 50 and <= 57:
            {
                int amount = Random(4) + 1, mode = effect.Effect <= 54 ? 2 : 1;
                switch ((effect.Effect - 50) % 5)
                {
                    case 0: t.Strength += amount; t.StrengthMode = mode; break;
                    case 1: t.Intelligence += amount; t.IntelligenceMode = mode; break;
                    case 2: t.Agility += amount; t.AgilityMode = mode; break;
                    case 3: t.MaxHp += amount; t.MaxHpMode = mode; break;
                    default: t.MaxMp += amount; t.MaxMpMode = mode; break;
                }
                break;
            }
            case 58:
            {
                _critical = false;
                int amount = Amount(r, effect, index, t, live);
                t.Hp += amount;
                t.HpMode = _critical ? 3 : 1;
                if (t.Void) break;
                var shares = Split(r.Record, t, amount);
                if (!who.Object) t.Clear |= who.Status & 0x8000;
                if (live) Wear(r.Record, r.Caster, who, amount, shares);
                break;
            }
            case 59:
            {
                int amount = Amount(r, effect, index, t, live);
                if (who.Mp < amount) { amount = who.Mp; _previous = who.Mp; }
                t.MpMode = 1;
                t.Mp += amount;
                break;
            }
            case 60:
                if (who.Blade.Id == 0) break;
                t.BladePp += who.Blade.Pp;
                t.BladePpMode = 1;
                break;
            case 61:
                if (!Landed || who.Shield.Id == 0) break;
                t.ShieldPp += who.Shield.Pp;
                t.ShieldPpMode = 1;
                break;
            case 62:
            {
                int amount = Amount(r, effect, index, t, live);
                t.HpMode = 2;
                t.Hp += amount;
                if (!t.Void) HealLimbs(t, amount);
                break;
            }
            case 63:
                t.Mp += Amount(r, effect, index, t, live);
                t.MpMode = 2;
                break;
            case 64:
                t.BladePp += Amount(r, effect, index, t, live);
                t.BladePpMode = 2;
                break;
            case 65:
                t.BladeDp += Amount(r, effect, index, t, live);
                t.BladeDpMode = 2;
                break;
            case 66:
            {
                int amount = Amount(r, effect, index, t, live);
                if (amount == 0) break;
                t.Risk += amount;
                t.RiskMode = 2;
                break;
            }
        }
    }

    private static int[] Split(ActionRecord record, BattleOutcome t, int amount)
    {
        var shares = new int[6];
        var c = t.Who;
        int limb = t.Limb;
        switch (record.TargetKind)
        {
            case <= 4:
            {
                int count = 0;
                foreach (var l in c.Limbs) if (l.MaxHp != 0) count++;
                if (count == 0) break;
                for (int i = 0; i < 6 && i < c.Limbs.Count; i++) if (c.Limbs[i].MaxHp != 0) shares[i] = amount / count;
                break;
            }
            case 5 or 7 or 14:
                if (limb >= 0 && limb < c.Limbs.Count) for (int i = 0; i < 6; i++) shares[i] = amount * c.Limbs[limb].Split[i] / 100;
                break;
            case 6 or 8 or 11 or 12:
                if (limb is >= 0 and < 6) shares[limb] = amount;
                break;
        }
        for (int i = 0; i < 6; i++) t.LimbHp[i] += shares[i];
        return shares;
    }

    private static void HealLimbs(BattleOutcome t, int amount)
    {
        var limbs = t.Who.Limbs;
        int total = 0;
        foreach (var l in limbs) total += l.MaxHp - l.Hp;
        if (total <= 0) return;
        for (int i = 0; i < 6 && i < limbs.Count; i++) t.LimbHp[i] += (short)(amount * (limbs[i].MaxHp - limbs[i].Hp) / total) * 2;
    }

    private static void Wear(ActionRecord record, BattleFighter? caster, BattleFighter target, int damage, int[] shares)
    {
        if (record.CostKind != 1 && caster != null)
        {
            caster.Blade.Wear(damage);
            caster.Blade.Gain(damage / 10 * (caster.Blade.Has(9) ? 105 : 100) / 100);
        }
        if (target.Drawn)
        {
            target.Shield.Wear(damage);
            target.Shield.Gain(damage / 10 * (target.Shield.Has(9) ? 95 : 100) / 100);
        }
        for (int i = 0; i < 6 && i < target.Limbs.Count; i++) target.Limbs[i].Armour.Wear(shares[i]);
    }

    private int Amount(BattleResolution r, ActionEffect effect, int index, BattleOutcome t, bool live)
    {
        var c = r.Caster;
        var who = t.Who;
        int f = effect.Factor, links = Links - 1;
        var taken = _rules.Action(BlowAction);
        int amount = !t.Void && who.Object ? 999 : effect.Reckoning switch
        {
            0 => 0x1130,
            1 => _previous,
            2 => Physical(r, effect, t, index, live, arts: false),
            3 => Magic(r, effect, t, index, live),
            4 or 6 or 18 => LastDamage * f / 10 + links,
            5 => c != null ? (c.MaxHp - c.Hp) * f / 10 + links : 0,
            7 => who.Hp * f / 100 + links,
            8 => (c?.Blade.Pp ?? 0) + links,
            9 or 19 => taken.CostKind == 1 && Landed ? LastDamage * f / 10 : 0,
            10 or 20 => taken.CostKind != 1 && Landed ? LastDamage * f / 10 : 0,
            11 => c != null ? (c.MaxMp - c.Mp) * f / 10 + links : 0,
            12 => Trapped(effect, who, t.Limb, live, cap: true),
            13 => Mending(r, effect, t, index, live),
            14 => Trapped(effect, who, t.Limb, live, cap: false),
            15 => Math.Max(0, f * 5 + (live ? Bell(11) - 5 : 0)),
            16 => who.MaxHp - who.Hp,
            17 => who.MaxMp - who.Mp,
            21 => taken.CostKind == 1 ? taken.Cost * f / 10 : 0,
            22 => Landed ? LastDamage * f / 10 : 0,
            23 => c?.Shield.Pp ?? 0,
            24 => (int)((uint)(_previous * f) / 10),
            25 => Physical(r, effect, t, index, live, arts: true),
            26 => who.Risk,
            _ => 0,
        };
        _previous = (short)amount;
        return _previous;
    }

    private static int GemScale(ActionRecord record, int value, BattleFighter? caster, BattleFighter target)
    {
        bool spell = record.CostKind == 1;
        int scale = 100 + (caster != null && caster.Blade.Has(spell ? 4 : 3) ? 5 : 0) - (target.Shield.Has(spell ? 8 : 7) ? 5 : 0);
        return (short)((short)value * scale / 100);
    }

    private int Physical(BattleResolution r, ActionEffect effect, BattleOutcome target, int index, bool live, bool arts)
    {
        var a = r.Caster;
        var d = target.Who;
        if (a == null) return 0;
        int type = effect.Type != 0 ? effect.Type : a.DamageType;
        int affinity = effect.Affinity != 0 ? effect.Affinity - 1 : a.Affinity;
        int ac = a.Class & 7, tc = d.Class & 7;
        int strength = a.EffectiveStrength + a.Accessory.Strength, term = 0;
        if (a.Drawn)
        {
            var blade = a.Blade;
            strength += blade.Strength;
            term = blade.Types[a.DamageType] + blade.Affinities[affinity] + blade.Classes[tc] - blade.Worn;
            if (blade.MaxPp != 0) term += blade.Pp * _rules.PhantomShare(a.Category) / blade.MaxPp;
        }
        term += a.Accessory.Types[type] + a.Accessory.Classes[tc] + a.Accessory.Affinities[affinity];
        int attack = (short)strength * (short)(term / 4 + 100) / 100;
        attack = attack * (effect.Factor * 10 + 100) / 100;
        var limb = target.Limb >= 0 && target.Limb < d.Limbs.Count ? d.Limbs[target.Limb] : new BattleLimb();
        var armour = limb.Armour;
        int limbFactor = 100 + limb.Types[type] + limb.Affinities[affinity] + d.Accessory.Types[type] + d.Accessory.Classes[ac] + d.Accessory.Affinities[affinity];
        int armourFactor = 100 + armour.Types[type] + armour.Classes[ac] + armour.Affinities[affinity] - armour.Worn / 4;
        int shieldStrength = 0, shieldFactor = 100;
        if (d.Drawn)
        {
            var shield = d.Shield;
            shieldStrength = shield.Strength;
            shieldFactor = 100 + (shield.Types[type] & 0xFF) + shield.Affinities[affinity] + shield.Classes[ac] - shield.Worn / 4 + (shield.MaxPp != 0 ? shield.Pp * 100 / shield.MaxPp / 4 : 0);
        }
        int defence = (((short)(d.EffectiveStrength + d.Accessory.Strength) - 20) * limbFactor + shieldStrength * shieldFactor + armour.Strength * armourFactor) / (d.Risk / 2 + 100);
        int damage = GemScale(r.Record, (short)(attack - defence), a, d);
        if (damage < 0) damage = 0;
        if (live) damage += 1 + Random(5);
        if (arts && (a.Status & 2) != 0) damage = (short)damage / 2;
        if (live && r.Record.Id < 6 && Random(100) < a.Risk / 10 + 10)
        {
            damage = (damage & 0xFFFF) * 2;
            _critical = true;
        }
        if (live && index == 0 && !target.Void)
        {
            int strongest = 0, most = 0;
            for (int i = 0; i < 7; i++)
            {
                int guard = limb.Affinities[i] + armour.Affinities[i] + (d.Drawn ? d.Shield.Affinities[i] : 0);
                if (guard > most) (strongest, most) = (i, guard);
            }
            WeaponDrift(r.Record, a, tc + 1, strongest + 1);
            GuardDrift(r.Record, d, ac + 1, affinity + 1, target.Limb);
        }
        return (short)damage;
    }

    private void WeaponDrift(ActionRecord record, BattleFighter c, int classArg, int affinityArg)
    {
        if (record.CostKind == 1 || c.Blade.Id == 0) return;
        if (classArg != 0) ClassDrift(c.Blade, classArg - 1, OnGearNotice?.Invoke(c, 240));
        int index = record.Effects[0].Affinity != 0 ? record.Effects[0].Affinity - 1 : affinityArg - 1;
        if (affinityArg == 0 || index is < 0 or > 6) return;
        int raised = new[] { 0, 3, 4, 1, 2, 6, 5 }[index];
        c.Blade.Drift(true, raised, index == 0 ? new[] { 1, 2, 3, 4, 5, 6 } : new[] { 0, index }, Random, OnGearNotice?.Invoke(c, 240));
    }

    private void GuardDrift(ActionRecord record, BattleFighter c, int classArg, int affinityArg, int limb)
    {
        var pieces = new List<BattleGear>();
        bool shield = c.Drawn && c.Shield.Id != 0;
        bool Armoured(int l) => l >= 0 && l < c.Limbs.Count && c.Limbs[l].MaxHp != 0 && c.Limbs[l].Armour.Id != 0;
        switch (record.TargetKind)
        {
            case >= 1 and <= 4:
                if (shield) pieces.Add(c.Shield);
                for (int l = 0; l < 6; l++) if (Armoured(l)) pieces.Add(c.Limbs[l].Armour);
                break;
            case 5 or 7 or 14:
                if (shield) pieces.Add(c.Shield);
                if (Armoured(limb)) pieces.Add(c.Limbs[limb].Armour);
                break;
            case 6 or 8 or 11 or 12:
                if (Armoured(limb)) pieces.Add(c.Limbs[limb].Armour);
                break;
        }
        if (pieces.Count == 0) return;
        var piece = pieces[Random(pieces.Count)];
        var told = OnGearNotice?.Invoke(c, ReferenceEquals(piece, c.Shield) ? 241 : c.Limbs.Find(l => ReferenceEquals(l.Armour, piece))?.Part ?? 0);
        if (classArg != 0) ClassDrift(piece, classArg - 1, told);
        int index = record.Effects[0].Affinity != 0 ? record.Effects[0].Affinity - 1 : affinityArg - 1;
        if (affinityArg == 0 || index is < 0 or > 6) return;
        piece.Drift(true, index, index == 0 ? new[] { 1, 2, 3, 4, 5, 6 } : new[] { 0, new[] { 0, 3, 4, 1, 2, 6, 5 }[index] }, Random, told);
    }

    private void ClassDrift(BattleGear gear, int c, Action<int, bool>? told)
    {
        if (c is < 0 or > 5) return;
        gear.Drift(false, c, new[] { (c + 1) % 6, (c + 2) % 6 }, Random, told);
    }

    private int Magic(BattleResolution r, ActionEffect effect, BattleOutcome target, int index, bool live)
    {
        var a = r.Caster;
        var d = target.Who;
        if (a == null) return 0;
        int type = effect.Type, affinity = effect.Affinity != 0 ? effect.Affinity - 1 : a.Affinity;
        int intelligence = a.EffectiveIntelligence + a.Accessory.Intelligence, term = 0;
        if (a.Drawn)
        {
            var blade = a.Blade;
            intelligence += blade.Intelligence;
            term = blade.Affinities[affinity] - blade.Worn + (blade.MaxPp != 0 ? blade.Pp * 100 / blade.MaxPp : 0);
        }
        term += a.Accessory.Types[type] + a.Accessory.Affinities[affinity];
        int attack = (short)intelligence * (short)(term / 4 + 100) / 100;
        attack = attack * (effect.Factor * 10 + 100) / 100;
        int damage = GemScale(r.Record, (short)(attack - MindDefence(d, target.Limb, type, affinity, affinity >= 0)), a, d);
        if (damage < 0) damage = 0;
        if (live) damage += 1 + Random(5);
        if (live && index == 0 && affinity != 0 && !target.Void) GuardDrift(r.Record, d, 0, affinity + 1, target.Limb);
        return (short)damage;
    }

    private int Mending(BattleResolution r, ActionEffect effect, BattleOutcome target, int index, bool live)
    {
        var a = r.Caster;
        var d = target.Who;
        if (a == null) return 0;
        int type = effect.Type, affinity = effect.Affinity - 1;
        bool affine = affinity != 0;
        int Of(int[] values) => affine && affinity >= 0 ? values[affinity] : 0;
        int intelligence = a.EffectiveIntelligence + a.Accessory.Intelligence, term = 0;
        if (a.Drawn)
        {
            var blade = a.Blade;
            intelligence += blade.Intelligence;
            term = Of(blade.Affinities) - blade.Worn + (blade.MaxPp != 0 ? blade.Pp * 100 / blade.MaxPp : 0);
        }
        term += a.Accessory.Types[type] + (affinity >= 0 ? a.Accessory.Affinities[affinity] : 0);
        int amount = intelligence * (term / 4 + 100) / 100;
        amount = amount * (effect.Factor * 10 + 100) / 100;
        int result = GemScale(r.Record, amount - MindDefence(d, target.Limb, type, affinity, affine), a, d);
        if (result < 0) result = 0;
        if (live) result = Math.Max(0, result + Bell(11) - 5);
        if (live && index == 0 && affine && !target.Void) GuardDrift(r.Record, d, 0, affinity + 1, target.Limb);
        return (short)result;
    }

    private static int MindDefence(BattleFighter d, int limbIndex, int type, int affinity, bool affine)
    {
        var limb = limbIndex >= 0 && limbIndex < d.Limbs.Count ? d.Limbs[limbIndex] : new BattleLimb();
        var armour = limb.Armour;
        int Of(int[] values) => affine && affinity >= 0 ? values[affinity] : 0;
        int limbFactor = 100 + (type != 0 ? limb.Types[type] : 0) + Of(limb.Affinities) + d.Accessory.Types[type] + (affinity >= 0 ? d.Accessory.Affinities[affinity] : 0);
        int armourFactor = 100 + (type != 0 ? armour.Types[type] : 0) + Of(armour.Affinities) - armour.Worn / 4;
        int shieldMind = 0, shieldFactor = 100;
        if (d.Drawn)
        {
            var shield = d.Shield;
            shieldMind = shield.Intelligence;
            shieldFactor = 100 + (type != 0 ? shield.Types[type] & 0xFF : 0) + Of(shield.Affinities) - shield.Worn / 4 + (shield.MaxPp != 0 ? shield.Pp * 100 / shield.MaxPp / 4 : 0);
        }
        return (((short)(d.EffectiveIntelligence + d.Accessory.Intelligence) - 20) * limbFactor + shieldMind * shieldFactor + armour.Intelligence * armourFactor) / (d.Risk / 2 + 100);
    }

    /// <summary>A trap's damage or a heal panel's healing (BATTLE.PRG 0x8008255c and 0x80082ff4; reckonings 12 and 14).</summary>
    public int Trapped(ActionEffect effect, BattleFighter target, int limbIndex, bool live, bool cap)
    {
        int value = (short)(target.MaxHp / 10) * effect.Factor + (TrapLevel + 1) * 10;
        int type = effect.Type, affinity = effect.Affinity - 1;
        bool affine = affinity is > 0 and < 8;
        var limb = limbIndex >= 0 && limbIndex < target.Limbs.Count ? target.Limbs[limbIndex] : new BattleLimb();
        var armour = limb.Armour;
        int limbFactor = 100 + (type != 0 ? limb.Types[type] : 0) + (affine ? limb.Affinities[affinity] : 0);
        int armourFactor = 100 + (type != 0 ? armour.Types[type] : 0) + (affine ? armour.Affinities[affinity] : 0) - armour.Worn / 4;
        int shieldStrength = 0, shieldFactor = 100;
        if (target.Drawn)
        {
            var shield = target.Shield;
            shieldStrength = shield.Strength;
            shieldFactor = 100 + (type != 0 ? shield.Types[type] & 0xFF : 0) + (affine ? shield.Affinities[affinity] : 0) - shield.Worn / 4 + (shield.MaxPp != 0 ? shield.Pp * 100 / shield.MaxPp / 4 : 0);
        }
        limbFactor += target.Accessory.Types[type] + (affinity is >= 0 and < 8 ? target.Accessory.Affinities[affinity] : 0);
        int defence = (((short)(target.EffectiveStrength + target.Accessory.Strength) - 20) * limbFactor + shieldStrength * shieldFactor + armour.Strength * armourFactor) / (target.Risk / 2 + 100);
        int damage = Math.Max(0, value - defence);
        if (live) damage = Math.Max(0, damage + Bell(11) - 5);
        if (cap && damage >= target.Hp) damage = target.Hp - 1;
        return damage;
    }

    private void Settle(BattleOutcome t, BattleFighter? ashley)
    {
        var c = t.Who;
        if (t.Void || c.Object) return;
        int After(int limb)
        {
            if (limb < 0 || limb >= c.Limbs.Count || limb >= 6) return 0;
            int hp = c.Limbs[limb].Hp;
            return t.HpMode switch { 2 => hp + t.LimbHp[limb], 1 or 3 => hp - t.LimbHp[limb], _ => hp };
        }
        if (c.SlowingLimbs is { } slowing && (slowing.A | slowing.B) != 0)
        {
            bool standing = slowing.A != 0 && After(slowing.A) >= 2 || slowing.B != 0 && After(slowing.B) >= 2;
            if ((c.Status & 0x10) == 0 && !standing) Afflict(t, 4);
            else if ((c.Status & 0x10) != 0 && standing) Cure(t, 4);
        }
        if (!ReferenceEquals(c, ashley)) return;
        for (int limb = 0; limb < 4; limb++)
        {
            int bit = _rules.CrippledBit(limb);
            if ((c.Status >> bit & 1) != 0) { if (After(limb) >= 2) Cure(t, bit); }
            else if (After(limb) < 2) Afflict(t, bit);
        }
    }

    /// <summary>
    /// Grades a chain or defense ability button press (BATTLE.PRG 0x80078AB4) in 60 Hz ticks relative to the hit:
    /// 0 too fast, 1 fast, 2 in time, 3 slow, 4 too slow, against a margin of max(2, 10 - chain / 3).
    /// </summary>
    public static (int Margin, int Grade) GradeAbilityTiming(int ticks, int chain)
    {
        int margin = Math.Max(2, 10 - chain / 3);
        int grade = ticks <= -margin ? 0 : ticks <= 0 ? 1 : ticks <= margin ? 2 : ticks <= margin * 2 ? 3 : 4;
        return (margin, grade);
    }

    /// <summary>
    /// Whether Unseal breaks a seal (BATTLE.PRG 0x8007f434): a roll under 100 beats the caster's risk plus 150,
    /// times 100 over 256 (100 at most), and 20 more.
    /// </summary>
    public bool Unseals(BattleFighter caster) => Random(100) < Math.Min(100, (caster.Risk + 150) * 100 / 256) + 20;

    /// <summary>Pays an action's cost (BATTLE.PRG 0x8008574c). <paramref name="apply"/> charges it.</summary>
    public bool Pay(ActionRecord record, BattleFighter c, bool apply)
    {
        int kind = record.CostKind, cost = record.Cost;
        if (kind == 6) (kind, cost) = (c.CostKind, c.Cost);
        if (record.Id is >= 22 and <= 39 && kind == 2 && Exchanges >= 10) cost += Exchanges * Exchanges / 10;
        int have;
        switch (kind)
        {
            case 1: have = c.Mp; break;
            case 2: have = 100 - c.Risk; break;
            case 3: have = c.Hp; cost++; break;
            case 4: have = c.Blade.Pp; break;
            default: return true;
        }
        if (have < cost)
        {
            if (kind != 2) return false;
            if (apply) c.Risk = 100;
            return true;
        }
        if (!apply) return true;
        switch (kind)
        {
            case 1: c.Mp = have - cost; break;
            case 2: c.Risk = 100 - (have - cost); break;
            case 3: c.Hp = have - (cost - 1); break;
            case 4: c.Blade.Lose(cost); break;
        }
        return true;
    }
}
