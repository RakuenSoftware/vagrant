// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Numerics;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// BATTLE.PRG's 32x32 enemy navigation grid (0x800f58b8 / 0x800f58d0): tile attribute flags, 64-unit floor heights,
/// resting crate stacks (bits 10..12), pit-edge flood fill, walled-step bitmaps, room bounds, and flyer ceiling.
/// </summary>
public sealed class BattleNavGrid
{
    /// <summary>The eight retail compass directions (0 N, 1 NW, 2 W, 3 SW, 4 S, 5 SE, 6 E, 7 NE).</summary>
    public static readonly (int X, int Z)[] Directions =
    {
        (0, -1), (-1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1), (1, 0), (1, -1),
    };

    private static readonly int[] TowardTable = { 1, 0, 7, 2, -1, 6, 3, 4, 5 };

    private ushort[]? _cells;
    private readonly ushort[] _floors = new ushort[1024];
    private byte[]? _walls;

    public bool IsSurveyed => _cells != null;
    public int Width { get; private set; }
    public int Depth { get; private set; }
    public int Ceiling { get; private set; }
    public (int MaxX, int MaxZ, int MinX, int MinZ) Bounds { get; private set; }
    public byte[]? Walls => _walls;

    /// <summary>Steps one tile in retail direction <paramref name="direction"/> (0..7).</summary>
    public static (int X, int Z) Step((int X, int Z) tile, int direction) =>
        (tile.X + Directions[direction].X, tile.Z + Directions[direction].Z);

    /// <summary>The retail direction (0..7) for a single-tile delta, or -1 for none/out-of-range.</summary>
    public static int Toward(int dx, int dz) =>
        dx is < -1 or > 1 || dz is < -1 or > 1 ? -1 : TowardTable[(dz + 1) * 3 + dx + 1];

    /// <summary>
    /// Surveys a room into the 32x32 AI navigation grid (BATTLE.PRG 0x800e6f9c): folds tile attributes, floor heights,
    /// level-0 traps (unless cleared), flood-fills pit floors from cardinal neighbours, and stores bounds, walls, and ceiling.
    /// </summary>
    public void Survey(
        int width,
        int depth,
        Func<int, int, long> tileAttributes,
        Func<int, int, int> tileFloor,
        Func<int, int, int> sample,
        IReadOnlyList<(int X, int Z, int Level, int Type, int Value)> traps,
        bool trapsCleared,
        (int MaxX, int MaxZ, int MinX, int MinZ)? bounds,
        byte[]? walls,
        int ceilingSteps)
    {
        _cells = new ushort[1024];
        Array.Clear(_floors);
        Width = width;
        Depth = depth;
        int cell = 0;
        for (int i = 0; i < 1024; i++)
        {
            int x = i & 31, z = i >> 5;
            if ((uint)x >= (uint)Width || (uint)z >= (uint)Depth)
            {
                cell |= 0x8000;
                _cells[i] = (ushort)cell;
                continue;
            }
            long t = tileAttributes(x, z);
            cell = (int)(t >> 23 & 15)
                | (int)(t >> 27 & 1) << 4
                | (int)(t >> 17 & 1) << 5
                | (int)(t >> 28 & 1) << 6
                | (int)(t >> 31 & 1) << 11
                | (int)(t >> 30 & 1) << 12
                | (int)(t >> 29 & 1) << 13;
            _floors[i] = (ushort)(tileFloor(x, z) >> 6 & 0x3FF);
            if (!trapsCleared)
            {
                for (int ti = 0; ti < traps.Count; ti++)
                {
                    var trap = traps[ti];
                    if (trap.X != x || trap.Z != z || trap.Level != 0) continue;
                    int type = trap.Type & 0xFFFF, kind = trap.Value & 0xFFFF;
                    if (type < 16 && kind < 2) cell |= 1 << (8 + kind);
                    break;
                }
            }
            _cells[i] = (ushort)cell;
        }
        // Flood-fill pit floors from the first clear cardinal neighbour (BATTLE.PRG 0x800e6098).
        for (int z = 0; z < 32; z++)
            for (int x = 0; x < 32; x++)
            {
                if ((_cells[z * 32 + x] & 0x20) == 0 || (_floors[z * 32 + x] & 0x2000) != 0) continue;
                int level = -1;
                for (int d = 0; d < 8; d += 2)
                {
                    int nx = x + Directions[d].X, nz = z + Directions[d].Z;
                    if ((uint)nx >= 32 || (uint)nz >= 32 || (_cells[nz * 32 + nx] & 0x70) != 0) continue;
                    level = sample(nx * 128 | 64, nz * 128 | 64) >> 6;
                    break;
                }
                if (level >= 0) FillPit(x, z, level);
            }
        Bounds = bounds ?? (Width, Depth, 0, 0);
        if (bounds.HasValue)
        {
            _walls = new byte[Math.Max(walls?.Length ?? 0, Width * Depth)];
            if (walls != null) Array.Copy(walls, _walls, walls.Length);
        }
        else
        {
            _walls = null;
        }
        Ceiling = -ceilingSteps * 64;
    }

