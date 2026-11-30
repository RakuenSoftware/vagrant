// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.Vagrant.Battle;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Portable player inventory, spells, arts, abilities, button bindings, visited rooms, permanent stat gains,
/// and teleport/results-music rules owned by <c>Vagrant.Gameplay</c> with zero Godot references.
/// </summary>
public sealed class FieldInventory
{
    public Dictionary<int, int> Items { get; } = new();
    public Dictionary<int, int> StoredItems { get; } = new();
    public List<int> Abilities { get; } = new();
    public int[] ChainButtons { get; } = new int[3];
    public int[] DefenseButtons { get; } = new int[3];
    public HashSet<(int Zone, int Map)> Visited { get; } = new();
    public List<int> Spells { get; } = new();
    public HashSet<int> Mastered { get; } = new();
    public List<int> Arts { get; } = new();
    public int[] Gains { get; } = new int[5];

    /// <summary>Moves a whole stack of an item into the container (<paramref name="store"/>=true) or back to the bag.</summary>
    public void MoveItems(int id, bool store)
    {
        var (from, to) = store ? (Items, StoredItems) : (StoredItems, Items);
        if (!from.Remove(id, out int count)) return;
        to[id] = to.GetValueOrDefault(id) + count;
    }

    public void ReclaimArt(int art)
    {
        if (!Arts.Contains(art)) Arts.Add(art);
    }

    public bool ReclaimAbility(int id)
    {
        if (Abilities.Contains(id)) return false;
        Abilities.Add(id);
        return true;
    }

    /// <summary>
    /// Permanently raises/lowers one of Ashley's stats (0 STR, 1 INT, 2 AGL, 3 MaxHP, 4 MaxMP),
    /// clamped to [0, 999], optionally filling HP/MP, and accumulates the delta in <see cref="Gains"/>.
    /// </summary>
    public int Grow(BattleFighter? ashley, int stat, int amount, bool fill = true)
    {
        if (ashley == null || amount == 0 || stat is < 0 or > 4) return 0;
        ref int value = ref ashley.Strength;
        switch (stat)
        {
            case 1: value = ref ashley.Intelligence; break;
            case 2: value = ref ashley.Agility; break;
            case 3: value = ref ashley.MaxHp; break;
            case 4: value = ref ashley.MaxMp; break;
        }
        amount = Math.Clamp(amount, -value, 999 - value);
        if (amount == 0) return 0;
        value += amount;
        if (fill && stat == 3) ashley.Hp = Math.Clamp(ashley.Hp + amount, 0, ashley.MaxHp);
        if (fill && stat == 4) ashley.Mp = Math.Clamp(ashley.Mp + amount, 0, ashley.MaxMp);
        Gains[stat] += amount;
        return amount;
    }

    /// <summary>Maps a CONGRATULATIONS bonus sprite (13 STR, 14 AGL, 15 INT, 16 HP, 17 MP) to its <see cref="Gains"/> index.</summary>
    public static int BonusStatIndex(int bonusSprite) => bonusSprite switch { 13 => 0, 15 => 1, 14 => 2, 16 => 3, 17 => 4, _ => -1 };

    /// <summary>MENUF 0x80103748: maps the playing music asset to its results theme (31..39 or 45..49 -> +100, else 128).</summary>
    public static string ResultsMusicAsset(string currentMusicAsset)
    {
        int playing = currentMusicAsset.StartsWith("music_", StringComparison.Ordinal) && int.TryParse(currentMusicAsset[6..], out int piece) ? piece : 0;
        return $"music_{(playing is >= 31 and <= 39 or >= 45 and <= 49 ? playing + 100 : 128):d3}";
    }

    /// <summary>Discovered teleport circles (0..47) in MENU0's order.</summary>
    public static List<int> TeleportChoices(IReadOnlyList<int> flags)
    {
        var list = new List<int>();
        for (int i = 0; i < 48; i++)
            if (0x156 + i < flags.Count && flags[0x156 + i] != 0) list.Add(i);
        return list;
    }

    /// <summary>MENU0 offers discovered destinations on a save circle unless sealed by the paling.</summary>
    public static bool TeleportAvailable(IReadOnlyList<int> flags, int savePoint) =>
        flags.Count > 0xB5 && flags[0xB5] != 0 && flags[0xB5] != 2 && savePoint > 0 && TeleportChoices(flags).Count > 0;

    /// <summary>Whether destination <paramref name="destination"/> can be selected (paling, silence, MP).</summary>
    public static bool CanTeleport(IReadOnlyList<int> flags, int savePoint, int destination, BattleFighter? ashley, int cost) =>
        destination is >= 0 and < 48 && TeleportAvailable(flags, savePoint)
        && flags[0x156 + destination] != 0 && flags[0x156 + destination] != 2
        && ashley != null && !ashley.Has(BattleStatus.Silence) && ashley.Mp >= cost;
}
