// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.PS1;
using Wol.Games.Vagrant.Installation;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Field;

public readonly record struct EffectRecordDefinition(int[] Corners, int[] Rect, bool Semi, int Blend);
public readonly record struct EffectAnchorDefinition(int Flags, int Bone, int Actor, int[] Transform, int[] Curves, int Packed, int Mode, int Shape);
public readonly record struct EffectTrackDefinition(int Type, List<int[]> Events);

/// <summary>Decoded immutable tables for a single visual effect.</summary>
public sealed class EffectDefinition
{
    public int Id;
    public byte[] Script = Array.Empty<byte>();
    public List<int[]> Emitters = new();
    public List<int[]> Curves = new();
    public List<int[]> Envelopes = new();
    public List<byte[]> Rumbles = new();
    public int[][][] Frames = Array.Empty<int[][]>();
    public EffectRecordDefinition[] Records = Array.Empty<EffectRecordDefinition>();
    public uint[][] Programs = Array.Empty<uint[]>();
    public List<List<EffectTrackDefinition>> Timelines = new();
    public List<EffectAnchorDefinition> Anchors = new();
    public int[] Gravity = new int[6], Drag = new int[2], Remap = new int[4];
    public int GravityCurve, DragCurve, AnchorCount;
    public Vector2 AtlasSize;
    public List<string> RendererKinds = new();
    public List<int[]> StandardColours = new();
    public Dictionary<string, int> Pages = new();

    private static int[] Ints(JsonArray? array)
    {
        var values = new int[array?.Count ?? 0];
        for (int i = 0; i < values.Length; i++) values[i] = array![i]?.GetValue<int>() ?? 0;
        return values;
    }

    public static EffectDefinition FromJson(JsonObject data, Action<string, string>? onPage = null)
    {
        var def = new EffectDefinition { Id = data["id"]?.GetValue<int>() ?? 0 };
        if (data["script"] is JsonArray script)
        {
            def.Script = new byte[script.Count];
            for (int i = 0; i < script.Count; i++) def.Script[i] = (byte)(script[i]?.GetValue<int>() ?? 0);
        }
        if (data["emitters"] is JsonArray emitters) foreach (var e in emitters) def.Emitters.Add(Ints(e as JsonArray));
        if (data["curves"] is JsonArray curves) foreach (var c in curves) def.Curves.Add(Ints(c as JsonArray));
        if (data["envelopes"] is JsonArray envelopes) foreach (var env in envelopes) def.Envelopes.Add(Ints(env as JsonArray));
        if (data["rumbles"] is JsonArray rumbles) foreach (var r in rumbles) def.Rumbles.Add(Array.ConvertAll(Ints(r as JsonArray), b => (byte)b));
        if (data["frames"] is JsonArray frames)
        {
            def.Frames = new int[frames.Count][][];
            for (int t = 0; t < frames.Count; t++)
            {
                var table = frames[t] as JsonArray;
                def.Frames[t] = new int[table?.Count ?? 0][];
                for (int f = 0; f < def.Frames[t].Length; f++) def.Frames[t][f] = Ints(table![f] as JsonArray);
            }
        }
        if (data["records"] is JsonArray records)
        {
            def.Records = new EffectRecordDefinition[records.Count];
            for (int r = 0; r < records.Count; r++)
            {
                var rec = records[r] as JsonObject;
                def.Records[r] = new(Ints(rec?["corners"] as JsonArray), Ints(rec?["rect"] as JsonArray),
                    rec?["semi"]?.GetValue<bool>() ?? false, rec?["blend"]?.GetValue<int>() ?? 0);
            }
        }
        if (data["programs"] is JsonArray programs)
        {
            def.Programs = new uint[programs.Count][];
            for (int p = 0; p < programs.Count; p++)
            {
                var words = programs[p] as JsonArray;
                def.Programs[p] = new uint[words?.Count ?? 0];
                for (int w = 0; w < def.Programs[p].Length; w++) def.Programs[p][w] = (uint)(words![w]?.GetValue<long>() ?? 0);
            }
        }
        if (data["timelines"] is JsonArray timelines)
        {
            foreach (var tl in timelines)
            {
                var list = new List<EffectTrackDefinition>();
                if (tl is JsonArray tracks)
                {
                    foreach (var v in tracks)
                    {
                        if (v is not JsonObject rec) continue;
                        var evs = new List<int[]>();
                        if (rec["events"] is JsonArray events) foreach (var e in events) evs.Add(Ints(e as JsonArray));
                        list.Add(new EffectTrackDefinition(rec["type"]?.GetValue<int>() ?? 0, evs));
                    }
                }
                def.Timelines.Add(list);
            }
        }
        if (data["anchors"] is JsonArray anchors)
        {
            foreach (var a in anchors)
            {
                if (a is not JsonObject d) continue;
                def.Anchors.Add(new EffectAnchorDefinition(
                    d["flags"]?.GetValue<int>() ?? 0, d["bone"]?.GetValue<int>() ?? 0, d["actor"]?.GetValue<int>() ?? 0,
                    Ints(d["transform"] as JsonArray), Ints(d["curves"] as JsonArray),
                    d["packed"]?.GetValue<int>() ?? 0, d["mode"]?.GetValue<int>() ?? 0, d["shape"]?.GetValue<int>() ?? 0));
            }
        }
        if (data["header"] is JsonObject header)
        {
            Array.Copy(Ints(header["gravity"] as JsonArray), def.Gravity, 6);
            Array.Copy(Ints(header["drag"] as JsonArray), def.Drag, 2);
            Array.Copy(Ints(header["remap"] as JsonArray), def.Remap, 4);
            def.GravityCurve = header["gravity_curve"]?.GetValue<int>() ?? 0;
            def.DragCurve = header["drag_curve"]?.GetValue<int>() ?? 0;
            def.AnchorCount = Math.Min(16, header["anchors"]?.GetValue<int>() ?? 0);
        }
        if (data["atlas_size"] is JsonArray size && size.Count >= 2)
            def.AtlasSize = new(size[0]?.GetValue<float>() ?? 0, size[1]?.GetValue<float>() ?? 0);
        if (data["renderers"] is JsonArray renderers)
            foreach (var v in renderers) if (v?.GetValue<string>() is { } kind) def.RendererKinds.Add(kind);
        if (data["colours"] is JsonArray colours)
            foreach (var v in colours) def.StandardColours.Add(Ints(v as JsonArray));
        if (data["pages"] is JsonObject pages && onPage != null)
        {
            int nextIndex = 1;
            foreach (var (key, asset) in pages)
            {
                def.Pages[key] = nextIndex++;
                onPage(key, asset?.GetValue<string>() ?? "");
            }
        }
        return def;
    }
}

