// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// A room's authoritative collision map in retail map units (32-unit sub-cells, 128-unit tiles, y down):
/// floor and ceiling height layers, sub-cell floor marks, tile attribute words (stairs, pits, blocking classes,
/// zones, perception), zone links, and A* walking routes.
/// </summary>
public sealed class RoomCollision
{
    private float[] _heights = Array.Empty<float>();
    private long[] _attributes = Array.Empty<long>();
    private bool[] _marks = Array.Empty<bool>();
    private int[] _ceilings = Array.Empty<int>();
    private uint[] _zoneLinks = Array.Empty<uint>();

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int TileColumns => Columns / 4;
    public int TileRows => Rows / 4;

    public void Load(int columns, int rows, float[] heights, long[] attributes, bool[] marks, int[] ceilings, uint[]? zoneLinks = null)
    {
        Columns = columns;
        Rows = rows;
        _heights = heights;
        _attributes = attributes;
        _marks = marks;
        _ceilings = ceilings;
        _zoneLinks = zoneLinks ?? Array.Empty<uint>();
    }

    public void LoadFromJson(JsonObject? room)
    {
        var floor = room?["floor"] as JsonObject;
        int columns = floor?["columns"]?.GetValue<int>() ?? 0;
        int rows = floor?["rows"]?.GetValue<int>() ?? 0;
        var rawHeights = floor?["heights"] as JsonArray;
        var heights = new float[rawHeights?.Count ?? 0];
        for (int i = 0; i < heights.Length; i++) heights[i] = rawHeights![i]?.GetValue<float>() ?? 0;
        var rawAttributes = room?["tile_attributes"] as JsonArray;
        var attributes = new long[rawAttributes?.Count ?? 0];
        for (int i = 0; i < attributes.Length; i++) attributes[i] = rawAttributes![i]?.GetValue<long>() ?? 0;
        var rawMarks = floor?["marks"] as JsonArray;
        var marks = new bool[rawMarks?.Count ?? 0];
        for (int i = 0; i < marks.Length; i++) marks[i] = (rawMarks![i]?.GetValue<int>() ?? 0) != 0;
        var rawCeilings = floor?["ceilings"] as JsonArray;
        var ceilings = new int[rawCeilings?.Count ?? 0];
        for (int i = 0; i < ceilings.Length; i++) ceilings[i] = rawCeilings![i]?.GetValue<int>() ?? 0;
        var rawLinks = room?["zone_links"] as JsonArray;
        var links = new uint[rawLinks?.Count ?? 0];
        for (int i = 0; i < links.Length; i++) links[i] = (uint)(rawLinks![i]?.GetValue<long>() ?? 0);
        Load(columns, rows, heights, attributes, marks, ceilings, links);
    }

    /// <summary>A blocked tile has blocking class 5 (bits 10 to 12 of its attributes); unblocking makes it plain floor.</summary>
    public void BlockTile(int tileX, int tileZ, bool blocked)
    {
        int width = TileColumns, index = tileZ * width + tileX;
        if (tileX >= 0 && tileZ >= 0 && tileX < width && index >= 0 && index < _attributes.Length)
            _attributes[index] = (_attributes[index] & ~(7L << 10)) | (blocked ? 5L << 10 : 0);
    }

    public void ToggleTileBlock(int tileX, int tileZ)
    {
        int width = TileColumns, index = tileZ * width + tileX;
        if (tileX >= 0 && tileZ >= 0 && tileX < width && index >= 0 && index < _attributes.Length)
            _attributes[index] ^= 5L << 10;
    }

    public float TileCentreHeight(int tileX, int tileZ) =>
        _heights.Length == 0 ? 0 : _heights[Math.Clamp(tileZ * 4 + 2, 0, Rows - 1) * Columns + Math.Clamp(tileX * 4 + 2, 0, Columns - 1)];

    /// <summary>A ground collision tile's attribute word, or 0 outside the room.</summary>
    public long TileAttributes(int x, int z)
    {
        int width = TileColumns, depth = TileRows;
        if (x < 0 || z < 0 || x >= width || z >= depth || z * width + x >= _attributes.Length) return 0;
        return _attributes[z * width + x];
    }

    /// <summary>
    /// The ceiling over a map position (BATTLE.PRG 0x8008dd0c, its 15 bits taken signed), 0 off the collision map. A
    /// ceiling layer height below the map's zero plane marks no ceiling, which reads as 0xF810: 2032 above the plane.
    /// </summary>
    public int CeilingAt(int x, int z)
    {
        if (_ceilings.Length == 0 || (uint)(x >> 7) >= (uint)TileColumns || (uint)(z >> 7) >= (uint)TileRows) return 0;
        int ceiling = _ceilings[(z >> 5) * Columns + (x >> 5)];
        return ceiling > 0 ? -2032 : ceiling << 17 >> 17;
    }

