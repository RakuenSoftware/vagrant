// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Authoritative playthrough record (MENUF.PRG / ENDING.PRG): enemy class kills, weapon attacks, kill streaks,
/// heal bonus, boss time trials, clear count, best clear time/map, and persistent title bitfield (0x8005fea0).
/// </summary>
public sealed class PlayRecord
{
    public readonly int[] EnemyKills = new int[6];
    public readonly int[] WeaponAttacks = new int[10];
    public readonly int[] ArtKills = new int[10];
    public readonly HashSet<int> TimeTrials = new();

    public int MaxChain, HealCount, Clears, BestMapPercent, SaveCount, RunSaveCount, AbilityPoints, AbilitiesReclaimed;
    public long PlayFrames, StreakScore, OtherScore, BestClearMinutes;
    public uint Titles;
    // Older saves predate the native per-game usage flags; their missing history cannot earn no-use titles.
    public bool ClearUseTracked = true;

    private int _streakClass = -1, _streakKills, _streakCategory = -1, _weaponStreak;

    public int TitleCount => BitOperations.PopCount(Titles & 0xFFFF);

    /// <summary>A link or defense in time: one point towards the next reclaim, up to its requirement.</summary>
    public void CountAbilityPoint(bool chain, int storyStage, IReadOnlyList<int> requirements, int[] flags)
    {
        if (0xb8 < flags.Length) flags[0xb8] = 1;
        if (chain && storyStage < 10) return;
        if (AbilitiesReclaimed < requirements.Count && AbilityPoints < requirements[AbilitiesReclaimed]) AbilityPoints++;
    }

    /// <summary>Whether enough points stand for the next battle-ability reclaim (BATTLE.PRG 0x8006F760).</summary>
    public bool AbilityDue(IReadOnlyList<int> requirements) =>
        AbilitiesReclaimed < requirements.Count && AbilityPoints >= requirements[AbilitiesReclaimed];

    /// <summary>Number of Break Arts learned (0..4) for weapon category (1..10).</summary>
    public static int ArtsLearned(int category, ICollection<int> arts)
    {
        int learned = 0;
        while (learned < 4 && arts.Contains(184 + (category - 1) * 4 + learned)) learned++;
        return learned;
    }

    /// <summary>The next Break Art of <paramref name="weaponCategory"/> whose kills stand, or -1.</summary>
    public int ArtDue(int weaponCategory, ICollection<int> arts, Func<int, int, int> thresholdAt)
    {
        if (weaponCategory <= 0) return -1;
        int row = weaponCategory % 10, learned = ArtsLearned(weaponCategory, arts);
        if (learned >= 4) return -1;
        return ArtKills[row] >= thresholdAt(row, learned) ? 184 + (weaponCategory - 1) * 4 + learned : -1;
    }

    /// <summary>Counts a kill by Ashley's hand towards the Break Arts of her weapon's category (BATTLE.PRG 0x80085500).</summary>
    public void CountArtKill(int weaponCategory, int storyStage, ICollection<int> arts, Func<int, int, int> thresholdAt)
    {
        if (storyStage < 10) return;
        int row = weaponCategory % 10, category = row == 0 ? 10 : row, learned = ArtsLearned(category, arts);
        if (learned >= 4) return;
        if (ArtKills[row] < thresholdAt(row, learned)) ArtKills[row]++;
    }

    /// <summary>Adds the heal bonus (100,000 less 100 per heal since the last results screen) and resets HealCount.</summary>
    public void ApplyHealBonus()
    {
        OtherScore = Math.Min(999999999L, OtherScore + Math.Max(0, 100000 - 100 * HealCount));
        HealCount = 0;
    }

    public long Reckon(ResultsState results, long playFrames) =>
        results.Reckon(EnemyKills, WeaponAttacks, MaxChain, Clears, TimeTrials.Count,
            Clears > 0 ? BestClearMinutes : playFrames / 3600, StreakScore, OtherScore);

    /// <summary>ENDING 0x8006b760/0x8006b9fc records clear achievements before resetting the story.</summary>
    public void RecordClear(long playFrames, int mapPercent, int[] flags, IReadOnlyCollection<int> arts, IReadOnlyCollection<int> abilities)
    {
        long minutes = playFrames / 3600;
        if (Clears == 1 || minutes < BestClearMinutes) BestClearMinutes = minutes;
        BestMapPercent = mapPercent;
        if (BestClearMinutes < 600) Titles |= 2;
        if (Enumerable.Range(184, 40).All(arts.Contains)) Titles |= 0x4000;
        if (Enumerable.Range(22, 32).Where(i => i is not (33 or 36 or 38 or 39)).All(abilities.Contains)) Titles |= 0x8000;
        if (RunSaveCount == 0) Titles |= 0x10000;
        if (ClearUseTracked)
            for (int i = 0; i < 3; i++) if (flags[0xb7 + i] == 0) Titles |= 0x20000u << i;
        for (int i = 0; i < 6; i++) if (flags[0xcc + i] != 0) Titles |= 0x10u << i;
        if (flags[0x383] != 0) Titles |= 0x1000;
        if (flags[0x387] != 0) Titles |= 0x2000;
    }

