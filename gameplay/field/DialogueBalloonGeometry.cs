// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.Imaging;

namespace Wol.Games.Vagrant.Field;

/// <summary>Portable dialogue balloon geometry (vertices, polygon faces, outline edges, and open duration).</summary>
public sealed record DialogueBalloonMesh(Vector2[] Points, int[][] Faces, (int From, int To)[] Edges, int OpenFrames);

/// <summary>
/// Portable dialogue balloon mesh builder (BATTLE.PRG 0x800CCE54) and room light-map sampler (0x80098B38).
/// </summary>
public static class FieldGeometryHelpers
{
    public static DialogueBalloonMesh? BuildBalloon(
        JsonObject? shape,
        int flags,
        float width,
        float height,
        int? openFramesOverride)
    {
        if (shape == null || shape.Count == 0) return null;
        int frames = openFramesOverride ?? ((0x45A5 >> (((flags >> 4) & 3) * 4)) & 0xF) * 2;
        int flip = (flags >> 6) & 3, tail = (flags >> 12) & 15;
        if (shape["parts"] is not JsonArray parts || shape["vertices"] is not JsonArray vertices || shape["polygons"] is not JsonArray polygons)
            return null;
        int total = vertices.Count;
        int outline = (parts[0] as JsonArray)?[2]?.GetValue<int>() ?? 0;

        (int X, int Y) Flip(int x, int y) => ((flip & 2) != 0 ? 255 - x : x, (flip & 1) != 0 ? 255 - y : y);

        var points = new List<Vector2>(total);
        for (int i = 0; i < outline; i++)
        {
            var v = (JsonArray)vertices[i]!;
            var p = Flip(v[0]!.GetValue<int>(), v[1]!.GetValue<int>());
            points.Add(new Vector2(p.X * width / 256f, p.Y * height / 256f));
        }

        bool hasTail = tail >= 1 && tail < parts.Count;
        int attach = hasTail ? ((JsonArray)parts[tail]!)[0]!.GetValue<int>() : -1;
        var anchor = attach >= 0 ? (JsonArray)vertices[attach]! : null;
        for (int i = outline; i < total; i++)
        {
            var v = (JsonArray)vertices[i]!;
            var o = Flip(v[0]!.GetValue<int>(), v[1]!.GetValue<int>());
            int dx = (sbyte)(byte)o.X, dy = (sbyte)(byte)o.Y;
            var a = anchor != null ? Flip(anchor[0]!.GetValue<int>(), anchor[1]!.GetValue<int>()) : (X: 0, Y: 0);
            points.Add(new Vector2((dx + a.X) * width / 256f, (dy + a.Y) * height / 256f));
        }

        static int[] Indices(JsonArray polygon)
        {
            int p3 = polygon[3]!.GetValue<int>();
            return p3 != 0xFF
                ? new[] { polygon[0]!.GetValue<int>(), polygon[1]!.GetValue<int>(), polygon[2]!.GetValue<int>(), p3 }
                : new[] { polygon[0]!.GetValue<int>(), polygon[1]!.GetValue<int>(), polygon[2]!.GetValue<int>() };
        }

        var faces = new List<int[]>();
        foreach (var polygon in (JsonArray)polygons[0]!) faces.Add(Indices((JsonArray)polygon!));
        if (hasTail) foreach (var polygon in (JsonArray)polygons[tail]!) faces.Add(Indices((JsonArray)polygon!));

        var edges = new List<(int, int)>();
        int tailStart = outline;
        for (int part = 1; part < tail && hasTail; part++) tailStart += ((JsonArray)parts[part]!)[2]!.GetValue<int>();
        int resume = hasTail ? ((JsonArray)parts[tail]!)[1]!.GetValue<int>() : -1;
        int tailCount = hasTail ? ((JsonArray)parts[tail]!)[2]!.GetValue<int>() : 0;
        for (int n = 0; n < outline; n++)
        {
            int from = n;
            if (n == attach)
            {
                for (int k = 0; k < tailCount; k++) { edges.Add((from, tailStart + k)); from = tailStart + k; }
                edges.Add((from, resume));
                n = resume;
                if (n == 0) break;
                from = n;
            }
            edges.Add((from, (n + 1) % outline));
        }
        return new DialogueBalloonMesh(points.ToArray(), faces.ToArray(), edges.ToArray(), frames);
    }

