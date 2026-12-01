// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Wol.Games.Vagrant.Field;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>Portable target-mode readout for the system box and battle HUD part lists.</summary>
public sealed record BattleTargetReadout(
    string SystemBoxText,
    List<string>? RightParts,
    int RightChosen,
    List<string>? LeftParts,
    int LeftChosen,
    int AimLimb,
    int HighlightLimb,
    bool ClearFlash);

/// <summary>Retail BATTLE.PRG top-level combat phase.</summary>
public enum BattlePhase { Free, Drawing, Sheathing, Sphere, Striking, Dying, Over, Casting }

/// <summary>
/// Engine-agnostic host port for <see cref="BattleSession"/>: owns actor/HUD/effect bindings
/// while <see cref="BattleSession"/> drives the 30 Hz combat phase machine and action lifecycle.
/// </summary>
public interface IBattleHost
{
    BattleFighter? Ashley { get; }
    bool AshleyAnimWaiting { get; }
    bool EnemyCastOrReleaseActive { get; }
    int TargetableHostileCount { get; }
    void StepNumbers();
    void StepClocks(bool openingSphere);
    void ShowRange(bool shown);
    void BeginDrawOrSheathe(BattlePhase phase);
    void OpenSphere();
    void SetAshleyAnimationSet(string set);
    void StepSphere();
    void PulseHighlight();
    void StepStrike();
    void StepCast();
    void EmbodyEnemies();
    void OnActionEnded();
    void Replan();
    void StepBalloons(bool sphereOpen);
    void StepEnemiesAndCast();
    void StepEnemyRelease();
    void StepRange();
    void ShowWeapons();
    void ShowStatus();
    void StepActing();
}

/// <summary>
/// Portable 30 Hz combat phase state machine (BATTLE.PRG main battle loop): weapon draw/sheathe,
/// sphere pause, strike/cast/dying/over transitions, enemy body-before-AI ordering, and replanning
/// on action completion or hostile-count changes.
/// </summary>
public sealed class BattleSession
{
    public BattlePhase Phase { get; set; } = BattlePhase.Free;
    public bool Drawn { get; set; }
    public int Frames { get; set; }
    public int Stagger { get; set; }
    public int EmptySphere { get; set; }
    public bool WasActing { get; set; }
    public int HostileCount { get; set; } = -1;

    public bool GameOver => Phase == BattlePhase.Over;
    public bool Paused => Phase == BattlePhase.Sphere;
    public bool Busy => Phase != BattlePhase.Free || Stagger > 0;

    /// <summary>Ashley's weapon shows from partway into draw (&lt;40 frames left) until partway into sheathe (&gt;35 frames left).</summary>
    public bool AshleyWeaponVisible => Phase switch
    {
        BattlePhase.Drawing => Frames < 40,
        BattlePhase.Sheathing => Frames > 35,
        _ => Drawn,
    };

    /// <summary>Advances the battle session by one 30 Hz frame.</summary>
    public void Step(Func<string, bool> pressed, IBattleHost host)
    {
        var ashley = host.Ashley;
        if (ashley == null) return;
        host.StepNumbers();
        if (Stagger > 0) Stagger--;

        host.StepClocks(Phase == BattlePhase.Free && Drawn && !ashley.Has(BattleStatus.Paralysis) && pressed("ps_circle"));

        switch (Phase)
        {
            case BattlePhase.Free:
                if (EmptySphere > 0 && --EmptySphere == 0) host.ShowRange(false);
                if (ashley.Has(BattleStatus.Paralysis)) break;
                if (pressed("ps_circle"))
                {
                    if (!Drawn) host.BeginDrawOrSheathe(BattlePhase.Drawing);
                    else host.OpenSphere();
                }
                else if (Drawn && pressed("ps_cross"))
                    host.BeginDrawOrSheathe(BattlePhase.Sheathing);
                break;
            case BattlePhase.Drawing:
            case BattlePhase.Sheathing:
                if (--Frames > 0 && host.AshleyAnimWaiting) break;
                Drawn = Phase == BattlePhase.Drawing;
                ashley.Drawn = Drawn;
                ashley.Set = Drawn ? ashley.BattleSet : "base";
                host.SetAshleyAnimationSet(ashley.Set);
                Phase = BattlePhase.Free;
                break;
            case BattlePhase.Sphere:
                host.StepSphere();
                host.PulseHighlight();
                break;
            case BattlePhase.Striking:
                host.StepStrike();
                break;
            case BattlePhase.Dying:
                if (--Frames <= 0) Phase = BattlePhase.Over;
                break;
            case BattlePhase.Casting:
                host.StepCast();
                break;
        }

        if (Phase is BattlePhase.Free or BattlePhase.Drawing or BattlePhase.Sheathing && !ashley.Dead)
            host.EmbodyEnemies();

        bool acting = Phase is BattlePhase.Striking or BattlePhase.Casting || host.EnemyCastOrReleaseActive;
        int hostile = host.TargetableHostileCount;
        if (!acting && WasActing) host.OnActionEnded();
        else if (!acting && hostile != HostileCount) host.Replan();
        WasActing = acting;
        if (!acting) HostileCount = hostile;

        host.StepBalloons(Phase == BattlePhase.Sphere);
        if (Phase is BattlePhase.Free or BattlePhase.Drawing or BattlePhase.Sheathing)
            host.StepEnemiesAndCast();
        host.StepEnemyRelease();
        host.StepRange();
        host.ShowWeapons();
        host.ShowStatus();
        host.StepActing();
    }

