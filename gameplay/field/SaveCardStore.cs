// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Wol.Games.Vagrant.Battle;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Engine-agnostic memory-card save store (2 cards x 5 slots plus legacy game.json fallback) and
/// retail cleared-game save transformation (ENDING 0x8006b760).
/// </summary>
public static class SaveCardStore
{
    public const int CardCount = 2;
    public const int SlotCount = 5;

    public static string CardDirectory(string savesRoot, int card) =>
        Path.Combine(savesRoot, $"card{card}");

    public static string CardFilePath(string savesRoot, int card, int slot) =>
        Path.Combine(savesRoot, $"card{card}", $"file{slot}.json");

    public static string OldSaveFilePath(string savesRoot) =>
        Path.Combine(savesRoot, "game.json");

    /// <summary>Reads a version-1 save JSON object from <paramref name="path"/>, or null if missing/invalid.</summary>
    public static JsonObject? ReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject obj
                && obj["version"] is JsonValue v
                && TryGetInt(v, out int version)
                && version == 1)
                return obj;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    public static JsonObject? ReadCard(string savesRoot, int card, int slot) =>
        ReadFile(CardFilePath(savesRoot, card, slot));

    /// <summary>Returns the newest save across all memory cards by generation, falling back to legacy game.json.</summary>
    public static JsonObject? ReadNewest(string savesRoot)
    {
        JsonObject? newest = null;
        int bestGeneration = int.MinValue;
        for (int card = 1; card <= CardCount; card++)
            for (int slot = 1; slot <= SlotCount; slot++)
                if (ReadCard(savesRoot, card, slot) is { } save)
                {
                    int generation = GetInt(save, "generation");
                    if (newest == null || generation > bestGeneration)
                    {
                        newest = save;
                        bestGeneration = generation;
                    }
                }
        return newest ?? ReadFile(OldSaveFilePath(savesRoot));
    }

    /// <summary>
    /// Computes the next monotonic generation across all memory card slots, stamps <c>generation</c> and
    /// <c>location</c> onto <paramref name="save"/>, and writes it to disk.
    /// </summary>
    public static int WriteCard(string savesRoot, int card, int slot, int location, JsonObject save)
    {
        int generation = 0;
        for (int c = 1; c <= CardCount; c++)
            for (int f = 1; f <= SlotCount; f++)
                if (ReadCard(savesRoot, c, f) is { } other)
                    generation = Math.Max(generation, GetInt(other, "generation"));
        int nextGeneration = generation + 1;
        save["generation"] = nextGeneration;
        save["location"] = location;
        Directory.CreateDirectory(CardDirectory(savesRoot, card));
        File.WriteAllText(CardFilePath(savesRoot, card, slot), save.ToJsonString());
        return nextGeneration;
    }

    /// <summary>
    /// Transforms a live save snapshot into a New Game+ cleared-game save (ENDING 0x8006b760):
    /// clears story/room flags 0x10..end, promotes flag 1->2, increments clear count (flag 0, max 99),
    /// resets room/position/HUD/visited/run_save_count, and enables clear_use_tracked.
    /// </summary>
    public static JsonObject ToClearedSave(JsonObject save)
    {
        var cleared = (JsonObject)save.DeepClone();
        if (cleared["flags"] is JsonArray flags && flags.Count > 2)
        {
            for (int i = 0x10; i < flags.Count; i++) flags[i] = 0;
            if (GetInt(flags[1]) != 0) flags[2] = 1;
            else flags[1] = 1;
            int clears = Math.Min(99, GetInt(flags[0]) + 1);
            flags[0] = clears;
            cleared["clear_count"] = clears;
        }
        cleared["zone"] = 1;
        cleared["map"] = 0;
        cleared["tile"] = new JsonArray(0, 0);
        cleared["facing"] = 0;
        cleared["hud"] = false;
        cleared["drawn"] = false;
        cleared["visited"] = new JsonArray();
        cleared["clear_use_tracked"] = true;
        cleared["run_save_count"] = 0;
        return cleared;
    }

    /// <summary>Result of restoring a save into portable gameplay state, with room/player/camera values for the host.</summary>
    public readonly record struct RestoredSaveState(
        int Zone, int Map, int TileX, int TileZ, float Facing,
        int PlayerHp, int PlayerMp, bool PlayerDrawn,
        bool HudShown, uint Options, float Yaw, float Distance);

    /// <summary>Builds a version-1 save <see cref="JsonObject"/> from portable gameplay state.</summary>
    public static JsonObject BuildSave(
        int zone, int map, int tileX, int tileZ, float facing,
        Func<int, int> flagValue,
        FieldInventory inv,
        PlayRecord rec,
        BattleFighter fighter,
        bool drawn, bool hudShown, uint options,
        float yaw, float distance, int mapPercent)
    {
        var flags = new JsonArray();
        for (int i = 0; i < 1024; i++) flags.Add(flagValue(i));
        var items = new JsonObject();
        foreach (var (id, count) in inv.Items) items[id.ToString()] = count;
        var storedItems = new JsonObject();
        foreach (var (id, count) in inv.StoredItems) storedItems[id.ToString()] = count;
        var equipment = new JsonArray();
        foreach (var e in inv.Equipment) equipment.Add(e.DeepClone());
        var stored = new JsonArray();
        foreach (var s in inv.Stored) stored.Add(s.DeepClone());
        var weaponSave = new JsonObject();
        if (inv.EquippedWeapon is { } ew)
        {
            weaponSave["blade"] = ew.Blade.DeepClone();
            weaponSave["grip"] = ew.Grip.DeepClone();
            weaponSave["name"] = ew.Name;
            weaponSave["entry"] = ew.Entry.DeepClone();
        }
        var armour = new JsonArray();
        foreach (var (limb, r) in inv.EquippedArmour)
            armour.Add(new JsonObject { ["limb"] = limb, ["record"] = r.DeepClone() });

        static JsonArray Ints(IEnumerable<int> list)
        {
            var a = new JsonArray();
            foreach (int v in list) a.Add(v);
            return a;
        }

        return new JsonObject
        {
            ["version"] = 1,
            ["zone"] = zone,
            ["map"] = map,
            ["tile"] = new JsonArray(tileX, tileZ),
            ["facing"] = facing,
            ["flags"] = flags,
            ["items"] = items,
            ["equipment"] = equipment,
            ["stored"] = stored,
            ["stored_items"] = storedItems,
            ["hp"] = fighter.Hp,
            ["mp"] = fighter.Mp,
            ["abilities"] = Ints(inv.Abilities),
            ["chain_buttons"] = Ints(inv.ChainButtons),
            ["defense_buttons"] = Ints(inv.DefenseButtons),
            ["spells"] = Ints(inv.Spells),
            ["visited"] = Ints(inv.Visited.Select(r => r.Zone * 256 + r.Map)),
            ["arts"] = Ints(inv.Arts),
            ["score"] = new JsonObject
            {
                ["kills"] = Ints(rec.EnemyKills),
                ["attacks"] = Ints(rec.WeaponAttacks),
                ["max_chain"] = rec.MaxChain,
                ["heals"] = rec.HealCount,
                ["streak"] = rec.StreakScore,
                ["other"] = rec.OtherScore,
                ["ability_kills"] = rec.AbilityPoints,
                ["abilities_reclaimed"] = rec.AbilitiesReclaimed,
                ["clears"] = rec.Clears,
                ["titles"] = (long)rec.Titles,
                ["best_minutes"] = rec.BestClearMinutes,
                ["best_map_percent"] = rec.BestMapPercent,
                ["time_trials"] = Ints(rec.TimeTrials),
            },
            ["mastered"] = Ints(inv.Mastered),
            ["weapon"] = weaponSave,
            ["unarmed"] = inv.Unarmed,
            ["armour"] = armour,
            ["gains"] = Ints(inv.Gains),
            ["art_kills"] = Ints(rec.ArtKills),
            ["drawn"] = drawn,
            ["hud"] = hudShown,
            ["options"] = (long)options,
            ["yaw"] = yaw,
            ["distance"] = distance,
            ["clear_use_tracked"] = rec.ClearUseTracked,
            ["map_percent"] = mapPercent,
            ["save_count"] = Math.Min(9999, rec.SaveCount + 1),
            ["run_save_count"] = Math.Min(9999, rec.RunSaveCount + 1),
            ["clear_count"] = flagValue(0),
            ["frames"] = rec.PlayFrames,
            ["max_hp"] = fighter.MaxHp,
            ["max_mp"] = fighter.MaxMp,
        };
    }

    /// <summary>Restores a version-1 save <see cref="JsonObject"/> into portable gameplay state.</summary>
    public static RestoredSaveState RestoreSave(JsonObject save, int[] flags, FieldInventory inv, PlayRecord rec)
    {
        static long GetLong(JsonObject? obj, string key, long fallback = 0)
        {
            if (obj == null || !obj.TryGetPropertyValue(key, out var node) || node is not JsonValue v) return fallback;
            if (v.TryGetValue(out long l)) return l;
            if (v.TryGetValue(out int i)) return i;
            if (v.TryGetValue(out double d)) return (long)d;
            return fallback;
        }
        static float GetFloat(JsonObject? obj, string key, float fallback = 0f)
        {
            if (obj == null || !obj.TryGetPropertyValue(key, out var node) || node is not JsonValue v) return fallback;
            if (v.TryGetValue(out float f)) return f;
            if (v.TryGetValue(out double d)) return (float)d;
            if (v.TryGetValue(out int i)) return i;
            return fallback;
        }
        static bool GetBool(JsonObject? obj, string key, bool fallback = false) =>
            obj != null && obj.TryGetPropertyValue(key, out var node) && node is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

        rec.ClearUseTracked = GetBool(save, "clear_use_tracked");
        rec.PlayFrames = GetLong(save, "frames");
        rec.SaveCount = GetInt(save, "save_count");
        rec.RunSaveCount = save.ContainsKey("run_save_count") ? GetInt(save, "run_save_count") : rec.SaveCount;
        if (save["flags"] is JsonArray savedFlags)
            for (int i = 0; i < savedFlags.Count && i < flags.Length; i++) flags[i] = GetInt(savedFlags[i]);
        if (save["items"] is JsonObject savedItems)
            foreach (var (id, count) in savedItems) inv.Items[int.Parse(id)] = GetInt(count);
        if (save["equipment"] is JsonArray savedEq)
            foreach (var node in savedEq) if (node is JsonObject obj) inv.Equipment.Add((JsonObject)obj.DeepClone());
        if (save["stored"] is JsonArray savedStored)
            foreach (var node in savedStored) if (node is JsonObject obj) inv.Stored.Add((JsonObject)obj.DeepClone());
        if (save["stored_items"] is JsonObject savedStoredItems)
            foreach (var (id, count) in savedStoredItems) inv.StoredItems[int.Parse(id)] = GetInt(count);
        if (save["abilities"] is JsonArray savedAbilities)
            foreach (var node in savedAbilities) inv.Abilities.Add(GetInt(node));
        var chainButtons = save["chain_buttons"] as JsonArray;
        var defenseButtons = save["defense_buttons"] as JsonArray;
        for (int i = 0; i < 3; i++)
        {
            inv.ChainButtons[i] = chainButtons != null && i < chainButtons.Count ? GetInt(chainButtons[i]) : 0;
            inv.DefenseButtons[i] = defenseButtons != null && i < defenseButtons.Count ? GetInt(defenseButtons[i]) : 0;
        }
        if (save["spells"] is JsonArray savedSpells)
            foreach (var node in savedSpells) inv.Spells.Add(GetInt(node));
        if (save["arts"] is JsonArray savedArts)
            foreach (var node in savedArts) inv.Arts.Add(GetInt(node));
        if (save["mastered"] is JsonArray savedMastered)
            foreach (var node in savedMastered) inv.Mastered.Add(GetInt(node));

        var score = save["score"] as JsonObject;
        if (score?["kills"] is JsonArray killed)
            for (int i = 0; i < killed.Count && i < 6; i++) rec.EnemyKills[i] = GetInt(killed[i]);
        if (score?["attacks"] is JsonArray attacks)
            for (int i = 0; i < attacks.Count && i < 10; i++) rec.WeaponAttacks[i] = GetInt(attacks[i]);
        rec.MaxChain = score != null ? GetInt(score, "max_chain") : 0;
        rec.HealCount = score != null ? GetInt(score, "heals") : 0;
        rec.StreakScore = GetLong(score, "streak");
        rec.OtherScore = GetLong(score, "other");
        rec.Clears = score != null ? GetInt(score, "clears") : 0;
        rec.Titles = (uint)GetLong(score, "titles");
        rec.BestClearMinutes = score != null && score.ContainsKey("best_minutes") ? GetLong(score, "best_minutes") : (rec.Clears > 0 ? rec.PlayFrames / 3600 : 0);
        rec.BestMapPercent = score != null && score.ContainsKey("best_map_percent") ? GetInt(score, "best_map_percent") : (rec.Clears > 0 ? GetInt(save, "map_percent") : 0);
        rec.TimeTrials.Clear();
        if (score?["time_trials"] is JsonArray trials)
            foreach (var node in trials) rec.TimeTrials.Add(GetInt(node));
        rec.AbilityPoints = score != null ? GetInt(score, "ability_kills") : 0;
        rec.AbilitiesReclaimed = score != null ? GetInt(score, "abilities_reclaimed") : 0;
        if (save["visited"] is JsonArray visited)
            foreach (var node in visited) { int room = GetInt(node); inv.Visited.Add((room >> 8, room & 0xFF)); }

        if (save["weapon"] is JsonObject weapon && weapon.Count > 0)
        {
            var blade = inv.FindCarried((weapon["blade"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject());
            var grip = inv.FindCarried((weapon["grip"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject());
            var savedEntry = (weapon["entry"] as JsonObject)?.DeepClone() as JsonObject;
            var entry = savedEntry != null && savedEntry.Count > 0
                ? inv.Equipment.FirstOrDefault(e => JsonNode.DeepEquals(e, savedEntry)) ?? savedEntry
                : new JsonObject();
            inv.EquippedWeapon = new WeaponAssembly(blade, grip, weapon["name"]?.GetValue<string>() ?? "", entry);
        }
        inv.Unarmed = GetBool(save, "unarmed");
        if (save["armour"] is JsonArray savedArmour)
        {
            foreach (var node in savedArmour)
            {
                if (node is not JsonObject d || d["record"] is not JsonObject r) continue;
                inv.EquippedArmour[GetInt(d, "limb")] = inv.FindCarried((JsonObject)r.DeepClone());
            }
        }
        if (save["gains"] is JsonArray gains)
            for (int i = 0; i < gains.Count && i < 5; i++) inv.Gains[i] = GetInt(gains[i]);
        if (save["art_kills"] is JsonArray artKills)
            for (int i = 0; i < artKills.Count && i < 10; i++) rec.ArtKills[i] = GetInt(artKills[i]);

        var tile = save["tile"] as JsonArray;
        return new RestoredSaveState(
            GetInt(save, "zone"),
            GetInt(save, "map"),
            tile != null && tile.Count > 0 ? GetInt(tile[0]) : 0,
            tile != null && tile.Count > 1 ? GetInt(tile[1]) : 0,
            GetFloat(save, "facing"),
            GetInt(save, "hp"),
            GetInt(save, "mp"),
            GetBool(save, "drawn"),
            GetBool(save, "hud", true),
            (uint)GetLong(save, "options"),
            GetFloat(save, "yaw"),
            GetFloat(save, "distance"));
    }

    private static int GetInt(JsonObject obj, string key) =>
        obj.TryGetPropertyValue(key, out var node) ? GetInt(node) : 0;

    private static int GetInt(JsonNode? node) =>
        node is JsonValue v && TryGetInt(v, out int value) ? value : 0;

    private static bool TryGetInt(JsonValue value, out int result)
    {
        if (value.TryGetValue(out int i)) { result = i; return true; }
        if (value.TryGetValue(out long l)) { result = (int)l; return true; }
        if (value.TryGetValue(out double d)) { result = (int)d; return true; }
        result = 0;
        return false;
    }
}