/// <summary>Portable actor surface read by effect anchors and events.</summary>
public interface IEffectActor
{
    string Id { get; }
    float Facing { get; }
    Vector3 Position(int bone = -1);
    Matrix4x4 BoneBasis(int bone);
    Vector3 BonePoint(int bone, Vector3 offset);
}

/// <summary>What an effect is aimed from or at: an actor (at a bone, or its middle) or a point.</summary>
public sealed class EffectEntity
{
    public IEffectActor? Actor;
    public Vector3 Point;
    public int Bone = -1;

    public Vector3 Position(int bone = -1)
    {
        int b = bone >= 0 ? bone : Bone;
        return Actor != null ? Actor.Position(b) : Point;
    }
}

/// <summary>Camera transform and projection parameters for portable effect triangle generation.</summary>
public readonly record struct EffectViewCamera(
    Vector3 GlobalPosition,
    Vector3 Right,
    Vector3 Up,
    Vector3 Forward,
    Matrix4x4 WorldToEye,
    Matrix4x4 EyeToWorld,
    float FovDegrees,
    float Near,
    float VisibleLines);

/// <summary>
/// Portable BATTLE.PRG visual effect runtime (0x800CE9B0): script VM instances, timelines, anchors,
/// particle emitters/physics, PLG renderers, camera moves, shake, and triangle emission.
/// </summary>
public sealed class EffectController
{
    private sealed class Anchor
    {
        public Vector3 Translation, From, To, Control1, Control2;
        public Matrix4x4 Basis = Matrix4x4.Identity;
        public bool Path, Spline, Started, Aimed, Shaped, Reversed;
        public int Tick, Limit, Ease, Curve;
        public IEffectActor? Actor;
        public int Bone = -1;
    }

    private sealed class Instance
    {
        public int Pc, Frame, Children;
        public readonly int[] Vars = new int[4];
        public Instance? Parent;
        public bool Root, Ended;
        public EffectEntity Source = null!, Secondary = null!, Target = null!;
        public List<EffectTrack>? Timeline;
        public int TimelineFrame, ChildAt;
        public bool Paused;
        public readonly List<EffectParticle> Particles = new();
        public readonly Anchor[] Anchors = new Anchor[16];
        public readonly List<(int Delay, EffectEntity Target, int Timeline)> Pending = new();
        public readonly List<EffectRendererState> Renderers = new();
    }

    private readonly EffectDefinition _def;
    private readonly List<Instance> _instances = new();
    private readonly List<EffectEntity> _targets;
    private readonly EffectEntity _source;
    private readonly int[] _curveTable = new int[33];
    private readonly EffectShake _shake = new();
    private readonly EffectCameraMove _cameraMove = new();
    private readonly HashSet<IEffectActor?> _shifted = new();
    private readonly HashSet<int> _startedParts = new();
    private readonly EffectRendererContext _rendererContext;
    private readonly Func<int, int, int> _randomRange;
    private readonly Func<float> _randomFloat;
    private readonly Func<float> _randomNormal;
    private Vector3 _gravityNow;
    private int _dragNow, _ticks, _lastActorSound = -1;
    private (Vector3 Eye, Vector3 Target, float Projection) _home;
    private Func<(Vector3 Eye, Vector3 Target, float Projection)>? _camera;

    public bool Armed { get; }
    public bool Finished { get; private set; }
    public bool Idle => Armed && _instances.Count == 0;
    public int Ticks => _ticks;
    public int Mode;
    public float NearLimit;
    public float Projection;
    public bool SequenceStarted { get; private set; }
    public bool Struck { get; private set; }
    public float MostShake => _shake.MostShake;
    public Vector4 Shake => _shake.Current;
    public (Vector3 Eye, Vector3 Target, float Projection)? View =>
        _cameraMove.Current is { } view && !Finished ? (view.Eye, view.Target, _home.Projection) : null;

    public required FieldContent Content { get; init; }
    public Func<int, IEffectActor?>? Slot { get; init; }
    public Func<IEnumerable<IEffectActor>>? Bystanders { get; init; }
    public Action? Released;
    public Action<IEffectActor?, int, Vector3, int>? ColourShift;
    public Action<byte[]>? Rumble;
    public Action<string, Vector3?>? Sound;
    public Action<int>? Sequence;
    public Action<int, Vector3, int>? SkyShift;
    public Action<IEffectActor?, int, int, bool>? Trail;
    public Action<Vector3>? RevealTrap;
    public Action<IEffectActor?, int>? WeaponGlow;
    public Action<int>? HoldPlatforms;
    public Action<IEffectActor?, int>? ActorSound;