    /// <summary>
    /// A sub-cell's floor as BATTLE.PRG's enemies read it (0x8008dc7c, at a map position): the height (y down) kept to
    /// 15 bits, with bit 15 the floor byte's flag, which reads as none; -32768 off the collision map.
    /// </summary>
    public short Sample(int x, int z)
    {
        if (_heights.Length == 0 || (uint)(x >> 7) >= (uint)TileColumns || (uint)(z >> 7) >= (uint)TileRows) return -32768;
        int i = (z >> 5) * Columns + (x >> 5);
        return (short)((int)_heights[i] & 0x7FFF | (i < _marks.Length && _marks[i] ? 0x8000 : 0));
    }

    /// <summary>
    /// A tile's floor as the enemies' map takes it (BATTLE.PRG 0x800e71dc, in <see cref="Sample"/>'s form): of its centre and the
    /// sixteen 32-unit points at its sub-cells' corners, the lowest by their 15-bit heights (those marked "no floor"
    /// as well), which keeps that sample's flag; but where any point reads none and no two-by-two block of them (all
    /// but the block of points (2, 2) to (3, 3)) is whole, the point (2, 2) alone.
    /// </summary>
    public short TileFloor(int x, int z)
    {
        int bx = x * 128, bz = z * 128;
        short best = Sample(bx + 64, bz + 64), centre = 0;
        int missing = 0;
        for (int i = 0; i < 16; i++)
        {
            short v = Sample(bx + (i >> 2) * 32, bz + (i & 3) * 32);
            if (i == 10) centre = v;
            if (v < 0) missing |= 1 << i;
            if (best << 17 >> 17 < v << 17 >> 17) best = v;
        }
        if (missing == 0) return best;
        int whole = ~missing;
        foreach (int k in new[] { 0, 1, 2, 4, 5, 6, 8, 9 }) if ((whole & 0x33 << k) == 0x33 << k) return best;
        return centre;
    }

    /// <summary>Whether whoever stands on a tile is perceived wherever it is (attribute bit 29).</summary>
    public bool Perceived(int x, int z) => (TileAttributes(x, z) >> 29 & 1) != 0;

    /// <summary>Whether a position is on a stair tile (attribute bit 5), where rises are not walls.</summary>
    public bool Stairs(Vector3 position) => (TileAttributes((int)MathF.Floor(position.X / 128), (int)MathF.Floor(position.Z / 128)) & 1 << 5) != 0;

    /// <summary>
    /// Whether a position is solid by its tile's blocking class (bits 10 to 12): 5 the whole tile, and 1 to 4 the
    /// half beyond a diagonal or an edge, by the position within the tile (fx, fz from 0 to 127).
    /// </summary>
    public bool Solid(Vector3 position)
    {
        int x = (int)MathF.Floor(position.X / 128), z = (int)MathF.Floor(position.Z / 128);
        float fx = position.X - x * 128, fz = position.Z - z * 128;
        return (TileAttributes(x, z) >> 10 & 7) switch
        {
            5 => true, 1 => fx + fz > 128, 2 => fx > fz, 3 => fx + fz < 128, 4 => fx < fz, _ => false,
        };
    }

    /// <summary>Whether a collision tile's blocking class (bits 10 to 12 of its attributes) is 5.</summary>
    public bool Blocked(int x, int z) => (TileAttributes(x, z) >> 10 & 7) == 5;

    /// <summary>The zone a tile is in (attribute bits 23 to 26), which enemies route between.</summary>
    public int TileZone(int x, int z) => (int)(TileAttributes(x, z) >> 23 & 15);

    /// <summary>The room's link from one zone to another, 0 for none.</summary>
    public uint ZoneLink(int to, int from)
    {
        int index = to * 16 + from;
        return (uint)index < (uint)_zoneLinks.Length ? _zoneLinks[index] : 0;
    }

    /// <summary>The room's floor height (retail y) under a map position, or <paramref name="position"/>.Y outside the room.</summary>
    public float FloorHeight(Vector3 position, Func<Vector3, float?>? platformTop = null, Func<Vector3, float?>? crateTop = null)
    {
        int x = (int)MathF.Floor(position.X / 32), z = (int)MathF.Floor(position.Z / 32);
        if (x < 0 || z < 0 || x >= Columns || z >= Rows) return position.Y;
        return platformTop?.Invoke(position) ?? crateTop?.Invoke(position) ?? _heights[z * Columns + x];
    }

