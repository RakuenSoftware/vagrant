// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.Display;
using Wol.Engine.Imaging;

namespace Wol.Games.Vagrant.Field;

/// <summary>Portable geometry for one room in the bottom-right minimap (sub-section 14).</summary>
public sealed record MinimapRoomData(
    bool Current,
    Vector3[] Vertices,
    (int A, int B)[] Lines,
    (int A, int B)[] Edges,
    (int A, int B, int D, int E)[] Quads,
    (int A, int B, int C)[] Triangles,
    (int Vertex, int Flags, int Seal)[] Markers)
{
    public static void LoadRoomsFromJson(JsonArray? rooms, ICollection<(int Zone, int Map)> visited, List<MinimapRoomData> output)
    {
        output.Clear();
        if (rooms == null) return;
        static (int, int)[] Pairs(JsonArray? arr)
        {
            var res = new (int, int)[arr?.Count ?? 0];
            for (int i = 0; i < res.Length; i++) { var e = arr![i] as JsonArray; res[i] = (e?[0]?.GetValue<int>() ?? 0, e?[1]?.GetValue<int>() ?? 0); }
            return res;
        }
        for (int i = 0; i < rooms.Count; i++)
        {
            if (rooms[i] is not JsonObject room) continue;
            if (i != 0 && !visited.Contains((room["zone"]?.GetValue<int>() ?? 0, room["map"]?.GetValue<int>() ?? 0))) continue;
            var rawVerts = room["vertices"] as JsonArray;
            var verts = new Vector3[rawVerts?.Count ?? 0];
            for (int v = 0; v < verts.Length; v++) { var p = rawVerts![v] as JsonArray; verts[v] = new(p?[0]?.GetValue<float>() ?? 0, p?[1]?.GetValue<float>() ?? 0, p?[2]?.GetValue<float>() ?? 0); }
            var rawQuads = room["quads"] as JsonArray;
            var quads = new (int, int, int, int)[rawQuads?.Count ?? 0];
            for (int q = 0; q < quads.Length; q++) { var a = rawQuads![q] as JsonArray; quads[q] = (a?[0]?.GetValue<int>() ?? 0, a?[1]?.GetValue<int>() ?? 0, a?[2]?.GetValue<int>() ?? 0, a?[3]?.GetValue<int>() ?? 0); }
            var rawTris = room["triangles"] as JsonArray;
            var tris = new (int, int, int)[rawTris?.Count ?? 0];
            for (int t = 0; t < tris.Length; t++) { var a = rawTris![t] as JsonArray; tris[t] = (a?[0]?.GetValue<int>() ?? 0, a?[1]?.GetValue<int>() ?? 0, a?[2]?.GetValue<int>() ?? 0); }
            var rawMarkers = room["markers"] as JsonArray;
            var markers = new (int, int, int)[rawMarkers?.Count ?? 0];
            for (int m = 0; m < markers.Length; m++) { var a = rawMarkers![m] as JsonArray; markers[m] = (a?[0]?.GetValue<int>() ?? 0, a?[2]?.GetValue<int>() ?? 0, a?[3]?.GetValue<int>() ?? 0); }
            output.Add(new MinimapRoomData(i == 0, verts, Pairs(room["lines"] as JsonArray), Pairs(room["edges"] as JsonArray), quads, tris, markers));
        }
    }
}

/// <summary>
/// Portable 30 Hz state, 50-degree perspective projection, and 2D overlay composition for the field's
/// bottom-right minimap (BATTLE.PRG 0x8008AC78 / 0x80098F8C).
/// </summary>
public sealed class MinimapState
{
    public const float TiltCos = 2633f / 4096f, TiltSin = 3138f / 4096f, Depth = 256f, H = 512f;
    public const float AreaX = 216f, AreaY = 156f, AreaWidth = 96f, AreaHeight = 64f;

    private static readonly Rgba32 FloorColour = new(0, 127, 63, 128);
    private static readonly Rgba32 LineColour = new(0, 95, 47, 128);
    private static readonly Rgba32 EdgeColour = new(0, 127, 255, 128);
    private static readonly Rgba32 EntryColour = new(255, 0, 127, 255);
    private static readonly Rgba32 ExitColour = new(0, 127, 255, 255);
    private static readonly Rgba32 DoorColour = new(127, 127, 127, 255);

    public float Yaw { get; private set; }
    public bool Shown { get; private set; }
    public bool Drawn { get; private set; }
    public int Slide { get; private set; }
    public int Pulse { get; private set; }
    public int Blink { get; private set; }

    public bool BlinkOn => (Blink & 16) != 0;

    public (bool AreaDirty, bool FrameDirty) Set(bool shown, float yaw, bool drawn)
    {
        bool areaDirty = yaw != Yaw;
        bool frameDirty = drawn != Drawn;
        (Shown, Yaw, Drawn) = (shown, yaw, drawn);
        return (areaDirty, frameDirty);
    }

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

    public int DrawnRedShade => 128 - (int)(Math.Sin(Pulse * 256 * Math.Tau / 4096) * 4096) / 64;

    /// <summary>Computes the 5 border corner colours (quarter-strength additive) for the minimap frame.</summary>
    public Rgba32[] FrameColours()
    {
        if (Drawn)
        {
            int shade = DrawnRedShade;
            static Rgba32 Red(int r) => new((byte)(Math.Clamp(r, 0, 255) / 4), 0, 0, 255);
            return new[] { Red(shade), Red(shade + 32), Red(shade + 63), Red(shade + 32), Red(shade) };
        }
        return new[]
        {
            new Rgba32(0, 32, 0, 255), new Rgba32(0, 48, 0, 255), new Rgba32(0, 63, 0, 255),
            new Rgba32(0, 48, 0, 255), new Rgba32(0, 32, 0, 255),
        };
    }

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

