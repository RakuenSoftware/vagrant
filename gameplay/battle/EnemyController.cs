// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Field;
using Wol.Games.Vagrant.Runtime;
using Behaviour = Wol.Games.Vagrant.Battle.EnemyBehaviour;
using Order = Wol.Games.Vagrant.Battle.EnemyOrder;
using Body = Wol.Games.Vagrant.Battle.EnemyBodyCommand;
using Mind = Wol.Games.Vagrant.Battle.EnemyMind;
using PlanEntry = Wol.Games.Vagrant.Battle.EnemyPlanEntry;

namespace Wol.Games.Vagrant.Battle;

/// <summary>An action made: who made it, which, and on whom, with the target's hit points as it began.</summary>
public sealed record ActedMove(BattleFighter Caster, int Action, BattleFighter Target)
{
    public int TargetHp { get; } = Target.Hp;
}

/// <summary>
/// Portable host boundary for <see cref="EnemyController"/> (BATTLE.PRG enemy AI &amp; movement).
/// </summary>
public interface IEnemyBattleHost
{
    FieldContent Content { get; }
    BattleFighter? Ashley { get; }
    IReadOnlyList<BattleFighter> Fighters(bool includeHidden = false);
    IEnumerable<BattleFighter> AllCombatants { get; }
    IReadOnlyList<BattleFighter> Crates { get; }
    BattleFighter?[] Breakables { get; }
    BattleFighter? CombatantById(string id);

    bool CanLaunchAction { get; }
    bool CanDriveBody { get; }
    bool SwoopEndBlocked { get; }
    int TokenLimit { get; }
    int RoomCooldown { get; }
    bool CrateAttacks { get; }
    int[] Spots { get; }
    int[][] Routes { get; }
    IReadOnlyList<((int X, int Z) Access, (int X, int Z) Dock)> Docks { get; }

    IEnumerable<Vector3> ActivePlatforms { get; }
    int PlatformUnder(Vector3 pos);
    (Vector3 Now, Vector3 Bound, int Waited, bool Off)? PlatformState(int index);
    float? FloorAt(Vector3 pos);
    bool Solid(Vector3 pos);
    short Sample(int x, int z);
    int TileAttributes(int x, int z);
    int CeilingAt(int x, int z);
    int TileZone(int x, int z);
    uint ZoneLink(int fromZone, int toZone);
    IEnumerable<(string Id, int Kind, int X, int Z, float Bottom, bool Resting)> CrateObjects { get; }
    bool RestingCrate(BattleFighter crate);
    bool Perceived(int x, int z);

    uint NextRandom();
    void PlaceObjects();
    void PlayActorSound(BattleFighter fighter, string sound);
    string? PlayPose(BattleFighter fighter, int number, int blend, bool once = false);
    void Materialise(BattleFighter fighter, bool appear);
    bool Materialising(BattleFighter fighter);
    void ExecutePlan(BattleFighter caster, PlanEntry entry);
    List<(BattleFighter Who, int Limb)> GatherPlanTargets(ActionRecord record, BattleFighter enemy, BattleFighter target, int limb);
    BattleResolution ResolvePlanPreview(int action, BattleFighter caster, List<(BattleFighter Who, int Limb)> targets);
    FieldPlayer CreateMover(BattleFighter fighter);

    int GetFlag(int index);
    void SetFlag(int index, int value);

    bool WalkingContains(BattleFighter fighter);
    void WalkingAdd(BattleFighter fighter);
    bool WalkingRemove(BattleFighter fighter);
}

/// <summary>
/// Portable BATTLE.PRG enemy AI and movement controller: owns navigation grid, token holders, planner,
/// decision pass, behaviours, body command dispatch, leaps, flight, platform riding, and scripted walks.
/// </summary>
public sealed partial class EnemyController : BattlePlanner.IBehaviourHost
{
    private readonly IEnemyBattleHost _host;
    private readonly BattleNavGrid _nav = new();
    private readonly BattlePlanner _planner;
    private readonly List<BattleFighter> _holders = new();
    private bool _launched;
    private int _engagers;
    private int _rotating;
    private FinalFormBoss? _finalForm;

    public ActedMove? Acted { get; set; }
    public BattleNavGrid Nav => _nav;
    public BattlePlanner Planner => _planner;

    public EnemyController(IEnemyBattleHost host)
    {
        _host = host;
        _planner = new BattlePlanner(host.Content, host.NextRandom);
    }

