// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Games.Vagrant.Field;

internal static class RoomTrapsAndActorContracts
{
    public static void Check()
    {
        CheckGteProjection();
        CheckRoomTraps();
        CheckActorControls();
        Console.WriteLine("ROOM_TRAPS_AND_ACTOR_CONTRACTS_OK: Ps1GteProjection, RoomTraps, ActorSoundMix and ActorHeadLook without Godot");
    }

    private static void CheckGteProjection()
    {
        // Standard point in front of camera (negative Z is forward).
        var (screen, drawn) = Ps1GteProjection.Project(new Vector3(80, -40, -200), 200f, 100f, 10f);
        if (MathF.Abs(screen.X - 90f) > 0.01f || MathF.Abs(screen.Y - 40f) > 0.01f || MathF.Abs(drawn.Z + 200f) > 0.01f)
            throw new InvalidOperationException($"Unexpected GTE projection: screen={screen}, drawn={drawn}.");

        // Point behind eye clamps divisor to least and drawn depth to nearest.
        var (nearScreen, nearDrawn) = Ps1GteProjection.Project(new Vector3(100, 0, 50), 200f, 100f, 16f);
        if (MathF.Abs(nearScreen.X - 225f) > 0.01f || MathF.Abs(nearDrawn.Z + 16f) > 0.01f)
            throw new InvalidOperationException($"Unexpected near GTE clamp: screen={nearScreen}, drawn={nearDrawn}.");

        // GPU drops triangles wider than 1023 or taller than 511.
        if (Ps1GteProjection.GpuDrops(new Vector2(0, 0), new Vector2(1023, 0), new Vector2(0, 511)))
            throw new InvalidOperationException("1023x511 triangle should not be dropped.");
        if (!Ps1GteProjection.GpuDrops(new Vector2(0, 0), new Vector2(1024, 0), new Vector2(0, 10)))
            throw new InvalidOperationException("1024px wide triangle should be dropped.");
        if (!Ps1GteProjection.GpuDrops(new Vector2(0, 0), new Vector2(10, 0), new Vector2(0, 512)))
            throw new InvalidOperationException("512px tall triangle should be dropped.");
    }

    private static void CheckRoomTraps()
    {
        var traps = new RoomTraps();
        traps.Add(2, 3, 0, 4, 0);   // Hidden trap (type 4 -> action 10)
        traps.Add(5, 5, 0, 16, 7);  // Save circle (type 16 -> save point 7)
        if (traps.RevealedCount != 0) throw new InvalidOperationException("Hidden trap started revealed.");

        var targets = traps.RevealTargets(cleared: false);
        if (targets.Count != 1 || targets[0] != (2 * 128 + 64, 3 * 128 + 64))
            throw new InvalidOperationException("RevealTargets should return only non-save-circle trap centres.");
        if (traps.RevealTargets(cleared: true).Count != 0)
            throw new InvalidOperationException("Cleared room should yield no reveal targets.");

        // MarkSeen reveals level-0 trap at that tile.
        var seen = traps.MarkSeen(new Vector3(2 * 128 + 50, 0, 3 * 128 + 50), cleared: false);
        if (seen != (2, 3) || traps.RevealedCount != 1)
            throw new InvalidOperationException("MarkSeen did not reveal trap at tile (2, 3).");

        // Stepping panels climbs fade by 4/frame to 128 and advances animation frames after 4 ticks.
        var draws = traps.StepPanels(cleared: false, tileFrameCount: 6);
        if (draws.Count != 1 || draws[0] != new TrapPanelDraw(2, 3, 4, 0))
            throw new InvalidOperationException($"Unexpected first panel draw: {draws.Count}.");
        for (int i = 0; i < 3; i++) draws = traps.StepPanels(cleared: false, tileFrameCount: 6);
        if (draws[0].Fade != 16 || draws[0].Frame != 2)
            throw new InvalidOperationException($"Unexpected 4th panel draw: {draws[0]}.");

        // Cleared room fades panels down by 2/frame.
        draws = traps.StepPanels(cleared: true, tileFrameCount: 6);
        if (draws[0].Fade != 14) throw new InvalidOperationException("Cleared trap did not fade down by 2.");

        // StepOn save circle works even when cleared; trap triggers only when not cleared.
        var save = traps.StepOn(5, 5, cleared: true, hasPlayer: true);
        if (save is not { IsSavePoint: true, SavePointLocation: 7 })
            throw new InvalidOperationException("Save circle did not report save point 7.");
        if (traps.StepOn(2, 3, cleared: true, hasPlayer: true) != null)
            throw new InvalidOperationException("Cleared trap should not spring.");
        var sprung = traps.StepOn(2, 3, cleared: false, hasPlayer: true);
        if (sprung is not { IsSavePoint: false, TrapType: 4, TrapActionId: 10 })
            throw new InvalidOperationException("Trap did not spring with action type + 6.");
    }

