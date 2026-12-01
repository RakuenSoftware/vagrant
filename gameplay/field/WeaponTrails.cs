// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

/// <summary>One cubic-interpolated quad of a weapon trail ribbon in retail map coordinates.</summary>
public readonly record struct TrailQuad(
    int Strip,
    bool Subtract,
    Vector3 BaseA,
    Vector3 TipA,
    Vector3 BaseB,
    Vector3 TipB,
    Vector3 BaseColour,
    Vector3 TipColour);

/// <summary>
/// Authoritative 30 Hz weapon trail ring-buffer and cubic spline ribbon simulator (BATTLE.PRG 0x800ce174 / 0x800d1390).
/// Tracks active bone trails (newest 8 base/tip pairs), runs 8 fade-out frames after end, and emits half-step ribbon quads.
/// </summary>
public sealed class WeaponTrails
{
    public sealed class Entry
    {
        public required string ActorId;
        public int Part, Count, Strip, Ending = -1;
        public float Length;
        public Vector3 Colour;
        public bool Subtract;
        public readonly Vector3[] Bases = new Vector3[8], Tips = new Vector3[8];
    }

    private readonly List<Entry> _trails = new();
    private readonly List<TrailQuad> _quads = new();
    private readonly List<PortableTriangle> _triangles = new();

    public void PresentTo(
        IPortableFieldPresentation? field,
        string key,
        string? atlasTextureId,
        Vector2 atlasSize,
        Vector4[] strips,
        Func<string, int, float, (Vector3 Base, Vector3 Tip)?> sampleBone,
        float unitsPerMetre,
        uint layerMask)
    {
        if (field == null) return;
        _quads.Clear();
        Step(sampleBone, _quads);
        _triangles.Clear();
        float inv = 1f / unitsPerMetre;
        var size = atlasSize.X > 0 && atlasSize.Y > 0 ? atlasSize : Vector2.One;
        foreach (var q in _quads)
        {
            string? texId = q.Strip < strips.Length ? atlasTextureId : null;
            var strip = texId != null ? strips[q.Strip] : default;
            Vector2 Uv(float across, float along) => texId == null ? default : new((strip.X + across * strip.Z) / size.X, (strip.Y + along * strip.W) / size.Y);
            var blend = q.Subtract ? PortableFieldBlend.Subtract : PortableFieldBlend.Add;
            Vector3 Retail(Vector3 p) => new(p.X * inv, -p.Y * inv, -p.Z * inv);
            Vector3 baseA = Retail(q.BaseA), tipA = Retail(q.TipA), baseB = Retail(q.BaseB), tipB = Retail(q.TipB);
            var baseShade = new Vector4(q.BaseColour.X, q.BaseColour.Y, q.BaseColour.Z, 1f);
            var tipShade = new Vector4(q.TipColour.X, q.TipColour.Y, q.TipColour.Z, 1f);
            _triangles.Add(new(texId, blend, baseA, baseB, tipA, Uv(0, 0), Uv(0, 1), Uv(1, 0), baseShade, baseShade, tipShade));
            _triangles.Add(new(texId, blend, baseB, tipB, tipA, Uv(0, 1), Uv(1, 1), Uv(1, 0), baseShade, tipShade, tipShade));
        }
        field.DrawTriangles(key, CollectionsMarshal.AsSpan(_triangles), layerMask);
    }

    public int ActiveCount => _trails.Count;

    public void Clear() => _trails.Clear();

    /// <summary>Ends every currently running trail so it runs its 8-frame tail (0x800cf830).</summary>
    public void EndAll()
    {
        foreach (var trail in _trails)
            if (trail.Ending < 0) trail.Ending = 8;
    }

    /// <summary>Adds a new trail attached to <paramref name="actorId"/>'s bone <paramref name="part"/>.</summary>
    public void Add(string actorId, int part, float length, int style, (int Red, int Green, int Blue) rgb)
    {
        _trails.Add(new Entry
        {
            ActorId = actorId,
            Part = part,
            Length = length,
            Strip = style / 10,
            Colour = new Vector3(rgb.Red / 128f, rgb.Green / 128f, rgb.Blue / 128f),
            Subtract = style % 10 == 7,
        });
    }

    /// <summary>
    /// Advances all trails by one 30 Hz frame, sampling each trail's current (Base, Tip) via <paramref name="sampleBone"/>,
    /// and emits all ribbon quads into <paramref name="destination"/>.
    /// </summary>
    public void Step(Func<string, int, float, (Vector3 Base, Vector3 Tip)?> sampleBone, ICollection<TrailQuad> destination)
    {
        _trails.RemoveAll(trail => trail.Ending == 0);
        foreach (var trail in _trails)
        {
            if (trail.Ending > 0) trail.Ending--;
            if (sampleBone(trail.ActorId, trail.Part, trail.Length) is not var (boneBase, boneTip)) continue;
            Array.Copy(trail.Bases, 0, trail.Bases, 1, 7);
            Array.Copy(trail.Tips, 0, trail.Tips, 1, 7);
            trail.Bases[0] = boneBase;
            trail.Tips[0] = boneTip;
            trail.Count++;
            if (trail.Count < 4) continue;
            int gaps = Math.Min(trail.Count - 3, 5), quads = 2 * gaps + 1;
            for (int k = 0; k < quads; k++)
            {
                Vector3 baseA = CubicAt(trail.Bases, k), tipA = CubicAt(trail.Tips, k);
                Vector3 baseB = CubicAt(trail.Bases, k + 1), tipB = CubicAt(trail.Tips, k + 1);
                int count = 2 * gaps + 2 - k;
                Vector3 baseShade = trail.Colour * (count / 2 / 8f);
                Vector3 tipShade = trail.Colour * ((count - 1) / 2 / 8f);
                destination.Add(new TrailQuad(trail.Strip, trail.Subtract, baseA, tipA, baseB, tipB, baseShade, tipShade));
            }
        }
    }

    /// <summary>Cubic interpolation through the 4 places starting at gap g (BATTLE.PRG 0x800d1390).</summary>
    public static Vector3 CubicAt(Vector3[] kept, int halfStep)
    {
        int g = Math.Max(0, (halfStep - 2) / 2);
        float t = halfStep / 2f - g - 1;
        Vector3 p0 = kept[g], p1 = kept[g + 1], p2 = kept[g + 2], p3 = kept[g + 3];
        return -t * (t - 1) * (t - 2) / 6f * p0
            + (t + 1) * (t - 1) * (t - 2) / 2f * p1
            - (t + 1) * t * (t - 2) / 2f * p2
            + (t + 1) * t * (t - 1) / 6f * p3;
    }
}