    private int Sin(int angle) => _host.Content.Sin(angle);
    private int Cos(int angle) => _host.Content.Cos(angle);
    private int Angle(float dx, float dz) => _host.Content.Angle((int)dx, (int)dz);
    private int Toward(BattleFighter c, Vector3 point) => Angle((int)c.Body!.Position.X - (int)point.X, (int)c.Body.Position.Z - (int)point.Z) & 0xFFF;
    private (int X, int Y, int Z) Normalise(int dx, int dy, int dz) => _host.Content.Normalise(dx, dy, dz);
    private int Roll(int range) => (int)(_host.NextRandom() & (uint)(range - 1));
    public static (int X, int Z) TileOf(BattleFighter c) => ((int)MathF.Floor(c.Body!.Position.X / 128f), (int)MathF.Floor(c.Body.Position.Z / 128f));
    private static Vector3 Centre((int X, int Z) tile, float y) => new(tile.X * 128 + 64, y, tile.Z * 128 + 64);

    private BattleFighter? At(int index)
    {
        if (index is < 0 or >= 16) return null;
        foreach (var f in _host.Fighters()) if (f.Index == index) return f;
        foreach (var o in _host.Crates) if (o.Index == index) return o;
        return null;
    }

    public void AwakenFromJson(BattleFighter c, uint ai, System.Text.Json.Nodes.JsonObject stats, System.Text.Json.Nodes.JsonObject? definition)
    {
        (int X, int Z)? home = stats["home"] is System.Text.Json.Nodes.JsonArray h && h.Count == 2
            ? (h[0]?.GetValue<int>() ?? 0, h[1]?.GetValue<int>() ?? 0) : null;
        var profiles = stats["moves"] as System.Text.Json.Nodes.JsonArray;
        bool hasProfiles = profiles is { Count: 2 };
        var profileA = hasProfiles && profiles![0] is System.Text.Json.Nodes.JsonArray p0 && p0.Count >= 2 ? (p0[0]?.GetValue<int>() ?? 0, p0[1]?.GetValue<int>() ?? 0) : (0, 0);
        var profileB = hasProfiles && profiles![1] is System.Text.Json.Nodes.JsonArray p1 && p1.Count >= 2 ? (p1[0]?.GetValue<int>() ?? 0, p1[1]?.GetValue<int>() ?? 0) : (0, 0);
        Awaken(
            c, ai,
            definition?["girth"]?.GetValue<int>() ?? 63,
            definition?["height"]?.GetValue<int>() ?? 0,
            definition?["twists"]?.GetValue<bool>() ?? false,
            stats["behaviour"]?.GetValue<int>() ?? 0,
            stats["group"]?.GetValue<int>() ?? 0,
            stats["leader"]?.GetValue<int>() ?? 0,
            stats["home_radius"]?.GetValue<int>() ?? 0,
            stats["dormant"]?.GetValue<bool>() ?? false,
            stats["route"]?.GetValue<int>() ?? 0,
            stats["patrol_turns"]?.GetValue<int>() ?? 0,
            home, profileA, profileB, hasProfiles,
            stats["id"]?.GetValue<int>() ?? 0);
    }

    public void Awaken(
        BattleFighter c,
        uint ai,
        int girth,
        int headHeight,
        bool twists,
        int behaviour,
        int group,
        int leaderGroup,
        int homeRadius,
        bool dormant,
        int route,
        int patrolTurns,
        (int X, int Z)? home,
        (int A, int B) profileA,
        (int A, int B) profileB,
        bool hasProfiles,
        int characterId)
    {
        if (c.Cube || c.Index >= 16) return;
        var m = new Mind
        {
            Height = (int)c.Centre,
            Head = headHeight,
            Behaviour = (Behaviour)Math.Min(behaviour, (int)Behaviour.None),
            Group = group,
            LeaderGroup = leaderGroup,
            HomeRadius = homeRadius,
            Dormant = dormant ? 1 : 0,
            UsesSpots = (ai >> 12 & 1) != 0 && Array.Exists(_host.Spots, spot => (spot & 0x8000) != 0),
            Route = route & 3,
            Routes = c.Routes,
            PatrolTurns = _host.Content.PatrolTurns(patrolTurns),
            Twists = twists,
            Airborne = c.Gait == Gait.Fly && c.Altitude > 16,
        };
        if (home is { } h) m.Home = h;
        c.Faction = m.ConfigureFromAiWord(ai, c.Index, girth, profileA, profileB, hasProfiles, _host.Content);
        c.Mind = m;
        if (characterId is 172 or 173)
        {
            m.Behaviour = Behaviour.FinalForm;
            m.NeverRemembers = true;
            _finalForm = new FinalFormBoss(c, _host.Content.SwoopPath());
        }
        Relate(c);
        var fighters = _host.Fighters();
        foreach (var follower in fighters)
        {
            if (follower.Mind is not { Leader: 16 } f) continue;
            foreach (var leader in fighters) if (leader.Mind is { } l && l.Group == f.LeaderGroup) { f.Leader = leader.Index; break; }
        }
    }

