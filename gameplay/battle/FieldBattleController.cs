// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.Imaging;
using Wol.Games.Vagrant.Field;
using Wol.Games.Vagrant.Installation;
using Wol.Games.Vagrant.Runtime;
using Phase = Wol.Games.Vagrant.Battle.BattlePhase;
using PlanEntry = Wol.Games.Vagrant.Battle.EnemyPlanEntry;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Portable real-time field battle and enemy-AI controller on the 30 Hz clock in map units,
/// driving <see cref="BattleSession"/>, <see cref="BattleResolver"/>, <see cref="BattleTargeting"/>,
/// <see cref="EnemyController"/>, and <see cref="BattleHudController"/> with zero Godot references.
/// </summary>
public class FieldBattleController<TActor> : IBattleHost, IEnemyBattleHost where TActor : class, IBattleActor
{
    public const int Draw = 9, Sheathe = 10, AttackLow = 72, Attack = 73, AttackHigh = 74, FlinchFront = 64, FlinchBack = 66, AshleyFlinchFront = 68, AshleyFlinchBack = 69, Death = 70;
    public const int Degenerate = BattleStatus.Degenerate, Psychodrain = BattleStatus.Psychodrain, Leadbones = BattleStatus.Leadbones,
        Slow = BattleStatus.Slow, Herakles = BattleStatus.Herakles, Enlighten = BattleStatus.Enlighten, Invigorate = BattleStatus.Invigorate,
        Quicken = BattleStatus.Quicken, Silence = BattleStatus.Silence, Regen = BattleStatus.Regen, Paralysis = BattleStatus.Paralysis,
        Poison = BattleStatus.Poison, Numbness = BattleStatus.Numbness, Curse = BattleStatus.Curse;

    public sealed class Combatant : BattleFighter
    {
        private TActor _actor = null!;
        public TActor Actor { get => _actor; set { _actor = value; Body = value; } }
        public bool Targetable => Hostile && !Dead && Hp > 0 && !Suspended && Actor.Visible;
        public JsonObject? Drops;
        public JsonArray? DropItems;
    }

    protected readonly IFieldBattleHost<TActor> _host;
    private readonly BattleSession _session = new();
    private readonly Random _random = new();
    private readonly BattleResolver _resolver;
    private readonly EnemyController _enemies;
    public readonly Dictionary<string, Combatant> Combatants = new();
    public Combatant? Ashley { get; private set; }
    public bool Drawn { get => _session.Drawn; private set => _session.Drawn = value; }
    private Phase _phase { get => _session.Phase; set => _session.Phase = value; }
    private int _frames { get => _session.Frames; set => _session.Frames = value; }
    protected readonly List<(Combatant Who, List<int> Parts)> _targets = new();
    private int _target, _part;
    private Combatant? _attacker;
    protected Combatant? _victim;
    private int _victimLimb;
    private bool _struck;

    private BattleResolution? _blow;
    private int _landAt;
    private FieldPlayer? _player;
    private Func<string, bool> _pressed = _ => false;
    private readonly List<(Vector3 At, int Value, int Age)> _popups = new();
    private const int PopupFrames = 32;

    public event Action<Combatant>? Defeated;
    public event Action<Combatant, int>? Felled;
    public bool GameOver => _session.GameOver;
    public bool Paused => _session.Paused;
    public Combatant? SphereTarget => Paused && _target < _targets.Count ? _targets[_target].Who : null;
    public bool Busy => _session.Busy;
    public event Action? AshleyActed;
    private int _stagger { get => _session.Stagger; set => _session.Stagger = value; }

    protected BattleHudController? _hud;
    public BattleHudController? Hud => _hud;

    private readonly List<Combatant> _objects = new();
    private readonly Combatant?[] _breakables = new Combatant?[4];
    private int[]? _spots;
    private int[][]? _routes;
    private BattleNavGrid _nav => _enemies.Nav;
    private int[] Spots => _spots ??= BattleNavGrid.ReadIntArray(_host.RoomDocument?["special_spots"] as JsonArray);
    private int[][] Routes => _routes ??= BattleNavGrid.ReadRoutes(_host.RoomDocument?["patrol_routes"] as JsonArray);

    public int[] ChainSlots { get; private set; } = new int[3];
    public int[] DefenseSlots { get; private set; } = new int[3];
    private int _chain;
    private bool _attempted;
    public int LastGrade { get; private set; } = -1;
    public int Grades { get; private set; }
    public int? AshleyStrikeFrame => _phase == Phase.Striking && _attacker == Ashley && _attacker != null ? _landAt - _frames : null;
    public int? AshleyDefenseFrame => _phase == Phase.Striking && _victim == Ashley && _victim != null && !_attempted ? _landAt - _frames : null;
    private int _lastButton = -1;
    private Combatant? _lastStruck;

    private readonly HashSet<Combatant> _walking = new();
    private int _artNumber = -1;
    private JsonObject? _spell;
    private Combatant? _spellTarget;
    private BattleResolution? _resolution;
    private int _spellAction;
    private bool _released;
    private bool _landing;
    private FieldEffect? _chant;
    private Action? _itemApply;
    private Action? _onSettled;
    private (Combatant Caster, JsonObject Spell, Combatant Target, BattleResolution Result, int Frames)? _enemyCast;
    public bool EnemyActing => _enemyCast != null || _enemyRelease != null;
    private FieldEffect? _enemyChant;
    private FieldEffect? _castEffect;
    private FieldEffect? _enemyEffect;
    private (Combatant Caster, BattleResolution Result)? _enemyRelease;
    private Action<Combatant, int>? _aimed;
    private JsonObject? _aimSpell;
    private int _aimAction;
    private TActor? _highlighted;
    private int _flash;
    private bool _rangeVisible;
    private int _emptySphere { get => _session.EmptySphere; set => _session.EmptySphere = value; }
    private Vector3 _rangeRadii;
    private int _rangeGrow;
    private readonly List<(int At, string Sound)> _cues = new();
    private bool _wasActing { get => _session.WasActing; set => _session.WasActing = value; }
    private int _hostileCount { get => _session.HostileCount; set => _session.HostileCount = value; }
    private bool _statusVisible = true;

    public FieldBattleController(IFieldBattleHost<TActor> host, BattleHudController? hud = null)
    {
        _host = host;
        _hud = hud;
        _resolver = new BattleResolver(host.Content, n => n <= 0 ? 0 : _random.Next(n))
        {
            OnLineOfFire = LineOfFire,
            OnKillCounted = () => _host.CountKill(),
            OnSetFlag = flag => _host.Flags[flag] = 1,
            OnGearNotice = (owner, piece) => owner is Combatant c ? Told(c, piece) : null,
        };
        _enemies = new EnemyController(this);
        Survey();
    }

    public void ShowHud(bool shown)
    {
        if (_hud != null) _hud.Visible = shown;
        _host.SetHudOverlayVisible(shown);
        _statusVisible = shown;
        ShowStatus();
    }

