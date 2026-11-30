// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json.Nodes;
using Wol.Games.Vagrant.Field;

internal static class SaveCardStoreContracts
{
    public static void Check()
    {
        string root = Path.Combine(Path.GetTempPath(), "vagrant-save-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            if (SaveCardStore.ReadNewest(root) != null)
                throw new InvalidOperationException("Empty saves root should return null.");

            // Legacy game.json fallback when no memory card files exist.
            var legacy = new JsonObject { ["version"] = 1, ["zone"] = 9, ["map"] = 1 };
            File.WriteAllText(SaveCardStore.OldSaveFilePath(root), legacy.ToJsonString());
            if (SaveCardStore.ReadNewest(root)?["zone"]?.GetValue<int>() != 9)
                throw new InvalidOperationException("ReadNewest did not fall back to legacy game.json.");

            // Writing cards increments generation monotonically and stamps location.
            var flags = new JsonArray();
            for (int i = 0; i < 32; i++) flags.Add(i >= 0x10 ? 7 : 0);
            var saveA = new JsonObject
            {
                ["version"] = 1,
                ["zone"] = 12,
                ["map"] = 3,
                ["tile"] = new JsonArray(4, 5),
                ["facing"] = 1024,
                ["hud"] = true,
                ["drawn"] = true,
                ["visited"] = new JsonArray(100, 200),
                ["flags"] = flags,
                ["run_save_count"] = 4,
                ["save_count"] = 10,
            };
            int g1 = SaveCardStore.WriteCard(root, 1, 1, 34, saveA);
            if (g1 != 1 || SaveCardStore.ReadCard(root, 1, 1)?["location"]?.GetValue<int>() != 34)
                throw new InvalidOperationException("First WriteCard did not stamp generation 1 and location 34.");

            var saveB = (JsonObject)saveA.DeepClone();
            saveB["zone"] = 20;
            int g2 = SaveCardStore.WriteCard(root, 2, 3, 55, saveB);
            if (g2 != 2 || SaveCardStore.ReadNewest(root)?["zone"]?.GetValue<int>() != 20)
                throw new InvalidOperationException("Second WriteCard did not become newest by generation.");

            // ToClearedSave (ENDING 0x8006b760): clears story flags >= 0x10, sets flag 1 -> 1 (then flag 2 -> 1), increments clear count.
            var cleared1 = SaveCardStore.ToClearedSave(saveA);
            var cf1 = cleared1["flags"]!.AsArray();
            if (cf1[0]!.GetValue<int>() != 1 || cf1[1]!.GetValue<int>() != 1 || cf1[2]!.GetValue<int>() != 0 || cf1[0x10]!.GetValue<int>() != 0)
                throw new InvalidOperationException("First cleared save flags mismatch.");
            if (cleared1["zone"]!.GetValue<int>() != 1 || cleared1["map"]!.GetValue<int>() != 0
                || cleared1["hud"]!.GetValue<bool>() || cleared1["drawn"]!.GetValue<bool>()
                || cleared1["visited"]!.AsArray().Count != 0
                || !cleared1["clear_use_tracked"]!.GetValue<bool>()
                || cleared1["run_save_count"]!.GetValue<int>() != 0
                || cleared1["save_count"]!.GetValue<int>() != 10)
                throw new InvalidOperationException("First cleared save reset fields mismatch.");

            var cleared2 = SaveCardStore.ToClearedSave(cleared1);
            var cf2 = cleared2["flags"]!.AsArray();
            if (cf2[0]!.GetValue<int>() != 2 || cf2[1]!.GetValue<int>() != 1 || cf2[2]!.GetValue<int>() != 1)
                throw new InvalidOperationException("Second cleared save did not promote flag 2 and increment clear count.");

            // Corrupt/unsupported version files are ignored safely.
            File.WriteAllText(SaveCardStore.CardFilePath(root, 1, 2), "{\"version\":99}");
            if (SaveCardStore.ReadCard(root, 1, 2) != null)
                throw new InvalidOperationException("Unsupported save version should return null.");

            Console.WriteLine("SAVE_CARD_STORE_CONTRACTS_OK: card generation, legacy fallback, cleared-save NG+ transform and version validation without Godot");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
