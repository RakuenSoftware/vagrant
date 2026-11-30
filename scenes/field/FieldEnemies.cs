// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using GDictionary = Godot.Collections.Dictionary;
using Wol.Games.Vagrant.Battle;
using Behaviour = Wol.Games.Vagrant.Battle.EnemyBehaviour;
using Order = Wol.Games.Vagrant.Battle.EnemyOrder;
using Body = Wol.Games.Vagrant.Battle.EnemyBodyCommand;
using Mind = Wol.Games.Vagrant.Battle.EnemyMind;
using PlanEntry = Wol.Games.Vagrant.Battle.EnemyPlanEntry;

using Phase = Wol.Games.Vagrant.Battle.BattlePhase;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// The enemies' AI, as BATTLE.PRG runs it each battle frame: the tick (0x800d8ef4: timers, perception, plan upkeep),
/// then the decision pass (0x800daed0: launch, unstick, behaviour routine, wander). Moves come from the planner
/// (<see cref="PlanMoves"/>); the body carries out the orders the AI gives it (<see cref="Drive"/>).
/// </summary>
public sealed partial class FieldBattle : BattlePlanner.IBehaviourHost
{
    public sealed partial class Combatant
    {
        /// <summary>How long it has held a token (its AI's +0x8e), 0 with none: the frames of its telegraph.</summary>
        public int Telegraph => Mind?.Token ?? 0;
        /// <summary>The frames left after it let a token go (its AI's +0x9a), while its jagged balloon stands.</summary>
        public int Alert => Mind?.AfterRelease ?? 0;
        /// <summary>
        /// Where its body stands as the AI measures it (its object's +28 to +32): a crate's base, 64 under its middle
        /// (the crate's stand-in, which Ashley aims at, stands 150 under it).
        /// </summary>
        public Vector3 Origin => Cube ? Actor.Position + new Vector3(0, 64 - 150, 0) : Actor.Position;
    }

    /// <summary>An action made: who made it, which, and on whom, with the target's hit points as it began.</summary>
    /// <remarks>The action block BATTLE.PRG hands its replan (0x800dec88); its results' amounts (+4) are told here by the
    /// hit points the target has lost since.</remarks>
    public sealed record Acted(Combatant Caster, int Action, Combatant Target)
    {
        public int TargetHp { get; } = Target.Hp;
    }

    /// <summary>The actors holding a token, newest first (BATTLE.PRG's list at +0x1c of the battle AI block, and its count at +0x12).</summary>
    private readonly List<Combatant> _holders = new();
    /// <summary>Whether an actor launched an action this frame (0x800f58e0), and how many engaged this frame (the block's +0x24).</summary>
    private bool _launched;
    private int _engagers;
    /// <summary>The actor index perceived in turn after Ashley (0x800f58d4).</summary>
    private int _rotating;
    /// <summary>The room's crates as actors (BATTLE.PRG's objects at 0x800f45e0, each in an actor slot of its own), and the four breakable ones the enemies may strike (the battle AI block's +0x28 to +0x34).</summary>
    private readonly List<Combatant> _objects = new();
    private readonly Combatant?[] _breakables = new Combatant?[4];
    /// <summary>The room's special spots ([0x800f58c8]) and patrol routes ([0x800f58d8]), as halfwords (see <see cref="Installation.MapConversion"/>).</summary>
    private int[]? _spots;
    private int[][]? _routes;
    /// <summary>The action under way and who made it, heeded as it ends.</summary>
    private Acted? _acted;

    /// <summary>How many may hold a token at once less one (the battle AI block's +0x0d: the room's word at 0x450 of sub-section 5, bits 29 to 31).</summary>
    private int TokenLimit => Math.Max(0, _view.Document.GetValueOrDefault("telegraphs", 1).AsInt32() - 1);

    private int Sin(int angle) => _view.Content.Field.Sin(angle);
    private int Cos(int angle) => _view.Content.Field.Cos(angle);
    private int Root(long value) => _view.Content.Field.Root(value);
    private int Angle(float dx, float dz) => _view.Content.Field.Angle((int)dx, (int)dz);
    private int Toward(Combatant c, Vector3 point) => Angle((int)c.Actor.Position.X - (int)point.X, (int)c.Actor.Position.Z - (int)point.Z) & 0xFFF;
    private (int X, int Y, int Z) Normalise(int dx, int dy, int dz) => _view.Content.Field.Normalise(dx, dy, dz);
    private int Roll(int range) => (int)(_random.Randi() & (uint)(range - 1));
    internal static (int X, int Z) TileOf(Combatant c) => ((int)Mathf.Floor(c.Actor.Position.X / 128), (int)Mathf.Floor(c.Actor.Position.Z / 128));
    private static Vector3 Centre((int X, int Z) tile, float y) => new(tile.X * 128 + 64, y, tile.Z * 128 + 64);
    private Combatant? At(int index) => index is >= 0 and < 16 ? Fighters().Find(c => c.Index == index) ?? _objects.Find(o => o.Index == index) : null;