    public Combatant Enlist(TActor actor, JsonObject stats, bool hostile, bool marked, bool drawn, int[]? limbBones = null, int[]? limbParts = null, int stance = 2)
    {
        var charJson = _host.Content.Character($"character_{actor.Character:X2}")?.Definition;
        var combatant = new Combatant { Actor = actor };
        var (ai, shouldAwaken) = combatant.PopulateFromStats(stats, charJson, actor.Id, hostile, marked, drawn, limbBones, limbParts, stance, CharacterConversion.ModelScale);
        if (actor.Id != "slot:0")
        {
            combatant.Mover = new FieldPlayer(actor, _host.FloorAt, _host.Stairs) { Crowded = Crowded, Climbs = false, Animates = false, Turns = false, WalkSpeed = combatant.Gait == Gait.Walk ? combatant.Speed : 0 };
            if (_host.FloorAt(actor.Position) is { } under) combatant.Altitude = under - actor.Position.Y;
        }
        if (actor.Id == "slot:0" && actor.HasClip($"bt{combatant.Category:X}_1")) combatant.BattleSet = $"bt{combatant.Category:X}";
        combatant.Set = drawn ? combatant.BattleSet : "base";
        Combatants[actor.Id] = combatant;
        if (actor.Id == "slot:0") Ashley = combatant;
        if (shouldAwaken) Awaken(combatant, ai, stats);
        return combatant;
    }

    public void SetWeapon(string id, int mode)
    {
        if (!Combatants.TryGetValue(id, out var c)) return;
        bool drawn = mode == 2 ? !c.Drawn : mode == 1;
        c.Drawn = drawn;
        c.Actor.WeaponOut = null;
        c.Set = drawn ? c.BattleSet : "base";
        if (c == Ashley) Drawn = drawn;
        else if (!c.Dead) c.Hostile = drawn;
        if (c != Ashley && c.Side is 4 or 8) c.Side = drawn ? 4 : 8;
    }

    public void EquipWeapon(Combatant c, JsonObject blade, JsonObject grip, JsonArray? gems = null)
    {
        c.EquipWeapon(blade, grip, gems);
        if (c.Actor.HasClip($"bt{c.Category:X}_1")) c.BattleSet = $"bt{c.Category:X}";
        if (c.Drawn) c.Set = c.BattleSet;
    }

    public static void EquipArmour(Combatant c, int limb, JsonObject? record) => c.EquipArmour(limb, record);
    public bool Unseals(Combatant caster) => _resolver.Unseals(caster);
    public int HitPointPercent(string id) => Combatants.TryGetValue(id, out var c) && c.MaxHp > 0 ? (int)Math.Ceiling(c.Hp * 100.0 / c.MaxHp) : 0;

    public int HostileCount()
    {
        int count = 0;
        foreach (var c in Combatants.Values) if (c.Side == 4) count++;
        return count;
    }

    public void Step(FieldPlayer player, Func<string, bool> pressed)
    {
        _pressed = pressed;
        _player = player;
        _hud?.Step30Hz();
        _session.Step(pressed, this);
    }

    BattleFighter? IBattleHost.Ashley => Ashley;
    bool IBattleHost.AshleyAnimWaiting => Ashley?.Actor.Waiting != 0;
    bool IBattleHost.EnemyCastOrReleaseActive => _enemyCast != null || _enemyRelease != null;
    int IBattleHost.TargetableHostileCount
    {
        get
        {
            int hostile = 0;
            foreach (var c in Combatants.Values) if (c != Ashley && c.Targetable) hostile++;
            return hostile;
        }
    }
    void IBattleHost.StepNumbers() => StepNumbers();
    void IBattleHost.StepClocks(bool openingSphere) => Clocks(openingSphere);
    void IBattleHost.ShowRange(bool shown) => ShowRange(shown);
    void IBattleHost.BeginDrawOrSheathe(BattlePhase phase) => Begin(phase, _player!, phase == BattlePhase.Drawing ? Draw : Sheathe);
    void IBattleHost.OpenSphere() => OpenSphere(_player!);
    void IBattleHost.SetAshleyAnimationSet(string set) { if (_player != null) _player.Set = set; }
    void IBattleHost.StepSphere() => StepSphere(_player!);
    void IBattleHost.PulseHighlight() => PulseHighlight();
    void IBattleHost.StepStrike() => StepStrike();
    void IBattleHost.StepCast() => StepCast();
    void IBattleHost.EmbodyEnemies() { foreach (var c in Fighters()) if (c != Ashley && c.Mind != null && !c.Dead) Embody(c); }
    void IBattleHost.OnActionEnded() { _host.FrameStep = 2; Ended(); }
    void IBattleHost.Replan() => Replan(null);
    void IBattleHost.StepBalloons(bool sphereOpen) { if (!sphereOpen) StepBalloons(); else _hud?.Balloons(new(), _ => null); }
    void IBattleHost.StepEnemiesAndCast() { StepEnemies(); StepEnemyCast(); }
    void IBattleHost.StepEnemyRelease() => StepEnemyRelease();
    void IBattleHost.StepRange() => StepRange();
    void IBattleHost.ShowWeapons() => ShowWeapons();
    void IBattleHost.ShowStatus() => ShowStatus();
    void IBattleHost.StepActing() => StepActing();

    public void ShowWeapons()
    {
        foreach (var c in Combatants.Values)
        {
            bool shown = c.Actor.WeaponOut ?? (c == Ashley ? _session.AshleyWeaponVisible : c.Drawn && _host.Controlled);
            _host.SetWeaponVisible(c.Actor.Id, shown, shown);
        }
    }

    public void RemoveActor(string id)
    {
        if (!Combatants.Remove(id, out var removed)) return;
        ReleaseToken(removed);
        _walking.Remove(removed);
        removed.Plans.Clear();
        foreach (var other in Combatants.Values) other.Plans.RemoveAll(plan => plan.Target == removed);
        _targets.RemoveAll(target => target.Who == removed);
        _target = Math.Clamp(_target, 0, Math.Max(0, _targets.Count - 1));
        _host.ClearArmedModels(id);
        if (_enemyCast is { } cast && (cast.Caster == removed || cast.Target == removed))
        {
            _enemyCast = null;
            if (_enemyChant != null && !_enemyChant.Disposed) _enemyChant.Mode = 0;
            _enemyChant = null;
        }
        if (_enemyRelease is { } release && release.Caster == removed) { _enemyRelease = null; _enemyEffect = null; }
        if (Ashley == removed) Ashley = null;
    }

    public bool Crowded(IFieldActorBody mover, Vector3 next)
    {
        if (mover is not TActor actor || !Combatants.TryGetValue(actor.Id, out var moving) || moving.PassingThrough) return false;
        var others = new List<(BattleFighter, int, Vector3, bool)>(Combatants.Count);
        foreach (var other in Combatants.Values)
            others.Add((other, other.Index, other.Actor.Position, other.Actor.Visible));
        return BattleFighter.IsCrowded(moving, ReferenceEquals(actor, Ashley?.Actor), _host.Carrying, actor.Position, next, others);
    }

    private static string? Play(Combatant c, int number, int blend, bool once = false)
    {
        foreach (string set in c.Set != "base" ? new[] { c.Set, "base" } : new[] { "base" })
            if (c.Actor.Animate($"{set}_{number}", blend, once: once)) return set;
        return null;
    }

    private void Begin(Phase phase, FieldPlayer player, int animation)
    {
        player.Halt();
        _phase = phase;
        _frames = 45;
        Ashley!.Actor.Animate($"{Ashley.BattleSet}_{animation}", 5);
    }