    public void SurveyFromJson(
        JsonObject? room, int width, int depth,
        Func<int, int, long> tileAttributes, Func<int, int, int> tileFloor, Func<int, int, int> sample,
        bool trapsCleared)
    {
        var traps = new List<(int X, int Z, int Level, int Type, int Value)>();
        if (room?["traps"] is JsonArray rawTraps)
        {
            foreach (var entry in rawTraps)
            {
                if (entry is not JsonObject trap || trap["tile"] is not JsonArray at || at.Count < 2) continue;
                traps.Add((at[0]?.GetValue<int>() ?? 0, at[1]?.GetValue<int>() ?? 0,
                    trap["level"]?.GetValue<int>() ?? 0, trap["type"]?.GetValue<int>() ?? 0, trap["value"]?.GetValue<int>() ?? 0));
            }
        }
        var map = room?["enemy_map"] as JsonObject;
        (int MaxX, int MaxZ, int MinX, int MinZ)? bounds = null;
        if (map?["bounds"] is JsonArray b && b.Count == 4)
            bounds = (b[0]?.GetValue<int>() ?? 0, b[1]?.GetValue<int>() ?? 0, b[2]?.GetValue<int>() ?? 0, b[3]?.GetValue<int>() ?? 0);
        byte[]? walls = null;
        if (bounds.HasValue && map?["walls"] is JsonArray rawWalls)
        {
            walls = new byte[rawWalls.Count];
            for (int i = 0; i < rawWalls.Count; i++) walls[i] = (byte)(rawWalls[i]?.GetValue<int>() ?? 0);
        }
        Survey(width, depth, tileAttributes, tileFloor, sample, traps, trapsCleared, bounds, walls, map?["ceiling"]?.GetValue<int>() ?? 0);
    }

    public static int[] ReadIntArray(JsonArray? values)
    {
        var words = new int[values?.Count ?? 0];
        for (int i = 0; i < words.Length; i++) words[i] = values![i]?.GetValue<int>() ?? 0;
        return words;
    }

    public static int[][] ReadRoutes(JsonArray? routes)
    {
        var result = new int[routes?.Count ?? 0][];
        for (int r = 0; r < result.Length; r++) result[r] = ReadIntArray(routes![r] as JsonArray);
        return result;
    }

    public static List<((int X, int Z) Access, (int X, int Z) Dock)> ReadDocks(JsonArray? raw)
    {
        var docks = new List<((int, int), (int, int))>();
        if (raw == null) return docks;
        foreach (var entry in raw)
            if (entry is JsonArray e && e.Count >= 4)
                docks.Add(((e[0]?.GetValue<int>() ?? 0, e[1]?.GetValue<int>() ?? 0), (e[2]?.GetValue<int>() ?? 0, e[3]?.GetValue<int>() ?? 0)));
        return docks;
    }

    private void FillPit(int x, int z, int level)
    {
        _floors[z * 32 + x] = (ushort)(_floors[z * 32 + x] & 0xFC00 | level & 0x3FF | 0x2000);
        for (int d = 0; d < 8; d += 2)
        {
            int nx = x + Directions[d].X, nz = z + Directions[d].Z;
            if ((uint)nx < 32 && (uint)nz < 32 && (_cells![nz * 32 + nx] & 0x20) != 0 && (_floors[nz * 32 + nx] & 0x2000) == 0)
                FillPit(nx, nz, level);
        }
    }

    /// <summary>Updates bits 10..12 of each tile's floor word with the number of resting crates on that tile.</summary>
    public void CountCrates(IEnumerable<(int X, int Z, bool Resting)> crates)
    {
        if (_cells == null) return;
        for (int i = 0; i < 1024; i++) _floors[i] &= 0xE3FF;
        foreach (var (x, z, resting) in crates)
            if (resting && (uint)x < 32 && (uint)z < 32) _floors[z * 32 + x] = (ushort)(_floors[z * 32 + x] + 0x400);
    }

