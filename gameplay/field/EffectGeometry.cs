// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Installation;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// A portable effect triangle: texture slot (-1 untextured, 0 atlas, &gt;0 VRAM page index), PS1 blend mode,
/// world-space corners, UVs, RGBA vertex colours, depth pull, and background layer flag.
/// </summary>
public readonly record struct EffectTriangle(
    int Texture,
    int Mode,
    Vector3 A,
    Vector3 B,
    Vector3 C,
    Vector2 Ua,
    Vector2 Ub,
    Vector2 Uc,
    Vector4 Ca,
    Vector4 Cb,
    Vector4 Cc,
    float Pull = 0,
    int Layer = 0);

/// <summary>Camera parameters needed for billboarded effect ribbons.</summary>
public readonly record struct EffectCamera(Vector3 Position, Vector3 Forward, float FovDegrees, float VisibleLines);

/// <summary>A single running trail ribbon inside a trail renderer.</summary>
public struct EffectTrailState
{
    public int Steps, Samples, Collapse, Current;
    public Vector3[] Points;
    public long Progress, Speed;
}

/// <summary>Mutable runtime state for one active PLG renderer attached to an effect instance.</summary>
public sealed class EffectRendererState
{
    public string Kind = "";
    public int[] Emitter = Array.Empty<int>();
    public int Lifetime, Age, Param;
    public bool Alive = true;
    // Texture animation (sprite program over frame table).
    public int Table, Program, Pc, TimeLeft, Record = -1;
    // Rings and surfaces.
    public int Radius, RadiusSpeed, Height, HeightSpeed, Angle;
    public int[] Factors = Array.Empty<int>();
    // Grids.
    public int XSpacing, XSpeed, ZSpacing, ZSpeed, XPhase, ZPhase, UScroll, VScroll;
    // Meshes.
    public Vector3 Rotation;
    // Trails and strands: four spline points each.
    public readonly List<Vector3[]> Splines = new();
    public readonly List<EffectTrailState> Trails = new();
    public int[] Fade = Array.Empty<int>();
    public int Repick;
    public readonly List<EffectTriangle> Triangles = new();
}

/// <summary>Read-only effect tables and host callbacks passed to <see cref="EffectGeometry"/>.</summary>
public sealed class EffectRendererContext
{
    public required IReadOnlyList<int[]> Curves { get; init; }
    public required int[][][] Frames { get; init; }
    public required uint[][] Programs { get; init; }
    public required Func<int, int> RecordBlend { get; init; }
    public required Func<int, int[]> RecordRect { get; init; }
    public required Vector2 AtlasSize { get; init; }
    public required IReadOnlyList<int[]> StandardColours { get; init; }
    public required IReadOnlyDictionary<string, int> Pages { get; init; }
    public required Func<int, Vector2> PageSize { get; init; }
    public required Func<int, int, int> RandomRange { get; init; }
    public required Func<float> RandomFloat { get; init; }
}

/// <summary>
/// Portable PLG renderers: geometry an effect's code draws beside its particles, from an emitter record (block 5) read
/// with the effect's curves at the renderer's age. Templates: rings closed (16 columns) and open (9), grids,
/// hemispherical surfaces (plain, mirrored and twisting), a split tetrahedron, spline trails and lightning strands.
/// Positions are map units (y down), angles 4096 a turn; a renderer's lifetime counts down to its end, 0 lasting until stopped.
/// </summary>
public static class EffectGeometry
{
    public static Vector3 RetailToWorld(Vector3 retail) =>
        new(retail.X / MapConversion.UnitsPerMetre, -retail.Y / MapConversion.UnitsPerMetre, -retail.Z / MapConversion.UnitsPerMetre);

    /// <summary>A PS1 blend's tint: half and half draws at half alpha, a quarter add at a quarter of the colour.</summary>
    public static Vector4 Tint(int mode, Vector4 colour) => mode switch
    {
        0 => new Vector4(colour.X, colour.Y, colour.Z, 0.5f),
        3 => colour * 0.25f,
        _ => colour,
    };