    private static bool Reaches(Combatant attacker, Vector3 point)
    {
        var offset = point - Middle(attacker);
        float angle = attacker.Actor.Facing * MathF.Tau / 4096f;
        // Rotate by -angle around Y, then by tilt around X (matching Godot Basis(Vector3.Right, tilt) * (Basis(Vector3.Up, -angle) * offset)).
        float cy = MathF.Cos(-angle), sy = MathF.Sin(-angle);
        float rx = offset.X * cy + offset.Z * sy;
        float ry = offset.Y;
        float rz = -offset.X * sy + offset.Z * cy;
        float tilt = attacker.Tilt * 16 * MathF.Tau / 4096f;
        float cx = MathF.Cos(tilt), sx = MathF.Sin(tilt);
        float lx = rx;
        float ly = ry * cx - rz * sx;
        float lz = ry * sx + rz * cx;
        var r = attacker.AttackRange;
        return lx * lx / (r.X * r.X) + ly * ly / (r.Y * r.Y) + lz * lz / (r.Z * r.Z) < 1;
    }

    public static bool InSphere(Combatant attacker, Combatant target)
    {
        bool limbs = false;
        for (int limb = 0; limb < target.Limbs.Count; limb++)
        {
            if (target.Limbs[limb].MaxHp <= 0) continue;
            limbs = true;
            if (Reaches(attacker, Aim(target, limb))) return true;
        }
        return !limbs && Reaches(attacker, Aim(target, -1));
    }

    public BattleResolution Resolve(int action, Combatant? caster, List<(Combatant Who, int Limb)> targets, bool live)
    {
        var list = new List<(BattleFighter Who, int Limb)>(targets.Count);
        foreach (var (who, limb) in targets) list.Add((who, limb));
        return _resolver.Resolve(action, caster, Ashley, list, live);
    }

    public bool Pay(ActionRecord record, Combatant c, bool apply) => _resolver.Pay(record, c, apply);

    private Action<int, bool>? Told(Combatant owner, int piece)
    {
        if (owner != Ashley || _hud == null || (_host.Options & (piece == 240 ? 0x40u : 0x80u)) == 0) return null;
        int sprite = piece switch { 240 => 0, 241 => 1, 1 => 4, 4 => 6, 6 => 5, 2 or 3 or 5 => piece, _ => piece };
        return (index, raised) =>
        {
            var (pu, pv, pw, ph) = _host.Content.NoticeSprite(false, sprite);
            var (vu, vv, vw, vh) = _host.Content.NoticeSprite(true, index);
            var (r, g, b) = _host.Content.NoticeColour(raised);
            _hud.AddNotice(pu, pv, pw, ph, vu, vv, vw, vh, raised, r / 128f, g / 128f, b / 128f, 1f);
        };
    }

    private void Apply(BattleOutcome t, int action = -1, bool flinch = true, bool front = true) =>
        BattleSession.ApplyOutcome(t, _host.Content, Ashley, action, flinch, front,
            (c, dmg, fl, fr) => Strike((Combatant)c, dmg, fl, fr),
            (c, text) => Number((Combatant)c, text),
            c => _host.BreakCrate(((Combatant)c).Actor.Id),
            (stat, by) => _host.Grow(stat, by, fill: false));

    private static Vector3 Middle(Combatant c) => c.Actor.Position + new Vector3(0, c.Centre, 0);

    private List<(Combatant Who, int Limb)> Scan(ActionRecord record, Combatant caster, BattleShape shape) =>
        BattleTargeting.Scan(caster, shape, _host.Content.TargetKind(record.TargetKind), Combatants.Values,
            c => c.Actor.Visible, Middle, Aim);

    private List<(Combatant Who, int Limb)> Area(ActionRecord record, Combatant caster, Combatant target, int limb, List<(Combatant Who, int Limb)> candidates) =>
        BattleTargeting.Area(record, caster, target, limb, candidates, _host.Content.TargetKind(record.TargetKind), Combatants.Values,
            c => c.Actor.Visible, Middle, Aim, (c, p) => c.Actor.FacingToward(p));

    private List<(Combatant Who, int Limb)> Targets(ActionRecord record, Combatant caster, Combatant target, int limb) =>
        BattleTargeting.Targets(record, caster, target, limb, caster.Actor.Facing, _host.Content.TargetKind(record.TargetKind), Combatants.Values,
            c => c.Actor.Visible, Middle, Aim, (c, p) => c.Actor.FacingToward(p));

    private List<(Combatant Who, int Limb)> Reckoned(ActionRecord record, Combatant caster, Combatant target, int limb) =>
        BattleTargeting.Reckoned(record, caster, target, limb, Middle, Aim, (c, p) => c.Actor.FacingToward(p));

    private void LineOfFire(BattleResolution r, BattleOutcome entry) =>
        BattleTargeting.LineOfFire(r, entry, Combatants.Values,
            c => c.Actor.Visible, c => c.Actor.Position, Middle, Aim,
            _host.Crates, Crate, _host.PlatformPoints, _host.FloorAt);

    private List<(Combatant Who, int Limb)> Request(ActionRecord record, Combatant target, int limb) =>
        BattleTargeting.Request(target, limb, _host.Content.TargetKind(record.TargetKind).Limbs);

    private bool StepAbilities()
    {
        int lastGrade = LastGrade, grades = Grades;
        bool hold = BattleSession.StepAbilityWindow(
            _attacker, _victim, Ashley, _struck, _resolver.Landed, _blow,
            ChainSlots, DefenseSlots, _frames, ref _landAt, ref _chain, ref _lastButton, ref _attempted,
            ref lastGrade, ref grades, _pressed, () => _random.Next(8),
            margin => { var p = Ashley!.Actor.Position - new Vector3(0, Crown(Ashley), 0); _hud?.Cue(p, margin, Project); },
            (grade, icon) => _hud?.Timing(grade, icon),
            UseAbility,
            chain => _host.CountAbilityPoint(chain),
            c => _hud?.Chains(c));
        LastGrade = lastGrade;
        Grades = grades;
        return hold;
    }

    private void UseAbility(int id, bool chain)
    {
        int visual = BattleSession.ExecuteAbility(
            _host.Content, _resolver, id, chain, Ashley, _lastStruck, _attacker, _victimLimb,
            (actionId, caster, target, limb) => Resolve(actionId, (Combatant)caster, new List<(Combatant, int)> { ((Combatant)target, limb) }, live: true),
            (outcome, actionId, flinch) => Apply(outcome, actionId, flinch),
            links => _host.MaxChain = Math.Max(_host.MaxChain, links));
        if (visual > 0 && Ashley != null && _lastStruck != null)
            _host.PlayResident(visual, chain ? Ashley.Actor : _lastStruck.Actor, chain ? _lastStruck.Actor : Ashley.Actor);
    }

    public string Art(int id, FieldPlayer player)
    {
        var art = BattleSession.SpellDefinition(_host.Content, id);
        if (BattleSession.ValidateArt(Ashley, EnemyActing, Drawn, _phase, art) is { } err) return err;
        var aim = BattleSession.FindNearestArtTarget(
            Ashley!, Ashley!.Actor.Position,
            _host.Content.TargetKind(_host.Content.Action(id).TargetKind).Sides,
            Combatants.Values, c => c.Actor.Visible, c => InSphere(Ashley!, c), c => c.Actor.Position);
        if (aim is not { } target) return _host.RetailMessage(0);
        _resolver.Links = 0;
        _resolver.Exchanges = 1;
        _resolution = Resolve(id, Ashley, Request(_host.Content.Action(id), target.Who, target.Limb), live: true);
        player.Halt();
        _spell = art;
        _spellTarget = target.Who;
        _enemies.Acted = new ActedMove(Ashley!, id, target.Who);
        _victimLimb = target.Limb;
        _artNumber = (id - 184) % 4;
        _released = false;
        _host.Attacked();
        Ashley!.Actor.Facing = Ashley.Actor.FacingToward(target.Who.Actor.Position);
        _phase = Phase.Casting;
        HoldCamera(Ashley, target.Who, art!, () =>
        {
            if (Play(Ashley, 91, 8) == null) Play(Ashley, 93, 8);
            _frames = Math.Max(10, (int)Math.Ceiling((Ashley.Actor.CurrentAnimationLength > 0 ? Ashley.Actor.CurrentAnimationLength : 0.5) * 30));
            _host.Announce(25, art!["name"]?.GetValue<string>() ?? "");
        });
        return "";
    }

