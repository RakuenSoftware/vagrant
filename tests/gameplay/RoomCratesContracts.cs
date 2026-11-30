// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class RoomCratesContracts
{
    public static void Check()
    {
        var crates = new RoomCrates();
        // Matching magnetic blocks (kind 5) on same tile raise the upper block by an extra 128 units.
        var lower = crates.Add("1", kind: 5, x: 2, z: 2, moves: 0, orientation: -1, stack: 0, ground: 0);
        var upper = crates.Add("2", kind: 5, x: 2, z: 2, moves: 0, orientation: -1, stack: 1, ground: 0);
        if (lower.Bottom != 0 || upper.Bottom != -256 || crates.CrateTop(new Vector3(2 * 128 + 64, 0, 2 * 128 + 64)) != -384)
            throw new InvalidOperationException($"Initial matching magnetic support did not lift upper block (bottom {upper.Bottom}).");

        // Lift a block (kind 4) and set it down on a matching tile, or break a wooden crate (kind 2) and drop the one above.
        var ashley = new Body { Position = new Vector3(1 * 128 + 64, 0, 1 * 128 + 64) };
        crates.Clear();
        crates.Add("base", kind: 2, x: 2, z: 1, moves: 0, orientation: -1, stack: 0, ground: 0);
        var top = crates.Add("top", kind: 4, x: 2, z: 1, moves: 0, orientation: -1, stack: 1, ground: 0);

        if (crates.Break("base") == null) throw new InvalidOperationException("Break did not mark wooden crate broken.");
        int landedSound = 0;
        var collapseSteps = new[] { (16, 64, 64, 64), (32, 32, 32, 32) };
        for (int i = 0; i < 30; i++)
            crates.Step([], collapseSteps, (_, _) => { }, (_, _, _) => { }, _ => { }, _ => { }, (_, s) => landedSound = s);
        if (top.Bottom != 0 || landedSound != 49)
            throw new InvalidOperationException($"Stacked block did not fall onto floor with sound 49 (bottom {top.Bottom}, sound {landedSound}).");

        // Lift and place the kind-4 block.
        var lift = crates.Interact(ashley, frontX: 2, frontZ: 1, _ => 0f, _ => 0f);
        if (lift.Action != CrateAction.Lifted || !crates.Carrying)
            throw new InvalidOperationException("Interact did not lift kind-4 block.");
        var place = crates.Interact(ashley, frontX: 2, frontZ: 1, _ => 0f, _ => 0f);
        if (place.Action != CrateAction.Placed || crates.Carrying || top.Bottom != 0)
            throw new InvalidOperationException("Interact did not place carried block back down.");

        Console.WriteLine("ROOM_CRATES_CONTRACTS_OK: magnetic lift, breaking/collapse, stacked fall and lift/place without Godot");
    }

    private sealed class Body : IFieldActorBody
    {
        public Vector3 Position { get; set; }
        public float Facing => 0;
        public void TurnOver(float heading, int frames) { }
        public bool Animate(string clip, int blendFrames, int skipFrames = 0, bool once = false) => true;
        public void Queue(string clip, int blendFrames) { }
    }
}
