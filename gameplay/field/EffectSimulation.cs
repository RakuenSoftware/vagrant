// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Portable PS1 visual-effect math (BATTLE.PRG 0x800CE9B0): curve/envelope evaluation, integer cubic splines,
/// 8192-weighted easing, and GTE Euler rotation (Rx·Ry·Rz in 4096ths of a turn).
/// </summary>
public static class EffectCurves
{
    public static int Sample(IReadOnlyList<int[]> curves, int id, int t)
    {
        if (id <= 0 || id > curves.Count) return 0;
        var curve = curves[id - 1];
        if (curve.Length == 0) return 0;
        return curve[((t % curve.Length) + curve.Length) % curve.Length];
    }

    public static int Lerp(int start, int end, int value) => start + ((end - start) * value >> 7);

    /// <summary>Retail's lerp of whole units by a weight over 8192, rounded toward zero (0x800D1678).</summary>
    public static int Ease(int from, int to, int w) => from + (to - from) * w / 8192;

    public static Vector3 Ease(Vector3 from, Vector3 to, int w) =>
        new(Ease((int)from.X, (int)to.X, w), Ease((int)from.Y, (int)to.Y, w), Ease((int)from.Z, (int)to.Z, w));

    /// <summary>The cubic through four points at -4096, 0, 4096 and 8192 (0x800D1390), in retail's 32-bit integer steps.</summary>
    public static int Cubic(int p0, int p1, int p2, int p3, int u)
    {
        unchecked
        {
            int t3 = -u, t2 = u - 4096, t1 = u + 4096, t0 = u - 8192;
            int w0 = ((((t3 * t2) >> 12) * t0 >> 12) * 2730) >> 14;
            int w1 = ((t1 * t2) >> 12) * t0 >> 13;
            int w2 = ((t1 * t3) >> 12) * t0 >> 13;
            int w3 = ((((t1 * u) >> 12) * t2 >> 12) * 2730) >> 14;
            return (short)p0 * w0 + (short)p1 * w1 + (short)p2 * w2 + (short)p3 * w3 >> 12;
        }
    }

    /// <summary>An envelope at a time: linear between its points' values, -1 after its end.</summary>
    public static int Envelope(IReadOnlyList<int[]> envelopes, int index, int time)
    {
        if (index < 0 || index >= envelopes.Count) return 0;
        var points = envelopes[index];
        int at = 0;
        while (at + 1 < points.Length && points[at] != 0 && time - points[at] >= 0) { time -= points[at]; at += 2; }
        if (at + 1 >= points.Length) return -1;
        if (points[at] != 0) return at + 3 < points.Length ? (points[at + 3] - points[at + 1]) * time / points[at] + points[at + 1] : points[at + 1];
        return time == 0 ? points[at + 1] : -1;
    }

    /// <summary>Turns a vector by angles (4096 a turn) as the GTE's RotMatrix builds them (0x80041200): Rx·Ry·Rz.</summary>
    public static Vector3 Rotate(Vector3 v, Vector3 angles)
    {
        static float Unit(float a) => a * MathF.Tau / 4096f;
        var rz = Vector3.Transform(v, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Unit(angles.Z)));
        var ry = Vector3.Transform(rz, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Unit(angles.Y)));
        return Vector3.Transform(ry, Quaternion.CreateFromAxisAngle(Vector3.UnitX, Unit(angles.X)));
    }
}

/// <summary>
/// Four-channel PS1 effect camera shake (BATTLE.PRG 0x800D1EF0 / 0x800D206C): across, up, toward target (in map units),
/// and roll (in 4096ths of a turn).
/// </summary>
public sealed class EffectShake
{
    private sealed class Channel
    {
        public bool On, SpeedCurve, JitterCurve;
        public int Envelope, Gain, Speed, Jitter, Time, Phase;
    }

    private readonly Channel[] _channels = { new(), new(), new(), new() };
    private readonly int[] _values = new int[4];

    public Vector4 Current { get; private set; }
    public float MostShake { get; private set; }

    public void Reset()
    {
        foreach (var ch in _channels) ch.On = false;
        Array.Clear(_values);
        Current = Vector4.Zero;
    }

