// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>One timeline track inside an active effect instance (BATTLE.PRG 0x800D6AEC).</summary>
public sealed class EffectTrack
{
    public int Type;
    public int Cursor;
    public int Firing = -1;
    public int Fired;
    public List<int[]> Events = new();
    public bool Done => Cursor >= Events.Count && Firing < 0;
}

/// <summary>Portable effect camera look-at transition state (track 12 actions 13 &amp; 14).</summary>
public sealed class EffectCameraMove
{
    public (Vector3 Eye, Vector3 Target) Home;
    public (Vector3 Eye, Vector3 Target) From, To;
    public (Vector3 Eye, Vector3 Target)? Current;
    public int Tick, Length;
    public bool ReturningHome;

    public void Start(Vector3 currentEye, Vector3 currentTarget, Vector3 toEye, Vector3 toTarget, int length, bool returningHome)
    {
        From = (Floor(currentEye), Floor(currentTarget));
        To = (Floor(toEye), Floor(toTarget));
        Length = Math.Max(1, length);
        Tick = 0;
        ReturningHome = returningHome;
    }

    public void Step(Func<int, int> cos)
    {
        if (Length == 0) return;
        int w = 4096 - cos((Tick << 11) / Length);
        Current = (Ease(From.Eye, To.Eye, w), Ease(From.Target, To.Target, w));
        if (++Tick <= Length) return;
        Tick = Length = 0;
        if (ReturningHome) Current = null;
    }

    public static Vector3 Floor(Vector3 v) => new(MathF.Floor(v.X), MathF.Floor(v.Y), MathF.Floor(v.Z));

    private static Vector3 Ease(Vector3 from, Vector3 to, int w) =>
        new(EffectCurves.Ease((int)from.X, (int)to.X, w), EffectCurves.Ease((int)from.Y, (int)to.Y, w), EffectCurves.Ease((int)from.Z, (int)to.Z, w));
}

/// <summary>Host callbacks invoked by <see cref="EffectScriptVm"/> during bytecode execution.</summary>
public interface IEffectScriptHost
{
    int Mode { get; set; }
    int ParticleCount { get; }
    int RendererCount { get; }
    bool TimelineDone { get; }
    int PendingCount { get; }
    void SpawnSibling(int pc);
    void LoadTimeline(int index);
    void ClearTimeline();
    void RunTimeline(int childAt);
    void InitAnchors();
    void UpdateAnchors();
    void TickRenderers();
    void FireEmitter(int emitter);
    void TickParticles();
    void UpdateForces();
    void SetEmitterAnchors(int emitter, int a, int b, int c);
    void OnReleased();
    void DecrementParentChildren();
}

/// <summary>
/// Portable BATTLE.PRG effect bytecode VM (0x800CF060) and timeline helpers.
/// </summary>
public static class EffectScriptVm
{
    private static readonly int[] ModeEmitters = { 0, 43, 44, 45 };

    public static uint PackWord(int[] e) => (uint)(e[0] | e[1] << 8 | e[2] << 16 | e[3] << 24);

    public static int EventFrame(int trackType, int[] e) => trackType switch
    {
        1 => e[0],
        3 => e[7],
        12 or 2 or 4 or 5 => (e[0] | e[1] << 8) & 0x1FF,
        _ => (short)(e[0] | e[1] << 8),
    };

    /// <summary>Track 12 action 11 sound selection: n+4 below 4, else one of 4..6 distinct from the last.</summary>
    public static int PickActorSound(int arg, ref int lastActorSound, Func<int, int> roll)
    {
        int sound = arg < 4 ? arg + 4 : 4 + roll(3);
        if (arg >= 4 && sound == lastActorSound) sound = 4 + (sound - 4 + 1 + roll(2)) % 3;
        lastActorSound = sound;
        return sound;
    }

    /// <summary>Steps up to 256 bytecode instructions until yield (op 0) or end (op 3 / unknown).</summary>
    public static void Run(
        byte[] script,
        ref int pc,
        ref bool ended,
        int[] vars,
        bool isRoot,
        int[] timelineRemap,
        IEffectScriptHost host)
    {
        int Byte(int at) => at < script.Length ? script[at] : 3;
        int Word(int at) => Byte(at) | Byte(at + 1) << 8;
        for (int steps = 0; steps < 256; steps++)
        {
            int cur = pc, op = Byte(cur);
            switch (op)
            {
                case 0: pc = Word(cur + 1); return;
                case 1: pc = Word(cur + 1); continue;
                case 2:
                    host.SpawnSibling(Word(cur + 1));
                    pc += 3; continue;
                case 3: ended = true; return;
                case 4: pc += 2; continue;
                case 5: pc += 6; continue;
                case 6: pc = host.RendererCount == 0 ? Word(cur + 1) : cur + 3; continue;
                case 7: host.LoadTimeline(Byte(cur + 1)); pc = 0xB7; continue;
                case 8: pc = host.Mode == 0 ? Word(cur + 1) : cur + 3; continue;
                case 15: if (host.Mode < 4) vars[3] = ModeEmitters[host.Mode]; pc += 1; continue;
                case 35: host.OnReleased(); pc += 1; continue;
                case 36: host.Mode = 0; pc += 1; continue;
                case 11: host.TickRenderers(); pc += 1; continue;
                case 13: case 40: case 46: case 48: pc += 1; continue;
                case 12: host.UpdateAnchors(); pc += 1; continue;
                case 14: host.InitAnchors(); pc += 1; continue;
                case 16: vars[Byte(cur + 1) & 3] = Byte(cur + 2); pc += 4; continue;
                case 17: pc = vars[Byte(cur + 1) & 3] == Word(cur + 2) ? Word(cur + 4) : cur + 6; continue;
                case 22: pc = host.ParticleCount == Byte(cur + 1) ? Word(cur + 2) : cur + 4; continue;
                case 32: host.FireEmitter(vars[Byte(cur + 1) & 3]); pc += 2; continue;
                case 33: host.TickParticles(); pc += 1; continue;
                case 34: host.UpdateForces(); pc += 1; continue;
                case 41:
                {
                    int timeline = vars[Byte(cur + 1) & 3];
                    if (isRoot && timeline < 4 && timelineRemap[timeline] != 0) timeline = timelineRemap[timeline] - 1;
                    host.LoadTimeline(timeline);
                    pc += 2; continue;
                }
                case 42: host.RunTimeline(Word(cur + 1)); pc += 3; continue;
                case 43: pc = host.TimelineDone && host.PendingCount == 0 ? Word(cur + 1) : cur + 3; continue;
                case 44: host.ClearTimeline(); pc += 1; continue;
                case 45:
                {
                    int packed = Byte(cur + 1) | Byte(cur + 2) << 8 | Byte(cur + 3) << 16;
                    host.SetEmitterAnchors(packed & 0x3F, (packed >> 6) & 0x3F, (packed >> 12) & 0x3F, (packed >> 18) & 0x3F);
                    pc += 4; continue;
                }
                case 47:
                    host.DecrementParentChildren();
                    pc += 1; continue;
                default: ended = true; return;
            }
        }
    }
}