    public string Cast(int id, FieldPlayer player, Action? confirmed = null)
    {
        var spell = BattleSession.SpellDefinition(_host.Content, id);
        if (BattleSession.ValidateCast(Ashley, EnemyActing, _phase, spell) is { } err) return err;
        var record = _host.Content.Action(id);
        var found = Scan(record, Ashley!, BattleShape.Of(record.Range[0] == 255 ? Ashley!.WeaponRange : record.Range, Ashley!.Actor.Facing, Middle(Ashley)));
        if (found.Count == 0) return _host.RetailMessage(0);
        var candidates = BattleSession.GroupCandidates(found);
        player.Halt();
        if (!AimAt(candidates, spell, (target, limb) => { confirmed?.Invoke(); BeginCast(id, spell!, target, limb, found, player); }, spellAction: id)) return "Not now.";
        return "";
    }

    private void BeginCast(int id, JsonObject spell, Combatant target, int limb, List<(Combatant Who, int Limb)> found, FieldPlayer player)
    {
        if (Ashley == null) return;
        var record = _host.Content.Action(id);
        if (!Pay(record, Ashley, apply: false)) return;
        _resolver.Links = 0;
        _resolver.Exchanges = 1;
        _resolution = Resolve(id, Ashley, Area(record, Ashley, target, limb, found), live: true);
        _host.Acted(id);
        player.Halt();
        _spell = spell;
        _spellAction = id;
        _spellTarget = target;
        _enemies.Acted = new ActedMove(Ashley, id, target);
        _released = false;
        if (target != Ashley) Ashley.Actor.Facing = Ashley.Actor.FacingToward(target!.Actor.Position);
        _phase = Phase.Casting;
        HoldCamera(Ashley, target!, spell, () =>
        {
            if (Play(Ashley, 85, 6) == null) Play(Ashley, 87, 6);
            Chant(2);
            _host.Announce(23, spell["name"]?.GetValue<string>() ?? "");
        });
    }

    private void Chant(int mode)
    {
        _chant = _host.PlayResident(56, Ashley!.Actor, Ashley.Actor, mode: mode);
        _frames = _host.AnnounceFrames + 9;
    }

    private void EndChant()
    {
        if (_chant != null && !_chant.Disposed) _chant.Mode = 0;
        _chant = null;
    }

    private void HoldCamera(Combatant actor, Combatant target, JsonObject action, Action? start)
    {
        var (mid, view) = BattleSession.CameraHoldTarget(actor.Actor.Position, target.Actor.Position, action, GameplayCamera.LookHeight);
        _host.Gameplay.Act(mid, view);
        _onSettled = start;
        _frames = 1;
    }

    public void UseItem(JsonObject definition, Action apply)
    {
        if (Ashley == null || _phase != Phase.Free) { apply(); return; }
        _player?.Halt();
        _spell = definition;
        _spellAction = 0;
        _spellTarget = Ashley;
        _released = false;
        _artNumber = -1;
        _phase = Phase.Casting;
        HoldCamera(Ashley, Ashley, definition, () =>
        {
            _itemApply = apply;
            if (Play(Ashley, 85, 6) == null) Play(Ashley, 87, 6);
            Chant(1);
            if (definition["name"]?.GetValue<string>() is { } itemName) _host.Announce(27, itemName);
        });
    }

    private void StepCast()
    {
        if (_onSettled is { } start)
        {
            if (!_host.Gameplay.Settled) return;
            _onSettled = null;
            start();
            return;
        }
        bool playing = _castEffect != null && !_castEffect.Disposed && !_castEffect.Finished;
        _session.StepCastFrame(
            playing, Lands(_castEffect), Ashley!.Dead,
            ref _landing, ref _released,
            applyRelease: () => { if (_resolution != null) Release(_resolution); _resolution = null; },
            beginRelease: () =>
            {
                if (_artNumber >= 0)
                    Ashley!.Actor.Animate(BattleSession.ArtClipName(Ashley.Category, _artNumber, Aim(_spellTarget!, _victimLimb), Ashley.Actor.Position), 4, once: true);
                else
                {
                    EndChant();
                    if (_itemApply is { } apply) { _itemApply = null; apply(); _frames = 1; return false; }
                    if (Play(Ashley!, 88, 4) == null) Play(Ashley!, 89, 4);
                }
                _frames = Math.Max(10, (int)Math.Ceiling((Ashley!.Actor.CurrentAnimationLength > 0 ? Ashley.Actor.CurrentAnimationLength : 0.5) * 30));
                _castEffect = _host.PlayEffect(_spell?["visual"]?.GetValue<int>() ?? 0, Ashley!.Actor, _spellTarget!.Actor);
                return true;
            },
            finishCast: () =>
            {
                if (_artNumber < 0 && _spellAction > 0 && _host.Mastered.Add(_spellAction)) _host.Announce(30, _spell?["name"]?.GetValue<string>() ?? "");
                _artNumber = -1;
                _spellAction = 0;
                Play(Ashley!, 1, 6);
            });
    }

    private void Release(BattleResolution r) => BattleSession.ApplyRelease(r, Ashley, (outcome, action) => Apply(outcome, action));

    private (int Points, int Chance) SpellReadout(int action, Combatant target, int limb) =>
        BattleSession.SpellReadout(Resolve(action, Ashley, Request(_host.Content.Action(action), target, limb), live: false), target.Hp);

    public int TrapDamage(Combatant target, ActionEffect effect, int level, int limb, bool vary)
    {
        _resolver.TrapLevel = level;
        return _resolver.Trapped(effect, target, limb, vary, cap: true);
    }

    public void Trap(int action, int visual, int level)
    {
        if (Ashley is not { } ashley || ashley.Dead) return;
        _host.PlayEffect(visual, ashley.Actor, ashley.Actor);
        _resolver.TrapLevel = level;
        Release(Resolve(action, null, new List<(Combatant, int)> { (ashley, ashley.Struck) }, live: true));
        ShowStatus();
    }

    public BattleOutcome? UseAction(int action)
    {
        if (Ashley is not { } ashley) return null;
        var result = Resolve(action, ashley, new List<(Combatant, int)> { (ashley, ashley.Struck) }, live: true);
        Release(result);
        ShowStatus();
        return result.Targets[0];
    }

    public bool Strike(Combatant target, int damage, bool flinch = true, bool front = true)
    {
        target.Hp = Math.Max(0, target.Hp - damage);
        if (!target.Cube) Number(target, Math.Min(999, damage).ToString());
        if (target.Dead || target.Hp == 0) return true;
        int flinched = target == Ashley ? (front ? AshleyFlinchFront : AshleyFlinchBack) : front ? FlinchFront : FlinchBack;
        if (flinch && Play(target, flinched, 2) is { } set) target.Actor.Queue($"{set}_1", 6);
        return false;
    }

    private void Die(Combatant c)
    {
        c.Dead = true;
        c.Side |= 0x8000;
        Play(c, Death, 4, once: true);
        if (c == Ashley) { _phase = Phase.Dying; _frames = 90; return; }
        if (c.FelledBy >= 0) Felled?.Invoke(c, c.FelledBy);
        Defeated?.Invoke(c);
    }