    public static EffectRendererState Create(string kind, int[] emitter, int lifetime, int parameter, IReadOnlyList<int[]> curves)
    {
        var r = new EffectRendererState { Kind = kind, Emitter = emitter, Lifetime = lifetime & 0xFF, Param = parameter };
        string template = kind.Split(':')[0];
        // Closed rings and surfaces take their texture animation from bytes 0xca and 0xcb; the others from 1 and 0.
        (r.Table, r.Program) = template is "closed_ring" or "surface" or "mirrored_surface" or "rotating_surface"
            ? (emitter[0xCA], emitter[0xCB])
            : (emitter[1], emitter[0]);
        if (template is "surface" or "mirrored_surface" or "rotating_surface")
        {
            int rows = template == "mirrored_surface" ? 9 : 5, curve = emitter[0xC7];
            r.Factors = new int[rows];
            for (int i = 0; i < rows; i++)
            {
                if (curve > 0 && curve <= curves.Count)
                {
                    int length = curves[curve - 1].Length, last = length >= 2 ? length - 1 : length;
                    int value = curves[curve - 1][Math.Min(curves[curve - 1].Length - 1, last * i / (rows - 1))] * 2;
                    r.Factors[i] = value == 256 ? 255 : value;
                }
                else r.Factors[i] = 255;
            }
        }
        if (template == "trail")
        {
            int samples = kind.EndsWith(":5", StringComparison.Ordinal) ? 5 : 9, curve = emitter[0xC7];
            r.Fade = new int[samples];
            for (int j = 0; j < samples; j++)
                r.Fade[j] = curve > 0 && curve <= curves.Count && curves[curve - 1].Length > 0
                    ? curves[curve - 1][Math.Min(curves[curve - 1].Length - 1, j * Math.Max(1, curves[curve - 1].Length - 1) / (samples - 1))]
                    : 128;
        }
        return r;
    }

    public static void Step(
        EffectRendererState r,
        EffectRendererContext ctx,
        Func<Vector3> targetPosition,
        Func<int, Vector3> anchorAt,
        EffectCamera? camera,
        Action<int, EffectParticle, int> fire)
    {
        r.Triangles.Clear();
        StepTexture(r, ctx);
        switch (r.Kind.Split(':')[0])
        {
            case "closed_ring": case "ring": RenderRing(r, ctx, targetPosition, anchorAt, fire); break;
            case "grid": RenderGrid(r, ctx, targetPosition, anchorAt); break;
            case "surface": case "mirrored_surface": RenderSurface(r, ctx, targetPosition, anchorAt); break;
            case "rotating_surface": RenderRotating(r, ctx, targetPosition, anchorAt); break;
            case "mesh": RenderMesh(r, ctx, targetPosition, anchorAt, fire); break;
            case "trail": RenderTrail(r, ctx, targetPosition, anchorAt, camera, fire); break;
            case "strands": RenderStrands(r, ctx, targetPosition, anchorAt, camera); break;
        }
        r.Age++;
        if (r.Lifetime > 0 && --r.Lifetime == 0) r.Alive = false;
    }

    private static void StepTexture(EffectRendererState r, EffectRendererContext ctx)
    {
        if (r.TimeLeft != 0) { r.TimeLeft -= 2; if (r.TimeLeft > 0) return; }
        if (r.Program >= ctx.Programs.Length) return;
        var words = ctx.Programs[r.Program];
        for (int guard = 0; guard < 64 && r.Pc < words.Length; guard++)
        {
            uint word = words[r.Pc];
            switch (word >> 28)
            {
                case 0:
                    if (r.Table < ctx.Frames.Length && ctx.Frames[r.Table] is var table && (word & 0xFFFF) < table.Length)
                        r.Record = table[(int)(word & 0xFFFF)][1];
                    r.TimeLeft = (int)(word >> 16) & 0x3FFF;
                    r.Pc++;
                    return;
                case 2: r.Pc = 0; continue;
                case 3: return;
                default: r.Pc++; continue;
            }
        }
    }

    private static int S16(int[] e, int at) => (short)(e[at] | e[at + 1] << 8);
    private static int At(EffectRendererState r, EffectRendererContext ctx, int at, int selector, int time = -1) =>
        EffectCurves.Lerp(S16(r.Emitter, at), S16(r.Emitter, at + 2), EffectCurves.Sample(ctx.Curves, r.Emitter[selector], time < 0 ? r.Age : time));
    private static Vector3 Triple(EffectRendererState r, EffectRendererContext ctx, int at, int selector, int time = -1) =>
        new(At(r, ctx, at, selector, time), At(r, ctx, at + 4, selector, time), At(r, ctx, at + 8, selector, time));
    private static (int, int) Pair(EffectRendererState r, EffectRendererContext ctx, int at, int selector, int time = -1) =>
        (At(r, ctx, at, selector, time), At(r, ctx, at + 4, selector, time));
    private static int RandomBetween(EffectRendererContext ctx, int a, int b) =>
        a == b ? a : ctx.RandomRange(Math.Min(a, b), Math.Max(a, b));
    private static float Rand(EffectRendererContext ctx, float low, float high) =>
        low + (high - low) * ctx.RandomFloat();
    private static float Sin(float angle) => MathF.Sin(angle * MathF.Tau / 4096f);
    private static float Cos(float angle) => MathF.Cos(angle * MathF.Tau / 4096f);

    private static Vector3 Centre(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, int time = -1)
    {
        var centre = Triple(r, ctx, 0x18, 8, time);
        int flags = r.Emitter[4] | r.Emitter[5] << 8 | r.Emitter[6] << 16;
        if ((flags & 7) == 1) centre += targetPosition();
        if ((flags & 7) == 2 || (flags & 0x20000) != 0) centre += anchorAt(r.Emitter[0xC8]);
        return centre;
    }