    public void Relate(BattleFighter s) => _planner.Relate(s, _host.Fighters(), _host.Ashley);
    public int Bearing(BattleFighter c) => BattlePlanner.Bearing(c);
    public void Restore(BattleFighter c, int standing) => BattlePlanner.Restore(c, standing, _host.Fighters(), a => _planner.Convert(a, true));

    public void StepEnemies()
    {
        var ashley = _host.Ashley;
        if (ashley == null || ashley.Dead) return;
        _launched = false;
        _engagers = 0;
        _planner.TickClock();
        foreach (var c in _host.AllCombatants) c.Recovery = c.Recovery >= 36 ? c.Recovery - 35 : 0;
        _host.PlaceObjects();
        var fighters = _host.Fighters();
        var fighterList = new List<BattleFighter>(fighters);
        var actors = new List<BattleFighter>(fighters);
        foreach (var crate in _host.Crates) if (crate.Index < 16) actors.Add(crate);
        for (int i = 0; i < 16; i++)
        {
            _rotating = (_rotating + 1) & 15;
            if (actors.Exists(f => f.Index == _rotating && (f.Mind != null || f.Cube))) break;
        }
        foreach (var c in _host.AllCombatants)
            if (c.Mind != null && c != ashley && (c.Dead || !c.Hostile || !fighterList.Contains(c)))
            {
                ReleaseToken(c);
                BattlePlanner.Show(c, 0);
                BattlePlanner.Show(c, 0x40);
            }
        foreach (var c in fighters)
        {
            if (c.Mind is not { } m || c == ashley) continue;
            m.Cue = 0;
            if (m.IconTimer != 0) BattlePlanner.Show(c, --m.IconTimer == 0 ? 0 : m.Icon);
            if (m.VoiceLockout > 0) m.VoiceLockout--;
        }
        foreach (var c in fighters) if (Acts(c)) Tick(c, actors);
        foreach (var c in fighters) if (Acts(c)) Decide(c, fighterList);
        foreach (var c in fighters) if (Acts(c)) Drive(c);
    }

    private bool Acts(BattleFighter c) => c != _host.Ashley && c.Mind != null && c.Hostile && c.Drawn && !c.Dead && c.Hp > 0;

    private void Tick(BattleFighter c, List<BattleFighter> fighters)
    {
        var m = c.Mind!;
        var ashley = _host.Ashley!;
        m.Refreshed = false;
        if (c.Cooldown > 0) c.Cooldown--;
        StepToken(c);
        m.Skip = true;
        if (m.Held || c.Suspended || c.Has(BattleStatus.Paralysis) || c.Mover is { Busy: true } || c.HopState != 0 || m.Settling != 0 || m.Settled) return;
        if (m.Lost)
        {
            if (m.IconTimer != 0 && m.Icon == 6) { KeepChase(c); return; }
            m.Lost = false;
        }
        if (m.Pause != 0)
        {
            m.Pause--;
            Face(c);
            Perceive(c, ashley, fighters);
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
        if (m.LastCommand != m.Command) _planner.Voice(c, 1, 64);
        m.LastCommand = m.Command;
        m.Tile = tile;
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
            m.RingX[m.RingIndex] = (byte)(int)c.Body!.Position.X;
            m.RingZ[m.RingIndex] = (byte)(int)c.Body.Position.Z;
            m.RingFill |= 1 << m.RingIndex;
            m.RingIndex = (m.RingIndex + 1) & 7;
        }
        else m.RingFill = 0;
        if ((m.Detour >> 5 & 0x7F) != 0) m.Detour -= 1u << 5;
        Perceive(c, ashley, fighters);
        if (_rotating != 0 && fighters.Find(f => f.Index == _rotating && (f.Mind != null || f.Cube)) is { } other) Perceive(c, other, fighters);
        if (Recheck(c)) { KeepChase(c); m.Skip = true; return; }
        if (m.LeapHold != 0) m.LeapHold--;
        bool retreat = m.FleeRule switch
        {
            1 => c.Hp * 4 < c.MaxHp,
            2 => c.Hp * 2 < c.MaxHp,
            3 => m.FleeTimer != 0 || fighters.Exists(k => k.Index < 16 && (m.Relations[k.Index] & 0x20) != 0 && (m.Relations[k.Index] >> 6 & 3) == 3),
            _ => false,
        };
        m.Retreating = m.FleeRule != 0 && (retreat || m.Phase == 2);
        if (!m.Stuck && m.Memory != null)
        {
            if (m.MemoryTimer == 0 || --m.MemoryTimer == 0) m.Memory = null;
            else if (At(m.MemoryTarget) is not { } target || TileOf(target) != m.MemoryTargetTile) m.Memory = null;
        }
    }

