// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.Vagrant.Field;

internal static class PlayRecordContracts
{
    public static void Check()
    {
        var record = new PlayRecord();
        var flags = new int[EventInterpreter.FlagCount];

        // Weapon attacks (category 10 maps to 0) and kill streaks.
        record.Attacked(10);
        if (record.WeaponAttacks[0] != 1) throw new InvalidOperationException("Category 10 attack did not map to slot 0.");
        record.RecordKill(enemyClass: 2, maxHp: 100, action: 10, ashleyWeaponCategory: 1);
        record.RecordKill(enemyClass: 2, maxHp: 100, action: 10, ashleyWeaponCategory: 1);
        // 1st kill: 100, 2nd kill: 100 + 50 (class streak 1) + 0 (weapon streak 0 -> incremented to 1 after) = 150 => total 250.
        if (record.EnemyKills[2] != 2 || record.StreakScore != 250)
            throw new InvalidOperationException($"Kill streak did not accumulate as retail (kills {record.EnemyKills[2]}, streak {record.StreakScore}).");

        // Healing action breaks weapon streak, sets magic flag 0xb7, and increments HealCount; ApplyHealBonus adds 100000 - 100*heals.
        record.Acted(action: 0x4D, flags);
        if (flags[0xb7] != 1 || record.HealCount != 1)
            throw new InvalidOperationException("Healing magic did not mark flag 0xb7 or count heal.");
        record.ApplyHealBonus();
        if (record.OtherScore != 99900 || record.HealCount != 0)
            throw new InvalidOperationException($"ApplyHealBonus produced {record.OtherScore} / {record.HealCount}.");

        // Clear recording: Clears=1, under 600 min -> bit 1 (0x2); RunSaveCount=0 -> 0x10000; no-use flags 0xb8/0xb9 -> 0x40000 | 0x80000.
        record.Clears = 1;
        record.RecordClear(playFrames: 3600 * 120, mapPercent: 85, flags, arts: [], abilities: []);
        if (record.BestClearMinutes != 120 || record.BestMapPercent != 85 ||
            (record.Titles & 0x2) == 0 || (record.Titles & 0x10000) == 0 ||
            (record.Titles & 0x20000) != 0 || (record.Titles & 0x40000) == 0 || (record.Titles & 0x80000) == 0)
            throw new InvalidOperationException($"RecordClear title bits did not match retail rules (0x{record.Titles:X}).");

        Console.WriteLine("PLAY_RECORD_CONTRACTS_OK: weapon attacks, kill streaks, heal bonus and clear title bits without Godot");
    }
}