    private static void CheckActorControls()
    {
        var mix = new ActorSoundMix();
        mix.Mix(mode: 1, pan: 200, volume: 60, frames: 2, placedPan: 100, placedVolume: 120);
        if (mix.Mode != 1 || mix.Pan != 100 || mix.Volume != 120)
            throw new InvalidOperationException("Sound mix slide did not start from placed pan/volume.");
        mix.Step();
        if (mix.Pan != 150 || mix.Volume != 90)
            throw new InvalidOperationException($"Unexpected midpoint sound mix: pan={mix.Pan}, vol={mix.Volume}.");
        mix.Step();
        if (mix.Pan != 200 || mix.Volume != 60)
            throw new InvalidOperationException($"Unexpected final sound mix: pan={mix.Pan}, vol={mix.Volume}.");

        // Head look clamps to [-800, 800] while idle, returns to 0 on non-idle clip, and respects HeldYaw.
        float yaw = ActorHeadLook.StepYaw(0, null, $"base_{FieldPlayer.Idle}", Vector3.Zero, 0, new Vector3(100, 0, 0), 0x1000);
        if (MathF.Abs(yaw + 800f) > 0.01f)
            throw new InvalidOperationException($"Expected head yaw -800 toward +X, got {yaw}.");
        float back = ActorHeadLook.StepYaw(yaw, null, "event_5", Vector3.Zero, 0, new Vector3(100, 0, 0), 200);
        if (MathF.Abs(back + 600f) > 0.01f)
            throw new InvalidOperationException($"Expected head yaw to step back by 200 to -600, got {back}.");
        if (ActorHeadLook.StepYaw(back, 350f, "event_5", Vector3.Zero, 0, null, 200) != 350f)
            throw new InvalidOperationException("HeldYaw did not override head look.");

        // ActorClipScript: movement deltas, sound op 10 (footstep 4->4+roll), phase handoff ops 23/24 and weapon ops 32..35.
        string moveClip = ""; int moveFrame = 0;
        var steps = new[] { new Vector3(10, 0, 0), new Vector3(25, 0, 5) };
        var d1 = ActorClipScript.StepMovement("base_1", 1, ref moveClip, ref moveFrame, steps.Length, i => steps[i]);
        var d2 = ActorClipScript.StepMovement("base_1", 2, ref moveClip, ref moveFrame, steps.Length, i => steps[i]);
        if (d1 != new Vector3(10, 0, 0) || d2 != new Vector3(15, 0, 5))
            throw new InvalidOperationException($"ActorClipScript.StepMovement delta mismatch: d1={d1}, d2={d2}.");

        string soundClip = ""; int soundFrame = -1;
        var played = new List<int>();
        ActorClipScript.CollectSounds("base_1", 5, 0f, ref soundClip, ref soundFrame,
            new[] { (2, 10, 4), (4, 10, 9), (6, 10, 12) }, _ => 2, s => played.Add(s));
        if (played.Count != 2 || played[0] != 6 || played[1] != 9)
            throw new InvalidOperationException("ActorClipScript.CollectSounds mismatch.");

        string scriptClip = ""; int scriptFrame = -1;
        var (nextClip, weaponOut) = ActorClipScript.StepScript("base_13", 10, controlled: false, ref scriptClip, ref scriptFrame,
            new[] { (4, 32), (8, 24) });
        if (nextClip != "base_14" || weaponOut != true)
            throw new InvalidOperationException($"ActorClipScript.StepScript mismatch: next={nextClip}, weapon={weaponOut}.");
    }
}