    /// <summary>
    /// Gives an actor its AI record as it joins the battle (BATTLE.PRG 0x800e6178 with the AI word's decoding,
    /// 0x800e5a9c): its senses, faction, temper, retreat rule and movement from the AI word; its behaviour routine,
    /// group and leader's group from its room record; its heights and girth from its model. Then its relations are set
    /// (<see cref="Relate"/>) and leaders found (0x800e5998).
    /// </summary>
    private void Awaken(Combatant c, uint ai, GDictionary stats)
    {
        if (c.Cube || c.Index >= 16) return;
        var definition = _view.Content.Character(c.Actor.Character);
        int girth = definition.GetValueOrDefault("girth", 63).AsInt32();
        var m = new Mind
        {
            Height = (int)c.Centre,
            Head = definition.GetValueOrDefault("height", 0).AsInt32(),
            Behaviour = (Behaviour)Math.Min(stats.GetValueOrDefault("behaviour", 0).AsInt32(), (int)Behaviour.None),
            Group = stats.GetValueOrDefault("group", 0).AsInt32(),
            LeaderGroup = stats.GetValueOrDefault("leader", 0).AsInt32(),
            HomeRadius = stats.GetValueOrDefault("home_radius", 0).AsInt32(),
            Dormant = stats.GetValueOrDefault("dormant", false).AsBool() ? 1 : 0,
            UsesSpots = (ai >> 12 & 1) != 0 && Array.Exists(Spots, spot => (spot & 0x8000) != 0),
            Route = stats.GetValueOrDefault("route", 0).AsInt32() & 3,
            Routes = c.Routes,
            PatrolTurns = _view.Content.Field.PatrolTurns(stats.GetValueOrDefault("patrol_turns", 0).AsInt32()),
            Twists = definition.GetValueOrDefault("twists", false).AsBool(),
            Airborne = c.Gait == Gait.Fly && c.Altitude > 16,
        };
        if (stats.GetValueOrDefault("home", new Godot.Collections.Array()).AsGodotArray() is { Count: 2 } home)
            m.Home = (home[0].AsInt32(), home[1].AsInt32());
        var profiles = stats.GetValueOrDefault("moves", new Godot.Collections.Array()).AsGodotArray();
        var profileA = profiles.Count == 2 ? (profiles[0].AsGodotArray()[0].AsInt32(), profiles[0].AsGodotArray()[1].AsInt32()) : (0, 0);
        var profileB = profiles.Count == 2 ? (profiles[1].AsGodotArray()[0].AsInt32(), profiles[1].AsGodotArray()[1].AsInt32()) : (0, 0);
        c.Faction = m.ConfigureFromAiWord(ai, c.Index, girth, profileA, profileB, profiles.Count == 2, _view.Content.Field);
        c.Mind = m;
        // Guildenstern's final form (characters 172 and 173, 0x800e5e3c): its own routine, no memory of failing, and the
        // fight's block for its orbit and swoop (0x800e7660).
        if (stats.GetValueOrDefault("id", 0).AsInt32() is 172 or 173)
        {
            m.Behaviour = Behaviour.FinalForm;
            m.NeverRemembers = true;
            _finalForm = new FinalFormBoss(c, _view.Content.Field.SwoopPath());
        }
        Relate(c);
        // Leaders (0x800e5998): one without finds the first actor, Ashley first, whose group is its leader's group.
        foreach (var follower in Fighters())
        {
            if (follower.Mind is not { Leader: 16 } f) continue;
            foreach (var leader in Fighters()) if (leader.Mind is { } l && l.Group == f.LeaderGroup) { f.Leader = leader.Index; break; }
        }
    }

    private void Relate(Combatant s) => _planner.Relate(s, Fighters(), Ashley);

    public int Bearing(Combatant c) => BattlePlanner.Bearing(c);

    public void Restore(Combatant c, int standing) =>
        BattlePlanner.Restore(c, standing, Fighters(), a => Convert((Combatant)a, true));

    /// <summary>
    /// One battle frame of the enemies' AI (BATTLE.PRG's callbacks at 0x800f16bc): the next actor perceived in turn
    /// (0x800e50c8), every actor's tick (<see cref="Tick"/>), then every enemy's decision (<see cref="Decide"/>), then
    /// their bodies carry out the orders (<see cref="Drive"/>).
    /// </summary>
    private void StepEnemies()
    {
        if (Ashley == null || Ashley.Dead) return;
        _launched = false;
        _engagers = 0;
        _planner.TickClock();
        foreach (var c in Combatants.Values) c.Recovery = c.Recovery >= 36 ? c.Recovery - 35 : 0;
        PlaceObjects();
        var fighters = Fighters();
        // The crates are perceived in turn too (their nodes' +0x1c has 0x10, which puts them in the mask at
        // 0x800f590c), and stand in lines of fire.
        var actors = new List<Combatant>(fighters);
        foreach (var crate in _objects) if (crate.Index < 16) actors.Add(crate);
        for (int i = 0; i < 16; i++)
        {
            _rotating = (_rotating + 1) & 15;
            if (actors.Exists(f => f.Index == _rotating && (f.Mind != null || f.Cube))) break;
        }
        // One that has left the battle lets its token go and its icons (0x800d82cc, 0x800d821c).
        foreach (var c in Combatants.Values)
            if (c.Mind != null && c != Ashley && (c.Dead || !c.Hostile || !fighters.Contains(c)))
            {
                ReleaseToken(c);
                Show(c, 0);
                Show(c, 0x40);
            }
        // The tick's first steps for every actor (0x800d8ef4 steps 2 and 3): its voiced cue is wiped (one made by a
        // replan before this tick is never heard), and its icon and voice timers run.
        foreach (var c in fighters)
        {
            if (c.Mind is not { } m || c == Ashley) continue;
            m.Cue = 0;
            if (m.IconTimer != 0) Show(c, --m.IconTimer == 0 ? 0 : m.Icon);
            if (m.VoiceLockout > 0) m.VoiceLockout--;
        }
        foreach (var c in fighters) if (Acts(c)) Tick(c, actors);
        foreach (var c in fighters) if (Acts(c)) Decide(c, fighters);
        foreach (var c in fighters) if (Acts(c)) Drive(c);
    }

    /// <summary>Whether an enemy fights by the AI: a hostile one with its weapon drawn.</summary>
    private bool Acts(Combatant c) => c != Ashley && c.Mind != null && c.Hostile && c.Drawn && !c.Dead && c.Hp > 0;

