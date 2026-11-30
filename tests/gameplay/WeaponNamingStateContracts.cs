// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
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

        // StatusScreenState (MENU4 STATUS).
        var status = new StatusScreenState();
        status.Open();
        if (status.Chosen != 0 || status.DefencePage != -1 || status.EquipStage != 0)
            throw new InvalidOperationException("StatusScreenState.Open did not reset state.");

        // Limb navigation (0 -> 1 -> 2, and skip missing limbs to stat row 6).
        var down = status.Step(a => a == "ps_down", _ => false, true, true, 2, 2, 2, 0, 0, _ => true, i => i);
        if (status.Chosen != 1 || down.Sound != StatusScreenSound.Change)
            throw new InvalidOperationException("StatusScreenState down from limb 0 failed.");
        status.Step(a => a == "ps_down", _ => false, true, true, 2, 2, 2, 0, 0, _ => true, i => i);
        if (status.Chosen != 6)
            throw new InvalidOperationException("StatusScreenState did not skip missing limbs to stat row 6.");
        // Left from stat row 6 enters icon row 13, right/left navigates icons.
        status.Step(a => a == "ps_left", _ => false, true, true, 2, 2, 2, 0, 0, _ => true, i => i);
        if (status.Chosen != 13 || status.Icon != 0)
            throw new InvalidOperationException("StatusScreenState did not enter icon row 13.");
        status.Step(a => a == "ps_right", _ => false, true, true, 2, 2, 2, 0, 0, _ => true, i => i);
        if (status.Icon != 1)
            throw new InvalidOperationException("StatusScreenState did not advance icon index.");

        // L2 + d-pad rotates model without moving cursor.
        var turn = status.Step(_ => false, a => a is "ps_l2" or "ps_right" or "ps_up", true, true, 2, 2, 2, 0, 0, _ => true, i => i);
        if (turn.TurnYaw != 64 || turn.TurnPitch != -64)
            throw new InvalidOperationException("StatusScreenState L2 rotation mismatch.");

        // Fighter cycling via R1.
        var cycle = status.Step(a => a == "ps_r1", _ => false, true, true, 2, 2, 3, 0, 0, _ => true, i => i);
        if (cycle.FighterDelta != 1 || cycle.Sound != StatusScreenSound.Change)
            throw new InvalidOperationException("StatusScreenState R1 fighter cycle failed.");

        // Defence page (Square on Ashley limb -> page 1 AFFINITY, Square -> page 2 TYPE, L1/R1 cycles limb, Cross exits).
        status.Chosen = 0;
        var defOpen = status.Step(a => a == "ps_square", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        if (status.DefencePage != 1 || defOpen.Sound != StatusScreenSound.Select)
            throw new InvalidOperationException("StatusScreenState did not open DefencePage 1.");
        status.Step(a => a == "ps_square", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        if (status.DefencePage != 2)
            throw new InvalidOperationException("StatusScreenState did not toggle DefencePage 1 -> 2.");
        status.Step(a => a == "ps_r1", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        if (status.Chosen != 1)
            throw new InvalidOperationException("StatusScreenState R1 on DefencePage did not cycle limb.");
        status.Step(a => a == "ps_cross", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        if (status.DefencePage != -1)
            throw new InvalidOperationException("StatusScreenState Cross did not close DefencePage.");

        // Equipment inspection (Circle -> stage 1, Circle -> stage 2, Square cycles stat page, Cross -> stage 1 -> stage 0).
        var eq1 = status.Step(a => a == "ps_circle", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i + 1);
        if (status.EquipStage != 1 || eq1.NewSlot != 4)
            throw new InvalidOperationException("StatusScreenState did not enter EquipStage 1 with limb slot.");
        var eq2 = status.Step(a => a == "ps_circle", _ => false, true, true, 3, 0, 1, 4, 0, s => s == 4, i => i + 1);
        if (status.EquipStage != 2 || eq2.NewStatPage != 0)
            throw new InvalidOperationException("StatusScreenState did not enter EquipStage 2.");
        var eqPage = status.Step(a => a == "ps_square", _ => false, true, true, 3, 0, 1, 4, 0, _ => true, i => i + 1);
        if (eqPage.NewStatPage != 1)
            throw new InvalidOperationException("StatusScreenState EquipStage 2 did not advance stat page.");
        status.Step(a => a == "ps_cross", _ => false, true, true, 3, 0, 1, 4, 1, _ => true, i => i + 1);
        var eqBack = status.Step(a => a == "ps_cross", _ => false, true, true, 3, 0, 1, 4, 1, _ => true, i => i + 1);
        if (status.EquipStage != 0 || !eqBack.ResetChosenFromSlot)
            throw new InvalidOperationException("StatusScreenState EquipStage 1 Cross did not return to stage 0.");

        // Cross at overview leaves page; Triangle closes menu.
        var leave = status.Step(a => a == "ps_cross", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        var close = status.Step(a => a == "ps_triangle", _ => false, true, true, 3, 0, 1, 0, 0, _ => true, i => i);
        if (leave.Action != StatusScreenAction.LeavePage || close.Action != StatusScreenAction.CloseMenu)
            throw new InvalidOperationException("StatusScreenState Cross/Triangle exit actions mismatch.");

        // ReclaimState (MENU2.PRG actionUnlock).
        var reclaim = new ReclaimState();
        List<int> Rem(int kind) => kind == 0 ? new List<int> { 22, 23 } : new List<int> { 40 };
        var rOpen = reclaim.Open(188, ability: true, Rem);
        if (rOpen.Event != ReclaimEvent.ShowArt || rOpen.Id != 188 || reclaim.Stage != 0 || reclaim.Wait != 120 || ReclaimState.ArtCategory(188) != 2)
            throw new InvalidOperationException("ReclaimState.Open with art did not enter stage 0.");
        var rKind = reclaim.Step(a => a == "ps_circle", 0, Rem);
        if (!rKind.ClearMessage || reclaim.Stage != 1)
            throw new InvalidOperationException("ReclaimState dismissing art message did not enter kind choice stage 1.");
        reclaim.Step(_ => false, 1, Rem);
        if (reclaim.Cursor != 1) throw new InvalidOperationException("ReclaimState stage 1 did not toggle kind cursor.");
        reclaim.Step(a => a == "ps_circle", 0, Rem);
        if (reclaim.Stage != 2 || reclaim.Kind != 1 || reclaim.Reclaimable.Count != 1 || reclaim.Reclaimable[0] != 40)
            throw new InvalidOperationException("ReclaimState did not enter ability picker stage 2 for defense.");
        var rBack = reclaim.Step(a => a == "ps_cross", 0, Rem);
        if (reclaim.Stage != 1 || rBack.Sound != ReclaimSound.Leave || reclaim.Cursor != 1)
            throw new InvalidOperationException("ReclaimState Cross in stage 2 did not return to kind choice.");
        reclaim.Step(_ => false, -1, Rem); // back to chain (0)
        reclaim.Step(a => a == "ps_circle", 0, Rem);
        reclaim.Step(_ => false, 1, Rem); // cursor 0 -> 1 (ability 23)
        var rPick = reclaim.Step(a => a == "ps_circle", 0, Rem);
        if (rPick.Event != ReclaimEvent.ShowAbility || rPick.Id != 23 || reclaim.Stage != 3 || reclaim.Wait != 120)
            throw new InvalidOperationException("ReclaimState did not reclaim chosen ability 23.");
        var rClose = reclaim.Step(a => a == "ps_circle", 0, Rem);
        if (rClose.Event != ReclaimEvent.Close || !rClose.ClearMessage)
            throw new InvalidOperationException("ReclaimState stage 3 dismiss did not close.");

        // MagicMenuState (MENU0) & BreakArtsMenuState (MENU1).
        var magic = new MagicMenuState();
        var mOpen = magic.Step(a => a == "ps_circle", 0, true, true, 2, new[] { 0, 1, 2 }, c => c == 0 ? new[] { 10, 11 } : Array.Empty<int>(), s => s == 10);
        if (magic.MagicClass != 0 || mOpen.Sound != MenuSound.Select)
            throw new InvalidOperationException("MagicMenuState did not open class 0.");
        var mCast = magic.Step(a => a == "ps_circle", 0, true, true, 2, new[] { 0, 1, 2 }, _ => new[] { 10, 11 }, s => s == 10);
        if (mCast.Action != MagicAction.CastSpell || mCast.TargetId != 10)
            throw new InvalidOperationException("MagicMenuState did not cast castable spell 10.");
        magic.Step(a => a == "ps_cross", 0, true, true, 2, new[] { 0, 1, 2 }, _ => new[] { 10, 11 }, _ => true);
        magic.Cursor = 4; // Teleport
        magic.Step(a => a == "ps_circle", 0, true, true, 2, new[] { 0, 1, 2 }, _ => Array.Empty<int>(), _ => true);
        if (magic.MagicClass != 4 || magic.Cursor != 1)
            throw new InvalidOperationException("MagicMenuState Teleport did not preselect current savePoint-1.");
        var mTele = magic.Step(a => a == "ps_circle", 1, true, true, 2, new[] { 0, 1, 2 }, _ => Array.Empty<int>(), _ => true);
        if (mTele.Action != MagicAction.Teleport || mTele.TargetId != 2)
            throw new InvalidOperationException("MagicMenuState Teleport did not return destination 2.");

        var arts = new BreakArtsMenuState { Category = 1 };
        var reclaimed = new List<int> { 184, 185, 188 };
        if (BreakArtsMenuState.CategoryArts(1, reclaimed).Count != 2 || !BreakArtsMenuState.IsUsable(184, true, 1, 100, 25) || BreakArtsMenuState.IsUsable(184, false, 1, 100, 25))
            throw new InvalidOperationException("BreakArtsMenuState CategoryArts/IsUsable mismatch.");
        var aUse = arts.Step(a => a == "ps_circle", 0, reclaimed, _ => true);
        if (aUse.Action != ArtsAction.UseArt || aUse.ArtId != 184)
            throw new InvalidOperationException("BreakArtsMenuState did not use art 184.");
        arts.Cursor = 2; // View Arts
        arts.Step(a => a == "ps_circle", 0, reclaimed, _ => true);
        if (!arts.ViewingCategories || arts.Cursor != 0)
            throw new InvalidOperationException("BreakArtsMenuState did not open View Arts category picker.");
        arts.Step(a => a == "ps_circle", 1, reclaimed, _ => true); // category 2 (index 1)
        if (arts.ViewingCategories || arts.Category != 2 || arts.Cursor != 1)
            throw new InvalidOperationException("BreakArtsMenuState did not select category 2 and place cursor on View Arts.");

        // ContainerMenuState (MENU/MENUD).
        var box = new ContainerMenuState();
        box.Open();
        if (box.Stage != -1) throw new InvalidOperationException("ContainerMenuState.Open did not start at stage -1.");
        var bAccess = box.Step(a => a == "ps_circle", 0, 2, _ => new List<int>(), _ => ("", false));
        if (bAccess.Action != ContainerAction.EnterAccess || box.Stage != -2)
            throw new InvalidOperationException("ContainerMenuState YES did not enter card access stage -2.");
        box.Step(_ => false, 0, 2, _ => new List<int>(), _ => ("", false));
        box.Step(_ => false, 0, 2, _ => new List<int>(), _ => ("", false));
        if (box.Stage != 0) throw new InvalidOperationException("ContainerMenuState did not reach stage 0 after access wait.");
        var bStore = box.Step(a => a == "ps_circle", 1, 2, _ => new List<int>(), _ => ("", false));
        if (bStore.Action != ContainerAction.LoadEntries || !box.Storing || box.Stage != 1 || box.Category != ContainerMenuState.PickedCategory)
            throw new InvalidOperationException("ContainerMenuState STORE did not load entries in stage 1.");
        // Move right to category 0 (weapons), pick entry 2, discard entry 0 -> pending index shifts 2 -> 1.
        box.Step(a => a == "ps_right", 0, 2, _ => new List<int> { 0, 2 }, _ => ("", false));
        box.Step(a => a == "ps_circle", 1, 2, _ => new List<int> { 0, 2 }, _ => ("", false)); // opens action box on entry 2
        box.Step(a => a == "ps_circle", 0, 2, _ => new List<int> { 0, 2 }, _ => ("", false)); // queues entry 2
        if (box.Pending.Count != 1 || box.Pending[0] != 2)
            throw new InvalidOperationException("ContainerMenuState did not queue entry 2.");
        box.Step(a => a == "ps_circle", 0, 2, _ => new List<int> { 0 }, _ => ("", false)); // opens action box on entry 0
        var bDisc = box.Step(a => a == "ps_circle", 1, 2, _ => new List<int> { 0 }, _ => ("", true)); // discards entry 0
        if (!bDisc.DiscardSound || box.Pending[0] != 1)
            throw new InvalidOperationException("ContainerMenuState discard did not shift pending index 2 -> 1.");
        box.Step(a => a == "ps_cross", 0, 2, _ => new List<int>(), _ => ("", false));
        if (box.Stage != 2) throw new InvalidOperationException("ContainerMenuState Cross with pending did not enter confirmation stage 2.");
        var bCommit = box.Step(a => a == "ps_circle", 0, 2, _ => new List<int>(), _ => ("", false));
        if (bCommit.Action != ContainerAction.CommitTransfer || box.Stage != 0)
            throw new InvalidOperationException("ContainerMenuState YES confirm did not commit transfer.");

        // MagicMenuState.GrimoireSpell and AbilitiesMenuState (MENU2).
        if (MagicMenuState.GrimoireSpell(106, new[] { 106, 107 }) != 108 || MagicMenuState.GrimoireSpell(106, new[] { 106, 107, 108, 109 }) != 109)
            throw new InvalidOperationException("GrimoireSpell levelled spell progression mismatch.");
        var ab = new AbilitiesMenuState();
        int[] chains = new int[3], defs = new int[3];
        var knownAb = new[] { 22, 23, 40 };
        ab.Step(a => a == "ps_circle", 0, k => AbilitiesMenuState.KindAbilities(k, knownAb), chains, defs);
        if (ab.Kind != 0) throw new InvalidOperationException("AbilitiesMenuState did not open chain kind 0.");
        ab.Step(a => a == "ps_circle", 0, k => AbilitiesMenuState.KindAbilities(k, knownAb), chains, defs);
        ab.Step(a => a == "ps_triangle", 0, k => AbilitiesMenuState.KindAbilities(k, knownAb), chains, defs); // moves 22 from Circle to Triangle
        if (chains[0] != 0 || chains[1] != 22)
            throw new InvalidOperationException("AbilitiesMenuState did not deduplicate ability 22 when rebinding to Triangle.");
        ab.Step(a => a == "ps_cross", 0, k => AbilitiesMenuState.KindAbilities(k, knownAb), chains, defs);
        var (abLeave, _) = ab.Step(a => a == "ps_cross", 0, k => AbilitiesMenuState.KindAbilities(k, knownAb), chains, defs);
        if (ab.Kind != -1 || !abLeave)
            throw new InvalidOperationException("AbilitiesMenuState Cross did not back out and leave page.");

        Console.WriteLine("WEAPON_NAMING_AND_STATUS_CONTRACTS_OK: MENU0 magic, MENU1 arts, MENU2 abilities/reclaim, MENU4 status, MENU8 keyboard, MENUD container and BattleFighter status icons/limbs without Godot");
    }
}
