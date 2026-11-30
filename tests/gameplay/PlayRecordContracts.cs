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

        // Battle-ability points & Break Art kill progression.
        var reqs = new[] { 2, 5 };
        record.CountAbilityPoint(chain: true, storyStage: 5, reqs, flags); // chain gated before story stage 10
        if (flags[0xb8] != 1 || record.AbilityPoints != 0)
            throw new InvalidOperationException("Chain ability point before story stage 10 should set flag 0xb8 only.");
        record.CountAbilityPoint(chain: true, storyStage: 10, reqs, flags);
        record.CountAbilityPoint(chain: false, storyStage: 10, reqs, flags);
        if (!record.AbilityDue(reqs) || record.AbilityPoints != 2)
            throw new InvalidOperationException("AbilityDue did not trigger at threshold 2.");

        var arts = new System.Collections.Generic.List<int>();
        record.CountArtKill(weaponCategory: 2, storyStage: 10, arts, (_, _) => 2);
        record.CountArtKill(weaponCategory: 2, storyStage: 10, arts, (_, _) => 2);
        if (record.ArtDue(2, arts, (_, _) => 2) != 188) // 184 + (2 - 1) * 4 + 0
            throw new InvalidOperationException("ArtDue did not return first sword art 188.");

        // MinimapState: slide 0..8, drawn red pulse, blink bit, and 50-degree projection.
        var minimap = new MinimapState();
        minimap.Set(shown: true, yaw: 0f, drawn: true);
        for (int i = 0; i < 8; i++) minimap.Step30Hz();
        if (minimap.Slide != 8 || minimap.Pulse != 8 || minimap.DrawnRedShade < 0 || minimap.DrawnRedShade > 255)
            throw new InvalidOperationException($"MinimapState slide/pulse mismatch: slide={minimap.Slide}, pulse={minimap.Pulse}.");
        var projected = minimap.ProjectLocal(System.Numerics.Vector3.Zero);
        if (MathF.Abs(projected.X - (264f - MinimapState.AreaX + 0.5f)) > 0.01f
            || MathF.Abs(projected.Y - (196f - MinimapState.AreaY + 0.5f)) > 0.01f)
            throw new InvalidOperationException($"MinimapState origin projection mismatch: {projected}.");

        Console.WriteLine("PLAY_RECORD_CONTRACTS_OK: weapon attacks, kill streaks, heal bonus, clear titles, ability/art progression and MinimapState without Godot");
    }
}
