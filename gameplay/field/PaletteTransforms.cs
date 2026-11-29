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
}