    /// <summary>
    /// An enemy's AI tick (BATTLE.PRG 0x800d8ef4): its icon, cooldown and token timers; held, taken out, paralysed or
    /// mid-hop, it does no more; its oscillation pause; its stuck count (2700 frames on one tile); an alert voiced when
    /// its body's code changed (<see cref="Voice"/>); the ring of its positions that catches it going back and forth (a
    /// 30-frame pause); its perception of Ashley and of the actor in turn (<see cref="Perceive"/>); its plan's upkeep (<see cref="Recheck"/>); whether it retreats; and its memory.
    /// </summary>
    private void Tick(Combatant c, List<Combatant> fighters)
    {
        var m = c.Mind!;
        m.Refreshed = false;
        if (c.Cooldown > 0) c.Cooldown--;
        StepToken(c);
        m.Skip = true;
        if (m.Held || c.Suspended || c.Has(Paralysis) || c.Mover is { Busy: true } || c.HopState != 0 || m.Settling != 0 || m.Settled) return;
        if (m.Lost)
        {
            if (m.IconTimer != 0 && m.Icon == 6) { KeepChase(c); return; }
            m.Lost = false;
        }
        if (m.Pause != 0)
        {
            m.Pause--;
            Face(c);
            Perceive(c, Ashley!, fighters);
            m.Refreshed = true;
            if (m.SameTile >= 2) m.SameTile--;
            KeepChase(c);
            return;
        }
        m.Skip = false;
        var tile = TileOf(c);
        if (tile == m.Tile)
        {
            if (m.SameTile != 0 && --m.SameTile == 0)
            {
                m.UnstickFace = 16;
                m.Stuck = true;
                m.Cycle = 40;
                m.Memory = tile;
            }
            if (m.Cycle != 0 && --m.Cycle == 0)
            {
                if (++m.Unstick >= 5) m.Unstick = 1;
                m.Cycle = 40;
            }
            m.Still = true;
        }
        else
        {
            m.SameTile = 2700;
            m.Still = false;
            if (m.Stuck) m.Memory = null;
            m.Stuck = false;
        }
        // A change in what its body does (but for a stop, code 8, which it never gives) is voiced as an alert.
        if (m.LastCommand != m.Command) Voice(c, 1, 64);
        m.LastCommand = m.Command;
        m.Tile = tile;
        // Walking, its last eight positions repeating every four frames is an oscillation: it pauses 30 frames.
        if (m.Order is Order.Path or Order.Away)
        {
            if (m.RingFill == 0xFF && Same(m.RingX) && Same(m.RingZ))
            {
                m.RingFill = 0;
                m.Pause = 30;
                KeepChase(c);
                m.Skip = true;
                return;
            }
            m.RingX[m.RingIndex] = (byte)(int)c.Actor.Position.X;
            m.RingZ[m.RingIndex] = (byte)(int)c.Actor.Position.Z;
            m.RingFill |= 1 << m.RingIndex;
            m.RingIndex = (m.RingIndex + 1) & 7;
        }
        else m.RingFill = 0;
        if ((m.Detour >> 5 & 0x7F) != 0) m.Detour -= 1u << 5;
        Perceive(c, Ashley!, fighters);
        if (_rotating != 0 && fighters.Find(f => f.Index == _rotating && (f.Mind != null || f.Cube)) is { } other) Perceive(c, other, fighters);
        if (Recheck(c)) { KeepChase(c); m.Skip = true; return; }
        if (m.LeapHold != 0) m.LeapHold--;
        // Whether it retreats (0x800d93ac): never; under a quarter or half its hit points; or while it has fled lately
        // or knows of a foe; any rule also with no plan and foes about.
        bool retreat = m.FleeRule switch
        {
            1 => c.Hp * 4 < c.MaxHp,
            2 => c.Hp * 2 < c.MaxHp,
            3 => m.FleeTimer != 0 || fighters.Exists(k => k.Index < 16 && (m.Relations[k.Index] & 0x20) != 0 && (m.Relations[k.Index] >> 6 & 3) == 3),
            _ => false,
        };
        m.Retreating = m.FleeRule != 0 && (retreat || m.Phase == 2);
        // Its memory of a failure goes once its 900 frames are up, or once the one it failed on leaves that tile.
        if (!m.Stuck && m.Memory != null)
        {
            if (m.MemoryTimer == 0 || --m.MemoryTimer == 0) m.Memory = null;
            else if (At(m.MemoryTarget) is not { } target || TileOf(target) != m.MemoryTargetTile) m.Memory = null;
        }
    }

    private static bool Same(byte[] ring) => ring[0] == ring[4] && ring[1] == ring[5] && ring[2] == ring[6] && ring[3] == ring[7];

    private void Perceive(Combatant self, Combatant other, List<Combatant> fighters) =>
        _planner.Perceive(self, other, fighters, _nav,
            f => ToNumerics(f.Actor.Position), f => ToNumerics(f.Origin), f => f.Actor.Facing, TileOf, _view.Perceived);

    private static uint Distance(Vector3 a, int ha, Vector3 b, int hb) =>
        BattlePlanner.Distance(ToNumerics(a), ha, ToNumerics(b), hb);

    private bool Clear(Vector3 p, int hp, Vector3 q, int hq) =>
        _nav.Clear(ToNumerics(p), hp, ToNumerics(q), hq);

    /// <summary>
    /// The decision pass for an enemy (BATTLE.PRG 0x800daed0): one that skipped its tick decides nothing, unless it
    /// perceived anyway, when it only measures Ashley and tries to launch. Otherwise its orders are cleared and it acts
    /// by priority (0x800db820): launch a move (<see cref="Launch"/>), step off a tile it is stuck or failed on
    /// (<see cref="Unstick"/>), its behaviour routine (<see cref="Behave"/>), else wander.
    /// </summary>
    private void Decide(Combatant c, List<Combatant> fighters)
    {
        var m = c.Mind!;
        if (m.Skip && !m.Refreshed) return;
        if (m.Skip)
        {
            m.Distances[0] = Distance(c.Actor.Position, m.Height, Ashley!.Actor.Position, Ashley.Mind?.Height ?? -64);
            Launch(c);
            return;
        }
        m.FaceTarget = 16;
        m.FacePoint = null;
        m.Run = false;
        m.Descends = m.CrossesZones = m.Wary = m.Away = m.Nearer = m.Wades = m.Grounded = m.Closing = m.Beside = false;
        m.Aimed = null;
        m.Order = Order.Stand;
        if (!(Launch(c) || Unstick(c) || Behave(c, fighters))) Wander(c);
        // Its stance (0x800db7b4): one dormant holds still; one stirring rises and is awake.
        if (m.Dormant == 1) m.Order = Order.Stand;
        else if (m.Dormant == 2) m.Dormant = 0;
    }

