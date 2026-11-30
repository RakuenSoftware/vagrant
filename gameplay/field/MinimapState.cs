// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Portable 30 Hz state and 50-degree perspective projection for the field's bottom-right minimap
/// (BATTLE.PRG 0x8008AC78 / 0x80098F8C).
/// </summary>
public sealed class MinimapState
{
    public const float TiltCos = 2633f / 4096f, TiltSin = 3138f / 4096f, Depth = 256f, H = 512f;
    public const float AreaX = 216f, AreaY = 156f, AreaWidth = 96f, AreaHeight = 64f;

    public float Yaw { get; private set; }
    public bool Shown { get; private set; }
    public bool Drawn { get; private set; }
    public int Slide { get; private set; }
    public int Pulse { get; private set; }
    public int Blink { get; private set; }

    public bool BlinkOn => (Blink & 16) != 0;

    /// <summary>Updates visibility, camera yaw, and drawn-weapon state; returns what needs redrawing.</summary>
    public (bool AreaDirty, bool FrameDirty) Set(bool shown, float yaw, bool drawn)
    {
        bool areaDirty = yaw != Yaw;
        bool frameDirty = drawn != Drawn;
        (Shown, Yaw, Drawn) = (shown, yaw, drawn);
        return (areaDirty, frameDirty);
    }

    /// <summary>Steps one 30 Hz tick: slide (0..8), drawn-weapon pulse, and blink counter.</summary>
    public (bool AreaDirty, bool FrameDirty) Step30Hz()
    {
        int prevSlide = Slide;
        bool prevBlink = BlinkOn;
        Slide = Shown ? Math.Min(8, Slide + 1) : Math.Max(0, Slide - 2);
        Pulse = Drawn ? Pulse + 1 : 0;
        Blink++;
        bool areaDirty = prevSlide != Slide || prevBlink != BlinkOn;
        bool frameDirty = prevSlide != Slide || Drawn;
        return (areaDirty, frameDirty);
    }

    /// <summary>Drawn-weapon red border base shade (0..255).</summary>
    public int DrawnRedShade => 128 - (int)(Math.Sin(Pulse * 256 * Math.Tau / 4096) * 4096) / 64;

    /// <summary>Projects a room-map vertex onto the 320x240 screen, offset relative to the minimap clip box.</summary>
    public Vector2 ProjectLocal(Vector3 v)
    {
        float angle = (0x800 - Yaw) * MathF.Tau / 4096f;
        float s = MathF.Sin(angle), c = MathF.Cos(angle);
        var centre = new Vector2(392f - Slide * 16f, 196f);
        float px = c * v.X + s * v.Z;
        float py = s * TiltSin * v.X + TiltCos * v.Y - c * TiltSin * v.Z;
        float pz = -s * TiltCos * v.X + TiltSin * v.Y + c * TiltCos * v.Z + Depth;
        var screen = centre + new Vector2(px, py) * H / MathF.Max(1f, pz);
        return new Vector2(MathF.Floor(screen.X) - AreaX + 0.5f, MathF.Floor(screen.Y) - AreaY + 0.5f);
    }
}
