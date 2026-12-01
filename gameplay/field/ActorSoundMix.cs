// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Retail 24: how an actor's own sounds are mixed (BATTLE.PRG 0x8009f9f4 / 0x800af2b4).
/// Mode 0 pans by world position at full volume; mode 1 holds or slides pan/volume over frames; mode 2 silences.
/// </summary>
public sealed class ActorSoundMix
{
    public int Mode { get; private set; }
    public int Pan { get; private set; }
    public int Volume { get; private set; }

    private int _targetPan, _targetVolume, _frames;

    public void Mix(int mode, int pan, int volume, int frames, int placedPan, int placedVolume)
    {
        if (mode == 0) { Pan = Volume = 0; _frames = 0; }
        else if (mode == 1 && frames == 0) { Pan = pan; Volume = volume; _frames = 0; }
        else if (mode == 1)
        {
            (_targetPan, _targetVolume, _frames) = (pan, volume, frames);
            if (Mode == 0) (Pan, Volume) = (placedPan, placedVolume);
            else if (Mode == 1) { if (Pan == 0) Pan = placedPan; if (Volume == 0) Volume = placedVolume; }
            else (Pan, Volume) = (128, 1);
            if (pan == 0) Pan = 0;
            if (volume == 0) Volume = 0;
        }
        Mode = mode;
    }

    /// <summary>Advances a 30 Hz sound-mix slide by one frame.</summary>
    public void Step()
    {
        if (Mode != 1 || _frames <= 0) return;
        Volume += (_targetVolume - Volume) / _frames;
        Pan += (_targetPan - Pan) / _frames;
        _frames--;
    }
}

/// <summary>
/// Retail 34, 38 and 39: head-turn yaw calculation toward a world point (BATTLE.PRG 0x8009fc60),
/// clamped to [-800, 800] (4096ths of a turn) while playing base idle or walk.
/// </summary>
public static class ActorHeadLook
{
    public static float StepYaw(
        float currentYaw,
        float? heldYaw,
        string currentClip,
        Vector3 position,
        float facing,
        Vector3? targetPoint,
        int lookSpeed)
    {
        if (heldYaw is { } held) return held;
        bool free = currentClip == $"base_{FieldPlayer.Idle}"
            || currentClip == $"base_{FieldPlayer.Walk}"
            || currentClip == $"base_{FieldPlayer.Walk + 1}";
        float want = 0f;
        if (free && targetPoint is { } target)
        {
            var offset = target - position;
            if (MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z) > 1f)
            {
                float toward = 3072f - MathF.Atan2(offset.Z, offset.X) * 4096f / MathF.Tau;
                toward = ((toward % 4096f) + 4096f) % 4096f;
                float delta = toward - facing;
                delta = ((delta + 2048f) % 4096f + 4096f) % 4096f - 2048f;
                want = Math.Clamp(delta, -800f, 800f);
            }
        }
        float step = lookSpeed <= 0 ? 0x1000 : lookSpeed;
        float diff = want - currentYaw;
        if (MathF.Abs(diff) <= step) return want;
        return currentYaw + MathF.Sign(diff) * step;
    }
}

/// <summary>
/// Portable SEQ animation clip execution (BATTLE.PRG 0x800AD714): root-motion frame deltas,
/// actor sound events (op 10, footstep 4 randomized 4..7), half-stride phase handoff (ops 23/24),
/// and cutscene weapon visibility (ops 32..35).
/// </summary>
public static class ActorClipScript
{
    public static Vector3 StepMovement(
        string clip,
        int clipFrame,
        ref string moveClip,
        ref int moveFrame,
        int stepCount,
        Func<int, Vector3> stepAt)
    {
        if (clip != moveClip) { moveClip = clip; moveFrame = 0; }
        if (clip.Length == 0 || stepCount == 0) return Vector3.Zero;
        int frame = Math.Min(stepCount, clipFrame);
        if (frame < moveFrame) moveFrame = 0;
        if (frame == moveFrame) return Vector3.Zero;
        var delta = (frame > 0 ? stepAt(frame - 1) : Vector3.Zero) - (moveFrame > 0 ? stepAt(moveFrame - 1) : Vector3.Zero);
        moveFrame = frame;
        return delta;
    }