    /// <summary>
    /// Tries to launch a planned move (BATTLE.PRG 0x800dad9c): each in turn (<see cref="TryLaunch"/>); then its
    /// fallback move (<see cref="BuildFallback"/>) on each of the room's four breakable crates in turn, one Ashley is
    /// not carrying that rests (its target stays the last crate tried).
    /// </summary>
    private bool Launch(Combatant c)
    {
        foreach (var entry in c.Plans.ToArray()) if (TryLaunch(c, entry)) return true;
        if (c.Mind!.Fallback is not { } fallback) return false;
        foreach (var crate in _breakables)
        {
            if (crate == null) continue;
            fallback.Target = crate;
            if (Resting(crate) && TryLaunch(c, fallback)) return true;
        }
        return false;
    }

    /// <summary>
    /// Builds an enemy's fallback move (BATTLE.PRG 0x800dd604, at every replan): of its usable actions (0x800e4df8) able
    /// to hit objects (0x800e5710's bit 6: the room lets its enemies strike crates, the action costs neither magic nor
    /// hit points, and its target kind is 14), the one with the longest reach, the first of equals; at weight 128, due
    /// now, with no margin, minding the line of fire, and needing a line of sight unless its action does not.
    /// </summary>
    private void BuildFallback(Combatant c)
    {
        var m = c.Mind!;
        m.Fallback = null;
        if (!_view.Document.GetValueOrDefault("crate_attacks", false).AsBool()) return;
        uint longest = 0;
        for (int slot = 0; slot < Math.Min(6, c.Limbs.Count); slot++)
            for (int i = 0; i < 4; i++)
            {
                int action = c.Limbs[slot].Actions[i];
                if (action == 0 || !Usable(c, slot, action)) continue;
                var record = _view.Content.Field.Action(action);
                if (record.CostKind is 1 or 3 || record.TargetKind != 14) continue;
                uint reach2 = Reach2(c, action);
                if (reach2 <= longest) continue;
                longest = reach2;
                m.Fallback = new PlanEntry { Action = action & 0xFF, Slot = slot, Index = i, Limb = -1, Weight = 128, Target = c };
            }
    }

    /// <summary>
    /// Keeps the room's crates as actors (BATTLE.PRG's objects at 0x800f45e0): each the room holds takes the first actor
    /// index from 2 that no character holds, as it is first seen (0x800765b0; retail's setup makes them after the room's
    /// characters, 0x8008911c), and the breakable ones (kinds 2 and 4) the first free of
    /// four places the enemies strike them from (0x800e6178); one gone gives both up (0x800e7454). Each stands for the
    /// AI where the crate stands, its stand-in 150 under the crate's middle.
    /// </summary>
    private void PlaceObjects()
    {
        if (_view.Field == null) return;
        var present = new Dictionary<string, (int Kind, int X, int Z, float Bottom)>();
        foreach (var (id, kind, x, z, bottom, _) in _view.CrateObjects) present[id] = (kind, x, z, bottom);
        for (int i = _objects.Count - 1; i >= 0; i--)
        {
            if (present.ContainsKey(_objects[i].Actor.Id)) continue;
            int slot = Array.IndexOf(_breakables, _objects[i]);
            if (slot >= 0) _breakables[slot] = null;
            _objects.RemoveAt(i);
        }
        foreach (var (id, (kind, x, z, bottom)) in present)
        {
            var crate = _objects.Find(o => o.Actor.Id == id);
            if (crate == null)
            {
                if (!_view.Field.Actors.TryGetValue(id, out var node)) continue;
                crate = new Combatant
                {
                    Actor = new EventActor(id, -1, node),
                    Name = _view.Content.Data("battle_text").GetValueOrDefault("cube", "").AsString(), Hp = 1, MaxHp = 1, Cube = true, CubeKind = kind,
                };
                var taken = new HashSet<int>();
                foreach (var other in Combatants.Values) taken.Add(other.Index);
                foreach (var other in _objects) taken.Add(other.Index);
                for (crate.Index = 2; crate.Index < 16 && taken.Contains(crate.Index); crate.Index++) { }
                _objects.Add(crate);
                int free = Array.IndexOf(_breakables, null);
                if (kind is 2 or 4 && crate.Index < 16 && free >= 0) _breakables[free] = crate;
            }
            crate.Actor.Position = new Vector3(x * 128 + 64, bottom - 64 + 150, z * 128 + 64);
        }
        CountCrates();
    }

    /// <summary>Whether a crate rests where it stands: not carried, breaking or falling (its object's +18 not Ashley and +26 at 0).</summary>
    private bool Resting(Combatant crate)
    {
        foreach (var (id, _, _, _, _, resting) in _view.CrateObjects) if (id == crate.Actor.Id) return resting;
        return false;
    }

    /// <summary>Whether no foe of an enemy stands beside a crate (BATTLE.PRG 0x800dbcec): none within a squared tile distance under 3.</summary>
    private bool Unguarded(Combatant c, Combatant crate)
    {
        var tile = TileOf(crate);
        foreach (var k in Fighters())
        {
            var at = TileOf(k);
            if (Relation(c, k) == 3 && (at.X - tile.X) * (at.X - tile.X) + (at.Z - tile.Z) * (at.Z - tile.Z) < 3) return false;
        }
        return true;
    }

    /// <summary>
    /// Launches one planned move if it may be made now (BATTLE.PRG 0x800dac80): it passes the gate
    /// (<see cref="Gate"/>), takes a token (<see cref="AcquireToken"/>) and has held it 32 frames; then the move is
    /// made, and one that cools starts its cooldown (the room's, or 50 won over).
    /// </summary>
    private bool TryLaunch(Combatant c, PlanEntry e)
    {
        var m = c.Mind!;
        if (!Gate(c, e)) return false;
        AcquireToken(c);
        if (m.Token < 32) return false;
        m.Executing = e;
        _launched = true;
        m.Order = Order.Stand;
        Execute(c, e);
        if (Cooled(c, e)) c.Cooldown = m.Converted ? 50 : _view.Document.GetValueOrDefault("cooldown", 150).AsInt32();
        return true;
    }