    public static int StatusBit(int effect) => BattleStatus.Bit(effect);
    public static int Relation(Combatant from, Combatant to) => BattlePlanner.Relation(from, to);

    private List<Combatant> Fighters(bool includeHidden = false)
    {
        var fighters = new List<Combatant>();
        if (Ashley != null && !Ashley.Dead) fighters.Add(Ashley);
        foreach (var c in Combatants.Values) if (c != Ashley && !c.Dead && !c.Cube && (includeHidden || c.Actor.Visible || c.HopState != 0 && (c.Actor.Flags & 1) != 0)) fighters.Add(c);
        return fighters;
    }

    private List<(BattleFighter Who, int Limb)> GatherPlanTargets(ActionRecord record, BattleFighter enemy, BattleFighter target, int limb)
    {
        var list = BattlePlanner.Targeting(record).Kind == 3
            ? Reckoned(record, (Combatant)enemy, (Combatant)target, limb)
            : Request(record, (Combatant)target, limb);
        return list.ConvertAll(item => ((BattleFighter)item.Who, item.Limb));
    }

    private BattleResolution ResolvePlanPreview(int action, BattleFighter caster, List<(BattleFighter Who, int Limb)> targets) =>
        Resolve(action, (Combatant)caster, targets.ConvertAll(item => ((Combatant)item.Who, item.Limb)), live: false);

    private void Replan(ActedMove? acted) => _enemies.Replan(acted);

    private bool EnemySpell(Combatant enemy, int action, Combatant target, BattleResolution result)
    {
        if (action is < 54 or > 183) return false;
        var spell = BattleSession.SpellDefinition(_host.Content, action);
        if (spell == null || spell.Count == 0) return false;
        enemy.Actor.Facing = enemy.Actor.FacingToward(target.Actor.Position);
        if (Play(enemy, 85, 6) == null) Play(enemy, 87, 6);
        _enemyCast = (enemy, spell, target, result, _host.AnnounceFrames + 9);
        _enemyChant = _host.PlayResident(56, enemy.Actor, enemy.Actor, mode: action <= 140 ? 2 : 3);
        HoldCamera(enemy, target, spell, null);
        _host.Announce(action <= 140 ? 23 : 24, spell["name"]?.GetValue<string>() ?? "");
        return true;
    }

    public void HideHudFor(FieldEffect? effect)
    {
        if (effect == null) return;
        _castEffect = effect;
        StepActing();
    }

    private void StepActing()
    {
        bool casting = _phase == Phase.Casting && _artNumber < 0 && (_spellAction > 0 || _onSettled != null || _itemApply != null) || _enemyCast != null;
        bool playing = _castEffect != null && !_castEffect.Disposed && !_castEffect.Finished;
        if (!casting && !playing) _castEffect = null;
        if (!casting && !playing && _phase != Phase.Casting) _host.Gameplay.EndAction();
        if (_hud != null) _hud.Acting = casting || playing;
    }

    private void StepEnemyCast()
    {
        if (_enemyCast is not { } cast) return;
        if (cast.Frames > 1) { _enemyCast = cast with { Frames = cast.Frames - 1 }; return; }
        _enemyCast = null;
        if (_enemyChant != null && !_enemyChant.Disposed) _enemyChant.Mode = 0;
        _enemyChant = null;
        if (cast.Caster.Dead || cast.Target.Dead || Ashley == null || Ashley.Dead) return;
        if (Play(cast.Caster, 88, 4) == null) Play(cast.Caster, 89, 4);
        cast.Caster.Actor.Queue($"{cast.Caster.Set}_1", 6);
        var target = cast.Target;
        _castEffect = _enemyEffect = _host.PlayEffect(cast.Spell["visual"]?.GetValue<int>() ?? 0, cast.Caster.Actor, target.Actor);
        _enemyRelease = (cast.Caster, cast.Result);
    }

    private static bool Lands(FieldEffect? effect) => effect == null || effect.Disposed || effect.Finished || effect.Struck;

    private void StepEnemyRelease()
    {
        if (_enemyRelease is not { } release) return;
        if (!Lands(_enemyEffect)) return;
        _enemyRelease = null;
        _enemyEffect = null;
        if (release.Caster.Dead) return;
        Release(release.Result);
    }

    public void Assign(IEnumerable<int> learned, int[]? chain = null, int[]? defense = null)
    {
        if (chain != null) ChainSlots = chain;
        if (defense != null) DefenseSlots = defense;
        BattleSession.AssignAbilities(learned, ChainSlots, DefenseSlots);
    }

    private static Vector3 Aim(Combatant c, int limb) =>
        limb >= 0 && limb < c.Limbs.Count && c.Limbs[limb].Bone >= 0 ? c.Actor.BonePosition(c.Limbs[limb].Bone) : c.Actor.Position + new Vector3(0, -150, 0);

    private void OpenSphere(FieldPlayer player)
    {
        PlaceObjects();
        var crates = new List<(Combatant, Vector3)>();
        foreach (var crate in _host.Crates)
            if (_objects.Find(o => o.Actor.Id == crate.Id) is { } cube)
                crates.Add((cube, new Vector3(crate.X * 128 + 64, crate.Bottom - 64, crate.Z * 128 + 64)));
        BattleSession.GatherAttackSphereTargets(
            Ashley!, _host.Content.TargetKind(_host.Content.Action(1).TargetKind).Sides,
            Combatants.Values, c => c.Actor.Visible, Aim,
            p => Reaches(Ashley!, p), c => InSphere(Ashley!, c), crates, _targets);
        if (_targets.Count == 0) { _host.Message(_host.RetailMessage(0), header: 1, lines: 4); ShowRange(true); _emptySphere = 30; return; }
        player.Halt();
        Ashley!.Actor.Animate($"{Ashley.BattleSet}_1", 4);
        _target = 0;
        _part = 0;
        _phase = Phase.Sphere;
        _host.SetActorsFrozen(true);
        _host.DimRoom(true);
        ShowRange(true);
        ShowTarget();
    }

    public bool AimAt(List<(Combatant Who, List<int> Parts)> candidates, JsonObject? spell, Action<Combatant, int> confirm, JsonObject? action = null, int spellAction = 0)
    {
        if (candidates.Count == 0 || Ashley == null || _phase != Phase.Free) return false;
        _targets.Clear();
        _targets.AddRange(candidates);
        _aimed = confirm;
        _aimSpell = spell;
        _aimAction = spellAction;
        _target = 0;
        _part = 0;
        _phase = Phase.Sphere;
        _host.SetActorsFrozen(true);
        _host.DimRoom(true);
        ShowRange(true, BattleSession.RangeRadii(action ?? spell));
        ShowTarget();
        return true;
    }

    private void StepSphere(FieldPlayer player)
    {
        if (_pressed("ps_cross")) { _aimed = null; CloseSphere(); return; }
        if (BattleSession.StepSphereNavigation(_pressed, _targets.Count, i => _targets[i].Parts.Count, ref _target, ref _part))
            ShowTarget();
        if (!_pressed("ps_circle")) return;
        var (who, chosen) = _targets[_target];
        int limb = chosen[Math.Min(_part, chosen.Count - 1)];
        if (_aimed is { } act)
        {
            _aimed = null;
            CloseSphere();
            act(who, limb);
            return;
        }
        CloseSphere();
        _enemies.Acted = new ActedMove(Ashley!, 1, who);
        _resolver.Links = 0;
        _resolver.Exchanges = 1;
        _blow = Resolve(1, Ashley!, Request(_host.Content.Action(1), who, limb), live: true);
        Strike(Ashley!, who, limb);
    }