    public Func<(Vector3 Eye, Vector3 Target, float Projection)>? Camera
    {
        get => _camera;
        init { _camera = value; if (value != null) _home = value(); }
    }

    public EffectController(
        EffectDefinition def,
        EffectEntity source,
        List<EffectEntity> targets,
        int entry,
        bool armed,
        Func<int, Vector2> pageSize,
        Func<int, int, int> randomRange,
        Func<float> randomFloat,
        Func<float> randomNormal)
    {
        _def = def;
        Armed = armed;
        _source = source;
        _targets = targets.Count > 0 ? targets : new List<EffectEntity> { source };
        _randomRange = randomRange;
        _randomFloat = randomFloat;
        _randomNormal = randomNormal;
        _rendererContext = new EffectRendererContext
        {
            Curves = _def.Curves,
            Frames = _def.Frames,
            Programs = _def.Programs,
            RecordBlend = r => r >= 0 && r < _def.Records.Length ? _def.Records[r].Blend : 1,
            RecordRect = r => _def.Records[r].Rect,
            AtlasSize = _def.AtlasSize,
            StandardColours = _def.StandardColours,
            Pages = _def.Pages,
            PageSize = pageSize,
            RandomRange = _randomRange,
            RandomFloat = _randomFloat,
        };
        if (!armed) _instances.Add(new Instance { Pc = entry, Root = true, Source = source, Secondary = source, Target = _targets[0] });
    }

    public void StartPart(int part)
    {
        if (Finished || (!Armed && _instances.Count == 0 && part > 0)) return;
        if (Armed && !_startedParts.Add(part)) return;
        var first = _instances.Count > 0 ? _instances[0] : null;
        var source = first?.Source ?? (Armed ? _source : new EffectEntity());
        var target = first?.Target ?? _targets[0];
        _instances.Add(new Instance { Pc = part * 3, Root = true, Source = source, Secondary = source, Target = target });
    }

    public void Clear()
    {
        _instances.Clear();
        _shake.Reset();
        if (!Armed) Finish();
    }

    /// <summary>Advances one 30 Hz tick. Returns true if the effect has active instances to draw.</summary>
    public bool Tick(EffectCamera? rendererCamera)
    {
        if (Finished || Idle) return false;
        if (++_ticks > 900) { Finish(); return false; }
        foreach (var instance in _instances.ToArray())
        {
            if (instance.Ended) { instance.Renderers.Clear(); if (instance.Particles.Count > 0) TickParticles(instance); continue; }
            EffectScriptVm.Run(_def.Script, ref instance.Pc, ref instance.Ended, instance.Vars, instance.Root, _def.Remap, new ScriptHost(this, instance, rendererCamera));
            instance.Frame++;
        }
        _cameraMove.Step(Content.Cos);
        _shake.Step(_def.Envelopes, _def.Curves, Content.Sin, n => _randomRange(0, n - 1));
        _instances.RemoveAll(i => i.Ended && i.Particles.Count == 0 && i.Renderers.Count == 0);
        if (_instances.Count == 0)
        {
            if (!Armed) Finish();
            return false;
        }
        return true;
    }

    private void Finish()
    {
        Finished = true;
        _shake.Reset();
        foreach (var actor in _shifted) ColourShift?.Invoke(actor, 8, Vector3.Zero, 0);
        _shifted.Clear();
    }

    private readonly struct ScriptHost(EffectController owner, Instance instance, EffectCamera? rendererCamera) : IEffectScriptHost
    {
        public int Mode { get => owner.Mode; set => owner.Mode = value; }
        public int ParticleCount => instance.Particles.Count;
        public int RendererCount => instance.Renderers.Count;
        public bool TimelineDone => instance.Timeline == null || instance.Timeline.TrueForAll(t => t.Done);
        public int PendingCount => instance.Pending.Count;
        public void SpawnSibling(int pc) => owner._instances.Add(new Instance { Pc = pc, Source = instance.Source, Secondary = instance.Secondary, Target = instance.Target });
        public void LoadTimeline(int index) => owner.LoadTimeline(instance, index);
        public void ClearTimeline() => instance.Timeline = null;
        public void RunTimeline(int childAt) { instance.ChildAt = childAt; owner.RunTimeline(instance); }
        public void InitAnchors() => owner.InitAnchors(instance);
        public void UpdateAnchors() => owner.UpdateAnchors(instance);
        public void TickRenderers() => owner.TickRenderers(instance, rendererCamera);
        public void FireEmitter(int emitter) => owner.Fire(instance, emitter, 0, null, 0);
        public void TickParticles() => owner.TickParticles(instance);
        public void UpdateForces()
        {
            owner._gravityNow = new Vector3(
                EffectCurves.Lerp(owner._def.Gravity[0], owner._def.Gravity[1], owner._curveTable[Math.Min(32, owner._def.GravityCurve)]),
                EffectCurves.Lerp(owner._def.Gravity[2], owner._def.Gravity[3], owner._curveTable[Math.Min(32, owner._def.GravityCurve)]),
                EffectCurves.Lerp(owner._def.Gravity[4], owner._def.Gravity[5], owner._curveTable[Math.Min(32, owner._def.GravityCurve)]));
            owner._dragNow = EffectCurves.Lerp(owner._def.Drag[0], owner._def.Drag[1], owner._curveTable[Math.Min(32, owner._def.DragCurve)]);
        }
        public void SetEmitterAnchors(int emitter, int a, int b, int c)
        {
            if (emitter < owner._def.Emitters.Count)
            {
                owner._def.Emitters[emitter][0xC4] = a;
                owner._def.Emitters[emitter][0xC5] = b;
                owner._def.Emitters[emitter][0xC6] = c;
            }
        }
        public void OnReleased() => owner.Released?.Invoke();
        public void DecrementParentChildren() { if (instance.Parent != null) instance.Parent.Children = Math.Max(0, instance.Parent.Children - 1); }
    }

