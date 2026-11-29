// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Field;

internal static class EnemyMindAndTextContracts
{
    public static void Check()
    {
        // RetailText.Fill substitutes string and number tokens from right to left without shifting offsets.
        var tokens = new[]
        {
            new RetailTextToken(Offset: 6, Slot: 0, Kind: "string"),
            new RetailTextToken(Offset: 13, Slot: 0, Kind: "number"),
            new RetailTextToken(Offset: 17, Slot: 1, Kind: "string"),
        };
        string filled = RetailText.Fill("Found  worth  HP.", tokens, new[] { "Cure Bulb", "!" }, new[] { 150 });
        if (filled != "Found Cure Bulb worth 150 HP.!")
            throw new InvalidOperationException($"Unexpected RetailText.Fill output: '{filled}'.");

        // EnemyMind.Walker() clones arrays independently, sets step height 320 / reach 3 / routes / detour 0, and points Script to itself.
        var mind = new EnemyMind
        {
            StepHeight = 130,
            StepReach = 1,
            Routes = false,
            Detour = 0x1234,
            Course = new Vector3(10, 20, 30),
        };
        mind.Relations[0] = 0xAA;
        mind.GoalPoint = (64, 96);
        if (mind.GoalPoint != (64, 96) || mind.Course.Y != 20)
            throw new InvalidOperationException("EnemyMind.GoalPoint did not preserve Course.Y.");

        var walker = mind.Walker();
        walker.Relations[0] = 0xFF;
        if (mind.Relations[0] != 0xAA || walker.StepHeight != 320 || walker.StepReach != 3 || !walker.Routes || walker.Detour != 0 || !ReferenceEquals(walker.Script, walker))
            throw new InvalidOperationException("EnemyMind.Walker() did not isolate arrays or configure scripted walk defaults.");

        // EnemyPlanEntry.Copy() duplicates value fields cleanly.
        var target = new BattleFighter { Name = "Ashley" };
        var plan = new EnemyPlanEntry { Score = 42, Action = 1, Slot = 0, Index = 2, Limb = 1, Horizon = 100, Weight = 96, Target = target };
        var copy = plan.Copy();
        copy.Weight = 0;
        if (plan.Weight != 96 || !ReferenceEquals(copy.Target, target))
            throw new InvalidOperationException("EnemyPlanEntry.Copy() did not produce an independent copy.");

        // WrapAngle, SetTwist, AimTurn/StepTurn, Pace.
        if (EnemyMind.WrapAngle(3000) != -1096 || EnemyMind.WrapAngle(-3000) != 1096 || EnemyMind.Apart((1, 2), (4, 6)) != 25)
            throw new InvalidOperationException("WrapAngle or Apart mismatch.");
        mind.Twists = false;
        mind.SetTwist(1, 10, 20, 40);
        if (mind.TwistMode != -2) throw new InvalidOperationException("SetTwist modified state when Twists is false.");
        mind.Twists = true;
        mind.SetTwist(1, 10, 20, 40);
        if (mind.TwistMode != 1 || mind.PitchTarget != 10 || mind.TwistTarget != 20 || mind.TwistRate != 40)
            throw new InvalidOperationException("SetTwist did not update targets when Twists is true.");

        float facing = mind.AimTurn(100, 200, 0, 1);
        if (facing != 300) throw new InvalidOperationException("Immediate AimTurn (0 frames) mismatch.");
        facing = mind.AimTurn(0, 1024, 4, 1);
        for (int i = 0; i < 4; i++) facing = mind.StepTurn(facing);
        if (facing != 1024 || mind.TurnFrames != 0 || mind.TurnLeft != 0)
            throw new InvalidOperationException("Multi-frame StepTurn did not reach target facing.");

        mind.FlagsA = 0x10; mind.SpeedA = 12; mind.FlagsB = 0x20; mind.SpeedB = 24;
        mind.Run = true;
        if (mind.Pace() != (24, 10)) throw new InvalidOperationException("Flyer Pace(Run=true) mismatch.");
        mind.Run = false;
        if (mind.Pace() != (12, 9)) throw new InvalidOperationException("Flyer Pace(Run=false) mismatch.");

        // Detour state machine: DetourExact, 5-start pause, FollowDetour, EndDetour.
        var detourMind = new EnemyMind { Tile = (2, 2), Goal = (2, 5) };
        int looks = 0;
        bool started = detourMind.DetourExact(0, d => d == 2 || d == 6, _ => 0, () => looks++);
        if (!started || looks != 1 || (detourMind.Detour & 1) == 0 || ((detourMind.Detour >> 1) & 7) != 2)
            throw new InvalidOperationException("DetourExact did not commit expected side direction.");
        for (int i = 0; i < 5; i++) detourMind.CommitDetour(detourMind.Detour, 2);
        if (detourMind.Pause != 120)
            throw new InvalidOperationException("Five consecutive detour starts on one tile did not trigger 120-frame pause.");
        detourMind.EndDetour();
        if ((detourMind.Detour & 1) != 0 || ((detourMind.Detour >> 5) & 0x7F) != 30)
            throw new InvalidOperationException("EndDetour did not clear active bit and retain 30-frame side hold.");

        // StepLegal, LeapOverPit, StepClimb on a 6x6 BattleNavGrid with a pit at (2,3).
        var nav = new BattleNavGrid();
        nav.Survey(6, 6, (x, z) => (x == 2 && z == 3) ? (1L << 17) : 0L, (x, z) => 0, (x, z) => 0, Array.Empty<(int, int, int, int, int)>(), false, null, null, 0);
        var jumper = new EnemyMind { Tile = (2, 2), Goal = (2, 5), StepReach = 3, StepHeight = 130, Zone = 0 };
        if (jumper.StepLegal((2, 2), (2, 3), 0, nav, _ => 0, null) != 0)
            throw new InvalidOperationException("StepLegal allowed stepping directly into a pit tile.");
        if (jumper.StepLegal((2, 2), (2, 4), 0, nav, _ => 0, null) != 1)
            throw new InvalidOperationException("StepLegal rejected landing tile across pit within reach.");
        var (leapTile, leapKind) = jumper.StepClimb(4, 4, 4, nav, (f, t, d) => jumper.StepLegal(f, t, d, nav, _ => 0, null), _ => 1);
        if (leapKind != 1 || leapTile != (2, 4))
            throw new InvalidOperationException($"StepClimb over pit returned ({leapTile}, kind={leapKind}) instead of ((2,4), 1).");

        // SetMode, LookAround, StepStall, RandomWalk, StepPatrol, StepUnstick.
        var patrol = new EnemyMind { Tile = (1, 1), Mode = 0 };
        patrol.SetMode(1);
        patrol.Searching = true;
        patrol.SetMode(6);
        patrol.SetMode(1);
        if (patrol.Searching || patrol.Mode != 1)
            throw new InvalidOperationException("SetMode(1) did not reset search latches.");

        if (!patrol.LookAround(128, 1, 1, _ => 0) || patrol.Glance != 800 || patrol.Order != EnemyOrder.Stand)
            throw new InvalidOperationException("LookAround kind 1 did not start 70-frame glance.");

        patrol.Still = true;
        patrol.Stall = 2;
        patrol.StepStall();
        if (patrol.Stall != 1) throw new InvalidOperationException("StepStall did not decrement while still.");
        patrol.Still = false;
        patrol.StepStall();
        if (patrol.Stall != 60) throw new InvalidOperationException("StepStall did not reset to 60 when moving.");

        var route = new int[8];
        route[0] = 0x8000 | (1 << 5) | 1; // (1,1)
        route[1] = 0x8000 | (3 << 5) | 1; // (1,3)
        bool faced = patrol.StepPatrol(route, _ => 1);
        if (faced || patrol.Goal != (1, 3) || patrol.Order != EnemyOrder.Path)
            throw new InvalidOperationException("StepPatrol on route point (1,1) did not advance to (1,3).");

        var stuck = new EnemyMind { Tile = (2, 2), Memory = (2, 2), Goal = (2, 4), UnstickFace = 0 };
        bool unsticking = stuck.StepUnstick(false, 0f, _ => 2048f, t => t == (2, 3), _ => 0);
        if (!unsticking || stuck.Order != EnemyOrder.Path || stuck.Goal != (2, 3))
            throw new InvalidOperationException("StepUnstick did not step onto walkable neighbour.");

        // StepTwist + LaunchJump/StepJump full crouch -> air -> land -> recover arc.
        var jumper2 = new EnemyMind { Twists = true, LeapTile = (1, 0), SpeedA = 16, SpeedB = 24 };
        jumper2.SetTwist(0, 0, 200, 50);
        var (upd, yaw) = jumper2.StepTwist(0, 0f);
        if (!upd || yaw != 50) throw new InvalidOperationException($"StepTwist expected (true, 50), got ({upd}, {yaw}).");

        var pos = new Vector3(64, 0, 64);
        var (launched, cry, _) = jumper2.LaunchJump(20, 0, 1, pos, 0f, 0);
        if (!launched || !cry || jumper2.Jump != 2)
            throw new InvalidOperationException("LaunchJump did not start crouch phase with cry.");
        for (int i = 0; i < 60 && jumper2.Jump != 0; i++)
            pos = jumper2.StepJump(1, 63, pos, (_, _) => -1000f, (_, _, _) => null, (_, _, _) => 0, (_, _) => { }, (_, _) => { }, (1, 0));
        if (jumper2.Jump != 0 || !jumper2.Settled || pos.Y != 0)
            throw new InvalidOperationException($"StepJump did not complete landing/recovery: Jump={jumper2.Jump}, Settled={jumper2.Settled}, Pos={pos}.");

        Console.WriteLine("ENEMY_MIND_AND_TEXT_CONTRACTS_OK: RetailText, EnemyMind (Walker/turn/twist/pace/detours/legal/climb/patrol/unstick/jump) and EnemyPlanEntry without Godot");
    }
}