    /// <summary>
    /// The battle core starting a launched move (command 24): its recovery and its user's, 256 a point, for actions
    /// outside 22 to 53 (0x800859b4; an action of 255 takes its user's weapon's, 0 in every zone's templates), then the
    /// spell or special attack (<see cref="EnemySpell"/>), else the attack (<see cref="Strike(Combatant, Combatant, int)"/>).
    /// </summary>
    private void Execute(Combatant c, PlanEntry e)
    {
        var record = _view.Content.Field.Action(e.Action);
        if (e.Action is < 22 or > 53) c.Recovery += ((record.Recovery == 255 ? 0 : record.Recovery) + c.RecoveryBonus) * 256;
        if (_walking.Remove(c)) c.Mover?.Halt();
        var target = (Combatant)e.Target;
        _acted = new Acted(c, e.Action, target);
        // It is resolved, and its cost paid, as it sets out (0x80072ec4 then 0x80070f28 with state+12 its index), on
        // what its kind takes: its target, or every fighter its area holds.
        c.Actor.Facing = c.Actor.FacingToward(target.Actor.Position);
        _resolver.Links = 0;
        _resolver.Exchanges = 1;
        var blow = Resolve(e.Action, c, Targets(record, c, target, e.Limb), live: true);
        if (EnemySpell(c, e.Action, target, blow)) return;
        _blow = blow;
        Strike(c, target, blow.Targets.Count > 0 ? blow.Targets[0].Limb : e.Limb);
    }

    /// <summary>
    /// A planned move's reach and flags (BATTLE.PRG 0x800e5710, copied into the entry by 0x800dd918): its reach squared
    /// (0x800e5698: the action's range, or its user's weapon's, 32 less past 32), the margin it keeps out of
    /// (0x800e5600), and its flags: 2 keeps that margin (action flags 0x2080), 4 needs no line of sight (0x1000), 8 needs
    /// no clear line of fire (its target kinds 2, 4, 6 and 8), 16 harm (it cools), 32 help, and 1 a harmful move reaching
    /// past 0x51000 squared without action flag 0x2000 (0x800dd918), which sends one that uses special spots to one
    /// first (<see cref="Choose"/>). The fallback move (<see cref="BuildFallback"/>) keeps no margin and has flag 4 at
    /// most.
    /// </summary>
    private (uint Reach2, int Margin, int Flags) Measure(Combatant c, PlanEntry e) => _planner.Measure(c, e);
    private uint Reach2(Combatant c, int action) => _planner.Reach2(c, action);
    private int RangeReach(int[] range) => _planner.RangeReach(range);
    private int Reach(Combatant c, PlanEntry e) => _planner.Reach(c, e);

    /// <summary>
    /// Whether a planned move may be launched now (BATTLE.PRG 0x800dbd80): it has weight; the planner's clock has come
    /// to it; its user is ready (<see cref="Ready"/>); its target is within its reach and, for one that keeps a margin,
    /// beyond it; a crate within 320, its user not won over and no foe beside it (<see cref="Unguarded"/>); its target
    /// perceived for targeting; Ashley not in an action; a line of sight unless it needs none, and no one in the line of
    /// fire unless it does not mind. Nothing else may be under way (the port makes one move at a time).
    /// </summary>
    private bool Gate(Combatant c, PlanEntry e)
    {
        var m = c.Mind!;
        if (e.Weight == 0 || _planner.PlanClock < e.Horizon || !Ready(c, e) || e.Target.Dead || e.Target.Index >= 16) return false;
        if (_phase != Phase.Free || _enemyCast != null || _enemyRelease != null || Ashley!.Mover is { Busy: true }) return false;
        var (reach2, margin, flags) = Measure(c, e);
        uint d = m.Distances[e.Target.Index], rel = m.Relations[e.Target.Index];
        if (e.Target.Cube && (d > 0x19000 || m.Converted || !Unguarded(c, (Combatant)e.Target))) return false;
        if (d > reach2) return false;
        if (margin > 0 && (flags & 2) != 0 && d < (uint)(margin * margin)) return false;
        if ((rel >> 31 & 1) == 0) return false;
        if ((flags & 4) == 0 && (rel & 4) == 0) return false;
        return (flags & 8) != 0 || (rel >> 27 & 1) == 0;
    }

    private bool Ready(Combatant c, PlanEntry e) => _planner.Ready(c, e);
    private bool Cooled(Combatant c, PlanEntry e) => _planner.Cooled(c, e);
    private bool AcquireToken(Combatant c) => BattlePlanner.AcquireToken(c, _holders, TokenLimit, _launched);
    private void ReleaseToken(Combatant c) => BattlePlanner.ReleaseToken(c, _holders, Fighters().Count);
    private void StepToken(Combatant c) => BattlePlanner.StepToken(c, _holders, Fighters().Count, Remember);
    private bool MayEngage(Combatant c, PlanEntry e) => BattlePlanner.MayEngage(c, e, _holders, TokenLimit, _engagers);
    private static void Show(Combatant c, int value) => BattlePlanner.Show(c, value);
    private static void Flash(Combatant c, int icon, int frames) => BattlePlanner.Flash(c, icon, frames);

    /// <summary>
    /// A reaction voiced (BATTLE.PRG 0x800e48a8): its odds drawn (a roll under <paramref name="odds"/> of
    /// <paramref name="odds"/>, so always), then, unless held or within 30 frames of the last, the cue its body cries
    /// out with its next order (<see cref="Gaze"/>): 1 alert, 2 calm.
    /// </summary>
    private void Voice(Combatant c, int cue, int odds) => _planner.Voice(c, cue, odds);