    private void LoadTimeline(Instance instance, int index)
    {
        instance.Timeline = null;
        instance.TimelineFrame = 0;
        if (index < 0 || index >= _def.Timelines.Count) return;
        instance.Timeline = new();
        foreach (var def in _def.Timelines[index])
        {
            var track = new EffectTrack { Type = def.Type };
            track.Events.AddRange(def.Events);
            instance.Timeline.Add(track);
        }
    }

    private void StartRenderer(Instance instance, int index, int lifetime, int emitter, int parameter)
    {
        if (index >= _def.RendererKinds.Count || _def.RendererKinds[index].Length == 0 || emitter >= _def.Emitters.Count) return;
        instance.Renderers.Add(EffectGeometry.Create(_def.RendererKinds[index], _def.Emitters[emitter], lifetime, parameter, _def.Curves));
    }

    private void TickRenderers(Instance instance, EffectCamera? cam)
    {
        foreach (var r in instance.Renderers.ToArray())
        {
            EffectGeometry.Step(r, _rendererContext, () => instance.Target.Position(), a => AnchorAt(instance, a), cam,
                (emitter, particle, age) => Fire(instance, emitter, 0, particle, age));
            if (!r.Alive) instance.Renderers.Remove(r);
        }
    }

    private void RunTimeline(Instance instance)
    {
        if (instance.Timeline == null) return;
        int frame = instance.TimelineFrame;
        foreach (var track in instance.Timeline)
        {
            if (track.Firing >= 0)
            {
                uint word = EffectScriptVm.PackWord(track.Events[track.Firing]);
                int repeat = Math.Max(1, (int)(word >> 8) & 0xFF);
                Fire(instance, (int)(word >> 20) & 0x3F, (int)(word >> 26) & 0x3F, null, track.Fired, (int)(word >> 16) & 0xF);
                if (!instance.Paused && ++track.Fired >= repeat) track.Firing = -1;
                continue;
            }
            while (track.Cursor < track.Events.Count)
            {
                var e = track.Events[track.Cursor];
                int at = track.Type switch { 1 => e[0], 3 => e[7], 12 or 2 or 4 or 5 => (e[0] | e[1] << 8) & 0x1FF, _ => (short)(e[0] | e[1] << 8) };
                if (at > frame) break;
                track.Cursor++;
                if (track.Type == 1)
                {
                    uint word = EffectScriptVm.PackWord(e);
                    track.Firing = track.Cursor - 1;
                    track.Fired = 0;
                    Fire(instance, (int)(word >> 20) & 0x3F, (int)(word >> 26) & 0x3F, null, 0, (int)(word >> 16) & 0xF);
                    if (++track.Fired >= Math.Max(1, (int)(word >> 8) & 0xFF)) track.Firing = -1;
                    break;
                }
                if (track.Type == 3)
                {
                    int delay = e[8];
                    for (int i = 0; i < _targets.Count; i++) instance.Pending.Add((i * delay, _targets[i], e[0]));
                    instance.Pending.Add((_targets.Count * delay, instance.Target, e[6]));
                }
                if (track.Type == 5 && Rumble != null)
                {
                    int value = e[0] | e[1] << 8, who = value >> 14, envelope = (value >> 9) & 0x1F;
                    bool player = who switch { 1 => instance.Source.Actor?.Id == "slot:0", 2 => instance.Target.Actor?.Id == "slot:0", 3 => _targets.Exists(t => t.Actor?.Id == "slot:0"), _ => true };
                    if (player && envelope < _def.Rumbles.Count) Rumble(_def.Rumbles[envelope]);
                }
                if (track.Type == 4)
                {
                    uint word = EffectScriptVm.PackWord(e);
                    StartRenderer(instance, (int)(word >> 18) & 7, (int)(word >> 9) & 0x1FF, (int)(word >> 21) & 0x3F, e[4] | e[5] << 8);
                }
                if (track.Type == 13)
                {
                    uint word = (uint)(e[4] | e[5] << 8 | e[6] << 16 | e[7] << 24);
                    _shake.Trigger(word, _def.Curves, n => _randomRange(0, n - 1));
                }
                if (track.Type == 2)
                {
                    uint word = EffectScriptVm.PackWord(e);
                    int id = (int)(word >> 9) & 0x1FF, bank = (int)(word >> 18) & 3;
                    Vector3? placed = ((word >> 20) & 3) != 0 ? AnchorAt(instance, (int)(word >> 22) & 0x3F) : null;
                    if (bank == 0) Sound?.Invoke($"effect_{id}_p128", placed);
                    if (bank is 1 or 3) Sound?.Invoke($"fx{_def.Id:d3}_{id}_p128", placed);
                    if (bank == 2 && Sequence != null) { Sequence(_def.Id); SequenceStarted = true; }
                }
                if (track.Type == 10 && SkyShift != null)
                {
                    SkyShift(e[7], new Vector3(e[4] - 128, e[5] - 128, e[6] - 128) / 255f, e[2] | e[3] << 8);
                }
                if (track.Type is >= 6 and <= 9 && ColourShift != null)
                {
                    int fade = e[2] | e[3] << 8, operation = e[7];
                    var change = new Vector3(e[4] - 128, e[5] - 128, e[6] - 128) / 31f;
                    var shifted = new List<IEffectActor?>();
                    if (track.Type == 6) shifted.Add(instance.Secondary.Actor);
                    if (track.Type == 7)
                    {
                        if (instance.Timeline!.Exists(t => t.Type == 3)) foreach (var target in _targets) shifted.Add(target.Actor);
                        else shifted.Add(instance.Target.Actor);
                    }
                    if (track.Type == 9) shifted.Add(null);
                    if (track.Type == 8 && Bystanders != null) foreach (var other in Bystanders()) if (other != instance.Source.Actor && !_targets.Exists(t => t.Actor == other)) shifted.Add(other);
                    foreach (var actor in shifted)
                    {
                        if (track.Type != 9 && actor == null) continue;
                        ColourShift(actor, operation, change, fade);
                        _shifted.Add(actor);
                    }
                }
                if (track.Type == 12)
                {
                    int action = (e[0] | e[1] << 8) >> 9;
                    if (action == 5 && e[2] < 16 && instance.Anchors[e[2]] is { } anchor) { anchor.Started = true; anchor.Tick = 0; }
                    if (action == 6) instance.Paused = true;
                    if (action is 0 or 1) Struck = true;
                    if (action == 9 && e[2] < 16 && instance.Anchors[e[2]] is { } replaced) replaced.Aimed = false;
                    if (action == 3 && e[2] < 16 && instance.Anchors[e[2]] is { Actor: { } bearer } placed)
                        Trail?.Invoke(bearer, placed.Bone >= 0 ? placed.Bone : 0x40, e[3], true);
                    if (action == 4) Trail?.Invoke(null, 0, 0, false);
                    if (action == 2) RevealTrap?.Invoke(instance.Target.Position());
                    if (action == 7) HoldPlatforms?.Invoke(180);
                    if (action == 8 && instance.Source.Actor != null) Released?.Invoke();
                    if (action == 10) WeaponGlow?.Invoke(instance.Secondary.Actor, e[2]);
                    if (action == 11 && ActorSound != null)
                        ActorSound(instance.Secondary.Actor, EffectScriptVm.PickActorSound(e[2], ref _lastActorSound, n => _randomRange(0, n - 1)));
                    if (action is 13 or 14 && _camera != null)
                    {
                        var live = _cameraMove.Current is { } cur ? (cur.Eye, cur.Target) : (_camera().Eye, _camera().Target);
                        var toEye = action == 13 ? live.Item1 : _home.Eye;
                        var toTarget = action == 13 ? AnchorAt(instance, e[2]) : _home.Target;
                        _cameraMove.Start(live.Item1, live.Item2, toEye, toTarget, e[3], action == 14);
                    }
                }
            }
        }
        for (int i = instance.Pending.Count - 1; i >= 0; i--)
        {
            var (delay, target, timeline) = instance.Pending[i];
            if (delay > 0) { instance.Pending[i] = (delay - 1, target, timeline); continue; }
            instance.Pending.RemoveAt(i);
            if (timeline >= _def.Timelines.Count) continue;
            var child = new Instance { Pc = instance.ChildAt, Parent = instance, Source = instance.Source, Secondary = instance.Source, Target = target };
            child.Vars[1] = timeline;
            instance.Children++;
            _instances.Add(child);
        }
        if (!instance.Paused) instance.TimelineFrame++;
    }

