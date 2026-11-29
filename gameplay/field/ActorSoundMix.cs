// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;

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
