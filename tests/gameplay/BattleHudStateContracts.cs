// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.Vagrant.Battle;

internal static class BattleHudStateContracts
{
    public static void Check()
    {
        // Limb health tiers: <2 -> 0, <25% -> 1, <75% -> 2, <100% -> 3, full -> 4.
        if (BattleHudState.LimbState(0, 100) != 0 || BattleHudState.LimbState(1, 100) != 0)
            throw new InvalidOperationException("LimbState under 2 HP must be 0.");
        if (BattleHudState.LimbState(24, 100) != 1 || BattleHudState.LimbState(25, 100) != 2)
            throw new InvalidOperationException("LimbState 25% boundary mismatch.");
        if (BattleHudState.LimbState(74, 100) != 2 || BattleHudState.LimbState(75, 100) != 3)
            throw new InvalidOperationException("LimbState 75% boundary mismatch.");
        if (BattleHudState.LimbState(99, 100) != 3 || BattleHudState.LimbState(100, 100) != 4)
            throw new InvalidOperationException("LimbState full boundary mismatch.");

        // Bar length: ceil(value * 64 / most), clamped to [0, 64].
        if (BattleHudState.BarLength(0, 100) != 0 || BattleHudState.BarLength(10, 0) != 0)
            throw new InvalidOperationException("BarLength zero/invalid mismatch.");
        if (BattleHudState.BarLength(1, 100) != 1 || BattleHudState.BarLength(50, 100) != 32 || BattleHudState.BarLength(120, 100) != 64)
            throw new InvalidOperationException("BarLength ceiling/clamp mismatch.");

        var hud = new BattleHudState();
        var limbs = new (int, int)[] { (100, 100), (80, 100), (50, 100), (10, 100), (1, 100) };
        if (!hud.SetValues(200, 250, 40, 80, 15, true, limbs))
            throw new InvalidOperationException("SetValues did not report change on first update.");
        if (hud.SetValues(200, 250, 40, 80, 15, true, limbs))
            throw new InvalidOperationException("SetValues reported change when values were identical.");
        if (hud.Limbs[0] != 4 || hud.Limbs[1] != 3 || hud.Limbs[2] != 2 || hud.Limbs[3] != 1 || hud.Limbs[4] != 0)
            throw new InvalidOperationException("SetValues limb states mismatch.");

        // BATTLE MODE banner slide (0..4) and pulse.
        for (int i = 0; i < 4; i++) hud.Step30Hz();
        if (hud.Slide != 4 || hud.BannerY != 8 || hud.Pulse != 0)
            throw new InvalidOperationException("BATTLE MODE did not finish sliding in over 4 frames.");
        hud.Step30Hz();
        if (hud.Pulse != 128)
            throw new InvalidOperationException("BATTLE MODE pulse did not advance once fully slid in.");
        var (r, g, b) = hud.BannerTint();
        if (r <= g || MathF.Abs(g - b) > 0.001f)
            throw new InvalidOperationException("BATTLE MODE banner tint did not pulse red over half-grey.");

        // Target part lists slide and centring.
        hud.SetTargets(new[] { "HEAD", "BODY", "LEGS" }, 1);
        if (hud.SlideFrames != 0 || hud.PartsFirstRow() != 106f)
            throw new InvalidOperationException("PartsFirstRow or SlideFrames reset mismatch.");
        if (BattleHudState.RowSlide(0, 0) != 56 || BattleHudState.RowSlide(0, 4) != 0)
            throw new InvalidOperationException("RowSlide mismatch.");

        // Timing labels, chain count, and cue lifetimes/clamping.
        hud.SetCue(100, 20, 3);
        hud.SetCue(200, 200, 2); // holds first position, adds frames
        if (hud.CueAt != (100, 20) || hud.CueFrames != 5)
            throw new InvalidOperationException("SetCue did not hold first point or accumulate frames.");
        if (hud.CueDrawPosition() != (120, 60))
            throw new InvalidOperationException("CueDrawPosition above y=40 clamp mismatch.");

        hud.SetTiming(2, 4);
        hud.SetChains(1);
        if (BattleHudState.TimingText(2, 4) != "PERFECT!" || BattleHudState.ChainsText(1) != "1 CHAIN" || BattleHudState.ChainsText(3) != "3 CHAINS")
            throw new InvalidOperationException("Timing/chain text formatting mismatch.");
        for (int i = 0; i < 46; i++) hud.StepLabels();
        if (hud.Timing != null || hud.CueAt != null || hud.Chains is not { Count: 1, Age: 46 })
            throw new InvalidOperationException("StepLabels lifetime mismatch at frame 46.");
        for (int i = 0; i < 45; i++) hud.StepLabels();
        if (hud.Chains != null)
            throw new InvalidOperationException("Chains label did not expire at frame 91.");

        // Edge pointer clamping octants.
        var topLeft = BattleHudState.ClampEdgePointer(0, 0);
        if (!topLeft.Offscreen || topLeft.X != 16 || topLeft.Y != 40 || topLeft.OctantIndex != 7)
            throw new InvalidOperationException("ClampEdgePointer top-left mismatch.");
        var onScreen = BattleHudState.ClampEdgePointer(160, 120);
        if (onScreen.Offscreen || onScreen.OctantIndex != -1)
            throw new InvalidOperationException("ClampEdgePointer on-screen mismatch.");

        // Status icon ordering.
        uint bits = (1u << BattleStatus.Bit(BattleStatus.Herakles)) | (1u << BattleStatus.Bit(BattleStatus.Degenerate));
        if (!hud.SetStatuses(bits) || hud.Statuses.Count != 2 || hud.Statuses[0] != BattleStatus.Degenerate || hud.Statuses[1] != BattleStatus.Herakles)
            throw new InvalidOperationException("SetStatuses ordering mismatch.");
        if (hud.SetStatuses(bits))
            throw new InvalidOperationException("SetStatuses reported change for identical bitmask.");

        // Gear-change notice queue: 21-frame clock, 10px lift on older notices, 61-frame lifetime.
        hud.AddNotice(0, 0, 16, 16, 16, 0, 16, 16, true, 1, 1, 1);
        hud.AddNotice(0, 0, 16, 16, 16, 0, 16, 16, false, 1, 0, 0);
        if (hud.NoticesShown != 0)
            throw new InvalidOperationException("Newly queued notices should wait before showing.");
        for (int i = 0; i < 21; i++) hud.StepNotices();
        if (hud.NoticesShown != 1 || hud.Notices[0].Lift != 0)
            throw new InvalidOperationException("First notice did not show after 21 frames.");
        for (int i = 0; i < 21; i++) hud.StepNotices();
        if (hud.NoticesShown != 2 || hud.Notices[0].Lift != 10 || hud.Notices[1].Lift != 0)
            throw new InvalidOperationException("Second notice did not show and lift the first by 10px.");
        for (int i = 0; i < 40; i++) hud.StepNotices();
        if (hud.Notices.Count != 1)
            throw new InvalidOperationException("First notice did not expire after 61 shown frames.");

        Console.WriteLine("BATTLE_HUD_STATE_CONTRACTS_OK");
    }
}