    private void InitAnchors(Instance instance)
    {
        for (int i = 0; i < _def.AnchorCount && i < _def.Anchors.Count; i++)
        {
            instance.Anchors[i] = new Anchor();
            PlaceAnchor(instance, i);
        }
    }

    private static EffectEntity Pick(Instance instance, int choice) => choice switch { 1 => instance.Secondary, 2 => instance.Target, _ => instance.Source };

    private void PlaceAnchor(Instance instance, int i)
    {
        var def = _def.Anchors[i];
        var anchor = instance.Anchors[i];
        int flags = def.Flags, bone = def.Bone;
        var t = def.Transform;
        int choice = (flags >> 3) & 3;
        var entity = choice == 0 && Slot?.Invoke(def.Actor) is { } fixedActor ? new EffectEntity { Actor = fixedActor } : Pick(instance, choice);
        var at = (flags & 2) != 0 ? entity.Position((flags & 4) != 0 ? -1 : bone) : instance.Source.Position();
        int boneFrame = (flags & 4) != 0 ? entity.Bone : bone;
        (anchor.Actor, anchor.Bone) = (entity.Actor, boneFrame);
        bool yawOnly = (flags & 0xC000) == 0x4000;
        anchor.Basis = (flags & 2) != 0 && entity.Actor != null
            ? yawOnly || boneFrame < 0 ? Matrix4x4.CreateRotationY(-entity.Actor.Facing * MathF.Tau / 4096f) : entity.Actor.BoneBasis(boneFrame)
            : Matrix4x4.Identity;
        if ((flags & 1) != 0)
        {
            int along = def.Curves[0] > 0 ? EffectCurves.Sample(_def.Curves, def.Curves[0], instance.Frame) : 0;
            var offset = new Vector3(t[6] + ((t[7] - t[6]) * along >> 7), t[8] + ((t[9] - t[8]) * along >> 7), t[10] + ((t[11] - t[10]) * along >> 7));
            at = (flags & 2) != 0 && entity.Actor != null && boneFrame >= 0 && !yawOnly ? entity.Actor.BonePoint(boneFrame, offset) : at + Vector3.Transform(offset, anchor.Basis);
        }
        anchor.From = at;
        anchor.Translation = at;
        Aim(instance, i);
        anchor.Path = ((flags >> 12) & 3) != 0;
        anchor.Limit = (def.Packed & 0xFF) + 1;
        anchor.Ease = (def.Mode >> 5) & 3;
        anchor.Curve = def.Curves[1];
        anchor.Reversed = (def.Mode & 0x80) != 0;
        anchor.Spline = ((flags >> 12) & 3) == 2;
        if (anchor.Spline && !anchor.Shaped)
        {
            var (c1, c2) = EffectCurves.BuildSplineControls(anchor.From, anchor.To, anchor.Reversed, def.Packed, def.Shape, Content.Cos, Content.Sin, () => _randomRange(0, 32767));
            anchor.Control1 = c1;
            anchor.Control2 = c2;
            anchor.Shaped = true;
        }
        if (anchor.Path && (flags & 0x80) != 0) anchor.Translation = PathPoint(anchor);
    }

