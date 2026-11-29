// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Imaging;
using Wol.Games.Vagrant.Ending;
using Wol.Games.Vagrant.Field;

internal static class ResultsStateContracts
{
    public static void Check()
    {
        var sounds = new List<int>();
        var stopped = new List<int>();
        var state = new ResultsState(() => 0x20) { Sound = sounds.Add, StopSound = stopped.Add };
        var reel0 = new (int, int)[16];
        for (int i = 0; i < 16; i++) reel0[i] = (13 + i % 5, i + 1);
        state.Configure(new ResultsTables(
            KillPoints: [100, 200],
            AttackPoints: [10, 25],
            TitleThresholds: [10, 5, 0],
            ScoreThresholds: [500000, 100000, 0],
            Reels: [reel0, reel0, reel0]));

        // Kills (2*100 + 1*200 = 400) + attacks (3*10 = 30) + chain 10*20=200 + 1 trial (20000) + 1 clear (100000) = 120630,
        // doubled for play time < 300 minutes = 241260, + streak 500 + other 1000 = 242760.
        long score = state.Reckon([2, 1], [3, 0], maxChain: 10, clears: 1, timeTrials: 1, playMinutes: 200, streak: 500, other: 1000);
        if (score != 242760) throw new InvalidOperationException($"Unexpected reckoned score {score}.");
        if (state.Rank(score, titles: 6) != 1 || state.Rank(score, titles: 2) != 2)
            throw new InvalidOperationException("Rank lookup did not respect both title and score thresholds.");

        state.Open((int)score, percent: 64, titles: 6, strength: 10, intelligence: 20, agility: 15);
        if (!state.Showing || state.ReelIndex != 0 || state.RankIndex != 1)
            throw new InvalidOperationException("ResultsState.Open did not select the expected reel and rank.");

        // Skip count-up with Circle, spin up to max speed, stop with Circle, confirm landed stop.
        state.Step(circle: true);
        for (int i = 0; i < 70 && state.Speed < 48; i++) state.Step(circle: false);
        if (state.Speed != 48 || !sounds.Contains(0x74) || !sounds.Contains(0x75))
            throw new InvalidOperationException("Bonus reel did not reach full speed and start its loop sound.");
        state.Step(circle: true);
        for (int i = 0; i < 100 && state.Phase == 1; i++) state.Step(circle: false);
        if (state.Phase != 2 || !stopped.Contains(0x74) || !stopped.Contains(0x75))
            throw new InvalidOperationException("Bonus reel did not land and stop its loop sound.");
        state.Step(circle: true);
        for (int i = 0; i < 10 && state.Showing; i++) state.Step(circle: false);
        if (state.Showing || state.Result.Amount <= 0)
            throw new InvalidOperationException("Results screen did not close and return the landed bonus.");

        // EndingPlayer: GTE Divide/Project, Sine/Ease, script execution and 128-frame Start skip onto Ps1GpuCanvas.
        if (EndingPlayer.Divide(512, 512) != 0x10000 || EndingPlayer.Project(0, 0, 0) != (160, 112))
            throw new InvalidOperationException("EndingPlayer GTE Divide/Project center mismatch.");
        var canvas = new Ps1GpuCanvas();
        var player = new EndingPlayer(canvas);
        var sine = new ushort[1026];
        for (int i = 0; i < 513; i++)
        {
            double rad = i * Math.PI / 2048.0;
            sine[i * 2] = (ushort)Math.Round(Math.Sin(rad) * 4096.0);
            sine[i * 2 + 1] = (ushort)Math.Round(Math.Cos(rad) * 4096.0);
        }
        // Script: 5 (FadeIn), 4, 2 (Mark), 1, 200 (Wait 400 frames), 255 (End).
        byte[] script = { 5, 4, 2, 1, 200, 255 };
        player.LoadSynthetic(script, 0, sine);
        if (player.Sine(1024) != 4096 || player.Sine(3072) != -4096 || player.Ease(0, 64, 128) != 2048)
            throw new InvalidOperationException("EndingPlayer Sine/Ease mismatch.");
        // Step 1 triggers Start skip; skip completes after 128 ticks of Skip task (total 129 steps).
        player.Step(startPressed: true);
        canvas.EndFrame();
        for (int i = 0; i < 127 && !player.Done; i++)
        {
            player.Step(startPressed: false);
            canvas.EndFrame();
        }
        if (player.Done) throw new InvalidOperationException("EndingPlayer Start skip finished too early.");
        player.Step(startPressed: false);
        canvas.EndFrame();
        if (!player.Done || player.Frames != 129)
            throw new InvalidOperationException($"EndingPlayer Start skip did not finish on frame 129: Done={player.Done}, Frames={player.Frames}.");

        Console.WriteLine("RESULTS_STATE_CONTRACTS_OK: score reckoning, rank thresholds, bonus reel spin/land, sound triggers and EndingPlayer credits/skip without Godot");
    }
}