    /// <summary>A tile's attribute word in the grid (0x1f8003c0), or 0x8000 off the grid.</summary>
    public int Cell((int X, int Z) t) => (uint)t.X < 32 && (uint)t.Z < 32 && _cells != null ? _cells[t.Z * 32 + t.X] : 0x8000;

    /// <summary>Raw floor word at grid index (0..1023).</summary>
    public ushort FloorWordAtIndex(int index) => _floors[index & 1023];

    /// <summary>
    /// 16-step line-of-sight height test against the navigation floor grid (BATTLE.PRG 0x800e44e8 / 0x800e4478):
    /// returns true if every step stays above the tile floor (filled pits treated as floor 0).
    /// </summary>
    public bool Clear(System.Numerics.Vector3 p, int hp, System.Numerics.Vector3 q, int hq)
    {
        int px = (int)p.X & 0xFFFF, py = (int)p.Y - hp, pz = (short)(int)p.Z;
        int sx = (((int)q.X & 0xFFFF) - px) >> 4, sy = ((int)q.Y - hq - py) >> 4, sz = ((short)(int)q.Z - pz) >> 4;
        for (int i = 0; i < 16; i++)
        {
            px += sx; py += sy; pz += sz;
            int v = FloorWordAtIndex((pz >> 7) * 32 + (px >> 7));
            int floor = (v & 0x2000) != 0 ? 0 : ((v << 22 >> 16) - ((v & 0x1C00) >> 3)) << 17 >> 17;
            if (py >= floor) return false;
        }
        return true;
    }

    /// <summary>A tile's floor before its sign is kept to 15 bits (BATTLE.PRG 0x800e4320): negative where it has none.</summary>
    public int RawFloor((int X, int Z) t)
    {
        int v = _floors[(t.Z & 31) * 32 + (t.X & 31)];
        return (v << 22 >> 16) - ((v & 0x1C00) >> 3);
    }

    /// <summary>A tile's floor height (BATTLE.PRG 0x800e42e0), y down.</summary>
    public int FloorOf((int X, int Z) t) => RawFloor(t) << 17 >> 17;

    /// <summary>Resting crate stack count (0..7) on a tile.</summary>
    public int CrateCount((int X, int Z) t) => _floors[(t.Z & 31) * 32 + (t.X & 31)] >> 10 & 7;

    /// <summary>The walled-step bitmap for a tile, or 0xFF when none/out of bounds.</summary>
    public int WallsOf((int X, int Z) t) =>
        _walls == null || t.Z * Width + t.X is var i && (uint)i >= (uint)_walls.Length ? 0xFF : _walls[i];

    /// <summary>Whether stepping from <paramref name="t"/> in direction <paramref name="d"/> is walled.</summary>
    public bool Walled((int X, int Z) t, int d)
    {
        if (_walls != null) return (WallsOf(t) >> d & 1) != 0;
        var n = Step(t, d);
        return RawFloor(n) < 0 || Math.Abs(FloorOf(t) - FloorOf(n)) >= 64;
    }

    /// <summary>Marks a revealed trap tile with bit 0x400 (BATTLE.PRG 0x800e68ec).</summary>
    public void MarkTrap(int x, int z)
    {
        if (_cells != null && (uint)x < 32 && (uint)z < 32) _cells[z * 32 + x] |= 0x400;
    }

    /// <summary>Whether a tile carries any bit of <paramref name="mark"/>.</summary>
    public bool IsMarked((int X, int Z) tile, int mark) => (Cell(tile) & mark) != 0;

    /// <summary>Marks or clears bit 0x80 (occupied/reserved) on a tile.</summary>
    public void Reserve((int X, int Z) tile, bool taken)
    {
        if (_cells == null || (uint)tile.X >= 32 || (uint)tile.Z >= 32) return;
        _cells[tile.Z * 32 + tile.X] = (ushort)(taken ? _cells[tile.Z * 32 + tile.X] | 0x80 : _cells[tile.Z * 32 + tile.X] & 0xFF7F);
    }

    public bool InBounds((int X, int Z) tile) =>
        tile.X <= Bounds.MaxX && tile.X >= Bounds.MinX && tile.Z <= Bounds.MaxZ && tile.Z >= Bounds.MinZ;

    public (int X, int Z) ClampToBounds((int X, int Z) tile) =>
        (Math.Clamp(tile.X, Bounds.MinX, Bounds.MaxX), Math.Clamp(tile.Z, Bounds.MinZ, Bounds.MaxZ));

    public const int Cruise = -128;

