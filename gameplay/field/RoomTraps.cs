// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// A room trap as BATTLE.PRG keeps it (12-byte records): its tile, level, type (16 is a save circle), location
/// (revealed flag for traps, destination id for save circles), whether it is revealed, and its floor panel fade (0..128).
/// </summary>
public sealed class RoomTrap
{
    public int X, Z, Level, Type, Location, Fade;
    public bool Revealed;
}

/// <summary>A visible trap panel ready for the renderer to draw on the floor at its tile.</summary>
public readonly record struct TrapPanelDraw(int X, int Z, int Fade, int Frame);

/// <summary>
/// Result of stepping onto a room tile that holds a trap or save circle.
/// </summary>
public readonly record struct TrapStepResult(bool IsSavePoint, int SavePointLocation, int TrapType, int TrapActionId);

/// <summary>
/// Owns a room's trap records, reveal/clear state, 30 Hz panel fade and animation clock, and tile trigger rules.
/// </summary>
public sealed class RoomTraps
{
    private readonly List<RoomTrap> _traps = new();
    private readonly List<PortableTriangle> _triangles = new();
    private int _panelClock;

    public void LoadFromJson(JsonObject? room, out string? panelTextureKey, out Vector4[] panelTiles)
    {
        Clear();
        panelTextureKey = null;
        panelTiles = Array.Empty<Vector4>();
        if (room?["traps"] is JsonArray traps)
        {
            foreach (var node in traps)
            {
                if (node is not JsonObject trap || trap["tile"] is not JsonArray tile || tile.Count < 2) continue;
                Add(tile[0]?.GetValue<int>() ?? 0, tile[1]?.GetValue<int>() ?? 0,
                    trap["level"]?.GetValue<int>() ?? 0, trap["type"]?.GetValue<int>() ?? 0, trap["location"]?.GetValue<int>() ?? 0);
            }
        }
        if (room?["trap_panel"] is JsonObject panel && panel["texture"]?.GetValue<string>() is { } texKey && panel["tiles"] is JsonArray tiles)
        {
            panelTextureKey = texKey;
            panelTiles = new Vector4[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                var r = tiles[i] as JsonArray;
                panelTiles[i] = new Vector4(r?[0]?.GetValue<float>() ?? 0, r?[1]?.GetValue<float>() ?? 0, r?[2]?.GetValue<float>() ?? 0, r?[3]?.GetValue<float>() ?? 0);
            }
        }
    }

    public void PresentPanelsTo(
        IPortableFieldPresentation? field,
        string key,
        string? textureId,
        Vector2 textureSize,
        Vector4[] tiles,
        bool trapsCleared,
        Func<Vector3, float?> floorAt,
        float unitsPerMetre,
        float pull,
        uint layerMask)
    {
        if (_traps.Count == 0 || field == null) return;
        _triangles.Clear();
        float inv = 1f / unitsPerMetre;
        var size = textureSize.X > 0 && textureSize.Y > 0 ? textureSize : Vector2.One;
        foreach (var draw in StepPanels(trapsCleared, tiles.Length))
        {
            float floor = floorAt(new Vector3(draw.X * 128, 0, draw.Z * 128)) ?? 0f;
            Vector3 Corner(int dx, int dz) => new((draw.X * 128 + dx) * inv, -floor * inv, -(draw.Z * 128 + dz) * inv);
            var tile = draw.Frame < tiles.Length ? tiles[draw.Frame] : default;
            Vector2 Uv(float u, float v) => new((tile.X + u * tile.Z) / size.X, (tile.Y + v * tile.W) / size.Y);
            float f = draw.Fade / 128f;
            var shade = new Vector4(f, f, f, 1f);
            Vector3 a = Corner(128, 128), b = Corner(0, 128), c = Corner(128, 0), d = Corner(0, 0);
            _triangles.Add(new(textureId, PortableFieldBlend.Add, a, b, c, Uv(1, 1), Uv(0, 1), Uv(1, 0), shade, shade, shade, pull));
            _triangles.Add(new(textureId, PortableFieldBlend.Add, b, d, c, Uv(0, 1), Uv(0, 0), Uv(1, 0), shade, shade, shade, pull));
        }
        field.DrawTriangles(key, CollectionsMarshal.AsSpan(_triangles), layerMask);
    }