    /// <summary>Composes the minimap rooms, floor polygons, outlines, and markers into an <see cref="OverlayLayer"/> in local area coordinates (96×64).</summary>
    public void ComposeArea(OverlayLayer layer, IReadOnlyList<MinimapRoomData> rooms, int entered, Func<int, bool> isFlagOpen, string cursorAtlasId)
    {
        layer.Clear();
        if (Slide <= 0 || rooms.Count == 0) return;
        layer.Pin(OverlayPin.Stretch);
        for (int r = rooms.Count - 1; r >= 0; r--)
        {
            var room = rooms[r];
            var points = new Vector2[room.Vertices.Length];
            for (int i = 0; i < points.Length; i++) points[i] = ProjectLocal(room.Vertices[i]);

            void EmitLines((int A, int B)[] list, Rgba32 colour)
            {
                var cols = new[] { colour, colour };
                foreach (var (a, b) in list)
                    if (a < points.Length && b < points.Length)
                        layer.Polyline(new[] { points[a], points[b] }, cols, 1f);
            }

            if (room.Current) EmitLines(room.Lines, LineColour);
            EmitLines(room.Edges, EdgeColour);
            if (!room.Current) continue;

            foreach (var (a, b, d, e) in room.Quads)
            {
                if (Math.Max(Math.Max(a, b), Math.Max(d, e)) >= points.Length) continue;
                layer.Polygon(new[] { points[a], points[b], points[d] }, FloorColour);
                layer.Polygon(new[] { points[a], points[d], points[e] }, FloorColour);
            }
            foreach (var (a, b, c) in room.Triangles)
            {
                if (a < points.Length && b < points.Length && c < points.Length)
                    layer.Polygon(new[] { points[a], points[b], points[c] }, FloorColour);
            }

            for (int index = 0; index < room.Markers.Length; index++)
            {
                var (vertex, rawFlags, seal) = room.Markers[index];
                if (vertex >= points.Length) continue;
                int flags = rawFlags | (index == entered ? 0x10 : 0);
                var at = new Vector2(MathF.Round(points[vertex].X - 0.5f), MathF.Round(points[vertex].Y - 0.5f));
                if (seal != 0 && !isFlagOpen(0x33F + seal))
                {
                    layer.Sprite(cursorAtlasId, 216, 152, 8, 8, at.X - 3, at.Y - 4, 8, 8);
                    continue;
                }
                Rgba32 colour;
                if ((flags & 0x10) != 0) { if (!BlinkOn) continue; colour = EntryColour; }
                else if ((flags & 4) != 0) colour = ExitColour;
                else if ((flags & 0x1F) == 0) colour = DoorColour;
                else continue;
                layer.Rect(at.X, at.Y - 1, 1, 3, colour);
                layer.Rect(at.X - 1, at.Y, 3, 1, colour);
            }
        }
    }

    /// <summary>Composes the minimap's additive border frame into an <see cref="OverlayLayer"/> pinned to the right edge.</summary>
    public void ComposeFrame(OverlayLayer layer)
    {
        layer.Clear();
        if (Slide <= 0) return;
        layer.Pin(OverlayPin.Right);
        var points = new[]
        {
            new Vector2(215.5f, 155.5f), new Vector2(313.5f, 155.5f),
            new Vector2(313.5f, 220.5f), new Vector2(215.5f, 220.5f), new Vector2(215.5f, 155.5f),
        };
        layer.Polyline(points, FrameColours(), 1f);
    }
}

/// <summary>Portable presenter driving <see cref="MinimapState"/> over two <see cref="IScreenOverlay"/> hosts (clipped area + right-pinned frame).</summary>
public sealed class MinimapPresenter
{
    private readonly MinimapState _state = new();
    private readonly List<MinimapRoomData> _rooms = new();
    private readonly IScreenOverlay _areaOverlay, _frameOverlay;
    private readonly OverlayLayer _areaLayer, _frameLayer;
    private Func<int, bool> _open = _ => true;
    private int _entered = -1;

    public MinimapPresenter(IScreenOverlay areaOverlay, IScreenOverlay frameOverlay, float visibleLines, float pixelAspect)
    {
        _areaOverlay = areaOverlay;
        _frameOverlay = frameOverlay;
        _areaLayer = new OverlayLayer { VirtualWidth = MinimapState.AreaWidth, VirtualHeight = MinimapState.AreaHeight, PixelAspect = 1f };
        _frameLayer = new OverlayLayer { VirtualWidth = 320f, VirtualHeight = visibleLines, PixelAspect = pixelAspect };
    }

    public void SetRooms(JsonArray? rooms, ICollection<(int Zone, int Map)> visited, Func<int, bool> open, int entered)
    {
        _open = open;
        _entered = entered;
        MinimapRoomData.LoadRoomsFromJson(rooms, visited, _rooms);
        RedrawArea();
    }

    public void Set(bool shown, float yaw, bool drawn)
    {
        var (areaDirty, frameDirty) = _state.Set(shown, yaw, drawn);
        if (areaDirty) RedrawArea();
        if (frameDirty) RedrawFrame();
    }

    public void Step30Hz()
    {
        var (areaDirty, frameDirty) = _state.Step30Hz();
        if (areaDirty) RedrawArea();
        if (frameDirty) RedrawFrame();
    }

    private void RedrawArea()
    {
        _state.ComposeArea(_areaLayer, _rooms, _entered, _open, "cursor");
        _areaOverlay.SetLayer("minimap", _areaLayer);
    }

    private void RedrawFrame()
    {
        _state.ComposeFrame(_frameLayer);
        _frameOverlay.SetLayer("minimap_frame", _frameLayer);
    }
}