    private static bool Same(byte[] ring) => ring[0] == ring[4] && ring[1] == ring[5] && ring[2] == ring[6] && ring[3] == ring[7];

    private void Perceive(BattleFighter self, BattleFighter other, List<BattleFighter> fighters) =>
        _planner.Perceive(self, other, fighters, _nav, f => f.Body!.Position, f => f.Origin, f => f.Body!.Facing, TileOf, _host.Perceived);

    private void Decide(BattleFighter c, List<BattleFighter> fighters)
    {
        var m = c.Mind!;
        var ashley = _host.Ashley!;
        if (m.Skip && !m.Refreshed) return;
        if (m.Skip)
        {
            m.Distances[0] = BattlePlanner.Distance(c.Body!.Position, m.Height, ashley.Body!.Position, ashley.Mind?.Height ?? -64);
            Launch(c);
            return;
        }
        m.FaceTarget = 16;
        m.FacePoint = null;
        m.Run = false;
        m.Descends = m.CrossesZones = m.Wary = m.Away = m.Nearer = m.Wades = m.Grounded = m.Closing = m.Beside = false;
        m.Aimed = null;
        m.Order = Order.Stand;
        if (!(Launch(c) || Unstick(c) || _planner.Behave(c, fighters, this))) Wander(c);
        if (m.Dormant == 1) m.Order = Order.Stand;
        else if (m.Dormant == 2) m.Dormant = 0;
    }

    private bool Launch(BattleFighter c)
    {
        foreach (var entry in c.Plans.ToArray()) if (TryLaunch(c, entry)) return true;
        if (c.Mind!.Fallback is not { } fallback) return false;
        foreach (var crate in _host.Breakables)
        {
            if (crate == null) continue;
            fallback.Target = crate;
            if (_host.RestingCrate(crate) && TryLaunch(c, fallback)) return true;
        }
        return false;
    }

    private void BuildFallback(BattleFighter c)
    {
        var m = c.Mind!;
        m.Fallback = null;
        if (!_host.CrateAttacks) return;
        uint longest = 0;
        for (int slot = 0; slot < Math.Min(6, c.Limbs.Count); slot++)
            for (int i = 0; i < 4; i++)
            {
                int action = c.Limbs[slot].Actions[i];
                if (action == 0 || !_planner.Usable(c, slot, action)) continue;
                var record = _host.Content.Action(action);
                if (record.CostKind is 1 or 3 || record.TargetKind != 14) continue;
                uint reach2 = _planner.Reach2(c, action);
                if (reach2 <= longest) continue;
                longest = reach2;
                m.Fallback = new PlanEntry { Action = action & 0xFF, Slot = slot, Index = i, Limb = -1, Weight = 128, Target = c };
            }
    }

    private bool Unguarded(BattleFighter c, BattleFighter crate)
    {
        var tile = TileOf(crate);
        foreach (var k in _host.Fighters())
        {
            var at = TileOf(k);
            if (BattlePlanner.Relation(c, k) == 3 && (at.X - tile.X) * (at.X - tile.X) + (at.Z - tile.Z) * (at.Z - tile.Z) < 3) return false;
        }
        return true;
    }