    /// <summary>Barycentric PS1 light-map lookup (BATTLE.PRG 0x80098B38) for an actor at <paramref name="position"/>.</summary>
    public static Vector3 SampleLightMap(int[][] records, Vector3 defaultColour, Vector3 position)
    {
        int x = (int)position.X, z = (int)position.Z;
        foreach (var r in records)
        {
            if (x < r[0] || x > r[2] || z < r[1] || z > r[3]) continue;
            static long Nclip(long ax, long ay, long bx, long by, long cx, long cy) => ax * by + bx * cy + cx * ay - ax * cy - bx * ay - cx * by;
            long whole = Nclip(r[4], r[5], r[8], r[9], r[6], r[7]);
            if (whole <= 0) continue;
            long w0 = Nclip(x, z, r[8], r[9], r[6], r[7]);
            if (w0 < 0) continue;
            long w2 = Nclip(x, z, r[6], r[7], r[4], r[5]);
            if (w2 < 0) continue;
            long w1 = whole - w0 - w2;
            if (w1 < 0) continue;
            float Mix(int ch) => (r[10 + ch] * w0 + r[13 + ch] * w1 + r[16 + ch] * w2) / (float)whole;
            return new Vector3(Mix(0), Mix(1), Mix(2));
        }
        return defaultColour;
    }

    /// <summary>Builds retail's 320×224 vignette frame overlay (BATTLE.PRG 0x800f9df8) as an RGBA8 <see cref="RasterImage"/>.</summary>
    public static RasterImage BuildFrameOverlayRaster()
    {
        const int W = 320, H = 224;
        var pixels = new byte[W * H * 4];
        static float Swell(float step)
        {
            float at = ((step % 64f) + 64f) % 64f;
            int i = (int)at;
            float t = at - i;
            static float S(int n) => (64 + Math.Abs(8 - ((n + 8) & 15))) / 64f;
            float a = S(i), b = S((i + 1) % 64);
            return a + (b - a) * t;
        }
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float across = (x + 0.5f - 160f) / 1.375f, down = y + 0.5f - 112f;
                float swell = Swell(MathF.Atan2(across, down) / (MathF.PI * 2f) * 64f);
                float reach = MathF.Sqrt(across * across + down * down) / swell;
                float dx = x + 0.5f - 160f, dy = y + 0.5f - 112f;
                float exit = (dx == 0 && dy == 0) ? 0f : MathF.Min(dx != 0 ? 160f / MathF.Abs(dx) : float.MaxValue, dy != 0 ? 112f / MathF.Abs(dy) : float.MaxValue);
                float edge = exit * MathF.Sqrt(across * across + down * down) / swell;
                float level = reach < 96f ? 0f : reach < 128f ? (reach - 96f) / 32f * 0xA0 / 255f
                    : (0xA0 / 255f) + (1f - 0xA0 / 255f) * Math.Clamp((reach - 128f) / MathF.Max(1f, edge - 128f), 0f, 1f);
                byte v = (byte)Math.Clamp((int)MathF.Round(level * 255f), 0, 255);
                int idx = (y * W + x) * 4;
                pixels[idx] = pixels[idx + 1] = pixels[idx + 2] = v;
                pixels[idx + 3] = 255;
            }
        return new RasterImage(W, H, RasterFormat.Rgba8, pixels);
    }

    /// <summary>Builds the 128×128 radial shadow disc as an RGBA8 <see cref="RasterImage"/>.</summary>
    public static RasterImage BuildShadowDiscRaster()
    {
        const int Size = 128;
        var pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float dx = x + 0.5f - Size / 2f, dy = y + 0.5f - Size / 2f;
                float distance = MathF.Sqrt(dx * dx + dy * dy) / (Size / 2f);
                byte strength = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(1f - distance, 0f, 1f) * 255f), 0, 255);
                int idx = (y * Size + x) * 4;
                pixels[idx] = pixels[idx + 1] = pixels[idx + 2] = strength;
                pixels[idx + 3] = distance <= 1f ? (byte)255 : (byte)0;
            }
        return new RasterImage(Size, Size, RasterFormat.Rgba8, pixels);
    }

    /// <summary>Computes retail's floor shadow scale, slopes, floor height, and alpha (BATTLE.PRG 0x800B4B14).</summary>
    public static (float Scale, float SlopeX, float SlopeZ, float FloorY, float Alpha) ComputeShadow(
        Vector3 position, int shadowRadius, Vector3 light, Func<Vector3, float> floorHeight)
    {
        float floor = MathF.Max(floorHeight(position), position.Y);
        float radius = MathF.Max(20f, shadowRadius + (position.Y - floor) / 8f);
        float Slope(Vector3 step)
        {
            float before = floor - floorHeight(position - step), after = floorHeight(position + step) - floor;
            float rise = MathF.Abs(before) < MathF.Abs(after) ? before : after;
            return MathF.Abs(MathF.Atan2(rise, radius)) < 0x280 * (MathF.PI * 2f) / 4096f ? rise / radius : 0f;
        }
        float slopeX = Slope(new Vector3(radius, 0, 0)), slopeZ = Slope(new Vector3(0, 0, radius));
        float scale = radius / 64f;
        var l = light.X < 0 ? new Vector3(128, 128, 128) : light;
        float alpha = Math.Clamp((l.X + 2 * l.Y + l.Z) / 4f + 0x40, 0f, 255f) / 255f;
        return (scale, slopeX, slopeZ, floor - 1f, alpha);
    }
}