    public long TickCount { get; private set; }
    private int _blanks;
    private int _sphereUp;

    /// <summary>
    /// Runs the BATTLE.PRG battle/act clocks (0x8007a408..0x8007a4a0, 0x80088b8c, 0x80088554).
    /// </summary>
    public void StepClocks(
        bool opening,
        bool acting,
        int frameStep,
        ref int actClock,
        ref int battleClock,
        ref int mending,
        BattleFighter? ashley,
        IEnumerable<BattleFighter> combatants,
        FieldContent content,
        Func<int, int> random,
        Func<int, int> bell,
        Action<BattleFighter, int> onPoisonHarm,
        Action<BattleFighter> onDied)
    {
        if (Phase != BattlePhase.Sphere) TickCount++;
        if (Phase == BattlePhase.Sphere) { if (++_sphereUp == 1) actClock = 0; }
        else _sphereUp = 0;
        _blanks += 2;
        if (_blanks < frameStep) return;
        _blanks = 0;
        if (opening) return;
        if (Phase == BattlePhase.Sphere)
        {
            if (_sphereUp >= 2)
            {
                if (ashley != null && (ashley.Status & 8) != 0 && actClock == 0 && ashley.Risk < 100) ashley.Risk++;
                actClock = (actClock + frameStep) % 30;
            }
            return;
        }
        if (acting || ashley == null || ashley.Dead) return;
        if (battleClock % 30 == 0)
        {
            foreach (var c in new List<BattleFighter>(combatants))
            {
                c.StepRecovery(battleClock, mending, c == ashley ? Drawn : c.Drawn, c == ashley, content, random, bell, out int poisonHarm, out bool died);
                if (poisonHarm > 0) onPoisonHarm(c, poisonHarm);
                if (died) onDied(c);
            }
        }
        battleClock = (battleClock + frameStep) % 720;
        if (battleClock % 240 == 0) mending = (mending + 1) % 6;
    }

    public static string PartName(FieldContent content, BattleFighter who, int limb)
    {
        var names = content.Data("battle_text")?["parts"] as JsonArray;
        int part = who.PartNameIndex(limb);
        return names != null && part >= 0 && part < names.Count
            ? (names[part] as JsonObject)?["text"]?.GetValue<string>() ?? who.Name
            : who.Name;
    }