    private bool TryLaunch(BattleFighter c, PlanEntry e)
    {
        var m = c.Mind!;
        if (!Gate(c, e)) return false;
        AcquireToken(c);
        if (m.Token < 32) return false;
        m.Executing = e;
        _launched = true;
        m.Order = Order.Stand;
        _host.ExecutePlan(c, e);
        if (_planner.Cooled(c, e)) c.Cooldown = m.Converted ? 50 : _host.RoomCooldown;
        return true;
    }

    private bool Gate(BattleFighter c, PlanEntry e)
    {
        var m = c.Mind!;
        if (e.Weight == 0 || _planner.PlanClock < e.Horizon || !_planner.Ready(c, e) || e.Target.Dead || e.Target.Index >= 16) return false;
        if (!_host.CanLaunchAction) return false;
        var (reach2, margin, flags) = _planner.Measure(c, e);
        uint d = m.Distances[e.Target.Index], rel = m.Relations[e.Target.Index];
        if (e.Target.Cube && (d > 0x19000 || m.Converted || !Unguarded(c, e.Target))) return false;
        if (d > reach2) return false;
        if (margin > 0 && (flags & 2) != 0 && d < (uint)(margin * margin)) return false;
        if ((rel >> 31 & 1) == 0) return false;
        if ((flags & 4) == 0 && (rel & 4) == 0) return false;
        return (flags & 8) != 0 || (rel >> 27 & 1) == 0;
    }

    private bool AcquireToken(BattleFighter c) => BattlePlanner.AcquireToken(c, _holders, _host.TokenLimit, _launched);
    public void ReleaseToken(BattleFighter c) => BattlePlanner.ReleaseToken(c, _holders, _host.Fighters().Count);
    private void StepToken(BattleFighter c) => BattlePlanner.StepToken(c, _holders, _host.Fighters().Count, Remember);
    private bool MayEngage(BattleFighter c, PlanEntry e) => BattlePlanner.MayEngage(c, e, _holders, _host.TokenLimit, _engagers);

    private void Remember(BattleFighter c)
    {
        var m = c.Mind!;
        if (c.Plans.Count == 0 || m.NeverRemembers) return;
        m.Memory = m.Tile;
        m.MemoryTarget = c.Plans[0].Target.Index;
        m.MemoryTimer = 900;
        m.MemoryTargetTile = TileOf(c.Plans[0].Target);
    }

    private void Choose(BattleFighter c) => _planner.Choose(c, c.Body!.Position, _host.Spots, _nav);
    private bool Recheck(BattleFighter enemy) => _planner.Recheck(enemy, _host.Fighters(), _host.Ashley, Choose);

    public void Replan(ActedMove? acted)
    {
        var ashley = _host.Ashley;
        _planner.PlanClock = 0;
        var fighters = _host.Fighters();
        foreach (var c in fighters)
        {
            if (c.Mind is not { } mind || c == ashley) continue;
            mind.FaceLatch = false;
            mind.Pause = 0;
            if (acted?.Caster == c) mind.AfterRelease = 0;
            BuildFallback(c);
        }
        _planner.React(acted?.Caster, acted?.Action ?? 0, acted?.Target, acted?.TargetHp ?? 0, fighters, ashley,
            () => { if (_finalForm != null) _finalForm.Unhurt = false; });
        foreach (var enemy in fighters)
        {
            if (enemy == ashley || !enemy.Hostile || enemy.Hp == 0 || enemy.Mind == null) continue;
            _planner.PlanMoves(enemy, fighters, ashley, _host.GatherPlanTargets, _host.ResolvePlanPreview, Choose);
            if (_finalForm is { } boss) _host.SetFlag(FinalFormBoss.SwoopVariable, boss.OnPlanned(enemy, _host.GetFlag(FinalFormBoss.SwoopVariable)));
            if (enemy.Plans.Count == 0) enemy.Mind.State = 7;
            else Choose(enemy);
            if (enemy.Mind.Converted) BattlePlanner.Show(enemy, 0x80);
        }
        _planner.PlanClock = 0;
    }

    public void Ended()
    {
        var acted = Acted;
        Acted = null;
        if (acted?.Caster is { Mind: { Executing: { } entry } m } caster && caster != _host.Ashley)
        {
            m.UnstickFace = entry.Target.Index;
            Remember(caster);
            m.Executing = null;
        }
        Replan(acted);
        if (acted != null && acted.Caster != _host.Ashley) ReleaseToken(acted.Caster);
    }

