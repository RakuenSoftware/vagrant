// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.Vagrant.Battle;

internal static class BattleNavGridContracts
{
    public static void Check()
    {
        // Direction and Toward round-trip across all 8 compass directions.
        for (int d = 0; d < 8; d++)
        {
            var (dx, dz) = BattleNavGrid.Directions[d];
            if (BattleNavGrid.Toward(dx, dz) != d)
                throw new InvalidOperationException($"Toward({dx},{dz}) did not return {d}.");
        }
        if (BattleNavGrid.Toward(0, 0) != -1 || BattleNavGrid.Toward(2, 0) != -1)
            throw new InvalidOperationException("Out-of-range Toward did not return -1.");

        // Survey folds tile attributes, traps, pit flood-fill, bounds, walls, and ceiling.
        var nav = new BattleNavGrid();
        nav.Survey(
            width: 4,
            depth: 4,
            tileAttributes: (x, z) =>
            {
                long attrs = 2L << 23; // zone 2
                if (x == 1 && z == 1) attrs |= 1L << 17; // pit
                if (x == 2 && z == 1) attrs |= 1L << 17; // adjacent pit
                return attrs;
            },
            tileFloor: (x, z) => (x == 3 && z == 0) ? 128 : 0,
            sample: (px, pz) => 192, // pit neighbour sample = 192 (3 * 64)
            traps: new[] { (0, 2, 0, 4, 1) }, // level-0 trap type 4, value 1 -> bit 0x200
            trapsCleared: false,
            bounds: (3, 3, 0, 0),
            walls: new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            ceilingSteps: 5);

        if (!nav.IsSurveyed || nav.Width != 4 || nav.Depth != 4 || nav.Ceiling != -320)
            throw new InvalidOperationException("Survey did not populate grid dimensions or ceiling.");
        if ((nav.Cell((0, 0)) & 15) != 2 || (nav.Cell((4, 0)) & 0x8000) == 0)
            throw new InvalidOperationException("Zone or out-of-bounds cell flags mismatch.");
        if (!nav.IsMarked((0, 2), 0x200))
            throw new InvalidOperationException("Level-0 trap mark 0x200 missing.");

        // Pit flood-fill propagated neighbour floor (192) to both connected pit tiles.
        if (nav.FloorOf((1, 1)) != 192 || nav.FloorOf((2, 1)) != 192)
            throw new InvalidOperationException($"Pit flood-fill expected 192, got {nav.FloorOf((1, 1))} / {nav.FloorOf((2, 1))}.");

        // MarkTrap sets 0x400; Reserve sets/clears 0x80.
        nav.MarkTrap(2, 2);
        if (!nav.IsMarked((2, 2), 0x400)) throw new InvalidOperationException("MarkTrap did not set 0x400.");
        nav.Reserve((2, 2), true);
        if (!nav.IsMarked((2, 2), 0x80)) throw new InvalidOperationException("Reserve(true) did not set 0x80.");
        nav.Reserve((2, 2), false);
        if (nav.IsMarked((2, 2), 0x80)) throw new InvalidOperationException("Reserve(false) did not clear 0x80.");

        // Crate stacks raise tile floor by 128 per resting crate.
        nav.CountCrates(new[] { (0, 0, true), (0, 0, true), (0, 0, false) });
        if (nav.CrateCount((0, 0)) != 2 || nav.FloorOf((0, 0)) != -256)
            throw new InvalidOperationException($"Expected 2 crates / floor -256, got count={nav.CrateCount((0, 0))}, floor={nav.FloorOf((0, 0))}.");

        // Bounds clamping.
        if (nav.ClampToBounds((-2, 9)) != (0, 3) || !nav.InBounds((3, 3)) || nav.InBounds((4, 0)))
            throw new InvalidOperationException("Bounds clamp/check failed.");

        // TileFree, Ahead, WalkFree, Occupied, FlyFree.
        var mover = new BattleFighter { Index = 1, Mind = new EnemyMind { Tile = (0, 2), Girth = 40, Radius = 40, Head = 128, Shuns = 4 } };
        var blocker = new BattleFighter { Index = 2, Mind = new EnemyMind { Tile = (0, 3), Girth = 40, Radius = 40, Head = 128 } };
        var pos = new System.Collections.Generic.Dictionary<BattleFighter, System.Numerics.Vector3>
        {
            [mover] = new(64, 0, 2 * 128 + 100),
            [blocker] = new(64, 0, 3 * 128 + 30),
        };
        if (nav.TileFree(mover, (2, 2), pos.Keys, k => pos[k]) != 0)
            throw new InvalidOperationException("TileFree did not reject shunned trap tile (2,2).");
        if (nav.TileFree(mover, (0, 3), pos.Keys, k => pos[k]) != -1)
            throw new InvalidOperationException("TileFree did not report occupied (-1) on blocker tile.");
        if (nav.Ahead(mover, 4, pos[mover], pos.Keys, k => pos[k]) != 3)
            throw new InvalidOperationException("Ahead(south) did not detect blocker index+1 (3).");
        if (nav.WalkFree(mover, 4, pos[mover], pos.Keys, k => pos[k]))
            throw new InvalidOperationException("WalkFree(south) should be blocked by actor ahead.");
        nav.ResetProbe(mover.Mind);
        if (nav.Occupied(mover, 4, 1, pos[mover], new[] { new System.Numerics.Vector3(64, 0, 2 * 128 + 130) }, pos.Keys, k => pos[k]) != 1)
            throw new InvalidOperationException("Occupied did not detect active platform ahead.");

        Console.WriteLine("BATTLE_NAV_GRID_CONTRACTS_OK: survey, pit flood-fill, trap/reserve marks, crate stacks, bounds and directional probes without Godot");
    }
}