    public static BattleTargetReadout? BuildTargetReadout(
        FieldContent content,
        BattleFighter ashley,
        BattleFighter who,
        IReadOnlyList<int> parts,
        int partIndex,
        IReadOnlyList<(BattleFighter Who, List<int> Parts)> allTargets,
        bool isAimed,
        int aimAction,
        int? aimSpellAffinity,
        (int Points, int Chance)? aimSpellReadout,
        (int Hp, int Chance)? attackPreview,
        Func<BattleFighter, bool> leftOf)
    {
        var text = content.Data("battle_text");
        if (text == null) return null;
        int limb = parts[partIndex];
        string Entry(string list, int index)
        {
            var entries = text[list] as JsonArray;
            return entries != null && index >= 0 && index < entries.Count
                ? (entries[index] as JsonObject)?["text"]?.GetValue<string>() ?? ""
                : "";
        }
        string wholeLabel = (text["whole_target"]?.GetValue<string>() ?? "#TARGET").TrimStart('#');

        if (isAimed)
        {
            bool byLimb = aimAction != 0 && content.TargetKind(content.Action(aimAction).TargetKind).Limbs;
            string chance = aimSpellReadout is { } r
                ? RetailText.Fill(text["hit_points"] as JsonObject, numbers: new[] { r.Points, r.Chance })
                : RetailText.Fill(text["item_chance"] as JsonObject, numbers: new[] { 0, 100 });
            string boxText = RetailText.Fill(text["target"] as JsonObject, new[]
            {
                who.Name, chance, Entry("kinds", 1), "",
                aimSpellAffinity is { } aff ? Entry("affinities", aff) : "",
                aimSpellAffinity != null ? Entry("classes", who.Class & 7) : "",
            }).Trim(' ');
            return new BattleTargetReadout(boxText, new List<string> { wholeLabel }, 0, null, -1, byLimb ? limb : -1, byLimb ? limb : -2, true);
        }

        if (who.Cube)
        {
            string boxText = RetailText.Fill(text["target"] as JsonObject, new[]
            {
                who.Name, "", Entry("kinds", 1), Entry("damage", ashley.DamageType - 1), Entry("affinities", ashley.Affinity), "",
            }).Trim(' ');
            bool chosenSide = leftOf(who);
            var same = new List<string>();
            var others = new List<string>();
            int index = 0;
            foreach (var (c, _) in allTargets)
            {
                if (!c.Cube) continue;
                if (leftOf(c) != chosenSide) { others.Add(wholeLabel); continue; }
                if (c == who) index = same.Count;
                same.Add(wholeLabel);
            }
            return new BattleTargetReadout(
                boxText,
                chosenSide ? (others.Count > 0 ? others : null) : same,
                chosenSide ? -1 : index,
                chosenSide ? same : (others.Count > 0 ? others : null),
                chosenSide ? index : -1,
                -1, -2, true);
        }

        var prev = attackPreview ?? (0, 0);
        string hp = RetailText.Fill(text["hit_points"] as JsonObject, numbers: new[] { prev.Hp, prev.Chance });
        string atkText = RetailText.Fill(text["target"] as JsonObject, new[]
        {
            PartName(content, who, limb), hp, Entry("kinds", 1),
            Entry("damage", ashley.DamageType - 1), Entry("affinities", ashley.Affinity), Entry("classes", who.Class & 7),
        }).Trim(' ');
        bool chosenLeft = leftOf(who);
        List<string>? other = null;
        foreach (var (c, otherParts) in allTargets)
            if (c != who && leftOf(c) != chosenLeft) { other = otherParts.ConvertAll(p => PartName(content, c, p)); break; }
        var mine = new List<string>(parts.Count);
        for (int i = 0; i < parts.Count; i++) mine.Add(PartName(content, who, parts[i]));
        return new BattleTargetReadout(
            atkText,
            chosenLeft ? other : mine,
            chosenLeft ? -1 : partIndex,
            chosenLeft ? mine : other,
            chosenLeft ? partIndex : -1,
            limb, limb, false);
    }