    private static int Doubled(EffectRendererState r, EffectRendererContext ctx, int channel) =>
        r.Emitter[0xC4 + channel] == 0 ? 128 : Math.Min(255, EffectCurves.Sample(ctx.Curves, r.Emitter[0xC4 + channel], r.Age) * 2);

    private static Vector4 RowColour(EffectRendererState r, EffectRendererContext ctx, int factor)
    {
        float Channel(int c) => (r.Emitter[0xC4 + c] == 0 ? factor : factor * EffectCurves.Sample(ctx.Curves, r.Emitter[0xC4 + c], r.Age) / 128) / 128f;
        return new Vector4(Channel(0), Channel(1), Channel(2), 1f);
    }

    private static Vector2[] Fractions(EffectRendererContext ctx, int record, Vector2[] f)
    {
        var result = new Vector2[f.Length];
        if (record < 0 || ctx.AtlasSize.X <= 0) return result;
        var rect = ctx.RecordRect(record);
        for (int i = 0; i < f.Length; i++)
            result[i] = new Vector2((rect[0] + rect[2] * f[i].X) / ctx.AtlasSize.X, (rect[1] + rect[3] * f[i].Y) / ctx.AtlasSize.Y);
        return result;
    }

    private static Vector2[] Page(EffectRendererContext ctx, int texture, Vector2[] texels)
    {
        var size = ctx.PageSize(texture);
        if (size.X <= 0 || size.Y <= 0) size = Vector2.One;
        var result = new Vector2[texels.Length];
        for (int i = 0; i < texels.Length; i++) result[i] = texels[i] / size;
        return result;
    }

    private static void Lattice(
        EffectRendererState r,
        EffectRendererContext ctx,
        Vector3[,] points,
        Vector4[] rows,
        Func<int, int, int, Vector2> uv,
        bool closed,
        int texture = 0,
        int mode = -1)
    {
        int rowCount = points.GetLength(0), columns = points.GetLength(1), blend = mode >= 0 ? mode : ctx.RecordBlend(r.Record);
        if (texture == 0 && r.Record < 0) return;
        for (int row = 0; row + 1 < rowCount; row++)
            for (int column = 0; column < (closed ? columns : columns - 1); column++)
            {
                int next = (column + 1) % columns;
                Vector3 p0 = RetailToWorld(points[row, column]);
                Vector3 p1 = RetailToWorld(points[row, next]);
                Vector3 p2 = RetailToWorld(points[row + 1, column]);
                Vector3 p3 = RetailToWorld(points[row + 1, next]);
                var f = new[] { uv(row, column, 0), uv(row, column, 1), uv(row + 1, column, 0), uv(row + 1, column, 1) };
                Vector2[] coordinates = texture == 0 ? Fractions(ctx, r.Record, f) : Page(ctx, texture, f);
                Vector4 top = Tint(blend, rows[row]), bottom = Tint(blend, rows[row + 1]);
                r.Triangles.Add(new EffectTriangle(texture, blend, p0, p1, p2, coordinates[0], coordinates[1], coordinates[2], top, top, bottom));
                r.Triangles.Add(new EffectTriangle(texture, blend, p1, p3, p2, coordinates[1], coordinates[3], coordinates[2], top, bottom, bottom));
            }
    }

    private static Vector4[] StandardRows(EffectRendererState r, EffectRendererContext ctx)
    {
        var colour = ctx.StandardColours.Count > 0 ? ctx.StandardColours[r.Emitter[0xC7] & 7] : new[] { 255, 255, 255 };
        return new[] { RowColour(r, ctx, colour[0]), RowColour(r, ctx, colour[1]), RowColour(r, ctx, colour[2]) };
    }

