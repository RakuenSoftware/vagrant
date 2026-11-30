// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class FieldPlayerContracts
{
    public static void Check()
    {
        var body = new FakeBody();
        var player = new FieldPlayer(body, _ => 0f);

        // Standing jump: 5 frames crouch, then retail gravity arc (-30 + 3/frame => peak 135).
        player.Step(null, walk: false, jump: true);
        if (!player.Busy || body.LastClip != "base_47")
            throw new InvalidOperationException("Standing jump did not enter crouch animation.");
        float peak = 0;
        for (int i = 0; i < 40 && player.Busy; i++)
        {
            player.Step(null, walk: false);
            peak = Math.Max(peak, -body.Position.Y);
        }
        if (player.Busy || peak != 135 || body.Position.Y != 0)
            throw new InvalidOperationException($"Standing jump did not follow retail arc (peak {peak}, y {body.Position.Y}).");

        // Low ceiling (256 above floor, head at 192 => 64 headroom) turns her back down.
        var ceilingPlayer = new FieldPlayer(body, _ => 0f) { Ceiling = (_, _) => -256 };
        ceilingPlayer.Step(null, walk: false, jump: true);
        float lowPeak = 0;
        for (int i = 0; i < 40 && ceilingPlayer.Busy; i++)
        {
            ceilingPlayer.Step(null, walk: false);
            lowPeak = Math.Max(lowPeak, -body.Position.Y);
        }
        if (ceilingPlayer.Busy || lowPeak > 64)
            throw new InvalidOperationException($"Low ceiling did not bounce the jump (peak {lowPeak}).");

        // Pushing into a 128-unit ledge for 8 frames climbs onto it.
        body.Position = Vector3.Zero;
        var climber = new FieldPlayer(body, p => p.Z > -100 ? 0f : -128f);
        for (int i = 0; i < 40; i++) climber.Step(0, walk: false);
        if (body.Position.Y != -128)
            throw new InvalidOperationException($"Pushing into a 128-unit ledge did not climb onto it (y {body.Position.Y}).");

        // Wall sliding: blocked along Z, free along X (heading 3072 + 512 = 3584 moves +X, -Z).
        body.Position = Vector3.Zero;
        var slider = new FieldPlayer(body, p => p.Z < -60 ? null : 0f);
        slider.Step(3584, walk: false);
        if (body.Position.X <= 0 || body.Position.Z != 0)
            throw new InvalidOperationException($"Wall sliding did not drop only the blocked axis ({body.Position}).");

        Console.WriteLine("FIELD_PLAYER_CONTRACTS_OK: standing jump, ceiling bounce, ledge climb and wall sliding without Godot");
    }

    private sealed class FakeBody : IFieldActorBody
    {
        public Vector3 Position { get; set; }
        public float Facing { get; private set; }
        public string LastClip { get; private set; } = "";
        public readonly List<string> Clips = new();

        public void TurnOver(float heading, int frames) => Facing = heading;
        public bool Animate(string clip, int blendFrames, int skipFrames = 0, bool once = false)
        {
            LastClip = clip;
            Clips.Add(clip);
            return true;
        }
        public void Queue(string clip, int blendFrames) => Clips.Add(clip);
    }
}