    /// <summary>An attack or Break Art of Ashley's at an enemy: its weapon kind's count rises.</summary>
    public void Attacked(int weaponCategory)
    {
        int kind = weaponCategory == 10 ? 0 : Math.Clamp(weaponCategory, 0, 9);
        WeaponAttacks[kind] = Math.Min(0xFFFF, WeaponAttacks[kind] + 1);
    }

    /// <summary>
    /// An action of Ashley's past her attacks (a spell or an item, 55 and on) breaks her weapon's kill streak; a
    /// healing one (77, 96, 224 to 227, 232 to 235) counts as a heal against the heal bonus.
    /// </summary>
    public void Acted(int action, int[] flags)
    {
        if (action is >= 54 and < 141) flags[0xb7] = 1;
        if (action is >= 184 and < 224) flags[0xb9] = 1;
        if (action < 55) return;
        _weaponStreak = 0;
        if (action is 0x4D or 0x60 or >= 0xE0 and <= 0xE3 or >= 0xE8 and <= 0xEB) HealCount = Math.Min(1000, HealCount + 1);
    }

    /// <summary>
    /// An enemy Ashley felled: its class's kill count, the run of kills of one class, and the streak
    /// score (max HP + half per class-streak kill + half per weapon-streak kill).
    /// </summary>
    public void RecordKill(int enemyClass, int maxHp, int action, int? ashleyWeaponCategory)
    {
        int kind = enemyClass & 7;
        if (kind < 6) EnemyKills[kind] = Math.Min(0xFFFF, EnemyKills[kind] + 1);
        if (_streakClass != kind) { _streakClass = kind; _streakKills = 0; }
        else if (_streakKills < 100) _streakKills++;
        StreakScore = Math.Min(999999999L, StreakScore + maxHp + maxHp * _streakKills / 2 + maxHp * _weaponStreak / 2);
        if (action >= 40 || ashleyWeaponCategory is not int category) return;
        if (_streakCategory != category) { _streakCategory = category; _weaponStreak = 0; }
        else if (_weaponStreak < 100) _weaponStreak++;
    }

    /// <summary>
    /// MAP%: of the 361 rooms the disc counts (BATTLE.PRG's mask, by location number), how many Ashley has visited.
    /// Retail marks location 54 seen whenever location 55 is seen.
    /// </summary>
    public static int MapPercent(
        IReadOnlyList<(int Zone, int Map)> rooms,
        IReadOnlyList<long> countedMasks,
        IReadOnlySet<(int Zone, int Map)> visited,
        int bestPercent)
    {
        var seen = new HashSet<int>();
        var named = new HashSet<(int, int)>();
        for (int i = 0; i < rooms.Count; i++)
            if (named.Add(rooms[i]) && visited.Contains(rooms[i])) seen.Add(i);
        if (seen.Contains(55)) seen.Add(54);
        int count = 0;
        foreach (int room in seen)
            if (room < 512 && (room >> 5) < countedMasks.Count && (countedMasks[room >> 5] >> (room & 31) & 1) != 0) count++;
        return Math.Max(bestPercent, count * 100 / 361);
    }

    public static int MapPercentFromJson(System.Text.Json.Nodes.JsonObject? card, IReadOnlySet<(int Zone, int Map)> visited, int bestPercent)
    {
        if (card?["rooms"] is not System.Text.Json.Nodes.JsonArray rawRooms || card["counted"] is not System.Text.Json.Nodes.JsonArray rawCounted)
            return 0;
        var rooms = new (int Zone, int Map)[rawRooms.Count];
        for (int i = 0; i < rawRooms.Count; i++)
            if (rawRooms[i] is System.Text.Json.Nodes.JsonArray pair && pair.Count >= 2)
                rooms[i] = (pair[0]?.GetValue<int>() ?? 0, pair[1]?.GetValue<int>() ?? 0);
        var counted = new long[rawCounted.Count];
        for (int i = 0; i < rawCounted.Count; i++) counted[i] = rawCounted[i]?.GetValue<long>() ?? 0;
        return MapPercent(rooms, counted, visited, bestPercent);
    }
}