    private static void RenderRing(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, Action<int, EffectParticle, int> fire)
    {
        bool closed = r.Kind.StartsWith("closed", StringComparison.Ordinal);
        bool transposed = r.Kind.EndsWith("transposed", StringComparison.Ordinal);
        bool tiled = r.Kind.EndsWith("tiled", StringComparison.Ordinal);
        int textureColumns = r.Kind.EndsWith(":4", StringComparison.Ordinal) ? 4 : closed ? 16 : 8, columns = closed ? 16 : 9;
        float fraction = At(r, ctx, 0x30, 0x17) / 4096f;
        var centre = Centre(r, ctx, targetPosition, anchorAt);
        var extent = Triple(r, ctx, 0x24, 9);
        var growth = Triple(r, ctx, 0x4C, 0xD);
        var acceleration = Triple(r, ctx, 0x64, 0xE);
        var tilt = Triple(r, ctx, 0x34, 0xA);
        var (slow, fast) = Pair(r, ctx, 0xA4, 0xC);
        r.RadiusSpeed += (int)acceleration.X;
        r.Radius += (int)growth.X + r.RadiusSpeed;
        r.HeightSpeed += (int)acceleration.Y;
        r.Height += (int)growth.Y + r.HeightSpeed;
        float r0 = r.Radius + extent.X, r2 = r.Height + extent.Y, s = Sin(tilt.X), c = Cos(tilt.X);
        float h2 = r2 * s, r1 = r2 * fraction, h1 = r1 * s;
        r1 = r1 * c + r0;
        r2 = r2 * c + r0;
        float[] radius = { r0, r1, r2 }, height = { 0, h1, h2 };
        r.Angle += RandomBetween(ctx, slow, fast);
        var span = closed ? Vector3.Zero : Triple(r, ctx, 0x40, 0xB);
        var points = new Vector3[3, columns];
        for (int k = 0; k < columns; k++)
        {
            float angle = closed ? r.Angle + k * 256 : r.Angle + span.X * k / 8 - span.Y / 2 + span.Y * k / 8;
            for (int row = 0; row < 3; row++) points[row, k] = centre + new Vector3(radius[row] * Cos(angle), height[row], radius[row] * Sin(angle));
        }
        float[] rowV = { 0, fraction, 1 };
        int spread = closed ? 16 : 8;
        Lattice(r, ctx, points, StandardRows(r, ctx), (row, quad, side) =>
            tiled ? new Vector2(side, rowV[row]) :
            transposed ? new Vector2(rowV[row], (quad + side) / (float)spread) :
            new Vector2((quad % textureColumns + side) / (float)textureColumns, rowV[row]), closed);
        if (r.Emitter[3] > 0) fire(r.Emitter[3] - 1, new EffectParticle { Position = centre * 4096f }, r.Age);
    }

    private static (Vector3 Extent, Vector3 Growth, Vector3 Step, Vector3 Acceleration, Vector3 Jerk) Motion(EffectRendererState r, EffectRendererContext ctx) =>
        (Triple(r, ctx, 0x24, 9), Triple(r, ctx, 0x4C, 0xD), Triple(r, ctx, 0x58, 0xD), Triple(r, ctx, 0x64, 0xE), Triple(r, ctx, 0x70, 0xE));

    private static void Grow(EffectRendererState r, Vector3 growth, Vector3 acceleration)
    {
        r.HeightSpeed += (int)acceleration.Y;
        r.Height += (int)growth.Y + r.HeightSpeed;
        r.RadiusSpeed += (int)acceleration.X;
        r.Radius += (int)growth.X + r.RadiusSpeed;
    }

    private static void RenderGrid(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt)
    {
        var e = r.Emitter;
        var centre = Centre(r, ctx, targetPosition, anchorAt);
        var (extent, growth, step, acceleration, jerk) = Motion(r, ctx);
        var ripple = Triple(r, ctx, 0x34, 0xA);
        var phaseStep = Triple(r, ctx, 0x40, 0xB);
        var (rowPhaseX, rowPhaseZ) = Pair(r, ctx, 0xA4, 0xC);
        var (scrollU, scrollV) = Pair(r, ctx, 0x9C, 0x13);
        r.XSpeed += (int)acceleration.X;
        r.XSpacing += (int)growth.X + r.XSpeed;
        r.ZSpeed += (int)acceleration.Y;
        r.ZSpacing += (int)growth.Y + r.ZSpeed;
        r.XPhase += (int)phaseStep.X;
        r.ZPhase += (int)phaseStep.Y;
        float[] x = new float[9], z = new float[9];
        float offset = 0, spacing = extent.X + r.XSpacing, accel = 0;
        for (int i = 0; i < 5; i++) { x[4 - i] = centre.X - offset; x[4 + i] = centre.X + offset; offset += spacing; spacing += accel + step.X; accel += jerk.X; }
        offset = 0; spacing = extent.Y + r.ZSpacing; accel = 0;
        for (int i = 0; i < 5; i++) { z[4 - i] = centre.Z - offset; z[4 + i] = centre.Z + offset; offset += spacing; spacing += accel + step.Y; accel += jerk.Y; }
        var points = new Vector3[9, 9];
        float px = r.XPhase, pz = r.ZPhase;
        for (int row = 0; row < 9; row++)
        {
            float ax = px, az = pz;
            px += rowPhaseX; pz += rowPhaseZ;
            for (int column = 0; column < 9; column++)
            {
                points[row, column] = new Vector3(x[column] + Sin(ax) * ripple.X, centre.Y, z[row] + Cos(az) * ripple.Y);
                ax += phaseStep.X; az += phaseStep.Y;
            }
        }
        int width = Math.Max(1, S16(e, 0x94)), height = Math.Max(1, S16(e, 0x98));
        int u = S16(e, 0xAC) + r.UScroll, v = S16(e, 0xB0) + r.VScroll;
        r.UScroll = (r.UScroll + scrollU) % width;
        r.VScroll = (r.VScroll + scrollV) % height;
        string key = $"{e[0xCA] & 7}_{e[0xCB] & 7}_{(e[0xC7] >> 2) & 1}";
        if (!ctx.Pages.TryGetValue(key, out int texture)) return;
        var colour = new Vector4(Doubled(r, ctx, 0) / 128f, Doubled(r, ctx, 1) / 128f, Doubled(r, ctx, 2) / 128f, 1f);
        var rows = new Vector4[9];
        Array.Fill(rows, colour);
        Lattice(r, ctx, points, rows, (row, quad, side) => new Vector2(u + width * (quad + side) / 8f, v + height * row / 8f), false, texture, e[0xC7] & 3);
    }