    /// <summary>The floor height under a map position, or null where nothing can stand.</summary>
    public float? FloorAt(Vector3 position, Func<Vector3, float?>? platformTop = null, Func<Vector3, float?>? crateTop = null)
    {
        int x = (int)MathF.Floor(position.X / 32), z = (int)MathF.Floor(position.Z / 32);
        if (x < 0 || z < 0 || x >= Columns || z >= Rows) return null;
        if (platformTop?.Invoke(position) is { } platform) return platform;
        if (Solid(position)) return null;
        if (crateTop?.Invoke(position) is { } crate) return crate;
        // A pit has no landing at its encoded zero plane. Let the body pass retail's Y > 16 fall threshold.
        return (TileAttributes(x / 4, z / 4) & 1 << 17) != 0 ? 32 : _heights[z * Columns + x];
    }

    /// <summary>
    /// A walking route across the room's collision map from one map position to another, as the turning points of
    /// 16-unit route cells ending at <paramref name="to"/>; empty when none exists.
    /// </summary>
    public List<Vector3> Path(Vector3 from, Vector3 to, float maximumRise = FieldPlayer.StepHeight)
    {
        var route = new List<Vector3>();
        if (_heights.Length == 0) return route;
        int nativeColumns = Columns, columns = Columns * 2, rows = Rows * 2, cell = 16;
        var heights = _heights;
        float Height(int x, int z) => heights[(z / 2) * nativeColumns + x / 2];
        bool Inside(int x, int z) => x >= 0 && z >= 0 && x < columns && z < rows;
        var offsets = new Vector3[8];
        for (int i = 0; i < offsets.Length; i++) offsets[i] = new Vector3(MathF.Cos(i * MathF.PI / 4), 0, MathF.Sin(i * MathF.PI / 4)) * FieldPlayer.Radius;
        var clearance = new sbyte[columns * rows];
        bool Clear(int x, int z)
        {
            int index = z * columns + x;
            if (clearance[index] != 0) return clearance[index] > 0;
            clearance[index] = -1;
            var centre = new Vector3((x + 0.5f) * cell, Height(x, z), (z + 0.5f) * cell);
            if (Solid(centre)) return false;
            foreach (var offset in offsets)
            {
                var sample = centre + offset;
                int sx = (int)MathF.Floor(sample.X / cell), sz = (int)MathF.Floor(sample.Z / cell);
                if (!Inside(sx, sz) || Solid(sample) || centre.Y - Height(sx, sz) > maximumRise) return false;
            }
            clearance[index] = 1;
            return true;
        }
        (int, int) Cell(Vector3 p) => (Math.Clamp((int)MathF.Floor(p.X / cell), 0, columns - 1), Math.Clamp((int)MathF.Floor(p.Z / cell), 0, rows - 1));
        var start = Cell(from);
        var goal = Cell(to);
        var cost = new Dictionary<(int, int), float> { [start] = 0 };
        var came = new Dictionary<(int, int), (int, int)>();
        var open = new PriorityQueue<(int, int), float>();
        open.Enqueue(start, 0);
        bool found = false;
        var visited = new HashSet<(int, int)>();
        while (open.Count > 0)
        {
            var current = open.Dequeue();
            if (!visited.Add(current)) continue;
            if (current == goal) { found = true; break; }
            var (cx, cz) = current;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int nx = cx + dx, nz = cz + dz;
                    if (!Inside(nx, nz) || Height(cx, cz) - Height(nx, nz) > maximumRise || Blocked(nx / 8, nz / 8) && (nx / 8, nz / 8) != (goal.Item1 / 8, goal.Item2 / 8)) continue;
                    if ((nx, nz) != goal && !Clear(nx, nz)) continue;
                    if (dx != 0 && dz != 0 && (!Clear(cx + dx, cz) || !Clear(cx, cz + dz))) continue;
                    float next = cost[current] + (dx != 0 && dz != 0 ? 1.4142f : 1);
                    if (cost.TryGetValue((nx, nz), out var known) && known <= next) continue;
                    cost[(nx, nz)] = next;
                    came[(nx, nz)] = current;
                    open.Enqueue((nx, nz), next + new Vector2(goal.Item1 - nx, goal.Item2 - nz).Length());
                }
        }
        if (!found) return route;
        var cells = new List<(int, int)>();
        for (var c = goal; c != start; c = came[c]) cells.Add(c);
        cells.Reverse();
        (int, int)? direction = null;
        for (int i = 0; i < cells.Count - 1; i++)
        {
            var step = (cells[i + 1].Item1 - cells[i].Item1, cells[i + 1].Item2 - cells[i].Item2);
            if (step != direction && i > 0) route.Add(new Vector3((cells[i].Item1 + 0.5f) * cell, Height(cells[i].Item1, cells[i].Item2), (cells[i].Item2 + 0.5f) * cell));
            direction = step;
        }
        route.Add(to);
        return route;
    }
}