    public static int PartNameIndex(Combatant who, int limb) => who.PartNameIndex(limb);

    protected void ShowTarget()
    {
        if (!_host.HasAsset("battle_text") || Ashley == null) return;
        var (who, parts) = _targets[_target];
        int limb = parts[_part];
        int? aimAffinity = _aimed != null ? BattleSession.SpellAffinity(_aimSpell) : null;
        (int, int)? aimReadout = _aimed != null && _aimSpell != null ? SpellReadout(_aimAction, who, limb) : null;
        (int, int)? atkPreview = null;
        if (_aimed == null && !who.Cube)
        {
            var preview = Resolve(1, Ashley, Request(_host.Content.Action(1), who, limb), live: false).Targets[0];
            atkPreview = (preview.Hp, preview.Chance);
        }
        var allTargets = _targets.ConvertAll(t => ((BattleFighter)t.Who, t.Parts));
        var readout = BattleSession.BuildTargetReadout(
            _host.Content, Ashley, who, parts, _part, allTargets,
            _aimed != null, _aimAction, aimAffinity, aimReadout, atkPreview,
            f => LeftOf((Combatant)f));
        if (readout == null) return;
        _host.SystemBox.Open(4, 0);
        _host.SystemBox.Text = readout.SystemBoxText;
        _hud?.Targets(readout.RightParts, readout.RightChosen, readout.LeftParts, readout.LeftChosen);
        _hud?.AimedAt(Aim(who, readout.AimLimb), Project);
        Highlight(who, readout.HighlightLimb);
        if (readout.ClearFlash) _flash = 0;
    }

    private Combatant? Crate(string id)
    {
        PlaceObjects();
        return _objects.Find(o => o.Actor.Id == id);
    }

    private bool LeftOf(Combatant c)
    {
        if (Ashley == null) return false;
        var targetPos = c.Cube ? Aim(c, -1) : c.Actor.Position;
        var tp = Project(targetPos);
        var ap = Project(Ashley.Actor.Position);
        return tp is { } t && ap is { } a && t.X < a.X;
    }

    private void Highlight(Combatant? who, int limb)
    {
        if (who is { Cube: true })
        {
            if (_highlighted != null) _host.Presentation?.SetActorPartHighlight(_highlighted.Id, null, 0);
            _highlighted = null;
            _host.LightCrate(who.Actor.Id, 1);
            return;
        }
        _host.LightCrate(null, 0);
        if (_highlighted != null && _highlighted != who?.Actor) _host.Presentation?.SetActorPartHighlight(_highlighted.Id, null, 0);
        if (who != null && _highlighted == null) _flash = 24;
        _highlighted = who?.Actor;
        if (who == null) return;
        var limbs = BattleNavGrid.ReadIntArray(_host.Content.Character($"character_{who.Actor.Character:X2}")?.Definition["bone_limbs"] as JsonArray);
        _host.Presentation?.SetActorPartHighlight(who.Actor.Id, limbs, limb + 1);
    }

    private void PulseHighlight()
    {
        float pulse = 0.6f + 0.4f * MathF.Sin(_session.TickCount * MathF.Tau / 16);
        if (_phase == Phase.Sphere && _target < _targets.Count && _targets[_target].Who is { Cube: true } crate) _host.LightCrate(crate.Actor.Id, pulse);
        if (_highlighted == null) return;
        if (_flash > 0) _flash--;
        float flash = _flash / 24f;
        if (Ashley != null) _host.GlowAshley(flash);
        _host.Presentation?.PulseActorPartHighlight(_highlighted.Id, pulse, flash);
    }

    public void CoverHud(bool covered, bool window = false, bool banner = false)
    {
        if (_hud == null) return;
        _hud.Covered = covered && !window;
        _hud.FigureHidden = covered && window;
        _hud.BannerHidden = covered && window && !banner;
    }

    public void EndSphere()
    {
        if (_phase == Phase.Sphere) CloseSphere();
    }

    private void CloseSphere()
    {
        _host.SetActorsFrozen(false);
        _host.DimRoom(false);
        ShowRange(false);
        _host.SystemBox.Text = "";
        _hud?.Targets(null, 0);
        _hud?.AimedAt(null, null);
        Highlight(null, 0);
        if (Ashley != null) _host.GlowAshley(0);
        _phase = Phase.Free;
    }

    private void ShowRange(bool shown, Vector3? radii = null)
    {
        if (!shown || Ashley == null) { _rangeVisible = false; _host.Presentation?.HideRangeEllipsoid("battle_range"); return; }
        if (!_rangeVisible) _rangeGrow = 15;
        _rangeVisible = true;
        _rangeRadii = radii ?? Ashley.AttackRange;
        BuildRange();
    }

    private void StepRange()
    {
        if (!_rangeVisible || _rangeGrow == 0) return;
        _rangeGrow--;
        BuildRange();
    }

    private void BuildRange()
    {
        if (Ashley == null) return;
        var r = _rangeRadii * MathF.Cos(_rangeGrow * 64 * MathF.Tau / 4096);
        _host.Presentation?.ShowRangeEllipsoid("battle_range", _host.RetailSpaceMatrix, Ashley.Actor.Position + new Vector3(0, -90, 0), Ashley.Actor.Facing * MathF.Tau / 4096f, r, new Rgba32(0x30, 0x98, 0x38, 0xFF));
    }

    private void Strike(Combatant attacker, Combatant target, int limb)
    {
        if (attacker == Ashley && target.Hostile) _host.Attacked();
        _attacker = attacker;
        _victim = target;
        _victimLimb = limb;
        _struck = false;
        _attempted = false;
        if (_chain == 0) _lastButton = -1;
        attacker.Actor.Facing = attacker.Actor.FacingToward(target.Actor.Position);
        int animation = BattleSession.StrikePitchAnimation(Aim(target, limb), attacker.Actor.Position, AttackLow, Attack, AttackHigh);
        string? set = Play(attacker, animation, 6, once: true);
        if (set == null) { animation = Attack; set = Play(attacker, Attack, 6, once: true); }
        const int Ticks = EventConversion.TicksPerFrame;
        double animLen = attacker.Actor.CurrentAnimationLength > 0 ? attacker.Actor.CurrentAnimationLength : 1.0;
        _frames = Math.Max(2, (int)Math.Ceiling(animLen * EventConversion.FramesPerSecond * Ticks));
        var events = (_host.Content.Character($"character_{attacker.Actor.Character:X2}")?.Definition["events"] as JsonObject)?[$"{set}_{animation}"] as JsonArray;
        _landAt = BattleSession.ParseStrikeCues(events, _frames, Ticks, attacker, _host.SwingSounds, _cues);
        _phase = Phase.Striking;
    }

    private void StepStrike() =>
        _session.StepStrikeFrame(
            _attacker != null && _victim != null,
            _cues, ref _struck, _landAt,
            sound => _host.PlayActorSound(_attacker!.Actor, sound),
            () => Land(_attacker!, _victim!),
            StepAbilities,
            () =>
            {
                _chain = 0;
                _lastButton = -1;
                if (_attacker == Ashley) AshleyActed?.Invoke();
                Play(_attacker!, 1, 6);
                _attacker = _victim = null;
            });