    /// <summary>
    /// Remembers failing on its first planned move's target (BATTLE.PRG 0x800e4c8c: a token held out, or a move made):
    /// its own tile, the target and the target's tile, for 900 frames. While it stands there it steps off
    /// (<see cref="Unstick"/>).
    /// </summary>
    private void Remember(Combatant c)
    {
        var m = c.Mind!;
        if (c.Plans.Count == 0 || m.NeverRemembers) return;
        m.Memory = m.Tile;
        m.MemoryTarget = c.Plans[0].Target.Index;
        m.MemoryTimer = 900;
        m.MemoryTargetTile = TileOf((Combatant)c.Plans[0].Target);
    }

    private void Choose(Combatant c) => _planner.Choose(c, ToNumerics(c.Actor.Position), Spots, _nav);
    private void NearestSpot(Combatant c) => BattlePlanner.NearestSpot(c.Mind!, ToNumerics(c.Actor.Position), Spots, _nav);

    /// <summary>The room's eight special spots ([0x800f58c8], room sub-section 5 at 0x440): tile x bits 0-4, z bits 5-9, bit 15 in use.</summary>
    private int[] Spots => _spots ??= Halfwords(_view.Document.GetValueOrDefault("special_spots", new Godot.Collections.Array()).AsGodotArray());

    /// <summary>The room's four patrol routes of eight points ([0x800f58d8], room sub-section 5 at 0x400), as the spots.</summary>
    private int[][] Routes
    {
        get
        {
            if (_routes != null) return _routes;
            var routes = _view.Document.GetValueOrDefault("patrol_routes", new Godot.Collections.Array()).AsGodotArray();
            _routes = new int[routes.Count][];
            for (int r = 0; r < routes.Count; r++) _routes[r] = Halfwords(routes[r].AsGodotArray());
            return _routes;
        }
    }

    private static int[] Halfwords(Godot.Collections.Array values)
    {
        var words = new int[values.Count];
        for (int i = 0; i < words.Length; i++) words[i] = values[i].AsInt32();
        return words;
    }

    /// <summary>
    /// The behaviour routine (BATTLE.PRG's table at 0x800f1790, its AI +0x68): returns whether it gave an order.
    /// </summary>
    BattleFighter? BattlePlanner.IBehaviourHost.Ashley => Ashley;
    BattleFighter? BattlePlanner.IBehaviourHost.FighterAt(int index) => At(index);
    (int X, int Z) BattlePlanner.IBehaviourHost.TileOf(BattleFighter fighter) => TileOf((Combatant)fighter);
    System.Numerics.Vector3 BattlePlanner.IBehaviourHost.PositionOf(BattleFighter fighter) => ToNumerics(((Combatant)fighter).Actor.Position);
    System.Numerics.Vector3 BattlePlanner.IBehaviourHost.OriginOf(BattleFighter fighter) => ToNumerics(((Combatant)fighter).Origin);
    int BattlePlanner.IBehaviourHost.FloorOf((int X, int Z) tile) => FloorOf(tile);
    bool BattlePlanner.IBehaviourHost.Chase(BattleFighter self, BattleFighter target, int stop, bool backsOff) => Chase((Combatant)self, (Combatant)target, stop, backsOff);
    bool BattlePlanner.IBehaviourHost.HoldRange(BattleFighter self, BattleFighter target) => HoldRange((Combatant)self, (Combatant)target);
    bool BattlePlanner.IBehaviourHost.Flee(BattleFighter self, bool run, IReadOnlyList<BattleFighter> fighters) => Flee((Combatant)self, run, fighters);
    void BattlePlanner.IBehaviourHost.Wander(BattleFighter self) => Wander((Combatant)self);
    void BattlePlanner.IBehaviourHost.WanderAround(BattleFighter self, (int X, int Z) home, int radius) => WanderAround((Combatant)self, home, radius);
    void BattlePlanner.IBehaviourHost.GoTo(BattleFighter self, (int X, int Z) tile, int radius) => GoTo((Combatant)self, tile, radius);
    void BattlePlanner.IBehaviourHost.Patrol(BattleFighter self) => Patrol((Combatant)self);
    void BattlePlanner.IBehaviourHost.Face(BattleFighter self) => Face((Combatant)self);
    bool BattlePlanner.IBehaviourHost.FinalForm(BattleFighter self) => FinalForm((Combatant)self);
    bool BattlePlanner.IBehaviourHost.MayEngage(BattleFighter self, EnemyPlanEntry entry) => MayEngage((Combatant)self, entry);
    void BattlePlanner.IBehaviourHost.AcquireToken(BattleFighter self) => AcquireToken((Combatant)self);
    void BattlePlanner.IBehaviourHost.ReleaseToken(BattleFighter self) => ReleaseToken((Combatant)self);
    void BattlePlanner.IBehaviourHost.CountEngager() => _engagers++;

    private bool Behave(Combatant c, List<Combatant> fighters) => _planner.Behave(c, fighters, this);

    /// <summary>
    /// Sets the movement mode (BATTLE.PRG 0x800db4ac): changing it resets that mode's state (the chase's latches, the
    /// mode-6 turn) and its look-around.
    /// </summary>
    private static void SetMode(Combatant c, int mode) => c.Mind!.SetMode(mode);

    /// <summary>
    /// Chases a target to a stop distance (BATTLE.PRG 0x800db370 and 0x800e24ec). Seeing it, its range band moves with
    /// hysteresis (into range at D-96, out past D, too close at D-128, back past D-32; far without a low line of
    /// sight): far it walks for the target's tile (running beyond D, or D+128 already running), in range it faces it,
    /// too close it backs off facing it (only when <paramref name="backsOff"/>). Losing it, it searches the last known
    /// tile for 255 frames if it may, else looks about with the searching icon.
    /// </summary>
    private bool Chase(Combatant c, Combatant t, int stop, bool backsOff)
    {
        var m = c.Mind!;
        if (t.Mind == null || t.Index >= 16) return true;
        if (m.ChaseTarget != t.Index)
        {
            m.Searching = false;
            m.SearchTimer = 0;
            m.FaceLatch = false;
            m.Band = 0;
            m.LastFlag = false;
            m.LastChaseTarget = 0;
        }
        m.ChaseTarget = t.Index;
        m.Stop = stop;
        m.Goal = Aim(c, t);
        if (!ChaseStep(c, t, backsOff)) return false;
        SetMode(c, 1);
        return true;
    }