    private void Aim(Instance instance, int i)
    {
        var anchor = instance.Anchors[i];
        var def = _def.Anchors[i];
        if ((def.Flags & 0x80) == 0 || (anchor.Aimed && (def.Flags & 0x100) == 0)) return;
        anchor.To = Pick(instance, (def.Flags >> 10) & 3).Position((def.Flags & 0x200) != 0 ? -1 : def.Bone);
        anchor.Aimed = true;
    }

    private Vector3 PathPoint(Anchor anchor) =>
        EffectCurves.EvaluatePath(anchor.From, anchor.To, anchor.Reversed, anchor.Spline, anchor.Ease, anchor.Curve, anchor.Tick, anchor.Limit, anchor.Control1, anchor.Control2, _def.Curves, Content.Cos);

    private void UpdateAnchors(Instance instance)
    {
        for (int i = 0; i < _def.AnchorCount && i < _def.Anchors.Count; i++)
        {
            if (instance.Anchors[i] is not { } anchor) continue;
            if (!anchor.Started) { PlaceAnchor(instance, i); continue; }
            Aim(instance, i);
            if (!anchor.Path || (_def.Anchors[i].Flags & 0x80) == 0) continue;
            anchor.Translation = PathPoint(anchor);
            if (anchor.Tick < anchor.Limit) anchor.Tick++;
        }
    }

    private Vector3 AnchorAt(Instance instance, int index) =>
        index >= 0 && index < 16 && instance.Anchors[index] is { } anchor ? anchor.Translation : instance.Source.Position();

    private Vector3 ToAnchorWorld(Instance instance, int index, Vector3 local) =>
        index >= 0 && index < 16 && instance.Anchors[index] is { } anchor
            ? anchor.Translation + Vector3.Transform(local, anchor.Basis)
            : instance.Source.Position() + local;

    private Vector3 FromAnchorWorld(Instance instance, int index, Vector3 world)
    {
        if (index >= 0 && index < 16 && instance.Anchors[index] is { } anchor && Matrix4x4.Invert(anchor.Basis, out var inv))
            return Vector3.Transform(world - anchor.Translation, inv);
        return world - instance.Source.Position();
    }

    private float RandRange(float a, float b) => a == b ? a : MathF.Min(a, b) + MathF.Abs(b - a) * _randomFloat();

