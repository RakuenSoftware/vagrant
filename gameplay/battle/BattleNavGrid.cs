// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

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
}