    private static Vector3 Hemisphere(int ring, int k)
    {
        float elevation = ring * MathF.PI / 8f, around = k * MathF.PI / 8f;
        return new Vector3(MathF.Cos(elevation) * MathF.Cos(around), MathF.Sin(elevation), MathF.Cos(elevation) * MathF.Sin(around));
    }

    private static void RenderSurface(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt)
    {
        bool mirrored = r.Kind.StartsWith("mirrored", StringComparison.Ordinal);
        int rows = mirrored ? 9 : 5, textureColumns = r.Kind.EndsWith(":4", StringComparison.Ordinal) ? 4 : 16;
        var centre = Centre(r, ctx, targetPosition, anchorAt);
        var (extent, growth, step, acceleration, jerk) = Motion(r, ctx);
        Grow(r, growth, acceleration);
        float height = r.Height + extent.Y, radius = r.Radius + extent.X, radiusStep = 0, heightStep = 0;
        var points = new Vector3[rows, 16];
        var colours = new Vector4[rows];
        for (int row = 0; row < rows; row++)
        {
            int ring = mirrored ? (row < 5 ? 4 - row : row - 4) : row;
            float sign = mirrored && row >= 5 ? -1 : 1;
            for (int k = 0; k < 16; k++)
            {
                var unit = Hemisphere(ring, k);
                points[row, k] = centre + new Vector3(unit.X * radius, sign * unit.Y * height, unit.Z * radius);
            }
            radiusStep += jerk.X; radius += radiusStep + step.X;
            heightStep += jerk.Y; height += heightStep + step.Y;
            colours[row] = RowColour(r, ctx, r.Factors[row]);
        }
        Lattice(r, ctx, points, colours, (row, quad, side) => new Vector2((quad % textureColumns + side) / (float)textureColumns, row / (float)(rows - 1)), true);
    }

    private static void RenderRotating(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt)
    {
        int textureColumns = r.Kind.EndsWith(":4", StringComparison.Ordinal) ? 4 : 16;
        var centre = Centre(r, ctx, targetPosition, anchorAt);
        var (extent, growth, step, acceleration, jerk) = Motion(r, ctx);
        var twist = Triple(r, ctx, 0x40, 0xB);
        var (slow, fast) = Pair(r, ctx, 0xA4, 0xC);
        Grow(r, growth, acceleration);
        float height = r.Height + extent.Y, radius = r.Radius + extent.X;
        r.Angle += RandomBetween(ctx, slow, fast);
        float angle = r.Angle, angleSpeed = 0, angleAccel = 0, heightStep = 0, radiusStep = 0, heightAt = 0;
        var points = new Vector3[5, 16];
        var colours = new Vector4[5];
        for (int row = 0; row < 5; row++)
        {
            for (int k = 0; k < 16; k++) points[row, k] = centre + new Vector3(radius * Cos(angle + k * 256), heightAt, radius * Sin(angle + k * 256));
            heightStep += jerk.Y; height += heightStep + step.Y; heightAt += height;
            radiusStep += jerk.X; radius += radiusStep + step.X;
            angleAccel += twist.Z; angleSpeed += angleAccel + twist.Y; angle += angleSpeed + twist.X;
            colours[row] = RowColour(r, ctx, r.Factors[row]);
        }
        Lattice(r, ctx, points, colours, (row, quad, side) => new Vector2((quad % textureColumns + side) / (float)textureColumns, row / 4f), true);
    }