    // BattlePlanner.IBehaviourHost implementation.
    BattleFighter? BattlePlanner.IBehaviourHost.Ashley => _host.Ashley;
    BattleFighter? BattlePlanner.IBehaviourHost.FighterAt(int index) => At(index);
    (int X, int Z) BattlePlanner.IBehaviourHost.TileOf(BattleFighter fighter) => TileOf(fighter);
    Vector3 BattlePlanner.IBehaviourHost.PositionOf(BattleFighter fighter) => fighter.Body!.Position;
    Vector3 BattlePlanner.IBehaviourHost.OriginOf(BattleFighter fighter) => fighter.Origin;
    int BattlePlanner.IBehaviourHost.FloorOf((int X, int Z) tile) => _nav.FloorOf(tile);
    bool BattlePlanner.IBehaviourHost.Chase(BattleFighter self, BattleFighter target, int stop, bool backsOff) => Chase(self, target, stop, backsOff);
    bool BattlePlanner.IBehaviourHost.HoldRange(BattleFighter self, BattleFighter target) => HoldRange(self, target);
    bool BattlePlanner.IBehaviourHost.Flee(BattleFighter self, bool run, IReadOnlyList<BattleFighter> fighters) => Flee(self, run, fighters);
    void BattlePlanner.IBehaviourHost.Wander(BattleFighter self) => Wander(self);
    void BattlePlanner.IBehaviourHost.WanderAround(BattleFighter self, (int X, int Z) home, int radius) => WanderAround(self, home, radius);
    void BattlePlanner.IBehaviourHost.GoTo(BattleFighter self, (int X, int Z) tile, int radius) => GoTo(self, tile, radius);
    void BattlePlanner.IBehaviourHost.Patrol(BattleFighter self) => Patrol(self);
    void BattlePlanner.IBehaviourHost.Face(BattleFighter self) => Face(self);
    bool BattlePlanner.IBehaviourHost.FinalForm(BattleFighter self) => FinalForm(self);
    bool BattlePlanner.IBehaviourHost.MayEngage(BattleFighter self, PlanEntry entry) => MayEngage(self, entry);
    void BattlePlanner.IBehaviourHost.AcquireToken(BattleFighter self) => AcquireToken(self);
    void BattlePlanner.IBehaviourHost.ReleaseToken(BattleFighter self) => ReleaseToken(self);
    void BattlePlanner.IBehaviourHost.CountEngager() => _engagers++;

