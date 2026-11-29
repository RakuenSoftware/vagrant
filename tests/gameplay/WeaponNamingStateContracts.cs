// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Field;

internal static class WeaponNamingStateContracts
{
    public static void Check()
    {
        var grid = new string[9];
        for (int r = 0; r < 9; r++)
            grid[r] = new string((char)('A' + r), 14);
        grid[0] = "ABCDEFGHIJKLMN";
        grid[1] = "OPQRSTUVWXYZ01";

        var state = new WeaponNamingState();
        state.Begin("SWD");
        if (state.Wait != 8 || !state.Value.StartsWith("SWD", StringComparison.Ordinal) || state.Value.Length != 20)
            throw new InvalidOperationException("WeaponNamingState.Begin did not initialize 20-char buffer and 8-frame wait.");

        // Wait ticks down before accepting input.
        for (int i = 0; i < 8; i++)
        {
            var (outcome, sound) = state.Step(a => a == "ps_circle", grid, "Fandango");
            if (outcome != WeaponNamingOutcome.Ongoing || sound != WeaponNamingSound.None)
                throw new InvalidOperationException("Input was processed during 8-frame entrance wait.");
        }

        // Type 'A' at caret 0 -> "AWD", caret moves to 1.
        state.Step(a => a == "ps_circle", grid, "Fandango");
        if (!state.Value.StartsWith("AWD", StringComparison.Ordinal) || state.Caret != 1)
            throw new InvalidOperationException("Typing on grid did not overwrite cell and advance caret.");

        // Insert space at caret 1 -> "A WD".
        state.Step(a => a == "ps_triangle", grid, "Fandango");
        if (!state.Value.StartsWith("A WD", StringComparison.Ordinal))
            throw new InvalidOperationException("Insert did not shift characters right.");

        // Backspace -> removes 'A', caret -> 0, " WD".
        state.Step(a => a == "ps_cross", grid, "Fandango");
        if (!state.Value.StartsWith(" WD", StringComparison.Ordinal) || state.Caret != 0)
            throw new InvalidOperationException("Backspace did not move caret left and delete.");

        // Delete at caret 0 -> "WD".
        state.Step(a => a == "ps_square", grid, "Fandango");
        if (!state.Value.StartsWith("WD", StringComparison.Ordinal))
            throw new InvalidOperationException("Delete did not shift characters left.");

        // Move left from column 0 -> enters side command column (DEL=2 on row 0).
        state.Step(a => a == "ps_left", grid, "Fandango");
        if (state.Command != 2)
            throw new InvalidOperationException("Moving left from column 0 row 0 did not select command 2.");

        // Start opens confirmation prompt with trimmed candidate "WD", then Circle confirms.
        var (confirmPrompt, promptSound) = state.Step(a => a == "ps_start", grid, "Fandango");
        if (confirmPrompt != WeaponNamingOutcome.Ongoing || promptSound != WeaponNamingSound.Select || state.Answer != 0 || state.Candidate != "WD")
            throw new InvalidOperationException("Start did not open Yes/No/Cancel prompt with trimmed candidate.");
        var (confirmed, selectSound) = state.Step(a => a == "ps_circle", grid, "Fandango");
        if (confirmed != WeaponNamingOutcome.Confirmed || selectSound != WeaponNamingSound.Select)
            throw new InvalidOperationException("Confirming answer 0 did not return Confirmed.");

        // Empty name falls back to blade's default item name, and answer 2 cancels.
        state.Begin("");
        for (int i = 0; i < 8; i++) state.Step(_ => false, grid, "Fandango");
        state.Step(a => a == "ps_start", grid, "Fandango");
        if (state.Candidate != "Fandango")
            throw new InvalidOperationException("Empty name did not fall back to default weapon name.");
        state.Step(a => a == "ps_up", grid, "Fandango"); // 0 -> 2 (Cancel)
        var (cancelled, _) = state.Step(a => a == "ps_circle", grid, "Fandango");
        if (cancelled != WeaponNamingOutcome.Cancelled)
            throw new InvalidOperationException("Selecting answer 2 did not return Cancelled.");

        // BattleFighter.StatusIcons, ShownLimb, IndexOfLimb.
        var fighter = new BattleFighter();
        fighter.Status = (1u << BattleStatus.Bit(BattleStatus.Poison)) | (1u << BattleStatus.Bit(BattleStatus.Herakles));
        var icons = fighter.StatusIcons();
        if (icons.Count != 2 || icons[0] != 1 || icons[1] != 9)
            throw new InvalidOperationException("BattleFighter.StatusIcons ordering mismatch.");
        fighter.Limbs.Add(new BattleLimb { MaxHp = 0 });
        fighter.Limbs.Add(new BattleLimb { MaxHp = 50 });
        fighter.Limbs.Add(new BattleLimb { MaxHp = 0 });
        fighter.Limbs.Add(new BattleLimb { MaxHp = 80 });
        if (fighter.ShownLimb(0) != -1 || fighter.ShownLimb(1) != 0 || fighter.ShownLimb(3) != 1 || fighter.IndexOfLimb(1) != 3)
            throw new InvalidOperationException("BattleFighter.ShownLimb/IndexOfLimb mismatch.");

        Console.WriteLine("WEAPON_NAMING_AND_STATUS_CONTRACTS_OK: MENU8 keyboard, fallback/cancel and BattleFighter status icons/limbs without Godot");
    }
}
