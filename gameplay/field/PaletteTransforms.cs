// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// A retail palette transform state: <c>scale * colour + grey * luma + offset</c> in 5-bit units over 31,
/// fading from one state to the next over 30 Hz event frames.
/// </summary>
public sealed class PaletteState
{
    public float Scale = 1, Grey;
    public Vector3 Offset, Floor;
    public bool Add;
    public (float Scale, float Grey, Vector3 Offset) From, To;
    public int Frames, Elapsed;
    public bool Identity => Scale == 1 && Grey == 0 && Offset == Vector3.Zero && Floor == Vector3.Zero && !Add;
}

/// <summary>
/// Authoritative retail palette transform table (opcode 70 / SLUS_010.40 0x800483FC):
/// opcodes 0..15, 16-step fade schedule and 30 Hz interpolation.
/// </summary>
public sealed class PaletteTransforms
{
    private readonly Dictionary<string, PaletteState> _palettes = new();

    public IEnumerable<KeyValuePair<string, PaletteState>> All => _palettes;

    public void Clear() => _palettes.Clear();
    public bool Remove(string target) => _palettes.Remove(target);
    public PaletteState GetOrIdentity(string target) => _palettes.GetValueOrDefault(target) ?? new PaletteState();

    public PaletteState GetOrCreate(string target)
    {
        if (!_palettes.TryGetValue(target, out var palette)) _palettes[target] = palette = new PaletteState();
        return palette;
    }

    public PaletteState Transform(string target, int op, Vector3 delta, int fade)
    {
        fade &= 0xFF;
        int frames = fade == 0 ? 0 : fade >= 8 ? 16 * (fade >> 3) : fade >= 4 ? 8 : fade >= 2 ? 4 : 2;
        var palette = GetOrCreate(target);
        float scale = palette.Scale, grey = palette.Grey;
        var offset = palette.Offset;
        float offsetGrey = (2 * offset.X + 3 * offset.Y + offset.Z) / 6;
        (float, float, Vector3) to = op switch
        {
            1 => (scale / 2, grey / 2, offset / 2 + delta),
            2 => (0, scale + grey, new Vector3(offsetGrey, offsetGrey, offsetGrey) + delta),
            3 => (0, (scale + grey) / 2, new Vector3(offsetGrey, offsetGrey, offsetGrey) / 2 + delta),
            4 or 9 => (1, 0, delta),
            5 => (0.5f, 0, delta),
            6 => (0, 1, delta),
            7 => (0, 0.5f, delta),
            8 or 15 => (1, 0, Vector3.Zero),
            12 => (-scale, -grey, Vector3.One - offset + delta),
            13 => (0.75f, 0, delta),
            _ => (scale, grey, offset + delta),
        };
        if (op == 11) to = (scale, grey, offset);
        palette.From = (scale, grey, offset);
        palette.To = to;
        palette.Frames = op == 11 ? 0 : frames;
        palette.Elapsed = 0;
        if (palette.Frames == 0) (palette.Scale, palette.Grey, palette.Offset) = to;
        return palette;
    }

    public void Step(Action<string, PaletteState> apply)
    {
        foreach (var (target, palette) in _palettes)
        {
            if (palette.Elapsed < palette.Frames)
            {
                float t = (float)++palette.Elapsed / palette.Frames;
                palette.Scale = palette.From.Scale + (palette.To.Scale - palette.From.Scale) * t;
                palette.Grey = palette.From.Grey + (palette.To.Grey - palette.From.Grey) * t;
                palette.Offset = Vector3.Lerp(palette.From.Offset, palette.To.Offset, t);
            }
            apply(target, palette);
        }
    }

    /// <summary>
    /// Advances a retail opcode 71 / hopper materialise effect (BATTLE.PRG 0x800AC37C / 0x800AB9A4):
    /// modes 9 -> 10 -> 11 (reappear from white) and 6 -> 7 -> 8 (vanish via additive fade out).
    /// </summary>
    public static (int Mode, int Frames, bool Done, bool HideActor, bool SetTinted, Vector3? Light) StepMaterialise(
        PaletteState palette, int mode, int frames, Vector3 baseLight)
    {
        static float StepFifths(int fifths) => Math.Clamp(fifths, 0, 31) / 31f;
        bool setTinted = false;
        Vector3? light = null;

        switch (mode)
        {
            case 9:
                palette.Floor = Vector3.One;
                setTinted = true;
                light = new Vector3(255, 255, 255);
                mode = 10;
                frames = 0;
                break;
            case 10:
            {
                frames++;
                float floor = StepFifths(31 - 2 * frames);
                palette.Floor = new Vector3(floor, floor, floor);
                var colour = new Vector3(
                    Math.Max(baseLight.X, 255 - 8 * frames),
                    Math.Max(baseLight.Y, 255 - 8 * frames),
                    Math.Max(baseLight.Z, 255 - 8 * frames));
                light = colour;
                if (floor == 0 && colour == baseLight) mode = 11;
                break;
            }
            case 6:
                frames++;
                palette.Offset = new Vector3(StepFifths(frames), StepFifths(2 * frames), StepFifths(2 * frames));
                if (frames >= 15) { mode = 7; frames = 0; }
                break;
            case 7:
                frames++;
                palette.Add = true;
                palette.Offset = new Vector3(
                    StepFifths(15) - 4 * frames / 31f,
                    StepFifths(30) - 4 * frames / 31f,
                    StepFifths(30) - 4 * frames / 31f);
                if (4 * frames >= 31 + 30) mode = 8;
                break;
        }

        if (mode is 8 or 11)
        {
            palette.Floor = palette.Offset = Vector3.Zero;
            palette.Add = false;
            return (mode, frames, Done: true, HideActor: mode == 8, SetTinted: false, Light: baseLight);
        }
        return (mode, frames, Done: false, HideActor: false, SetTinted: setTinted, Light: light);
    }

    /// <summary>
    /// Computes the retail felled-enemy death fade light (BATTLE.PRG 0x800AB9A4 states 2-3):
    /// R and G drain by 2/31 per frame for 16 frames (leaving blue), then all channels drain by 4/31 for 8 frames.
    /// </summary>
    public static (Vector3 Light, bool Done) StepDeathFade(Vector3 baseLight, int frames)
    {
        float warm = Math.Max(0, 1 - frames * 2 / 31f);
        float cool = frames <= 16 ? 1 : Math.Max(0, 1 - (frames - 16) * 4 / 31f);
        return (new Vector3(baseLight.X * warm * cool, baseLight.Y * warm * cool, baseLight.Z * cool), frames >= 24);
    }
}
