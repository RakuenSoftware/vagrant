// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json.Nodes;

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