    private void Land(Combatant attacker, Combatant target)
    {
        var blow = _blow;
        _blow = null;
        BattleSession.LandBlow(
            blow, _resolver, attacker, Ashley,
            c => ((Combatant)c).Actor.Position,
            c => ((Combatant)c).Actor.Facing,
            (id, a, t, bone) => _host.PlayResident(id, ((Combatant)a).Actor, ((Combatant)t).Actor, bone),
            c => _host.BreakCrate(((Combatant)c).Actor.Id),
            (c, text) => Number((Combatant)c, text),
            (outcome, actionId, front) => Apply(outcome, actionId, front: front),
            c => _lastStruck = (Combatant)c,
            () => { _player?.Halt(); _stagger = 15; });
    }

    private void StepBalloons()
    {
        if (_hud == null) return;
        var shown = new List<(Vector3 Head, int Kind, int Side)>();
        if (Ashley == null || _host.Presentation == null) { _hud.Balloons(shown, Project); return; }
        var ashleyHead = Ashley.Actor.Position - new Vector3(0, Crown(Ashley), 0);
        float? hers = Project(ashleyHead)?.X;
        foreach (var enemy in Combatants.Values)
        {
            if (enemy.Dead || enemy == Ashley || enemy.Mind == null || enemy.Index is < 1 or > 15) continue;
            int icon = enemy.Mind.Shown, kind = (icon & 0x80) == 0 ? icon : (icon & 7) is >= 1 and <= 4 ? icon & 7 : 5;
            if (kind is < 1 or > 7) continue;
            var head = enemy.Actor.Position - new Vector3(0, Crown(enemy), 0);
            if (Project(head) is { } mine && hers is { } h)
            {
                float apart = (mine.X - h) / Math.Max(1f, _host.ViewportHeight / _host.VisibleLines);
                if (apart > 32) enemy.BalloonSide = 0;
                if (apart < -32) enemy.BalloonSide = 1;
            }
            shown.Add((head, kind, enemy.BalloonSide));
        }
        _hud.Balloons(shown, Project);
    }

    private int Crown(Combatant c) => _host.Content.Character($"character_{c.Actor.Character:X2}")?.Definition["crown"]?.GetValue<int>() ?? 0;

    private Vector2? Project(Vector3 point) =>
        _host.Presentation?.UnprojectPosition(Vector3.Transform(point, _host.RetailSpaceMatrix));

    public void Number(Combatant? target, string text, Vector3? position = null)
    {
        var at = position ?? target!.Actor.Position + new Vector3(0, -150, 0);
        if (int.TryParse(text, out int value) && value >= 0)
        {
            _popups.Add((at, value, 0));
            return;
        }
        var gp = Vector3.Transform(at, _host.RetailSpaceMatrix);
        var colour = target == Ashley ? new Rgba32(255, 128, 128, 255) : new Rgba32(255, 255, 255, 255);
        _host.Presentation?.ShowFloatingText(text, gp, colour, 40, pixelSize: 0.005f, fontSize: 48, risePerFrame: 0.01f);
    }

    public void StepNumbers()
    {
        for (int i = _popups.Count - 1; i >= 0; i--)
        {
            var (at, value, age) = _popups[i];
            if (++age >= PopupFrames) _popups.RemoveAt(i);
            else _popups[i] = (at, value, age);
        }
        _hud?.Numbers(_popups, Project);
        _hud?.StepLabels();
        _host.Presentation?.StepFloatingTexts();
    }

    private void Clocks(bool opening)
    {
        bool acting = _phase is Phase.Striking or Phase.Casting || EnemyActing || _castEffect != null && !_castEffect.Disposed && !_castEffect.Finished;
        int actClock = _host.ActClock, battleClock = _host.BattleClock, mending = _host.Mending;
        _session.StepClocks(
            opening, acting, _host.FrameStep,
            ref actClock, ref battleClock, ref mending,
            Ashley, Combatants.Values, _host.Content, _resolver.Random, _resolver.Bell,
            (c, harm) => Number((Combatant)c, harm.ToString()),
            c => Die((Combatant)c));
        (_host.ActClock, _host.BattleClock, _host.Mending) = (actClock, battleClock, mending);
    }

    private void ShowStatus()
    {
        if (Ashley == null) return;
        _hud?.Set(Ashley.Hp, Ashley.MaxHp, Ashley.Mp, Ashley.MaxMp, Ashley.Risk, Drawn, Ashley.Limbs.ConvertAll(limb => (limb.Hp, limb.MaxHp)));
        _hud?.ShowStatuses(Ashley.Status);
        string text = _hud == null ? $"HP {Ashley.Hp}/{Ashley.MaxHp}   MP {Ashley.Mp}/{Ashley.MaxMp}   RISK {Ashley.Risk}" + (Drawn ? "   BATTLE" : "") : "";
        if (GameOver) text += "   GAME OVER";
        _host.SetStatusText(text, _statusVisible);
    }

    public void Clear()
    {
        _host.Presentation?.ClearFloatingTexts();
        _host.Presentation?.HideRangeEllipsoid("battle_range");
        _rangeVisible = false;
        _popups.Clear();
        _hud?.Numbers(_popups, Project);
        _hud?.Clear();
        _host.OnBattleClear();
    }

    // --- Enemy AI bridge (previously FieldEnemies.cs) ---
    private void Survey()
    {
        var (width, depth) = _host.Tiles;
        _nav.SurveyFromJson(_host.RoomDocument, width, depth, (x, z) => _host.TileAttributes(x, z), (x, z) => _host.TileFloor(x, z), (x, z) => _host.Sample(x, z), _host.TrapsCleared);
        _enemies.ResetClaimed();
    }

    private void Awaken(Combatant c, uint ai, JsonObject stats) =>
        _enemies.AwakenFromJson(c, ai, stats, _host.Content.Character($"character_{c.Actor.Character:X2}")?.Definition);

    public int Bearing(Combatant c) => _enemies.Bearing(c);
    public void Restore(Combatant c, int standing) => _enemies.Restore(c, standing);
    public void MarkTrap(int x, int z) { if (!_nav.IsSurveyed) Survey(); _nav.MarkTrap(x, z); }
    public bool Marked((int X, int Z) tile, int mark) { if (!_nav.IsSurveyed) Survey(); return _nav.IsMarked(tile, mark); }
    public bool ScriptedWalk(string id, int x, int z) => _enemies.ScriptedWalk(id, x, z);
    public bool Scripted(string id) => _enemies.Scripted(id);
    public void StepScripted() => _enemies.StepScripted();
    public int FloorOf((int X, int Z) t) => _nav.FloorOf(t);
    public bool Walled((int X, int Z) t, int d) => _nav.Walled(t, d);
    public static int Toward(int dx, int dz) => BattleNavGrid.Toward(dx, dz);
    public static (int X, int Z) TileOf(Combatant c) => EnemyController.TileOf(c);
    public int JumpFloor(int x, int z) => _enemies.JumpFloor(x, z);
    public static int Pose(Combatant c) => EnemyController.Pose(c);
    public void Issue(Combatant c, int code) => _enemies.Issue(c, code);
    public void Post(Combatant c) => _enemies.Post(c);
    public void Embody(Combatant c) => _enemies.Embody(c);
    private void ReleaseToken(Combatant c) => _enemies.ReleaseToken(c);
    private void StepEnemies() => _enemies.StepEnemies();
    private void Ended() => _enemies.Ended();