    private bool ChaseStep(Combatant c, Combatant t, bool flag) =>
        c.Mind!.StepChase(
            t == c,
            t.Index,
            ToNumerics(c.Actor.Position),
            ToNumerics(t.Actor.Position),
            flag,
            _walking.Contains(c),
            _nav,
            _view.Content.Field,
            tile => TileFree(c, tile),
            Roll,
            () => Face(c),
            (icon, frames) => Flash(c, icon, frames));

    /// <summary>Keeps the chase's last known half-tile of its target fresh on a frame it skips (BATTLE.PRG 0x800e48f8).</summary>
    private void KeepChase(Combatant c)
    {
        var m = c.Mind!;
        if (m.Mode == 1 && At(m.ChaseTarget) is { } t) m.TargetHalf = ((int)t.Actor.Position.X >> 6, (int)t.Actor.Position.Z >> 6);
    }

    /// <summary>
    /// Holds in range (BATTLE.PRG 0x800db74c and 0x800e2b2c, mode 6): one that turns (its AI word's turning rate) turns
    /// to face the target once aware of it on a new tile, at its turn speed, and once facing it keeps turning with it
    /// while aware, else looks about.
    /// </summary>
    private bool HoldRange(Combatant c, Combatant t)
    {
        var m = c.Mind!;
        if (t.Index >= 16) return false;
        m.Goal = TileOf(t);
        if (!Turn(c, t)) return false;
        SetMode(c, 6);
        return true;
    }

    /// <summary>
    /// The hold in range's turn (BATTLE.PRG 0x800e2b2c): with no turn speed it does nothing; seeing its target where its
    /// goal has changed it latches the angle to it; latched, it turns head first at its range turn speed until it looks
    /// that way, then, the target no longer seen, looks about (kind 1) and lets the latch go, else takes up the angle
    /// afresh. (Its branch on AI +0x481 is never taken: nothing in BATTLE.PRG writes that byte.)
    /// </summary>
    private bool Turn(Combatant c, Combatant t) =>
        c.Mind!.StepTurnHold(t == c, t.Index, c.Actor.Facing, Toward(c, t.Actor.Position), Roll);

    /// <summary>
    /// Faces (BATTLE.PRG 0x800e2ccc): whom it faces, at its usual turn speed, head first (command 4); else the point it
    /// keeps facing, the body alone (command 3); else, head first, the lowest by the floors grid of the four tiles
    /// about the way it looks (its facing and twist), tried ahead, then a quarter one way, then the other way, then
    /// behind (retail's running sum of the steps), on the map; else it stands.
    /// </summary>
    private void Face(Combatant c)
    {
        var m = c.Mind!;
        if (Hover(c)) return;
        m.TurnRate = m.DefaultTurn;
        if (m.FaceTarget != 16 && At(m.FaceTarget) is { } t) { m.TurnTo = Toward(c, t.Actor.Position); m.Order = Order.Turn; m.Command = Body.Turn; return; }
        if (m.FacePoint is { } point) { m.TurnTo = Toward(c, ToGodot(point)); m.BodyTurn = true; m.Order = Order.Turn; m.Command = Body.Turn; return; }
        int v = (short)(int)c.Actor.Facing + m.Twist, q = (v & 0xFFF) >> 10, dir = (v & 0x3FF) <= 512 ? 2 * q : ((q + 1) & 3) * 2;
        int best = int.MinValue, chosen = -1;
        for (int i = 0; i < 4; i++)
        {
            dir = (dir + 2 * i) & 7;
            int x = (m.Tile.X + Directions[dir].X) & 0xFF, z = (m.Tile.Z + Directions[dir].Z) & 0xFF;
            if (x >= _nav.Width || z >= _nav.Depth) continue;
            int floor = FloorOf((x, z));
            if (floor > best) { best = floor; chosen = dir; }
        }
        if (chosen < 0) { m.Order = Order.Stand; m.Command = Body.Stand; return; }
        m.TurnTo = chosen << 9;
        m.Order = Order.Turn;
        m.Command = Body.Turn;
    }

    /// <summary>The eight directions by facing octant (BATTLE.PRG 0x800f16ec): tile steps in x and z.</summary>
    private static readonly (int X, int Z)[] Directions = { (0, -1), (-1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1), (1, 0), (1, -1) };

    /// <summary>
    /// Looks about (BATTLE.PRG 0x800e4180): a look of kind 1 (70 frames: one way, the other, then ahead) or 2 (24
    /// frames) starts on a roll under its chance and runs its frames; returns whether it is still looking. It stands
    /// while its head turns (command 16, at 64 a frame, held by the body as it stands, <see cref="Perform"/>): kind 1 800 to its left for 17 frames, 800
    /// to its right for 35, then ahead; kind 2 1280 for 13 frames (no more than 800 shows), then ahead.
    /// </summary>
    private bool LookAround(Combatant c, int chance, int kind, int slot) => c.Mind!.LookAround(chance, kind, slot, Roll);

    /// <summary>
    /// Flees (BATTLE.PRG 0x800db61c, mode 4): from the average of the foes it is aware of (or, for 90 frames after it
    /// last knew of one, from where they were), stepping away while facing them.
    /// </summary>
    private bool Flee(Combatant c, bool run, IReadOnlyList<BattleFighter> fighters)
    {
        var list = new List<(int, System.Numerics.Vector3)>(fighters.Count);
        for (int i = 0; i < fighters.Count; i++)
            list.Add((fighters[i].Index, ToNumerics(((Combatant)fighters[i]).Actor.Position)));
        return c.Mind!.StepFlee(run, ToNumerics(c.Actor.Position), list, _view.Content.Field.Angle);
    }