    private EnemyMind? _testing;
    private int _tested, _free, _looked;
    private readonly int[] _found = new int[8];

    /// <summary>Starts the frame's directional probe cache afresh for an actor (0x800db080).</summary>
    public void ResetProbe(EnemyMind m)
    {
        _testing = m;
        _tested = _free = _looked = 0;
    }

    /// <summary>Whether an actor may stand on tile <paramref name="t"/> (0x800d954c): 0 blocked, -1 occupied, 1 free.</summary>
    public int TileFree<T>(T c, (int X, int Z) t, IEnumerable<T> combatants, Func<T, Vector3> placed) where T : BattleFighter
    {
        var m = c.Mind!;
        if (t == m.Memory || (uint)t.X >= (uint)Width || (uint)t.Z >= (uint)Depth || (Cell(t) & (m.Shuns << 8 | 0x80B0)) != 0) return 0;
        int cx = t.X * 128 + 64, cz = t.Z * 128 + 64, cy = FloorOf(t);
        foreach (var k in combatants)
        {
            if (ReferenceEquals(k, c) || k.Dead || k.Mind is not { } km || k.Index >= 16) continue;
            var at = placed(k);
            int r = km.Girth + m.Girth;
            if (Math.Abs((int)at.X - cx) <= r && Math.Abs((int)at.Y - cy) <= 128 && Math.Abs((int)at.Z - cz) <= r) return -1;
        }
        return 1;
    }

    /// <summary>The actor ahead in direction <paramref name="d"/> (index + 1, or 0 none; 0x800d98e8), cached per frame.</summary>
    public int Ahead<T>(T c, int d, Vector3 p, IEnumerable<T> combatants, Func<T, Vector3> placed) where T : BattleFighter
    {
        var m = c.Mind!;
        if (_testing != m) ResetProbe(m);
        if ((_looked >> d & 1) != 0) return _found[d];
        var (dx, dz) = Directions[d];
        int px = (int)p.X + m.ReachBonus * dx, pz = (int)p.Z + m.ReachBonus * dz;
        int toward = Toward((px >> 7) - m.Tile.X, (pz >> 7) - m.Tile.Z);
        int y = toward < 0 || Walled(m.Tile, toward) ? (int)p.Y : FloorOf((px >> 7, pz >> 7));
        int found = 0;
        foreach (var k in combatants)
        {
            if (ReferenceEquals(k, c) || k.Dead || k.Mind is not { } km || k.Index >= 16) continue;
            var at = placed(k);
            int ex = (int)at.X - px, ey = (int)at.Y - y, ez = (int)at.Z - pz;
            if (dx > 0 && ex < 0 || dx < 0 && ex > 0 || dz > 0 && ez < 0 || dz < 0 && ez > 0) continue;
            int r = km.Girth + km.ReachBonus + m.Girth;
            if (Math.Abs(ex) <= r && Math.Abs(ez) <= r && Math.Abs(ey) <= (m.Head + km.Head) >> 1) { found = k.Index + 1; break; }
        }
        _looked |= 1 << d;
        return _found[d] = found;
    }

    /// <summary>Whether a walker may step in direction <paramref name="d"/> (0x800d9b6c), cached per frame.</summary>
    public bool WalkFree<T>(T c, int d, Vector3 p, IEnumerable<T> combatants, Func<T, Vector3> placed) where T : BattleFighter
    {
        var m = c.Mind!;
        if (_testing != m) ResetProbe(m);
        if ((_tested >> d & 1) != 0) return (_free >> d & 1) != 0;
        int key = d;
        bool blocked = Ahead(c, d, p, combatants, placed) != 0;
        if (!blocked)
        {
            int hx = ((int)p.X & 0xFFFF) >> 6 & 0xFF, hz = ((int)p.Z & 0xFFFF) >> 6 & 0xFF;
            var n = ((hx + Directions[d].X) >> 1, (hz + Directions[d].Z) >> 1);
            if (n != m.Tile)
            {
                if ((d & 1) != 0) key = Toward(n.Item1 - m.Tile.X, n.Item2 - m.Tile.Z) & 7;
                if (Walls == null) blocked = Walled(m.Tile, key);
                else blocked = m.Memory == n || (WallsOf(m.Tile) >> key & 1) != 0;
                if (!blocked)
                {
                    int a = Cell(n);
                    blocked = (a & 0x10) != 0 && !m.Wades || (a & 0xA0) != 0 || (m.Shuns & a >> 8) != 0;
                    if (!blocked && m.Routes && !m.CrossesZones && (Cell(m.Tile) & 15) != (a & 15)) blocked = (m.Passage & 15) != (a & 15);
                    if (!blocked) blocked = CrateCount(m.Tile) < CrateCount(n);
                }
            }
        }
        _tested |= 1 << key;
        _free = blocked ? _free & ~(1 << key) : _free | 1 << key;
        return !blocked;
    }