    /// <summary>
    /// Applies a resolved <see cref="BattleOutcome"/> to its target fighter (BATTLE.PRG 0x800875c8):
    /// HP/limb damage &amp; wear, MP, RISK, permanent stat changes, blade/shield DP &amp; PP, and status clears/sets.
    /// </summary>
    public static void ApplyOutcome(
        BattleOutcome t,
        IBattleRules rules,
        BattleFighter? ashley,
        int action,
        bool flinch,
        bool front,
        Action<BattleFighter, int, bool, bool> strike,
        Action<BattleFighter, string> number,
        Action<BattleFighter> breakCrate,
        Action<int, int> growAshley)
    {
        var c = t.Who;
        if (t.Void) return;
        if (c.Cube)
        {
            if (t.HpMode is 1 or 3) { c.Hp = 0; breakCrate(c); }
            return;
        }
        if (t.Kind == 4) { number(c, "Miss"); return; }
        switch (t.HpMode)
        {
            case 2:
                number(c, "+" + Math.Min(t.Hp, c.MaxHp - c.Hp));
                c.Hp = Math.Min(c.MaxHp, c.Hp + t.Hp);
                for (int i = 0; i < 6 && i < c.Limbs.Count; i++) c.Limbs[i].Hp = Math.Clamp(c.Limbs[i].Hp + t.LimbHp[i], 0, c.Limbs[i].MaxHp);
                break;
            case 1 or 3:
                for (int i = 0; i < 6 && i < c.Limbs.Count; i++)
                {
                    c.Limbs[i].Hp = Math.Max(0, c.Limbs[i].Hp - t.LimbHp[i]);
                    c.Limbs[i].Armour.Wear(t.LimbWear[i]);
                }
                if (c.Hp > 0 && c.Hp <= t.Hp) c.FelledBy = action;
                strike(c, t.Hp, flinch, front);
                break;
        }
        switch (t.MpMode)
        {
            case 2: c.Mp = Math.Min(c.MaxMp, c.Mp + t.Mp); break;
            case 1: c.Mp = Math.Max(0, c.Mp - t.Mp); break;
        }
        if (t.RiskMode == 2) c.Risk = Math.Max(0, c.Risk - t.Risk);
        foreach (var (stat, amount, mode) in new[] { (0, t.Strength, t.StrengthMode), (1, t.Intelligence, t.IntelligenceMode), (2, t.Agility, t.AgilityMode), (3, t.MaxHp, t.MaxHpMode), (4, t.MaxMp, t.MaxMpMode) })
        {
            if (mode == 0 || stat >= 3 && mode != 2) continue;
            int by = mode == 2 ? amount : -amount;
            if (c == ashley) { growAshley(stat, by); continue; }
            switch (stat)
            {
                case 0: c.Strength = Math.Clamp(c.Strength + by, 0, 999); break;
                case 1: c.Intelligence = Math.Clamp(c.Intelligence + by, 0, 999); break;
                case 2: c.Agility = Math.Clamp(c.Agility + by, 0, 999); break;
                case 3: c.MaxHp = Math.Min(999, c.MaxHp + by); break;
                default: c.MaxMp = Math.Min(999, c.MaxMp + by); break;
            }
        }
        if (t.BladeDpMode == 2) c.Blade.Mend(t.BladeDp);
        if (t.BladePpMode == 2) c.Blade.Gain(t.BladePp);
        else if (t.BladePpMode == 1) c.Blade.Lose(t.BladePp);
        if (t.WearMode == 1)
        {
            c.Shield.Wear(t.Wear);
            if (t.Limb >= 0 && t.Limb < c.Limbs.Count) c.Limbs[t.Limb].Armour.Wear(t.Wear);
        }
        if (t.ShieldPpMode == 1) c.Shield.Lose(t.ShieldPp);
        for (int bit = 0; bit < 32; bit++) if ((t.Clear >> bit & 1) != 0) c.ClearStatus(bit, rules);
        for (int bit = 0; bit < 32; bit++) if ((t.Set >> bit & 1) != 0) c.SetStatus(bit, rules);
    }

    /// <summary>Applies a released <see cref="BattleResolution"/> (self then targets) until Ashley dies (BATTLE.PRG 0x8006cb04).</summary>
    public static void ApplyRelease(BattleResolution r, BattleFighter? ashley, Action<BattleOutcome, int> apply)
    {
        int action = r.Caster == ashley && r.Record.CostKind is 2 or 3 or 6 ? r.Record.Id : -1;
        if (r.Self is { Nothing: false } self) apply(self, action);
        foreach (var target in r.Targets)
        {
            apply(target, action);
            if (ashley is { Dead: true }) return;
        }
    }

    /// <summary>Fills empty chain/defense ability buttons from learned abilities (actions 22..39 and 40..53).</summary>
    public static void AssignAbilities(IEnumerable<int> learned, int[] chainSlots, int[] defenseSlots)
    {
        var known = new List<int>(learned);
        foreach (var (slots, low, high) in new[] { (chainSlots, 22, 39), (defenseSlots, 40, 53) })
        {
            for (int i = 0; i < 3; i++) if (!known.Contains(slots[i])) slots[i] = 0;
            foreach (int id in known)
            {
                if (id < low || id > high || Array.IndexOf(slots, id) >= 0) continue;
                int empty = Array.IndexOf(slots, 0);
                if (empty < 0) break;
                slots[empty] = id;
            }
        }
    }

