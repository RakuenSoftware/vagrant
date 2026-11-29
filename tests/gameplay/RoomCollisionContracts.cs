// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class RoomCollisionContracts
{
    public static void Check()
    {
        // 4x4 tiles => 16x16 sub-cells (each 32 units).
        var collision = new RoomCollision();
        var heights = new float[16 * 16];
        var ceilings = new int[16 * 16];
        Array.Fill(ceilings, 1); // positive => no ceiling (-2032)
        ceilings[0] = -256;
        var attributes = new long[4 * 4];
        attributes[1] = 1L << 5; // tile (1, 0): stairs
        attributes[2] = 1L << 10; // tile (2, 0): diagonal block class 1 (fx + fz > 128)
        attributes[3] = 1L << 17; // tile (3, 0): pit (floor reads as 32)
        attributes[5] = 5L << 10; // tile (1, 1): full block class 5

        collision.Load(16, 16, heights, attributes, new bool[16 * 16], ceilings, new uint[256]);
        if (collision.CeilingAt(16, 16) != -256 || collision.CeilingAt(160, 16) != -2032)
            throw new InvalidOperationException("Ceiling decoding did not match retail signed 15-bit / no-ceiling rules.");
        if (!collision.Stairs(new Vector3(160, 0, 64)) || collision.Stairs(new Vector3(64, 0, 64)))
            throw new InvalidOperationException("Stair attribute bit 5 did not resolve.");
        if (collision.Solid(new Vector3(256 + 32, 0, 32)) || !collision.Solid(new Vector3(256 + 96, 0, 96)))
            throw new InvalidOperationException("Diagonal blocking class 1 did not split the tile.");
        if (collision.FloorAt(new Vector3(3 * 128 + 64, 0, 64)) != 32)
            throw new InvalidOperationException("Pit tile did not return the fall-through floor (32).");
        if (!collision.Blocked(1, 1) || collision.FloorAt(new Vector3(192, 0, 192)) != null)
            throw new InvalidOperationException("Blocked tile (class 5) did not reject standing.");

        collision.BlockTile(1, 1, blocked: false);
        if (collision.Blocked(1, 1) || collision.FloorAt(new Vector3(192, 0, 192)) != 0)
            throw new InvalidOperationException("Unblocking a tile did not restore plain floor.");
        collision.ToggleTileBlock(1, 1);
        if (!collision.Blocked(1, 1))
            throw new InvalidOperationException("Toggling a tile block did not set blocking class 5.");

        // A* path around the blocked centre tile (1, 1) from tile (0, 1) to tile (2, 1).
        var route = collision.Path(new Vector3(64, 0, 192), new Vector3(320, 0, 192));
        if (route.Count < 2 || route[^1] != new Vector3(320, 0, 192))
            throw new InvalidOperationException("A* pathfinding did not route around the blocked tile.");

        Console.WriteLine("ROOM_COLLISION_CONTRACTS_OK: heights, ceilings, stairs, pits, diagonal/full blocks and A* pathing");
    }
}