    /// <summary>What stands in a flyer's way in direction <paramref name="d"/> (0x800e02b4), cached per frame.</summary>
    public int Occupied<T>(
        T c,
        int d,
        int scale,
        Vector3 p,
        IEnumerable<Vector3> activePlatforms,
        IEnumerable<T> combatants,
        Func<T, Vector3> position) where T : BattleFighter
    {
        var m = c.Mind!;
        if (_testing != m) ResetProbe(m);
        if ((_looked >> d & 1) != 0) return _found[d];
        var (dx, dz) = Directions[d];
        int px = (int)p.X + dx * m.ReachBonus * scale, py = (int)p.Y, pz = (int)p.Z + dz * m.ReachBonus * scale;
        bool Behind(int ex, int ez) => scale != 0 && (dx > 0 && ex < 0 || dx < 0 && ex > 0 || dz > 0 && ez < 0 || dz < 0 && ez > 0);
        int found = 0;
        foreach (var plat in activePlatforms)
        {
            int ex = (int)plat.X - px, ez = (int)plat.Z - pz;
            if (Behind(ex, ez)) continue;
            if (Math.Abs(ex) <= m.Radius + 96 && Math.Abs(ez) <= m.Radius + 96 && Math.Abs((int)plat.Y - py) <= (m.Head + 32) >> 1)
            {
                found = 1;
                break;
            }
        }
        if (found == 0)
            foreach (var k in combatants)
            {
                if (ReferenceEquals(k, c) || k.Dead || k.Index is 0 or >= 16 || k.Mind is not { } km) continue;
                var at = position(k);
                int ex = (int)at.X - px, ez = (int)at.Z - pz;
                if (Behind(ex, ez)) continue;
                int r = km.Radius + m.Radius + km.ReachBonus;
                if (Math.Abs(ex) <= r && Math.Abs(ez) <= r && Math.Abs((int)at.Y - py) <= (m.Head + km.Head) >> 1) { found = k.Index + 1; break; }
            }
        _looked |= 1 << d;
        return _found[d] = found;
    }

    /// <summary>Whether a flyer may move in direction <paramref name="d"/> (0x800e0678), cached per frame.</summary>
    public bool FlyFree<T>(
        T c,
        int d,
        Vector3 p,
        IEnumerable<Vector3> activePlatforms,
        IEnumerable<T> combatants,
        Func<T, Vector3> position) where T : BattleFighter
    {
        var m = c.Mind!;
        if (_testing != m) ResetProbe(m);
        if ((_tested >> d & 1) != 0) return (_free >> d & 1) != 0;
        var n = Step(m.Tile, d);
        bool blocked = Occupied(c, d, 1, p, activePlatforms, combatants, position) != 0
            || !InBounds(n) || (Cell(n) & 0x40) != 0 || n == m.Memory;
        if (!blocked && Ceiling != 0 && FloorOf(n) + Cruise < Ceiling) return false;
        _tested |= 1 << d;
        _free = blocked ? _free & ~(1 << d) : _free | 1 << d;
        return !blocked;
    }

    /// <summary>Highest floor (most negative Y) of the free flyer steps about heading <paramref name="h"/> (0x800e0850); 0 at lowest.</summary>
    public int StepFloor((int X, int Z) tile, int h, Func<int, bool> flyFree)
    {
        int d = (h >> 9) & 6, low = 0;
        for (int i = 0; i < ((h & 0x3FF) == 0 ? 1 : 3); i++)
            if (flyFree((d + i) & 7)) low = Math.Min(low, FloorOf(Step(tile, (d + i) & 7)));
        return low;
    }

    /// <summary>Highest floor (most negative Y) sampled at 16 points along a straight route (0x800e6a6c); 0 at lowest.</summary>
    public int RouteFloor(int x0, int z0, int x1, int z1)
    {
        int sx = (x1 - x0) >> 4, sz = (z1 - z0) >> 4, low = 0;
        for (int i = 0; i < 16; i++)
        {
            x0 += sx;
            z0 += sz;
            low = Math.Min(low, FloorOf((x0 >> 7, z0 >> 7)));
        }
        return low;
    }
}