    private static readonly string[] AbilitySlotButtons = { "ps_circle", "ps_triangle", "ps_square" };

    /// <summary>
    /// Grades chain/defense ability timing for one frame (BATTLE.PRG 0x8006fd24), returning whether the strike
    /// should hold waiting for the slowest grade.
    /// </summary>
    public static bool StepAbilityWindow(
        BattleFighter? attacker,
        BattleFighter? victim,
        BattleFighter? ashley,
        bool struck,
        bool resolverLanded,
        BattleResolution? blow,
        int[] chainSlots,
        int[] defenseSlots,
        int frames,
        ref int landAt,
        ref int chain,
        ref int lastButton,
        ref bool attempted,
        ref int lastGrade,
        ref int grades,
        Func<string, bool> pressed,
        Func<int> rollIcon,
        Action<int> onCue,
        Action<int, int> onTiming,
        Action<int, bool> onUseAbility,
        Action<bool> onCountAbilityPoint,
        Action<int> onChainCount)
    {
        if (attacker == null || victim == null || ashley == null) return false;
        bool hits = struck ? resolverLanded : blow is { Targets.Count: > 0 } b && b.Targets[0] is { Void: false, Kind: not 4, Who.Cube: false };
        bool isChain = attacker == ashley && hits && !victim.Dead && victim.Hp > 0 && Array.Exists(chainSlots, slot => slot != 0);
        bool isDefense = victim == ashley && Array.Exists(defenseSlots, slot => slot != 0);
        if (!isChain && !isDefense) return false;
        int ticks = (landAt - frames) * 2;
        var (margin, grade) = BattleResolver.GradeAbilityTiming(ticks, chain);
        if (ticks == -2) onCue(margin);
        if (!attempted)
        {
            var slots = isChain ? chainSlots : defenseSlots;
            for (int i = 0; i < 3; i++)
            {
                if (slots[i] == 0 || !pressed(AbilitySlotButtons[i])) continue;
                attempted = true;
                lastGrade = grade;
                grades++;
                onTiming(grade, rollIcon());
                if (grade != 2 || i == lastButton) break;
                lastButton = i;
                onUseAbility(slots[i], isChain);
                onCountAbilityPoint(isChain);
                if (!isChain) break;
                chain++;
                onChainCount(chain);
                attempted = false;
                landAt = frames - 4;
                break;
            }
        }
        int left = landAt - frames;
        return !attempted && struck && left * 2 <= margin * 2;
    }

    /// <summary>Executes a live chain or defense ability and returns the visual effect id (0 if none).</summary>
    public static int ExecuteAbility(
        FieldContent content,
        BattleResolver resolver,
        int id,
        bool chain,
        BattleFighter? ashley,
        BattleFighter? lastStruck,
        BattleFighter? attacker,
        int victimLimb,
        Func<int, BattleFighter, BattleFighter, int, BattleResolution> resolve,
        Action<BattleOutcome, int, bool> apply,
        Action<int> onMaxChain)
    {
        if (ashley == null || lastStruck == null) return 0;
        var ability = content.Data("abilities")?[id.ToString()] as JsonObject;
        if (ability == null || ability.Count == 0) return 0;
        var other = chain ? lastStruck : attacker;
        if (other == null) return 0;
        int visual = ability["visual"]?.GetValue<int>() ?? 0;
        if (chain)
        {
            resolver.Links++;
            onMaxChain(resolver.Links);
        }
        resolver.Exchanges++;
        var result = resolve(id, ashley, other, chain ? victimLimb : other.Struck);
        if (result.Self != null) apply(result.Self, -1, true);
        foreach (var target in result.Targets)
        {
            if (chain && target.HpMode is 1 or 3 && target.Hp > 0) resolver.LastDamage = target.Hp;
            if (target.Kind != 4) apply(target, chain ? id : -1, false);
        }
        return visual;
    }