    private static void RenderMesh(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, Action<int, EffectParticle, int> fire)
    {
        if (r.Record < 0) return;
        var centre = Centre(r, ctx, targetPosition, anchorAt);
        var corners = Triple(r, ctx, 0x24, 9);
        var middles = Triple(r, ctx, 0x88, 0x10);
        var baseAngles = Triple(r, ctx, 0x34, 0xA);
        r.Rotation += Triple(r, ctx, 0x40, 0xB);
        var angles = r.Rotation + baseAngles;
        float rim = 0.7698f;
        var tetra = new[]
        {
            new Vector3(0, -1, 0),
            new Vector3(rim, 1 / 3f, 0),
            new Vector3(rim * Cos(1365.33f), 1 / 3f, rim * Sin(1365.33f)),
            new Vector3(rim * Cos(2730.67f), 1 / 3f, rim * Sin(2730.67f)),
        };
        Vector3 Corner(int i) => tetra[i] * corners;
        Vector3 Middle(int a, int b) => (tetra[a] + tetra[b]) / 2f * middles;
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X * MathF.Tau / 4096f);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y * MathF.Tau / 4096f);
        var qz = Quaternion.CreateFromAxisAngle(-Vector3.UnitZ, angles.Z * MathF.Tau / 4096f);
        Vector3 Place(Vector3 local)
        {
            var rotated = Vector3.Transform(Vector3.Transform(Vector3.Transform(local, qx), qy), qz);
            return RetailToWorld(centre + rotated);
        }
        var cornerColour = new Vector4(Doubled(r, ctx, 0) / 128f, Doubled(r, ctx, 1) / 128f, Doubled(r, ctx, 2) / 128f, 1f);
        float Middling(int at) => (S16(r.Emitter, at) == 0 ? 128 : Math.Min(255, EffectCurves.Sample(ctx.Curves, S16(r.Emitter, at), r.Age) * 2)) / 128f;
        var middleColour = new Vector4(Middling(0x4C), Middling(0x50), Middling(0x54), 1f);
        int blend = ctx.RecordBlend(r.Record);
        Vector4 cc = Tint(blend, cornerColour), mc = Tint(blend, middleColour);
        var uv = Fractions(ctx, r.Record, new[] { new Vector2(0.5f, 0), new Vector2(0.25f, 0.5f), new Vector2(0.75f, 0.5f), new Vector2(0, 1), new Vector2(0.5f, 1), new Vector2(1, 1) });
        foreach (var (a, b, c) in new[] { (0, 1, 2), (0, 2, 3), (0, 3, 1), (1, 3, 2) })
        {
            Vector3 pa = Place(Corner(a)), pb = Place(Corner(b)), pc = Place(Corner(c)), ab = Place(Middle(a, b)), bc = Place(Middle(b, c)), ca = Place(Middle(c, a));
            r.Triangles.Add(new EffectTriangle(0, blend, pa, ab, ca, uv[0], uv[1], uv[2], cc, mc, mc));
            r.Triangles.Add(new EffectTriangle(0, blend, ab, bc, ca, uv[1], uv[4], uv[2], mc, mc, mc));
            r.Triangles.Add(new EffectTriangle(0, blend, ab, pb, bc, uv[1], uv[3], uv[4], mc, cc, mc));
            r.Triangles.Add(new EffectTriangle(0, blend, ca, bc, pc, uv[2], uv[4], uv[5], mc, mc, cc));
        }
        if (r.Emitter[3] > 0) fire(r.Emitter[3] - 1, new EffectParticle { Position = centre * 4096f }, r.Age);
    }

    private static void PickEnds(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, int count, int time)
    {
        int flags = r.Emitter[4] | r.Emitter[5] << 8 | r.Emitter[6] << 16;
        var centre = Centre(r, ctx, targetPosition, anchorAt, time);
        var extent = Triple(r, ctx, 0x24, 9, time);
        var target = Triple(r, ctx, 0x7C, 0xF, time);
        var jitter = Triple(r, ctx, 0x88, 0x10, time);
        if ((flags & 0x1C0) == 0xC0) target += anchorAt(r.Emitter[0xC9]);
        else if ((flags & 0x1C0) == 0x80) target += targetPosition();
        r.Splines.Clear();
        for (int i = 0; i < count; i++)
        {
            Vector3 start;
            switch (flags & 0x38)
            {
                case 0:
                {
                    float a = ctx.RandomFloat() * 4096f, b = ctx.RandomFloat() * 4096f;
                    start = new Vector3(extent.X * Cos(b) * Cos(a), extent.Y * Cos(b) * Sin(a), extent.Z * Sin(b));
                    break;
                }
                case 8:
                {
                    float sx = Rand(ctx, -extent.X, extent.X);
                    float sy = Rand(ctx, -extent.Y, extent.Y);
                    float sz = Rand(ctx, -extent.Z, extent.Z);
                    float sign = ctx.RandomFloat() < 0.5f ? -1f : 1f;
                    int axis = ctx.RandomRange(0, 2);
                    start = axis switch
                    {
                        0 => new Vector3(sign * extent.X, sy, sz),
                        1 => new Vector3(sx, sign * extent.Y, sz),
                        _ => new Vector3(sx, sy, sign * extent.Z),
                    };
                    break;
                }
                default:
                {
                    int sides = (flags & 0x38) == 48 ? Math.Max(1, r.Emitter[0xCA]) : 4;
                    float angle = ctx.RandomRange(0, sides - 1) * 4096f / sides + 512f;
                    start = new Vector3(Cos(angle) * extent.X, 0, Sin(angle) * extent.Z);
                    break;
                }
            }
            var end = target + new Vector3(Rand(ctx, -jitter.X, jitter.X), Rand(ctx, -jitter.Y, jitter.Y), Rand(ctx, -jitter.Z, jitter.Z));
            r.Splines.Add(new[] { centre + start, Vector3.Zero, Vector3.Zero, end });
        }
    }

    private static void PickControls(EffectRendererState r, EffectRendererContext ctx, int time)
    {
        foreach (var points in r.Splines)
        {
            var line = points[3] - points[0];
            float length = line.Length();
            var (along0, along1) = Pair(r, ctx, 0xA4, 0xC, time);
            var (radius0, spread0) = Pair(r, ctx, 0x94, 0x12, time);
            var (radius1, spread1) = Pair(r, ctx, 0x98, 0x13, time);
            var angles = Triple(r, ctx, 0x34, 0xA, time);
            var spreads = Triple(r, ctx, 0x40, 0xB, time);
            var shares = Triple(r, ctx, 0x4C, 0xD, time);
            float z0 = length * (along0 + (shares.X != 0 ? Rand(ctx, 0, shares.X) - shares.X / 2 : 0)) / 256f;
            float z1 = length + length * (along1 + (shares.Y != 0 ? Rand(ctx, 0, shares.Y) - shares.Y / 2 : 0)) / 256f;
            float a0 = angles.X + (spreads.X != 0 ? Rand(ctx, -spreads.X, spreads.X) : 0);
            float a1 = angles.Y + (spreads.Y != 0 ? Rand(ctx, -spreads.Y, spreads.Y) : 0);
            float rr0 = radius0 + (spread0 != 0 ? Rand(ctx, 0, spread0) : 0);
            float rr1 = radius1 + (spread1 != 0 ? Rand(ctx, 0, spread1) : 0);
            var forward = length > 0 ? line / length : -Vector3.UnitZ;
            var sideRaw = Vector3.Cross(forward, MathF.Abs(forward.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            var side = sideRaw.LengthSquared() > 0 ? Vector3.Normalize(sideRaw) : Vector3.UnitX;
            var up = Vector3.Cross(side, forward);
            points[1] = points[0] + side * (Cos(a0) * rr0) + up * (Sin(a0) * rr0) + forward * z0;
            points[2] = points[0] + side * (Cos(a1) * rr1) + up * (Sin(a1) * rr1) + forward * z1;
        }
    }

    public static Vector3 Spline(Vector3[] p, float t)
    {
        float w0 = -t * (t - 1) * (t - 2) / 6f;
        float w1 = (t + 1) * (t - 1) * (t - 2) / 2f;
        float w2 = -(t + 1) * t * (t - 2) / 2f;
        float w3 = (t + 1) * t * (t - 1) / 6f;
        return p[0] * w0 + p[1] * w1 + p[2] * w2 + p[3] * w3;
    }

    private static void Ribbon(
        EffectRendererState r,
        EffectRendererContext ctx,
        EffectCamera? camera,
        IList<Vector3> retailPoints,
        IList<float> halfWidths,
        IList<float> texture,
        IList<Vector4> colours,
        int mode,
        bool textured = true)
    {
        if (camera is not { } cam || retailPoints.Count < 2 || textured && r.Record < 0) return;
        var points = new Vector3[retailPoints.Count];
        for (int i = 0; i < points.Length; i++) points[i] = RetailToWorld(retailPoints[i]);
        float tanHalf = MathF.Tan(cam.FovDegrees * MathF.PI / 360f);
        float Pixel(Vector3 p) => 2f * MathF.Max(0.01f, Vector3.Distance(cam.Position, p)) * tanHalf / cam.VisibleLines;
        var view = cam.Forward;
        Vector3 Side(int i)
        {
            var along = points[Math.Min(points.Length - 1, i + 1)] - points[Math.Max(0, i - 1)];
            var side = Vector3.Cross(along, view);
            return side.LengthSquared() > 0 ? Vector3.Normalize(side) * halfWidths[i] * Pixel(points[i]) : Vector3.Zero;
        }
        for (int i = 0; i + 1 < points.Length; i++)
        {
            Vector3 s0 = Side(i), s1 = Side(i + 1);
            Vector3 p0 = points[i] + s0, p1 = points[i + 1] + s1, p2 = points[i] - s0, p3 = points[i + 1] - s1;
            var f = new[] { new Vector2(texture[i], 0), new Vector2(texture[i + 1], 0), new Vector2(texture[i], 1), new Vector2(texture[i + 1], 1) };
            var uv = textured ? Fractions(ctx, r.Record, f) : new Vector2[4];
            Vector4 c0 = Tint(mode, colours[i]), c1 = Tint(mode, colours[i + 1]);
            int sheet = textured ? 0 : -1;
            r.Triangles.Add(new EffectTriangle(sheet, mode, p0, p1, p2, uv[0], uv[1], uv[2], c0, c1, c0));
            r.Triangles.Add(new EffectTriangle(sheet, mode, p1, p3, p2, uv[1], uv[3], uv[2], c1, c1, c0));
        }
    }

    private static void RenderTrail(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, EffectCamera? camera, Action<int, EffectParticle, int> fire)
    {
        int samples = r.Fade.Length;
        if (r.Trails.Count == 0 && r.Age == 0)
        {
            int count = Math.Clamp(S16(r.Emitter, 0xC0), 1, 8);
            PickEnds(r, ctx, targetPosition, anchorAt, count, 0);
            PickControls(r, ctx, 0);
            int low = EffectCurves.Lerp(S16(r.Emitter, 0xB4), S16(r.Emitter, 0xB6), 0);
            int high = EffectCurves.Lerp(S16(r.Emitter, 0xB8), S16(r.Emitter, 0xBA), 0);
            long speed = (long)EffectCurves.Lerp(S16(r.Emitter, 0x30), S16(r.Emitter, 0x32), 0) * 4096;
            foreach (var spline in r.Splines)
            {
                int steps = Math.Max(1, RandomBetween(ctx, low, high));
                var points = new Vector3[samples];
                points[0] = spline[0];
                r.Trails.Add(new EffectTrailState { Steps = steps, Samples = 1, Collapse = samples - 1, Current = 0, Points = points, Progress = 0, Speed = speed });
            }
        }
        const long One = 4096;
        for (int i = 0; i < r.Trails.Count; i++)
        {
            var t = r.Trails[i];
            if (t.Collapse == 0) continue;
            if (r.Age >= t.Steps)
            {
                t.Collapse--;
                if (t.Collapse < t.Steps) t.Samples = Math.Max(0, t.Samples - 1);
            }
            else
            {
                long left = t.Steps - r.Age;
                t.Speed += (6 * One * One - t.Progress * 2) / (left * left) - t.Speed * 2 / left;
                t.Progress += t.Speed;
                t.Current = (t.Current + 1) % samples;
                t.Points[t.Current] = Spline(r.Splines[i], t.Progress / 4096f / 4096f - 1f);
                if (t.Samples < samples) t.Samples++;
            }
            r.Trails[i] = t;
        }
        float width = Triple(r, ctx, 0x64, 0xE).X / 2f;
        var colour = new Vector4(Doubled(r, ctx, 0) / 128f, Doubled(r, ctx, 1) / 128f, Doubled(r, ctx, 2) / 128f, 1f);
        int mode = ctx.RecordBlend(r.Record);
        foreach (var t in r.Trails)
        {
            if (t.Samples < 2) continue;
            var points = new List<Vector3>(t.Samples);
            var widths = new List<float>(t.Samples);
            var texture = new List<float>(t.Samples);
            var colours = new List<Vector4>(t.Samples);
            for (int j = 0, sample = t.Current; j < t.Samples; j++, sample = (sample + samples - 1) % samples)
            {
                points.Add(t.Points[sample]);
                widths.Add(width);
                int fade = Math.Max(0, t.Collapse - j);
                texture.Add(fade / (float)(samples - 1));
                float scale = r.Fade[Math.Min(samples - 1, fade)] / 128f;
                colours.Add(new Vector4(colour.X * scale, colour.Y * scale, colour.Z * scale, colour.W * scale));
            }
            Ribbon(r, ctx, camera, points, widths, texture, colours, mode);
            if (r.Emitter[3] > 0) fire(r.Emitter[3] - 1, new EffectParticle { Position = t.Points[t.Current] * 4096f }, r.Age);
        }
    }

    private static void RenderStrands(EffectRendererState r, EffectRendererContext ctx, Func<Vector3> targetPosition, Func<int, Vector3> anchorAt, EffectCamera? camera)
    {
        bool lines = r.Kind.EndsWith("lines", StringComparison.Ordinal);
        int count = Math.Clamp(At(r, ctx, 0xC0, 0x16), 0, 8);
        if (r.Repick <= 0 || r.Splines.Count != count)
        {
            PickEnds(r, ctx, targetPosition, anchorAt, count, r.Age);
            r.Repick = S16(r.Emitter, 0x74);
        }
        r.Repick--;
        PickControls(r, ctx, r.Age);
        int jitter = Math.Max(1, At(r, ctx, 0x30, 0x17));
        var widthRange = Triple(r, ctx, 0x64, 0xE);
        var colour = new Vector4(Doubled(r, ctx, 0) / 128f, Doubled(r, ctx, 1) / 128f, Doubled(r, ctx, 2) / 128f, 1f);
        int mode = lines ? 1 : ctx.RecordBlend(r.Record);
        foreach (var spline in r.Splines)
        {
            var points = new List<Vector3>(9) { spline[0] };
            var places = new List<float>(9) { 0f };
            for (int s = 1; s < 8; s++)
            {
                float t = s * 3f / 8f + (ctx.RandomRange(0, jitter - 1) - jitter / 2) / 4096f;
                points.Add(Spline(spline, t - 1f));
                places.Add(t / 3f);
            }
            points.Add(spline[3]);
            places.Add(1f);
            var widths = new List<float>(points.Count);
            var colours = new List<Vector4>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                widths.Add(lines ? 0.5f : widthRange.X / 2f + (widthRange.Y != 0 ? Rand(ctx, 0, widthRange.Y) / 2f : 0));
                colours.Add(colour);
            }
            Ribbon(r, ctx, camera, points, widths, places, colours, mode, !lines);
        }
    }
}
