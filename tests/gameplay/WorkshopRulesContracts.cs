// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.Vagrant.Field;

internal static class WorkshopRulesContracts
{
    public static void Check()
    {
        // Bag categories and limits.
        if (WorkshopRules.BagCategory("weapons") != 0 || WorkshopRules.BagCategory("blade") != 1
            || WorkshopRules.BagCategory("grip") != 2 || WorkshopRules.BagCategory("shield") != 3
            || WorkshopRules.BagCategory("armour") != 4 || WorkshopRules.BagCategory("gem") != 5
            || WorkshopRules.BagCategory("item") != 6 || WorkshopRules.BagLimits[6] != 64)
            throw new InvalidOperationException("Unexpected bag category mapping or limits.");

        // Repair restores DP to max at 1 PP per 100 DP restored.
        var (newDp, newPp, repaired) = WorkshopRules.Repair(1300, 2000, 70);
        if (!repaired || newDp != 2000 || newPp != 63)
            throw new InvalidOperationException($"Repair mismatch: dp={newDp}, pp={newPp}, repaired={repaired}.");
        var (_, _, noop) = WorkshopRules.Repair(2000, 2000, 50);
        if (noop) throw new InvalidOperationException("Full-DP piece should not report repaired.");

        // MixTypes uses weight[1] when strongest type matches, weight[0] otherwise.
        var sameTop = WorkshopRules.MixTypes(new[] { 5, 10, 20, 5 }, new[] { 9, 4, 30, 5 }, new[] { 6, 8 });
        if (sameTop[0] != 5 || sameTop[1] != 11 || sameTop[2] != 40 || sameTop[3] != 8)
            throw new InvalidOperationException($"MixTypes (same top) mismatch: [{string.Join(",", sameTop)}].");
        var diffTop = WorkshopRules.MixTypes(new[] { 5, 30, 10, 5 }, new[] { 9, 4, 30, 5 }, new[] { 6, 8 });
        if (diffTop[0] != 5 || diffTop[1] != 20 || diffTop[2] != 24 || diffTop[3] != 6)
            throw new InvalidOperationException($"MixTypes (diff top) mismatch: [{string.Join(",", diffTop)}].");

        // MixAttributes preserves highest/lowest and scales intermediate sums.
        var positions = new int[36];
        positions[0 * 6 + 1] = 1;
        var mixed = WorkshopRules.MixAttributes(
            new[] { 40, 10, 0, -20, 5, 5, 99 },
            new[] { 10, 30, 0, 5, 5, 5, 77 },
            count: 6,
            positions: positions,
            weights: new[] { 5, 6 });
        if (mixed[0] != 40 || mixed[3] != -20 || mixed[1] != 24 || mixed[6] != 99)
            throw new InvalidOperationException($"MixAttributes mismatch: [{string.Join(",", mixed)}].");

        // Equipment class/affinity ranking.
        var (rank, tier, dominant) = WorkshopRules.RankEquipment(new[] { 10, 65, 25, 0, 0, 0, 98, 0, 0, 0, 0, 0, 0 });
        if (rank != 6 || tier != 2 || dominant != 6)
            throw new InvalidOperationException($"RankEquipment mismatch: rank={rank}, tier={tier}, dominant={dominant}.");

        // MENUC combining table cell math (blades, shields, armour, and invalid cross-kind rejection).
        var bladeCells = WorkshopRules.CombineCells("blade", 5, 4, 2, "blades", 10, 3, 1);
        if (bladeCells != ("blades", 5 * 96 + 10, 1 * 500 + 2 * 50 + 0 * 10 + 1, 0))
            throw new InvalidOperationException($"CombineCells blade mismatch: {bladeCells}.");
        var shieldCells = WorkshopRules.CombineCells("shield", 128, 3, 0, "shield", 130, 5, 0);
        if (shieldCells != ("shields", 2 * 17 + 4, 3 * 8 + 5, 126))
            throw new InvalidOperationException($"CombineCells shield mismatch: {shieldCells}.");
        var armourCells = WorkshopRules.CombineCells("armour", 145, 2, 3, "armour", 146, 4, 5);
        if (armourCells != ("armour", (19 - 16) * 65 + (20 - 16), 2 * 128 + 1 * 32 + 4 * 4 + 3, 126))
            throw new InvalidOperationException($"CombineCells armour mismatch: {armourCells}.");
        if (WorkshopRules.CombineCells("blade", 5, 4, 2, "shield", 128, 3, 0) != null)
            throw new InvalidOperationException("CombineCells did not reject blade+shield.");
        if (WorkshopRules.CombineCells("shield", 128, 3, 0, "armour", 145, 2, 3) != null)
            throw new InvalidOperationException("CombineCells did not reject shield+armour.");

        // GripFamily, Fits, IsTwoHanded, WorkshopWorks, TeleportCost.
        if (!WorkshopRules.Fits(2, 1) || !WorkshopRules.Fits(5, 2) || !WorkshopRules.Fits(8, 3) || !WorkshopRules.Fits(9, 4) || WorkshopRules.Fits(2, 2))
            throw new InvalidOperationException("GripFamily/Fits mismatch.");
        if (WorkshopRules.IsTwoHanded(2) || !WorkshopRules.IsTwoHanded(3) || !WorkshopRules.IsTwoHanded(8))
            throw new InvalidOperationException("IsTwoHanded mismatch.");
        if (!WorkshopRules.WorkshopWorks(1, 3, new[] { 0, 1 << 3 }) || WorkshopRules.WorkshopWorks(1, 4, new[] { 0, 1 << 3 }))
            throw new InvalidOperationException("WorkshopWorks mismatch.");
        if (WorkshopRules.TeleportCost(1, 4, new[] { 2, 3, 5, 7, 11 }) != 15 + 3 + 5 + 7
            || WorkshopRules.TeleportCost(4, 1, new[] { 2, 3, 5, 7, 11 }) != 15 + 3 + 5 + 7)
            throw new InvalidOperationException("TeleportCost mismatch.");

        // WorkshopMenuState (MENU12/MENUC) stage transitions.
        var wm = new WorkshopMenuState();
        wm.Open();
        if (wm.Stage != 0 || !WorkshopMenuState.IsWorkshopOnly(WorkshopMenuState.Assemble) || WorkshopMenuState.IsWorkshopOnly(WorkshopMenuState.Rename))
            throw new InvalidOperationException("WorkshopMenuState.Open / IsWorkshopOnly mismatch.");
        // Repair flow: stage 0 -> 4 -> 5 (RepairAll) -> 0.
        wm.Cursor = WorkshopMenuState.Repair;
        wm.Step(a => a == "ps_circle", 0, 6, _ => false, false, false, 0, false, "", () => 0);
        if (wm.Stage != 4) throw new InvalidOperationException("WorkshopMenuState did not enter Repair confirm stage 4.");
        var rep = wm.Step(a => a == "ps_circle", 0, 2, _ => false, false, false, 0, false, "", () => 0);
        if (rep.Event != WorkshopEvent.RepairAll || !rep.RepairSound || wm.Stage != 5)
            throw new InvalidOperationException("WorkshopMenuState did not trigger RepairAll -> stage 5.");
        wm.Step(a => a == "ps_circle", 0, 1, _ => false, false, false, 0, false, "", () => 0);
        if (wm.Stage != 0 || wm.Cursor != WorkshopMenuState.Repair)
            throw new InvalidOperationException("WorkshopMenuState stage 5 dismiss did not return to Repair.");
        // Assemble flow: stage 0 -> 10 -> 11 (PickBlade) -> 10 -> Start (14) -> CommitAssemble.
        wm.Cursor = WorkshopMenuState.Assemble;
        wm.Step(a => a == "ps_circle", 0, 6, _ => false, false, false, 0, false, "", () => 0);
        if (wm.Stage != 10) throw new InvalidOperationException("WorkshopMenuState did not enter Assemble stage 10.");
        wm.Step(a => a == "ps_circle", 0, 3, _ => false, false, false, 0, false, "", () => 0);
        if (wm.Stage != 11) throw new InvalidOperationException("WorkshopMenuState did not enter blade picker stage 11.");
        var bladePick = wm.Step(a => a == "ps_circle", 0, 2, _ => false, false, false, 0, false, "", () => 0);
        if (bladePick.Event != WorkshopEvent.PickBlade || wm.Stage != 10)
            throw new InvalidOperationException("WorkshopMenuState blade pick did not return to stage 10.");
        wm.Step(a => a == "ps_start", 0, 3, _ => false, true, true, 0, false, "", () => 0);
        if (wm.Stage != 14 || wm.Cursor != 1)
            throw new InvalidOperationException("WorkshopMenuState Start with blade+grip did not open confirm stage 14.");
        wm.Cursor = 0;
        var asm = wm.Step(a => a == "ps_circle", 0, 3, _ => false, true, true, 0, false, "", () => 0);
        if (asm.Event != WorkshopEvent.CommitAssemble || wm.Stage != 0)
            throw new InvalidOperationException("WorkshopMenuState confirm did not emit CommitAssemble.");

        // FieldInventory: MoveItems, Grow, ResultsMusicAsset, BonusStatIndex, Teleport availability.
        var inv = new FieldInventory();
        inv.Items[323] = 5;
        inv.MoveItems(323, store: true);
        if (inv.Items.ContainsKey(323) || inv.StoredItems[323] != 5)
            throw new InvalidOperationException("FieldInventory.MoveItems store failed.");
        inv.MoveItems(323, store: false);
        if (inv.StoredItems.ContainsKey(323) || inv.Items[323] != 5)
            throw new InvalidOperationException("FieldInventory.MoveItems retrieve failed.");
        var ash = new Wol.Games.Vagrant.Battle.BattleFighter { MaxHp = 100, Hp = 80, Strength = 50 };
        int grew = inv.Grow(ash, 3, 25, fill: true);
        if (grew != 25 || ash.MaxHp != 125 || ash.Hp != 105 || inv.Gains[3] != 25)
            throw new InvalidOperationException("FieldInventory.Grow MaxHp+fill mismatch.");
        if (FieldInventory.ResultsMusicAsset("music_035") != "music_135" || FieldInventory.ResultsMusicAsset("music_010") != "music_128")
            throw new InvalidOperationException("FieldInventory.ResultsMusicAsset mismatch.");
        if (FieldInventory.BonusStatIndex(13) != 0 || FieldInventory.BonusStatIndex(15) != 1 || FieldInventory.BonusStatIndex(14) != 2)
            throw new InvalidOperationException("FieldInventory.BonusStatIndex mismatch.");
        var flags = new int[0x200];
        flags[0xB5] = 1;
        flags[0x156 + 3] = 1;
        ash.Mp = 30;
        if (!FieldInventory.TeleportAvailable(flags, 1) || !FieldInventory.CanTeleport(flags, 1, 3, ash, 20) || FieldInventory.CanTeleport(flags, 1, 3, ash, 40))
            throw new InvalidOperationException("FieldInventory teleport rules mismatch.");

        Console.WriteLine("WORKSHOP_RULES_CONTRACTS_OK: bag limits, repair DP/PP cost, MENUC combining/mixing/menu, FieldInventory, grip/material/teleport rules and MAINMENU ranking without Godot");
    }
}