    /// <summary>Steps target-sphere directional navigation; returns true if the selection changed.</summary>
    public static bool StepSphereNavigation(
        Func<string, bool> pressed,
        int targetCount,
        Func<int, int> partCountAt,
        ref int target,
        ref int part)
    {
        int before = target * 64 + part;
        if (targetCount > 1 && pressed("ps_right")) { target = (target + 1) % targetCount; part = 0; }
        if (targetCount > 1 && pressed("ps_left")) { target = (target + targetCount - 1) % targetCount; part = 0; }
        int parts = partCountAt(target);
        if (parts > 1 && pressed("ps_down")) part = (part + 1) % parts;
        if (parts > 1 && pressed("ps_up")) part = (part + parts - 1) % parts;
        return target * 64 + part != before;
    }

    /// <summary>Parses animation event scripts into strike hit frame and sound cues.</summary>
    public static int ParseStrikeCues(
        JsonArray? events,
        int totalFrames,
        int ticksPerFrame,
        BattleFighter attacker,
        int[] swingSounds,
        List<(int At, string Sound)> cues)
    {
        int landAt = totalFrames / 2;
        cues.Clear();
        if (events == null) return landAt;
        foreach (var node in events)
        {
            if (node is not JsonArray entry || entry.Count < 2) continue;
            int frame = (entry[0]?.GetValue<int>() ?? 0) * ticksPerFrame;
            int op = entry[1]?.GetValue<int>() ?? 0;
            if (op == 2) landAt = Math.Clamp(totalFrames - frame, 0, totalFrames - 1);
            if (op is 4 or 5 && entry.Count > 2)
            {
                int sound = entry[2]?.GetValue<int>() ?? 0;
                if (sound == 88)
                {
                    int category = attacker.Drawn ? attacker.Category : 0;
                    sound = category < swingSounds.Length ? swingSounds[category] : 0;
                }
                if (sound > 0) cues.Add((totalFrames - frame, $"effect_{sound}_p128"));
            }
        }
        return landAt;
    }

    /// <summary>Lands a pre-resolved physical blow onto its target (BATTLE.PRG 0x8006c84c).</summary>
    public static void LandBlow(
        BattleResolution? blow,
        BattleResolver resolver,
        BattleFighter attacker,
        BattleFighter? ashley,
        Func<BattleFighter, System.Numerics.Vector3> positionOf,
        Func<BattleFighter, float> facingOf,
        Action<int, BattleFighter, BattleFighter, int> playResident,
        Action<BattleFighter> breakCrate,
        Action<BattleFighter, string> number,
        Action<BattleOutcome, int, bool> apply,
        Action<BattleFighter> onLastStruck,
        Action onAshleyStagger)
    {
        resolver.Landed = false;
        if (blow == null || blow.Targets.Count == 0) return;
        var entry = blow.Targets[0];
        var target = entry.Who;
        target.Engaged = true;
        if (entry.Void) { playResident(0x27, attacker, target, -1); return; }
        if (target.Cube)
        {
            playResident(1, attacker, target, -1);
            if (entry.Kind != 4) { target.Hp = 0; breakCrate(target); }
            return;
        }
        int limb = entry.Limb;
        var first = blow.Record.Effects[0];
        resolver.BlowAction = blow.Record.Id;
        resolver.BlowAffinity = first.Affinity != 0 ? first.Affinity - 1 : attacker.Affinity;
        int bone = limb >= 0 && limb < target.Limbs.Count ? target.Limbs[limb].Bone : -1;
        if (entry.Kind == 4) { number(target, "Miss"); playResident(0x27, attacker, target, bone); return; }
        playResident(1, attacker, target, bone);
        resolver.LastDamage = entry.HpMode is 1 or 3 ? entry.Hp : 0;
        onLastStruck(target);
        resolver.Landed = true;
        var aPos = positionOf(attacker);
        var tPos = positionOf(target);
        var toward = new System.Numerics.Vector3(aPos.X - tPos.X, 0, aPos.Z - tPos.Z);
        float facing = facingOf(target) * (MathF.PI * 2f) / 4096f;
        bool front = System.Numerics.Vector3.Dot(new System.Numerics.Vector3(-MathF.Sin(facing), 0, -MathF.Cos(facing)), toward) >= 0;
        if (blow.Self is { Nothing: false } self) apply(self, -1, true);
        apply(entry, attacker == ashley ? blow.Record.Id : -1, front);
        if (target.Hp == 0) return;
        if (target == ashley) onAshleyStagger();
        target.Timer = Math.Max(target.Timer, 30);
    }

