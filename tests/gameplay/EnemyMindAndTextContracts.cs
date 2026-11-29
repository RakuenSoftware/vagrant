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

        Console.WriteLine("ENEMY_MIND_AND_TEXT_CONTRACTS_OK: RetailText token substitution, EnemyMind.Walker cloning and EnemyPlanEntry without Godot");
    }
}