    /// <summary>Starts channels named in the low 4 bits of <paramref name="word"/> (timeline track 13).</summary>
    public void Trigger(uint word, IReadOnlyList<int[]> curves, Func<int, int> random)
    {
        for (int c = 0; c < 4; c++)
        {
            if (((word >> c) & 1) == 0) continue;
            var ch = _channels[c];
            ch.On = true;
            ch.Envelope = (int)(word >> 4) & 0x1F;
            ch.Gain = (int)(word >> 9) & 0x7F;
            ch.SpeedCurve = ((word >> 16) & 1) != 0;
            ch.Speed = (int)(word >> 17) & 0x7F;
            ch.JitterCurve = ((word >> 24) & 1) != 0;
            ch.Jitter = (int)(word >> 25) & 0x7F;
            ch.Time = 0;
            ch.Phase = JitterOf(ch, curves, random);
        }
    }

    /// <summary>Steps one 30 Hz tick of all four shake channels.</summary>
    public void Step(IReadOnlyList<int[]> envelopes, IReadOnlyList<int[]> curves, Func<int, int> sin, Func<int, int> random)
    {
        for (int c = 0; c < 4; c++)
        {
            var ch = _channels[c];
            if (!ch.On) continue;
            int v = EffectCurves.Envelope(envelopes, ch.Envelope, ch.Time);
            if (v < 0) { ch.On = false; continue; }
            int product = sin((ch.Phase & 0xFF) << 5) * v * ch.Gain;
            _values[c] = c == 3 ? product >> 20 : product >> 8;
            ch.Phase = (ch.Phase + (ch.SpeedCurve ? EffectCurves.Sample(curves, ch.Speed, ch.Time) : ch.Speed) + JitterOf(ch, curves, random)) & 0xFF;
            ch.Time = (ch.Time + 1) & 0xFF;
        }
        if (!Array.Exists(_channels, ch => ch.On)) Array.Clear(_values);
        var shake = new Vector4(_values[0] / 4096f, _values[1] / 4096f, _values[2] / 4096f, _values[3]);
        Current = shake;
        MostShake = MathF.Max(MostShake, MathF.Max(MathF.Abs(shake.X), MathF.Abs(shake.Y)));
    }

    private static int JitterOf(Channel ch, IReadOnlyList<int[]> curves, Func<int, int> random)
    {
        int jitter = ch.JitterCurve ? EffectCurves.Sample(curves, ch.Jitter, ch.Time) : ch.Jitter;
        return jitter == 0 ? 0 : random(jitter);
    }
}

/// <summary>
/// Portable PS1 effect particle state, fixed-point physics step, and sprite-program interpreter (BATTLE.PRG 0x800D4C18).
/// </summary>
public sealed class EffectParticle
{
    public Vector3 Position, Velocity, Force, Acceleration, Homing;
    public int Mass = 4096, GravityScale = 4096, HomingStrength, Lifetime = -1, Age, Scale = 4, Flags, Anchor = -1;
    public int Program, Table, Pc, TimeLeft, Frame, Death, Every;
    public int Depth, Layer;
    public bool Stopped;
    public int[] Colours = new int[3];
    public int ColourPhase;

    /// <summary>Advances velocity, position, force, and homing by one 30 Hz tick.</summary>
    public void StepPhysics(Vector3 gravityNow, int dragNow)
    {
        float mass = Mass;
        Velocity = (Velocity * (mass - dragNow) + Force * 4096f) / mass + gravityNow * GravityScale / 4096f;
        Position += Velocity;
        Force += Acceleration;
        if (HomingStrength != 0)
        {
            var toward = Homing * 4096f - Position;
            float lenSq = toward.LengthSquared();
            if (lenSq > 0f) Force += toward / MathF.Sqrt(lenSq) * HomingStrength;
        }
    }

    /// <summary>Advances the particle's sprite program bytecode by one tick.</summary>
    public void StepProgram(uint[][] programs)
    {
        if (Program >= programs.Length) { Stopped = true; return; }
        var words = programs[Program];
        if (TimeLeft <= 0 && !Stopped)
        {
            for (int guard = 0; guard < 64 && Pc < words.Length; guard++)
            {
                uint word = words[Pc];
                int command = (int)(word >> 28);
                if (command == 0)
                {
                    Frame = (int)(word & 0xFFFF);
                    TimeLeft = (int)(word >> 16) & 0xFF;
                    Layer = (int)(word >> 24) & 0x3F;
                    Pc++;
                    break;
                }
                if (command == 2) { Pc = 0; continue; }
                if (command == 3) { Stopped = true; break; }
                Pc++;
            }
        }
        TimeLeft -= 2;
    }
}
