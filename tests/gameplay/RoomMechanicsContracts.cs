// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class RoomMechanicsContracts
{
    public static void Check()
    {
        var mechanics = new RoomMechanics();

        // 1. GroupScript: op 1 velocity + op 5 drift for 2 frames + op 3 hide group.
        var script = new RoomGroupScript { Index = 1, Group = 7, Running = true };
        script.Commands.Add((1, [16, 0, 0, 0, 0, 0, 0, 0]));
        script.Commands.Add((5, [2, 2]));
        script.Commands.Add((3, []));
        mechanics.GroupScripts.Add(script);

        var hidden = new HashSet<int>();
        Vector3 lastPos = default;
        for (int i = 0; i < 3; i++)
            mechanics.StepGroupScripts((_, _, _) => 0, (g, h) => { if (h) hidden.Add(g); else hidden.Remove(g); }, _ => { }, _ => { }, (_, p, _) => lastPos = p);
        if (script.Running || lastPos.X != 2 || !hidden.Contains(7))
            throw new InvalidOperationException($"GroupScript did not drift 2 units and hide group 7 (pos {lastPos}, hidden {hidden.Contains(7)}).");

        // 2. Swing: opens to target, settles, and reverses for next start.
        var swing = new RoomSwing { Index = 2, Group = 8, Start = 0, Target = 512, Velocity = 64, Accel = 0, Damping = 3, Running = true, Fresh = true };
        mechanics.Swings.Add(swing);
        for (int i = 0; i < 40 && swing.Running; i++) mechanics.StepSwings(_ => true, _ => { });
        if (swing.Running || swing.Angle != 512 || swing.Start != 512 || swing.Target != 0)
            throw new InvalidOperationException("Swing did not settle at target and reverse its endpoints.");

        // 3. Platform: carries a riding actor along its leg and sets door bit 14 on arrival at DoorStop.
        var platform = new MovingPlatform
        {
            Group = 9, Target = 1, Forward = true, Leg = 0, DoorStop = 1, Last = 1,
            Position = new Vector3(100, 0, 100),
            HasFootprint = true, MinX = -64, MaxX = 64, Top = 0, MinZ = -64, MaxZ = 64,
        };
        platform.Waypoints.Add((new Vector3(100, 0, 100), 10));
        platform.Waypoints.Add((new Vector3(120, 0, 100), 10));
        platform.Legs.Add((new Vector3(10, 0, 0), 2));
        mechanics.Platforms.Add(platform);

        var rider = new RiderBody { Position = new Vector3(100, 0, 100) };
        if (mechanics.PlatformUnder(rider.Position) != 0 || mechanics.PlatformTop(rider.Position) != 0)
            throw new InvalidOperationException("Platform footprint did not detect rider.");
        mechanics.StepPlatforms(rider, null, (_, _) => { });
        mechanics.StepPlatforms(rider, null, (_, _) => { });
        if (rider.Position.X != 120 || !platform.Dwelling || (platform.Attributes & (1L << 14)) == 0)
            throw new InvalidOperationException($"Platform did not carry rider to door stop (rider {rider.Position}, dwelling {platform.Dwelling}).");

        Console.WriteLine("ROOM_MECHANICS_CONTRACTS_OK: group scripts, swinging lids and moving platforms without Godot");
    }

    private sealed class RiderBody : IFieldActorBody
    {
        public Vector3 Position { get; set; }
        public float Facing => 0;
        public void TurnOver(float heading, int frames) { }
        public bool Animate(string clip, int blendFrames, int skipFrames = 0, bool once = false) => true;
        public void Queue(string clip, int blendFrames) { }
    }
}