    public IReadOnlyList<RoomTrap> All => _traps;

    /// <summary>How many of the room's traps are currently revealed.</summary>
    public int RevealedCount
    {
        get
        {
            int count = 0;
            foreach (var trap in _traps) if (trap.Revealed) count++;
            return count;
        }
    }

    public void Clear()
    {
        _traps.Clear();
        _panelClock = 0;
    }

    public void Add(int x, int z, int level, int type, int location)
    {
        _traps.Add(new RoomTrap
        {
            X = x,
            Z = z,
            Level = level,
            Type = type,
            Location = location,
            Revealed = type < 16 && location != 0,
        });
    }

    /// <summary>
    /// Tile centres (x, z in map units) of every non-save-circle trap in the room, for Eureka / Eye of Argon
    /// (BATTLE.PRG 0x80070cac). Returns empty when traps are cleared (flags 32 or 64).
    /// </summary>
    public List<(int X, int Z)> RevealTargets(bool cleared)
    {
        var targets = new List<(int, int)>();
        if (cleared) return targets;
        foreach (var trap in _traps)
            if (trap.Type < 16) targets.Add((trap.X * 128 + 64, trap.Z * 128 + 64));
        return targets;
    }

    /// <summary>
    /// Marks the first level-0 trap at the retail point's tile as revealed (BATTLE.PRG 0x8006cdd8 / 0x8008d438).
    /// Returns the revealed trap's tile coordinates so the host can mark the enemy AI grid, or null if none.
    /// </summary>
    public (int X, int Z)? MarkSeen(Vector3 point, bool cleared)
    {
        int x = (short)(int)point.X / 128, z = (short)(int)point.Z / 128;
        var trap = _traps.Find(t => t.X == x && t.Z == z && t.Level == 0);
        if (trap == null || cleared && trap.Type < 16) return null;
        trap.Revealed = true;
        return (trap.X, trap.Z);
    }

    /// <summary>Reveals all traps on a tile (BATTLE.PRG 0x8008deac) unless traps are cleared.</summary>
    public void RevealAt(int x, int z, bool cleared)
    {
        if (cleared) return;
        foreach (var trap in _traps) if (trap.X == x && trap.Z == z) trap.Revealed = true;
    }

    /// <summary>
    /// Evaluates stepping on tile (<paramref name="x"/>, <paramref name="z"/>): returns a save-point result for type 16,
    /// or reveals and returns the sprung trap's action (<c>type + 6</c>) when not cleared; null if nothing triggers.
    /// </summary>
    public TrapStepResult? StepOn(int x, int z, bool cleared, bool hasPlayer)
    {
        foreach (var trap in _traps)
        {
            if (trap.X != x || trap.Z != z) continue;
            if (trap.Type == 16) return new TrapStepResult(true, trap.Location, trap.Type, 0);
            if (!hasPlayer || cleared) return null;
            RevealAt(x, z, cleared);
            return new TrapStepResult(false, 0, trap.Type, trap.Type + 6);
        }
        return null;
    }

    /// <summary>
    /// Steps trap panel fades (30 Hz, BATTLE.PRG 0x8008df14): revealed traps climb 4/frame to 128, hidden/cleared fall
    /// 2/frame to 0, and returns the visible panels with their animation frame index (0, then 1..5 cycling every 4 frames).
    /// </summary>
    public List<TrapPanelDraw> StepPanels(bool cleared, int tileFrameCount)
    {
        var draws = new List<TrapPanelDraw>();
        if (_traps.Count == 0) return draws;
        bool shown = false;
        foreach (var trap in _traps)
        {
            trap.Fade = trap.Revealed && !cleared ? Math.Min(128, trap.Fade + 4) : Math.Max(0, trap.Fade - 2);
            if (trap.Fade == 0 || trap.Type >= 16) continue;
            if (!shown) { shown = true; _panelClock++; }
            int frame = _panelClock < 4 || tileFrameCount < 6 ? 0 : 1 + _panelClock / 4 % 5;
            draws.Add(new TrapPanelDraw(trap.X, trap.Z, trap.Fade, frame));
        }
        return draws;
    }
}