    private bool Chase(BattleFighter c, BattleFighter t, int stop, bool backsOff)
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
        bool ok = m.StepChase(
            t == c, t.Index, c.Body!.Position, t.Body!.Position, backsOff,
            _host.WalkingContains(c), _nav, _host.Content,
            tile => TileFree(c, tile), Roll, () => Face(c),
            (icon, frames) => BattlePlanner.Flash(c, icon, frames));
        if (!ok) return false;
        m.SetMode(1);
        return true;
    }

    private void KeepChase(BattleFighter c)
    {
        var m = c.Mind!;
        if (m.Mode == 1 && At(m.ChaseTarget) is { } t) m.TargetHalf = ((int)t.Body!.Position.X >> 6, (int)t.Body.Position.Z >> 6);
    }

    private bool HoldRange(BattleFighter c, BattleFighter t)
    {
        var m = c.Mind!;
        if (t.Index >= 16) return false;
        m.Goal = TileOf(t);
        if (!m.StepTurnHold(t == c, t.Index, c.Body!.Facing, Toward(c, t.Body!.Position), Roll)) return false;
        m.SetMode(6);
        return true;
    }

    private static readonly (int X, int Z)[] Directions = { (0, -1), (-1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1), (1, 0), (1, -1) };

    private void Face(BattleFighter c)
    {
        var m = c.Mind!;
        if (Hover(c)) return;
        m.TurnRate = m.DefaultTurn;
        if (m.FaceTarget != 16 && At(m.FaceTarget) is { } t) { m.TurnTo = Toward(c, t.Body!.Position); m.Order = Order.Turn; m.Command = Body.Turn; return; }
        if (m.FacePoint is { } point) { m.TurnTo = Toward(c, point); m.BodyTurn = true; m.Order = Order.Turn; m.Command = Body.Turn; return; }
        int v = (short)(int)c.Body!.Facing + m.Twist, q = (v & 0xFFF) >> 10, dir = (v & 0x3FF) <= 512 ? 2 * q : ((q + 1) & 3) * 2;
        int best = int.MinValue, chosen = -1;
        for (int i = 0; i < 4; i++)
        {
            dir = (dir + 2 * i) & 7;
            int x = (m.Tile.X + Directions[dir].X) & 0xFF, z = (m.Tile.Z + Directions[dir].Z) & 0xFF;
            if (x >= _nav.Width || z >= _nav.Depth) continue;
            int floor = _nav.FloorOf((x, z));
            if (floor > best) { best = floor; chosen = dir; }
        }
        if (chosen < 0) { m.Order = Order.Stand; m.Command = Body.Stand; return; }
        m.TurnTo = chosen << 9;
        m.Order = Order.Turn;
        m.Command = Body.Turn;
    }

    private bool Flee(BattleFighter c, bool run, IReadOnlyList<BattleFighter> fighters)
    {
        var list = new List<(int, Vector3)>(fighters.Count);
        for (int i = 0; i < fighters.Count; i++) list.Add((fighters[i].Index, fighters[i].Body!.Position));
        return c.Mind!.StepFlee(run, c.Body!.Position, list, _host.Content.Angle);
    }

    private void GoTo(BattleFighter c, (int X, int Z) tile, int radius)
    {
        var m = c.Mind!;
        m.Goal = tile;
        m.SetMode(2);
        var centre = Centre(tile, _host.FloorAt(Centre(tile, 0)) ?? c.Body!.Position.Y);
        m.Order = Vector3.DistanceSquared(centre, c.Body!.Position) < radius * radius ? Order.Stand : Order.Path;
    }

    private void Wander(BattleFighter c) => WanderAround(c, c.Mind!.Home, c.Mind.HomeRadius);

    private void WanderAround(BattleFighter c, (int X, int Z) home, int radius) =>
        c.Mind!.StepWander(
            home, radius, _nav,
            d => Free(c, d, c.Mind.Airborne),
            t => Walkable(c, t),
            next => _host.FloorAt(Centre(next, c.Body!.Position.Y)) != null,
            Roll,
            () => Face(c));

    private void Patrol(BattleFighter c)
    {
        var m = c.Mind!;
        var routes = _host.Routes;
        int[] route = m.Route < routes.Length ? routes[m.Route] : Array.Empty<int>();
        if (m.StepPatrol(route, Roll)) Face(c);
    }

    private bool Unstick(BattleFighter c) =>
        c.Mind!.StepUnstick(
            blockedByFinalForm: _finalForm != null,
            currentFacing: c.Body!.Facing,
            facingTowardTile: tile => c.Body!.FacingToward(Centre(tile, c.Body!.Position.Y)),
            walkable: t => Walkable(c, t),
            roll: Roll);

    private void Gaze(BattleFighter c)
    {
        var m = c.Mind!;
        if (m.Cue != 0 && c.Body!.Position.Y < 3000) _host.PlayActorSound(c, $"c{c.Body.Character:X2}_{m.Cue}_p128");
    }

    private bool FinalForm(BattleFighter c)
    {
        var b = _finalForm!;
        var pos = c.Body!.Position;
        var player = _host.Ashley!.Body!.Position;
        int nextVar = b.Step(
            _host.GetFlag(FinalFormBoss.SwoopVariable),
            isActing: Acted?.Caster == c,
            due: c.Plans.Count != 0 && _planner.Ready(c, c.Plans[0]) && c.Plans[0].Horizon < _planner.PlanClock,
            swoopEndBlocked: _host.SwoopEndBlocked,
            selfPos: ((int)pos.X, (int)pos.Y, (int)pos.Z),
            playerPos: ((int)player.X, (int)player.Z),
            rules: _host.Content,
            nextRandom: _host.NextRandom,
            acquireToken: () => AcquireToken(c),
            releaseToken: () => ReleaseToken(c),
            facePlayer: () => Face(c),
            executeDive: action => _host.ExecutePlan(c, new PlanEntry { Action = action, Slot = 4, Index = 0, Target = _host.Ashley!, Limb = _host.Ashley!.Struck, Weight = 128 }));
        _host.SetFlag(FinalFormBoss.SwoopVariable, nextVar);
        return true;
    }
}