    /// <summary>Gathers all valid attack-sphere targets (fighters' limbs and reachable crates).</summary>
    public static void GatherAttackSphereTargets<T>(
        BattleFighter ashley,
        int allowedSides,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, int, System.Numerics.Vector3> aimPoint,
        Func<System.Numerics.Vector3, bool> reachesPoint,
        Func<T, bool> inSphere,
        IEnumerable<(T Cube, System.Numerics.Vector3 Middle)> crates,
        List<(T Who, List<int> Parts)> targets) where T : BattleFighter
    {
        targets.Clear();
        foreach (var c in combatants)
        {
            if (c == ashley || !BattleTargeting.Takes(c, allowedSides, isVisible(c))) continue;
            var parts = new List<int>();
            bool limbs = false;
            for (int limb = 0; limb < c.Limbs.Count; limb++)
                if (c.Limbs[limb].MaxHp > 0) { limbs = true; if (reachesPoint(aimPoint(c, limb))) parts.Add(limb); }
            if (!limbs && inSphere(c)) parts.Add(-1);
            if (parts.Count > 0) targets.Add((c, parts));
        }
        foreach (var (cube, middle) in crates)
            if (reachesPoint(middle)) targets.Add((cube, new List<int> { -1 }));
    }

    public static JsonObject? SpellDefinition(FieldContent content, int id) =>
        (content.Data("spells")?["actions"] as JsonObject)?[id.ToString()] as JsonObject;

    public static string? ValidateArt(BattleFighter? ashley, bool enemyActing, bool drawn, BattlePhase phase, JsonObject? art)
    {
        if (ashley == null || phase != BattlePhase.Free || enemyActing) return "Not now.";
        if (!drawn) return "Draw your weapon first.";
        if (art == null || art.Count == 0) return "That art is not known here.";
        int cost = art["cost"]?.GetValue<int>() ?? 0;
        if (ashley.Hp <= cost) return "Not enough HP.";
        return null;
    }

    public static string? ValidateCast(BattleFighter? ashley, bool enemyActing, BattlePhase phase, JsonObject? spell)
    {
        if (ashley == null || phase != BattlePhase.Free || enemyActing) return "Not now.";
        if (spell == null || spell.Count == 0) return "That spell is not known here.";
        int cost = spell["cost"]?.GetValue<int>() ?? 0;
        if (ashley.Mp < cost) return "Not enough MP.";
        if (ashley.Has(BattleStatus.Silence)) return "Ashley is silenced.";
        if (ashley.Has(BattleStatus.Paralysis)) return "Ashley is paralysed.";
        return null;
    }

    public static List<(T Who, List<int> Parts)> GroupCandidates<T>(IEnumerable<(T Who, int Limb)> found) where T : class
    {
        var candidates = new List<(T Who, List<int> Parts)>();
        foreach (var (who, limb) in found)
        {
            int at = candidates.FindIndex(c => ReferenceEquals(c.Who, who));
            if (at < 0) candidates.Add((who, new List<int> { limb }));
            else candidates[at].Parts.Add(limb);
        }
        return candidates;
    }

    public static (System.Numerics.Vector3 Midpoint, int View) CameraHoldTarget(
        System.Numerics.Vector3 actorPos, System.Numerics.Vector3 targetPos, JsonObject? action, float lookHeight)
    {
        int view = action?["camera"]?.GetValue<int>() ?? 0;
        var from = actorPos + new System.Numerics.Vector3(0, -lookHeight, 0);
        var to = targetPos + new System.Numerics.Vector3(0, -lookHeight, 0);
        if (view == 1 && (to - from).Length() >= 0x1C1) view = 0;
        return ((from + to) / 2f, view);
    }