    private void Fire(Instance instance, int index, int scale, EffectParticle? parent, int counter, int depth = 0)
    {
        if (index < 0 || index >= _def.Emitters.Count) return;
        for (int c = 1; c <= 32; c++) _curveTable[c] = EffectCurves.Sample(_def.Curves, c, counter);
        var e = _def.Emitters[index];
        int S16(int at) => (short)(e[at] | e[at + 1] << 8);
        int Sel(int field) => Math.Min(32, e[8 + field]);
        int Range(int at, int field) => EffectCurves.Lerp(S16(at), S16(at + 2), _curveTable[Sel(field)]);
        Vector3 Triple(int at, int field) => new(Range(at, field), Range(at + 4, field), Range(at + 8, field));
        int Between(int at, int field) { int a = Range(at, field), b = Range(at + 4, field); return a == b ? a : _randomRange(Math.Min(a, b), Math.Max(a, b)); }
        Vector3 Random3(int at, int field) { var low = Triple(at, field); var high = Triple(at + 12, field); return new(RandRange(low.X, high.X), RandRange(low.Y, high.Y), RandRange(low.Z, high.Z)); }
        Vector3 Sym(Vector3 j) => new(RandRange(-j.X, j.X), RandRange(-j.Y, j.Y), RandRange(-j.Z, j.Z));

        int flags = e[4] | e[5] << 8 | e[6] << 16 | e[7] << 24;
        int interval = Range(0xC0, 14);
        if (interval > 1 && instance.Frame % interval != 0) return;
        int count = Math.Clamp(Range(0xBC, 13), 0, 64);
        Vector3 origin = (flags & 7) switch
        {
            1 => instance.Target.Position(),
            2 => AnchorAt(instance, e[0xC8]),
            4 => parent != null ? (parent.Anchor >= 0 ? ToAnchorWorld(instance, parent.Anchor, parent.Position / 4096f) : parent.Position / 4096f) : instance.Source.Position(),
            _ => Vector3.Zero,
        };
        bool local = (flags & (1 << 17)) != 0;
        if (local && (flags & 7) == 2) origin = Vector3.Zero;
        else if (local && (flags & 7) == 4 && parent != null) origin = FromAnchorWorld(instance, e[0xC8], origin);
        origin += Triple(0x18, 0);
        Vector3 extent = Triple(0x24, 1);
        float inner = Range(0x30, 15) / 4096f;
        bool surface = ((flags >> 11) & 3) != 0;
        for (int n = 0; n < count && instance.Particles.Count < 255; n++)
        {
            var offset = EffectCurves.SampleSpawnShape((flags >> 3) & 7, extent, inner, surface, e[0xCA], _randomFloat, _randomNormal, _randomRange);
            var at = origin + offset;
            var angles = Triple(0x34, 2);
            var spread = Triple(0x40, 3);
            var turn = angles + Sym(spread);
            var direction = EffectCurves.Rotate(Vector3.UnitZ, turn);
            int mode = (flags >> 13) & 7;
            if (mode == 1) direction = offset.LengthSquared() > 0 ? Vector3.Normalize(offset) : new Vector3(0, -1, 0);
            else if (mode is 2 or 3)
            {
                var aim = (mode == 2 ? instance.Secondary : instance.Target).Position() - (local ? AnchorAt(instance, e[0xC8]) + at : at);
                if (aim.LengthSquared() > 0) direction = EffectCurves.Rotate(Vector3.Normalize(aim), turn - angles);
            }
            float speed = Between(0xA4, 4) * 32;
            var particle = new EffectParticle
            {
                Position = at * 4096f,
                Velocity = direction * speed,
                Force = Random3(0x4C, 5),
                Acceleration = Random3(0x64, 6),
                Homing = Triple(0x7C, 7) + Sym(Triple(0x88, 8)),
                HomingStrength = Between(0xAC, 9),
                Mass = Math.Max(1, Between(0x94, 10)),
                GravityScale = Between(0x9C, 11),
                Lifetime = Between(0xB4, 12),
                Program = e[0], Table = e[1], Death = e[2], Every = e[3], Flags = flags,
                Scale = scale != 0 ? scale : (flags >> 26) != 0 ? (flags >> 26) & 0x3F : parent?.Scale ?? 4,
                Anchor = local ? e[0xC8] : -1,
                Depth = depth != 0 ? depth : parent?.Depth ?? 0,
            };
            for (int k = 0; k < 3; k++) particle.Colours[k] = e[0xC4 + k];
            particle.ColourPhase = e[0xC7];
            instance.Particles.Add(particle);
        }
    }

    private void TickParticles(Instance instance)
    {
        foreach (var p in instance.Particles.ToArray())
        {
            p.StepPhysics(_gravityNow, _dragNow);
            p.StepProgram(_def.Programs);
            p.Age++;
            if (p.Every > 0) Fire(instance, p.Every - 1, 0, p, p.Age);
            bool dies = p.Lifetime == -1 ? p.Stopped : --p.Lifetime <= 0;
            if (!dies) continue;
            if (p.Death > 0) Fire(instance, p.Death - 1, 0, p, 0);
            instance.Particles.Remove(p);
        }
    }

    private float Channel(EffectParticle p, int channel)
    {
        int curve = p.Colours[channel];
        if (curve == 0) return 1f;
        int value = EffectCurves.Sample(_def.Curves, curve, ((p.ColourPhase + p.Age) & 255) + 1);
        return value == 0 ? 0f : (value * 2 - 1) / 128f;
    }

    private (Vector2 U0, Vector2 U1, Vector2 U2, Vector2 U3) RecordUv(int index)
    {
        if (index < 0 || index >= _def.Records.Length || _def.AtlasSize.X <= 0) return default;
        var rect = _def.Records[index].Rect;
        Vector2 At(float u, float v) => new((rect[0] + rect[2] * u) / _def.AtlasSize.X, (rect[1] + rect[3] * v) / _def.AtlasSize.Y);
        return (At(0, 0), At(1, 0), At(0, 1), At(1, 1));
    }

