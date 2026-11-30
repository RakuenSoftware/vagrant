// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.Vagrant.Field;

internal static class MemoryCardStateContracts
{
    private static string Text(int i) => $"T{i}";

    public static void Check()
    {
        CheckSaveAndOverwriteFlow();
        CheckLoadAndNoDataFlow();
        CheckMapPercent();
        Console.WriteLine("MEMORY_CARD_STATE_CONTRACTS_OK: save/overwrite, load/newest/no-data, fade, slides and MAP% without Godot");
    }

    private static void CheckSaveAndOverwriteFlow()
    {
        var state = new MemoryCardState();
        var gens = new int?[5];
        gens[0] = 5; // existing file in slot 1
        var sounds = new List<int>();
        int writes = 0;

        state.OpenSave(location: 12, access: false, Text);
        if (!state.Open || state.Stage != MemoryCardStage.Opening)
            throw new InvalidOperationException("OpenSave did not start in Opening.");

        int Step(string? button = null) => state.Step(
            b => b == button,
            Text,
            s => sounds.Add(s),
            (_, slot) => gens[slot - 1],
            (_, slot, _) => { writes++; gens[slot - 1] = 6; return true; });

        // Advance until Slots settles.
        for (int i = 0; i < 40 && state.Stage != MemoryCardStage.Slots; i++) Step();
        if (state.Stage != MemoryCardStage.Slots || !state.Settled())
            throw new InvalidOperationException($"Expected settled Slots, got {state.Showing}.");

        // Select slot 1 -> Checking -> Files.
        Step("ps_circle");
        if (state.Stage != MemoryCardStage.Checking) throw new InvalidOperationException("Circle did not enter Checking.");
        for (int i = 0; i < 100 && state.Stage != MemoryCardStage.Files; i++) Step();
        if (state.Stage != MemoryCardStage.Files) throw new InvalidOperationException("Checking did not reach Files.");

        // Pressing Circle on occupied slot 0 enters Overwrite (default NO).
        Step("ps_circle");
        if (state.Stage != MemoryCardStage.Overwrite || state.Confirm != 1)
            throw new InvalidOperationException("Occupied slot did not open Overwrite defaulting to NO.");
        for (int i = 0; i < 20 && !state.Settled(); i++) Step();
        // Move to YES (0) and confirm.
        Step("ps_up");
        if (state.Confirm != 0) throw new InvalidOperationException("Up did not switch confirm to YES.");
        Step("ps_circle");
        if (state.Stage != MemoryCardStage.Saving) throw new InvalidOperationException("YES did not enter Saving.");

        for (int i = 0; i < MemoryCardState.SaveFrames; i++) Step();
        if (state.Stage != MemoryCardStage.Saved || writes != 1 || state.Result != 1)
            throw new InvalidOperationException($"Save did not complete cleanly: stage={state.Stage}, writes={writes}, result={state.Result}.");

        // Dismiss after 16 frames.
        for (int i = 0; i < 17; i++) Step();
        int finalResult = Step("ps_circle");
        if (finalResult != 1 || state.Open)
            throw new InvalidOperationException($"Dismissing Saved did not close with 1: result={finalResult}, open={state.Open}.");
    }

    private static void CheckLoadAndNoDataFlow()
    {
        var state = new MemoryCardState();
        var gens = new int?[] { null, 3, null, 9, null }; // newest is index 3 (slot 4)
        (int Card, int FileIndex)? loaded = null;

        state.OpenLoad(fadeOut: true, Text);
        int Step(string? button = null) => state.Step(
            b => b == button,
            Text,
            null,
            (card, slot) => card == 1 ? gens[slot - 1] : null,
            null,
            (card, idx) => loaded = (card, idx));

        for (int i = 0; i < 40 && state.Stage != MemoryCardStage.Slots; i++) Step();
        // Choose card 2 (empty) -> NoData -> Back -> Slots.
        Step("ps_down");
        Step("ps_circle");
        for (int i = 0; i < 100 && state.Stage != MemoryCardStage.NoData; i++) Step();
        if (state.Stage != MemoryCardStage.NoData) throw new InvalidOperationException("Empty card on load did not enter NoData.");
        Step("ps_cross");
        for (int i = 0; i < 40 && state.Stage != MemoryCardStage.Slots; i++) Step();
        if (state.Stage != MemoryCardStage.Slots || state.Slot != 1)
            throw new InvalidOperationException("Returning from NoData did not restore slot 2 selection.");

        // Switch to card 1 -> Files starts on newest (index 3 -> Page=2, Slot=1).
        Step("ps_up");
        Step("ps_circle");
        for (int i = 0; i < 100 && state.Stage != MemoryCardStage.Files; i++) Step();
        if (state.Stage != MemoryCardStage.Files || state.ChosenFileIndex != 3)
            throw new InvalidOperationException($"Load did not focus newest file 3: got {state.ChosenFileIndex}.");

        Step("ps_circle");
        for (int i = 0; i < MemoryCardState.LoadFrames; i++) Step();
        if (state.Stage != MemoryCardStage.Saved || loaded != (1, 3))
            throw new InvalidOperationException("Load did not report loaded slot (1, 3).");

        // Dismiss -> Fading -> closed with 1.
        for (int i = 0; i < 17; i++) Step();
        Step("ps_circle");
        if (state.Stage != MemoryCardStage.Fading) throw new InvalidOperationException("Load did not enter Fading.");
        int res = 0;
        for (int i = 0; i < 35 && state.Open; i++) res = Step();
        if (res != 1 || state.Open || state.FadeAlpha < 0.9f)
            throw new InvalidOperationException($"Load fade did not finish cleanly: res={res}, open={state.Open}, alpha={state.FadeAlpha}.");
    }

    private static void CheckMapPercent()
    {
        var rooms = new (int Zone, int Map)[60];
        for (int i = 0; i < rooms.Length; i++) rooms[i] = (1, i);
        // Count bits 0..55 (all set in masks[0] and masks[1]).
        var masks = new long[] { -1L, -1L };
        // Visiting only room 55 also credits location 54 (2 rooms -> 2 * 100 / 361 = 0, so test 4 rooms + 55 -> 5 rooms = 1%).
        var visited = new HashSet<(int, int)> { (1, 0), (1, 1), (1, 2), (1, 55) };
        int pct = PlayRecord.MapPercent(rooms, masks, visited, bestPercent: 0);
        if (pct != 1) throw new InvalidOperationException($"Expected MAP% 1 (5/361), got {pct}.");
        int kept = PlayRecord.MapPercent(rooms, masks, visited, bestPercent: 42);
        if (kept != 42) throw new InvalidOperationException("BestMapPercent floor was not preserved.");
    }
}