/// <summary>Room light-map and fallback floor-light sampler loaded lazily from the portable room JSON.</summary>
public sealed class RoomLightMap
{
    private (int[][] Records, Vector3 Colour)? _lightMap;
    private Dictionary<(int, int), List<(int Y, Vector3 Color)>>? _floorLight;
    private bool _hasLightMapKey;
    private bool _loaded;

    public void Clear()
    {
        _lightMap = null;
        _floorLight = null;
        _hasLightMapKey = false;
        _loaded = false;
    }

    public Vector3 Sample(JsonObject? room, bool roomLit, Vector3 position)
    {
        if (!roomLit) return new Vector3(128, 128, 128);
        if (!_loaded)
        {
            _loaded = true;
            _hasLightMapKey = room != null && room.ContainsKey("light_map");
            if (room?["light_map"] is JsonObject map && map["records"] is JsonArray records && map["colour"] is JsonArray colour && colour.Count >= 3)
            {
                var table = new int[records.Count][];
                for (int i = 0; i < records.Count; i++)
                {
                    var rec = records[i] as JsonArray;
                    table[i] = new int[rec?.Count ?? 0];
                    for (int k = 0; k < table[i].Length; k++) table[i][k] = rec![k]?.GetValue<int>() ?? 0;
                }
                _lightMap = (table, new Vector3(colour[0]?.GetValue<float>() ?? 0, colour[1]?.GetValue<float>() ?? 0, colour[2]?.GetValue<float>() ?? 0));
            }
            else if (!_hasLightMapKey && room?["floor_light"] is JsonArray floorLight)
            {
                _floorLight = new();
                foreach (var node in floorLight)
                {
                    if (node is not JsonArray entry || entry.Count < 6) continue;
                    var key = (entry[0]?.GetValue<int>() ?? 0, entry[1]?.GetValue<int>() ?? 0);
                    if (!_floorLight.TryGetValue(key, out var list)) _floorLight[key] = list = new();
                    list.Add((entry[2]?.GetValue<int>() ?? 0, new Vector3(entry[3]?.GetValue<float>() ?? 0, entry[4]?.GetValue<float>() ?? 0, entry[5]?.GetValue<float>() ?? 0)));
                }
            }
        }
        if (_lightMap is var (lightRecords, lightColour))
            return FieldGeometryHelpers.SampleLightMap(lightRecords, lightColour, position);
        if (_hasLightMapKey || _floorLight == null) return new Vector3(128, 128, 128);
        var tile = ((int)MathF.Floor(position.X / 128f), (int)MathF.Floor(position.Z / 128f));
        if (!_floorLight.TryGetValue(tile, out var floors) || floors.Count == 0) return new Vector3(64, 64, 64);
        var best = floors[0];
        foreach (var floor in floors) if (Math.Abs(floor.Y - position.Y) < Math.Abs(best.Y - position.Y)) best = floor;
        return best.Color;
    }
}