    /// <summary>Goes to a tile (BATTLE.PRG 0x800db5dc, mode 2): stands once within the radius of its centre, else walks for it.</summary>
    private void GoTo(Combatant c, (int X, int Z) tile, int radius)
    {
        var m = c.Mind!;
        m.Goal = tile;
        SetMode(c, 2);
        var centre = Centre(tile, _view.FloorAt(Centre(tile, 0)) ?? c.Actor.Position.Y);
        m.Order = (centre - c.Actor.Position).LengthSquared() < radius * radius ? Order.Stand : Order.Path;
    }

    /// <summary>Wanders about its home (BATTLE.PRG 0x800db5b0).</summary>
    private void Wander(Combatant c) => WanderAround(c, c.Mind!.Home, c.Mind.HomeRadius);

    /// <summary>Wanders about a tile (BATTLE.PRG 0x800db5b8 and 0x800e1eac, mode 3).</summary>
    private void WanderAround(Combatant c, (int X, int Z) home, int radius) =>
        c.Mind!.StepWander(
            home,
            radius,
            _nav,
            d => Free(c, d, c.Mind.Airborne),
            t => Walkable(c, t),
            next => _view.FloorAt(Centre(next, c.Actor.Position.Y)) != null,
            Roll,
            () => Face(c));

    /// <summary>The wander's stall timer: 60 frames, run down while it stays on one tile.</summary>
    private static void Stalled(Mind m) => m.StepStall();

    private int RandomWalk(Combatant c, (int X, int Z) from, int radius) =>
        c.Mind!.RandomWalk(from, radius, t => Walkable(c, t), Roll);

    private void Patrol(Combatant c)
    {
        var m = c.Mind!;
        int[] route = m.Route < Routes.Length ? Routes[m.Route] : Array.Empty<int>();
        if (m.StepPatrol(route, Roll)) Face(c);
    }

    private bool Unstick(Combatant c) =>
        c.Mind!.StepUnstick(
            blockedByFinalForm: _finalForm != null,
            currentFacing: c.Actor.Facing,
            facingTowardTile: tile => c.Actor.FacingToward(Centre(tile, c.Actor.Position.Y)),
            walkable: t => Walkable(c, t),
            roll: Roll);

    private static (int X, int Z) Step((int X, int Z) tile, int direction) => (tile.X + Directions[direction].X, tile.Z + Directions[direction].Z);

    /// <summary>
    /// A move ended (BATTLE.PRG's action end): an enemy that made a planned move remembers its target's tile
    /// (0x800deb10, <see cref="Remember"/>) and faces it as it steps off; everyone heeds the move and plans anew
    /// (<see cref="Replan"/>); and its maker lets its token go (0x800d82a8).
    /// </summary>
    private void Ended()
    {
        var acted = _acted;
        _acted = null;
        if (acted?.Caster is { Mind: { Executing: { } entry } m } caster && caster != Ashley)
        {
            m.UnstickFace = entry.Target.Index;
            Remember(caster);
            m.Executing = null;
        }
        Replan(acted);
        if (acted != null && acted.Caster != Ashley) ReleaseToken(acted.Caster);
    }

    private void React(Acted? acted) =>
        _planner.React(acted?.Caster, acted?.Action ?? 0, acted?.Target, acted?.TargetHp ?? 0, Fighters(), Ashley,
            () => { if (_finalForm != null) _finalForm.Unhurt = false; });

    private void Convert(Combatant s, bool force) => _planner.Convert(s, force);

    /// <summary>
    /// Plays a reaction an enemy voiced (the cue in its node's +0x0b, 0x800e48a8) as the actor update takes the command
    /// posted with it (0x800756d0, a frame after the tick that voiced it, and only with a command waiting): its body
    /// cries out from its sound bank (0x800ae4fc: 1 the alert cry, 2 the calm one), unless it is 3000 or more down.
    /// The cue stays until the next tick wipes it.
    /// </summary>
    private void Gaze(Combatant c)
    {
        var m = c.Mind!;
        var actor = c.Actor;
        if (m.Cue != 0 && actor.Position.Y < 3000) _view.PlayActorSound(actor, $"c{actor.Character:X2}_{m.Cue}_p128");
    }

    /// <summary>
    /// Guildenstern's final form's block (BATTLE.PRG's 32 bytes at [0x800f5920], made by 0x800e7660 as the boss joins,
    /// its swoop cooldown at 900). That it exists at all keeps every actor from stepping off a tile (0x800db0bc), has
    /// Ashley's harm spoil the swoop (0x800dd220) and hides the boss's plan as the planner ends (0x800dea40). Its +0x18
    /// and +0x1a (the swoop's starting x and z) are written and never read, and are not kept.
    /// </summary>
    private FinalFormBoss? _finalForm;

    private bool FinalForm(Combatant c)
    {
        var b = _finalForm!;
        var pos = c.Actor.Position;
        var player = Ashley!.Actor.Position;
        bool swoopBlocked = _player is { Busy: true } || _phase != Phase.Free || _enemyCast != null || _enemyRelease != null;
        int nextVar = b.Step(
            _view.Flags[FinalFormBoss.SwoopVariable],
            isActing: _acted?.Caster == c,
            due: Due(c),
            swoopEndBlocked: swoopBlocked,
            selfPos: ((int)pos.X, (int)pos.Y, (int)pos.Z),
            playerPos: ((int)player.X, (int)player.Z),
            rules: _view.Content.Field,
            nextRandom: _random.Randi,
            acquireToken: () => AcquireToken(c),
            releaseToken: () => ReleaseToken(c),
            facePlayer: () => Face(c),
            executeDive: action => Execute(c, new PlanEntry { Action = action, Slot = 4, Index = 0, Target = Ashley!, Limb = Ashley!.Struck, Weight = 128 }));
        _view.Flags[FinalFormBoss.SwoopVariable] = nextVar;
        return true;
    }

    private bool Due(Combatant c) => c.Plans.Count != 0 && Ready(c, c.Plans[0]) && c.Plans[0].Horizon < _planner.PlanClock;

    private void Planned(Combatant enemy)
    {
        if (_finalForm is not { } b) return;
        _view.Flags[FinalFormBoss.SwoopVariable] = b.OnPlanned(enemy, _view.Flags[FinalFormBoss.SwoopVariable]);
    }

}