    public static void CollectSounds(
        string clip,
        int clipFrame,
        float posY,
        ref string soundClip,
        ref int soundFrame,
        System.Collections.Generic.IReadOnlyList<(int At, int Op, int Arg)> events,
        Func<int, int> roll,
        Action<int> playSound)
    {
        if (clip != soundClip) { soundClip = clip; soundFrame = -1; }
        if (clip.Length == 0 || posY >= 0xBB8) return;
        if (clipFrame < soundFrame) soundFrame = -1;
        for (int i = 0; i < events.Count; i++)
        {
            var (at, op, arg) = events[i];
            if (op != 10 || arg < 0 || at <= soundFrame || at > clipFrame) continue;
            int sound = arg == 4 ? 4 + roll(4) : arg;
            playSound(sound);
        }
        soundFrame = clipFrame;
    }

    public static (string? NextClip, bool? WeaponOut) StepScript(
        string clip,
        int clipFrame,
        bool controlled,
        ref string scriptClip,
        ref int scriptFrame,
        System.Collections.Generic.IReadOnlyList<(int At, int Op)> events)
    {
        if (clip != scriptClip) { scriptClip = clip; scriptFrame = -1; }
        if (clip.Length == 0) return (null, null);
        if (clipFrame < scriptFrame) scriptFrame = -1;
        bool? weaponOut = null;
        for (int i = 0; i < events.Count; i++)
        {
            var (at, op) = events[i];
            if (at <= scriptFrame || at > clipFrame) continue;
            if (op is 23 or 24)
            {
                int split = clip.LastIndexOf('_');
                if (split < 0 || !int.TryParse(clip[(split + 1)..], out int number)) continue;
                scriptFrame = clipFrame;
                return (clip[..(split + 1)] + (number + (op == 23 ? -1 : 1)), weaponOut);
            }
            if (!controlled && op is >= 32 and <= 35) weaponOut = op <= 33;
        }
        scriptFrame = clipFrame;
        return (null, weaponOut);
    }

    public static Vector3 StepMovementFromJson(JsonObject? characterDef, string clip, int clipFrame, ref string moveClip, ref int moveFrame)
    {
        var steps = clip.Length > 0 ? (characterDef?["movement"] as JsonObject)?[clip] as JsonArray : null;
        return StepMovement(clip, clipFrame, ref moveClip, ref moveFrame, steps?.Count ?? 0, i =>
        {
            var s = steps![i] as JsonArray;
            return new Vector3(s?[0]?.GetValue<int>() ?? 0, s?[1]?.GetValue<int>() ?? 0, s?[2]?.GetValue<int>() ?? 0);
        });
    }

    public static void CollectSoundsFromJson(
        JsonObject? characterDef, string clip, int clipFrame, float posY,
        ref string soundClip, ref int soundFrame, Func<int, int> roll, Action<int> playSound)
    {
        var raw = clip.Length > 0 ? (characterDef?["events"] as JsonObject)?[clip] as JsonArray : null;
        var list = new System.Collections.Generic.List<(int At, int Op, int Arg)>(raw?.Count ?? 0);
        if (raw != null)
            foreach (var node in raw)
                if (node is JsonArray e && e.Count >= 2)
                    list.Add((e[0]?.GetValue<int>() ?? 0, e[1]?.GetValue<int>() ?? 0, e.Count >= 3 ? e[2]?.GetValue<int>() ?? -1 : -1));
        CollectSounds(clip, clipFrame, posY, ref soundClip, ref soundFrame, list, roll, playSound);
    }

    public static (string? NextClip, bool? WeaponOut) StepScriptFromJson(
        JsonObject? characterDef, string clip, int clipFrame, bool controlled, ref string scriptClip, ref int scriptFrame)
    {
        var raw = clip.Length > 0 ? (characterDef?["events"] as JsonObject)?[clip] as JsonArray : null;
        var list = new System.Collections.Generic.List<(int At, int Op)>(raw?.Count ?? 0);
        if (raw != null)
            foreach (var node in raw)
                if (node is JsonArray e && e.Count >= 2)
                    list.Add((e[0]?.GetValue<int>() ?? 0, e[1]?.GetValue<int>() ?? 0));
        return StepScript(clip, clipFrame, controlled, ref scriptClip, ref scriptFrame, list);
    }
}