    /// <summary>Builds all triangles for the current frame (particle quads + PLG renderers).</summary>
    public void BuildTriangles(EffectViewCamera cam, List<EffectTriangle> output)
    {
        output.Clear();
        float unit = 1f / MapConversion.UnitsPerMetre;
        float front = MathF.Max(cam.Near * 1.05f, unit);
        Vector3 Placed(Vector3 world)
        {
            if (NearLimit <= 0) return world;
            var local = Vector3.Transform(world, cam.WorldToEye) / unit;
            if (-local.Z >= NearLimit) return world;
            return Vector3.Transform(Ps1GteProjection.Project(local, Projection, NearLimit, front / unit).Drawn * unit, cam.EyeToWorld);
        }
        foreach (var instance in _instances)
            foreach (var p in instance.Particles)
            {
                if (p.Table >= _def.Frames.Length || _def.AtlasSize.X <= 0) continue;
                var table = _def.Frames[p.Table];
                if (p.Frame >= table.Length) continue;
                int parts = table[p.Frame][0], first = table[p.Frame][1];
                var retail = p.Anchor >= 0 ? ToAnchorWorld(instance, p.Anchor, p.Position / 4096f) : p.Position / 4096f;
                var centre = EffectGeometry.RetailToWorld(retail);
                var colour = new Vector4(Channel(p, 0), Channel(p, 1), Channel(p, 2), 1f);
                float size = p.Scale / 4f * unit;
                Vector3 across = cam.Right, down = -cam.Up;
                if ((p.Flags & (1 << 16)) != 0 && p.Velocity.LengthSquared() > 0)
                {
                    float least = MathF.Max(NearLimit, front / unit);
                    var ahead = Ps1GteProjection.Project(Vector3.Transform(EffectGeometry.RetailToWorld(retail + p.Velocity / 4096f * 128f), cam.WorldToEye) / unit, MathF.Max(1, Projection), least, front / unit).Screen
                        - Ps1GteProjection.Project(Vector3.Transform(centre, cam.WorldToEye) / unit, MathF.Max(1, Projection), least, front / unit).Screen;
                    if (ahead.LengthSquared() > 0)
                    {
                        float angle = MathF.Atan2(ahead.Y, ahead.X);
                        across = cam.Right * MathF.Cos(angle) - cam.Up * MathF.Sin(angle);
                        down = cam.Right * -MathF.Sin(angle) - cam.Up * MathF.Cos(angle);
                    }
                }
                for (int k = 0; k < parts && first + k < _def.Records.Length; k++)
                {
                    var record = _def.Records[first + k];
                    var c = record.Corners;
                    Vector3 p0 = Placed(centre + (across * c[0] + down * c[1]) * size);
                    Vector3 p1 = Placed(centre + (across * c[2] + down * c[3]) * size);
                    Vector3 p2 = Placed(centre + (across * c[4] + down * c[5]) * size);
                    Vector3 p3 = Placed(centre + (across * c[6] + down * c[7]) * size);
                    int mode = record.Semi ? record.Blend : 4;
                    var tint = EffectGeometry.Tint(mode, colour);
                    int layerMode = p.Depth != 0 ? p.Depth : p.Layer;
                    float bias = layerMode switch { 1 => 32, 2 => 64, 3 => -32, 4 => -64, _ => 0 } * unit;
                    var (u0, u1, u2, u3) = RecordUv(first + k);
                    int layer = layerMode is >= 5 and <= 8 ? 1 : 0;
                    float pull = 128 * unit + bias;
                    output.Add(new EffectTriangle(0, mode, p0, p1, p2, u0, u1, u2, tint, tint, tint, pull, layer));
                    output.Add(new EffectTriangle(0, mode, p1, p3, p2, u1, u3, u2, tint, tint, tint, pull, layer));
                }
            }
        foreach (var instance in _instances)
            foreach (var renderer in instance.Renderers) output.AddRange(renderer.Triangles);
    }

    /// <summary>
    /// Advances one frame and submits triangles + optional enhanced glow light directly to
    /// <see cref="Wol.Engine.World.IPortableFieldPresentation"/>.
    /// </summary>
    public void PresentTo(
        Wol.Engine.World.IPortableFieldPresentation? presentation,
        string key,
        string? atlasId,
        IReadOnlyList<string?> pageTextureIds,
        Func<float, float, Vector3>? sampleAtlasRgb,
        float visibleLines,
        uint effectLayerMask,
        List<EffectTriangle> buffer,
        ref int mostQuads)
    {
        var cam = presentation?.GetCameraView();
        EffectCamera? tickCam = cam is { } c ? new EffectCamera(c.Position, c.Forward, c.FovDegrees, visibleLines) : null;
        if (!Tick(tickCam))
        {
            presentation?.DrawTriangles(key, ReadOnlySpan<Wol.Engine.World.PortableTriangle>.Empty, effectLayerMask);
            return;
        }
        if (presentation == null || cam is not { } vc) return;
        var viewCam = new EffectViewCamera(vc.Position, vc.Right, vc.Up, vc.Forward, vc.ViewMatrix, vc.WorldMatrix, vc.FovDegrees, vc.Near, visibleLines);
        BuildTriangles(viewCam, buffer);
        mostQuads = Math.Max(mostQuads, buffer.Count / 2);
        var drawn = new Wol.Engine.World.PortableTriangle[buffer.Count];
        Vector3 middle = Vector3.Zero, sum = Vector3.Zero;
        int sprites = 0;
        for (int i = 0; i < buffer.Count; i++)
        {
            var t = buffer[i];
            string? texId = t.Texture == 0 ? atlasId : t.Texture > 0 && t.Texture - 1 < pageTextureIds.Count ? pageTextureIds[t.Texture - 1] : null;
            var blend = t.Mode is 1 or 3 ? Wol.Engine.World.PortableFieldBlend.Add
                : t.Mode == 2 ? Wol.Engine.World.PortableFieldBlend.Subtract
                : Wol.Engine.World.PortableFieldBlend.Alpha;
            drawn[i] = new(texId, blend, t.A, t.B, t.C, t.Ua, t.Ub, t.Uc, t.Ca, t.Cb, t.Cc, t.Pull, t.Layer > 0);
            if (t.Mode is 1 or 3)
            {
                var texel = t.Texture == 0 && sampleAtlasRgb != null
                    ? sampleAtlasRgb((t.Ua.X + t.Ub.X + t.Uc.X) / 3f, (t.Ua.Y + t.Ub.Y + t.Uc.Y) / 3f)
                    : Vector3.One;
                sum += new Vector3(texel.X * t.Ca.X, texel.Y * t.Ca.Y, texel.Z * t.Ca.Z);
                middle += (t.A + t.B + t.C) / 3f;
                sprites++;
            }
        }
        if (sprites > 0) middle /= sprites;
        presentation.SetEffectLight(key, middle, sum, sprites, 1024f / MapConversion.UnitsPerMetre);
        presentation.DrawTriangles(key, drawn, effectLayerMask, presentation.EffectEmissionBoost);
    }
}