    public static string ArtClipName(int category, int artNumber, System.Numerics.Vector3 aimPos, System.Numerics.Vector3 actorPos)
    {
        var offset = aimPos - (actorPos + new System.Numerics.Vector3(0, -150, 0));
        float horizontal = MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        float pitch = MathF.Atan2(-offset.Y, horizontal) * 4096f / (MathF.PI * 2f);
        return $"art{category:X}{artNumber}_{(pitch < -228 ? 0 : pitch >= 172 ? 2 : 1)}";
    }

    public static (int Points, int Chance) SpellReadout(BattleResolution preview, int targetHp)
    {
        var entry = preview.Targets[0];
        int points = entry.HpMode is 1 or 2 or 3 ? entry.Hp : targetHp;
        return (points, entry.Chance);
    }

    public static int? SpellAffinity(JsonObject? spell)
    {
        if (spell == null) return null;
        if (spell["effects"] is JsonArray effects && effects.Count > 0 && effects[0] is JsonObject first)
            return Math.Max(0, (first["affinity"]?.GetValue<int>() ?? 0) - 1);
        return 0;
    }

    public static System.Numerics.Vector3? RangeRadii(JsonObject? action)
    {
        if (action?["range"] is JsonArray range && range.Count >= 3)
            return new System.Numerics.Vector3(
                range[0]?.GetValue<int>() ?? 0,
                range[1]?.GetValue<int>() ?? 0,
                range[2]?.GetValue<int>() ?? 0) * 32f;
        return null;
    }

    public static (T Who, int Limb)? FindNearestArtTarget<T>(
        BattleFighter ashley,
        System.Numerics.Vector3 ashleyPos,
        int allowedSides,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, bool> inSphere,
        Func<T, System.Numerics.Vector3> posOf) where T : BattleFighter
    {
        (T Who, int Limb)? aim = null;
        float bestDist = float.MaxValue;
        foreach (var c in combatants)
        {
            if (!BattleTargeting.Takes(c, allowedSides, isVisible(c)) || !inSphere(c)) continue;
            float dist = (posOf(c) - ashleyPos).Length();
            if (aim == null || dist < bestDist)
            {
                bestDist = dist;
                aim = (c, c.Limbs.FindIndex(limb => limb.MaxHp > 0));
            }
        }
        return aim;
    }

    public static int StrikePitchAnimation(System.Numerics.Vector3 aimPos, System.Numerics.Vector3 attackerPos, int lowAnim, int levelAnim, int highAnim)
    {
        var offset = aimPos - (attackerPos + new System.Numerics.Vector3(0, -150, 0));
        float horizontal = MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        float pitch = MathF.Atan2(-offset.Y, horizontal) * 4096f / (MathF.PI * 2f);
        return pitch < -228f ? lowAnim : pitch >= 172f ? highAnim : levelAnim;
    }

    /// <summary>Advances one frame of a physical strike (sound cues, blow landing, chain/defense abilities, completion).</summary>
    public void StepStrikeFrame(
        bool hasParticipants,
        List<(int At, string Sound)> cues,
        ref bool struck,
        int landAt,
        Action<string> playCueSound,
        Action landBlow,
        Func<bool> stepAbilities,
        Action finishStrike)
    {
        if (!hasParticipants) { Phase = BattlePhase.Free; return; }
        Frames--;
        for (int i = cues.Count - 1; i >= 0; i--)
            if (Frames <= cues[i].At) { playCueSound(cues[i].Sound); cues.RemoveAt(i); }
        if (!struck && Frames <= landAt)
        {
            struck = true;
            landBlow();
            if (Phase != BattlePhase.Striking) return;
        }
        if (stepAbilities()) return;
        if (Frames > 0) return;
        finishStrike();
        Phase = BattlePhase.Free;
    }

    /// <summary>Advances one frame of a spell, Break Art, or item cast.</summary>
    public void StepCastFrame(
        bool effectPlaying,
        bool effectLanded,
        bool ashleyDead,
        ref bool landing,
        ref bool released,
        Action applyRelease,
        Func<bool> beginRelease,
        Action finishCast)
    {
        if (landing && effectLanded)
        {
            landing = false;
            applyRelease();
            if (ashleyDead) return;
        }
        if (--Frames > 0) return;
        if (!released)
        {
            released = true;
            if (beginRelease()) landing = true;
            return;
        }
        if (effectPlaying || landing) return;
        finishCast();
        Phase = BattlePhase.Free;
    }
}