    private void PlaceObjects()
    {
        var present = new Dictionary<string, (int Kind, int X, int Z, float Bottom)>();
        foreach (var (id, kind, x, z, bottom, _) in _host.CrateObjects) present[id] = (kind, x, z, bottom);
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
                var actor = _host.CreateCrateActor(id);
                if (actor == null) continue;
                crate = new Combatant
                {
                    Actor = actor,
                    Name = _host.Content.Data("battle_text")?["cube"]?.GetValue<string>() ?? "", Hp = 1, MaxHp = 1, Cube = true, CubeKind = kind,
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
        var list = new List<(int X, int Z, bool Resting)>();
        foreach (var (_, _, x, z, _, resting) in _host.CrateObjects) list.Add((x, z, resting));
        _nav.CountCrates(list);
    }

    FieldContent IEnemyBattleHost.Content => _host.Content;
    BattleFighter? IEnemyBattleHost.Ashley => Ashley;
    IReadOnlyList<BattleFighter> IEnemyBattleHost.Fighters(bool includeHidden) => Fighters(includeHidden);
    IEnumerable<BattleFighter> IEnemyBattleHost.AllCombatants => Combatants.Values;
    IReadOnlyList<BattleFighter> IEnemyBattleHost.Crates => _objects;
    BattleFighter?[] IEnemyBattleHost.Breakables => _breakables;
    BattleFighter? IEnemyBattleHost.CombatantById(string id) => Combatants.TryGetValue(id, out var c) ? c : null;
    bool IEnemyBattleHost.CanLaunchAction => _phase == Phase.Free && _enemyCast == null && _enemyRelease == null && Ashley!.Mover is not { Busy: true };
    bool IEnemyBattleHost.CanDriveBody => _phase is Phase.Free or Phase.Drawing or Phase.Sheathing;
    bool IEnemyBattleHost.SwoopEndBlocked => _player is { Busy: true } || _phase != Phase.Free || _enemyCast != null || _enemyRelease != null;
    int IEnemyBattleHost.TokenLimit => Math.Max(0, (_host.RoomDocument?["telegraphs"]?.GetValue<int>() ?? 1) - 1);
    int IEnemyBattleHost.RoomCooldown => _host.RoomDocument?["cooldown"]?.GetValue<int>() ?? 150;
    bool IEnemyBattleHost.CrateAttacks => _host.RoomDocument?["crate_attacks"]?.GetValue<bool>() ?? false;
    int[] IEnemyBattleHost.Spots => Spots;
    int[][] IEnemyBattleHost.Routes => Routes;
    IReadOnlyList<((int X, int Z) Access, (int X, int Z) Dock)> IEnemyBattleHost.Docks =>
        BattleNavGrid.ReadDocks(_host.RoomDocument?["platform_docks"] as JsonArray);
    IEnumerable<Vector3> IEnemyBattleHost.ActivePlatforms
    {
        get
        {
            for (int i = _host.PlatformCount - 1; i >= 0; i--)
                if (_host.PlatformState(i) is { Off: false } platform)
                    yield return platform.Now;
        }
    }
    int IEnemyBattleHost.PlatformUnder(Vector3 pos) => _host.PlatformUnder(pos);
    (Vector3 Now, Vector3 Bound, int Waited, bool Off)? IEnemyBattleHost.PlatformState(int index) => _host.PlatformState(index);
    float? IEnemyBattleHost.FloorAt(Vector3 pos) => _host.FloorAt(pos);
    bool IEnemyBattleHost.Solid(Vector3 pos) => _host.Solid(pos);
    short IEnemyBattleHost.Sample(int x, int z) => _host.Sample(x, z);
    int IEnemyBattleHost.TileAttributes(int x, int z) => (int)_host.TileAttributes(x, z);
    int IEnemyBattleHost.CeilingAt(int x, int z) => _host.CeilingAt(x, z);
    int IEnemyBattleHost.TileZone(int x, int z) => _host.TileZone(x, z);
    uint IEnemyBattleHost.ZoneLink(int fromZone, int toZone) => _host.ZoneLink(fromZone, toZone);
    IEnumerable<(string Id, int Kind, int X, int Z, float Bottom, bool Resting)> IEnemyBattleHost.CrateObjects => _host.CrateObjects;
    bool IEnemyBattleHost.RestingCrate(BattleFighter crate)
    {
        string id = ((Combatant)crate).Actor.Id;
        foreach (var (cid, _, _, _, _, resting) in _host.CrateObjects) if (cid == id) return resting;
        return false;
    }
    bool IEnemyBattleHost.Perceived(int x, int z) => _host.Perceived(x, z);
    uint IEnemyBattleHost.NextRandom() => (uint)_random.NextInt64(0, 1L << 32);
    void IEnemyBattleHost.PlaceObjects() => PlaceObjects();
    void IEnemyBattleHost.PlayActorSound(BattleFighter fighter, string sound) => _host.PlayActorSound(((Combatant)fighter).Actor, sound);
    string? IEnemyBattleHost.PlayPose(BattleFighter fighter, int number, int blend, bool once) => Play((Combatant)fighter, number, blend, once);
    void IEnemyBattleHost.Materialise(BattleFighter fighter, bool appear) => _host.Materialise(((Combatant)fighter).Actor, appear);
    bool IEnemyBattleHost.Materialising(BattleFighter fighter) => _host.Materialising(((Combatant)fighter).Actor);
    void IEnemyBattleHost.ExecutePlan(BattleFighter caster, PlanEntry entry)
    {
        var c = (Combatant)caster;
        var record = _host.Content.Action(entry.Action);
        if (entry.Action is < 22 or > 53) c.Recovery += ((record.Recovery == 255 ? 0 : record.Recovery) + c.RecoveryBonus) * 256;
        if (_walking.Remove(c)) c.Mover?.Halt();
        var target = (Combatant)entry.Target;
        _enemies.Acted = new ActedMove(c, entry.Action, target);
        c.Actor.Facing = c.Actor.FacingToward(target.Actor.Position);
        _resolver.Links = 0;
        _resolver.Exchanges = 1;
        var blow = Resolve(entry.Action, c, Targets(record, c, target, entry.Limb), live: true);
        if (EnemySpell(c, entry.Action, target, blow)) return;
        _blow = blow;
        Strike(c, target, blow.Targets.Count > 0 ? blow.Targets[0].Limb : entry.Limb);
    }
    List<(BattleFighter Who, int Limb)> IEnemyBattleHost.GatherPlanTargets(ActionRecord record, BattleFighter enemy, BattleFighter target, int limb) =>
        GatherPlanTargets(record, enemy, target, limb);
    BattleResolution IEnemyBattleHost.ResolvePlanPreview(int action, BattleFighter caster, List<(BattleFighter Who, int Limb)> targets) =>
        ResolvePlanPreview(action, caster, targets);
    FieldPlayer IEnemyBattleHost.CreateMover(BattleFighter fighter) =>
        new(((Combatant)fighter).Actor, _host.FloorAt, _host.Stairs) { Crowded = Crowded, Climbs = false, Animates = false, Turns = false };
    int IEnemyBattleHost.GetFlag(int index) => _host.Flags[index];
    void IEnemyBattleHost.SetFlag(int index, int value) => _host.Flags[index] = value;
    bool IEnemyBattleHost.WalkingContains(BattleFighter fighter) => _walking.Contains((Combatant)fighter);
    void IEnemyBattleHost.WalkingAdd(BattleFighter fighter) => _walking.Add((Combatant)fighter);
    bool IEnemyBattleHost.WalkingRemove(BattleFighter fighter) => _walking.Remove((Combatant)fighter);
}
