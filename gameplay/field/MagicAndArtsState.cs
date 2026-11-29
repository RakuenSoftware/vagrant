// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Field;

public enum MenuSound { None, Change, Select, Leave, Invalid }

public enum MagicAction { Stay, LeavePage, CastSpell, Teleport }

public readonly record struct MagicStepResult(MagicAction Action, MenuSound Sound = MenuSound.None, int TargetId = -1);

/// <summary>
/// Portable MENU0.PRG Magic page state machine: class list (Warlock..Enchanter + optional Teleport),
/// known-spell selection, and teleport destination list.
/// </summary>
public sealed class MagicMenuState
{
    public int MagicClass { get; set; } = -1;
    public int Cursor { get; set; }

    public MagicStepResult Step(
        Func<string, bool> pressed,
        int step,
        bool hasTeleportFlag,
        bool teleportAvailable,
        int savePoint,
        IReadOnlyList<int> teleportChoices,
        Func<int, IReadOnlyList<int>> classSpells,
        Func<int, bool> spellCastable)
    {
        if (MagicClass < 0)
        {
            int count = hasTeleportFlag ? 5 : 4;
            var sound = MenuSound.None;
            if (step != 0) { Cursor = (Cursor + step + count) % count; sound = MenuSound.Change; }
            if (pressed("ps_circle"))
            {
                if (Cursor == 4)
                {
                    if (!teleportAvailable) return new(MagicAction.Stay, MenuSound.Invalid);
                    MagicClass = 4;
                    int idx = -1;
                    for (int i = 0; i < teleportChoices.Count; i++) if (teleportChoices[i] == savePoint - 1) { idx = i; break; }
                    Cursor = Math.Max(0, idx);
                    return new(MagicAction.Stay, MenuSound.Select);
                }
                if (classSpells(Cursor).Count == 0) return new(MagicAction.Stay, MenuSound.Invalid);
                MagicClass = Cursor;
                Cursor = 0;
                return new(MagicAction.Stay, MenuSound.Select);
            }
            if (pressed("ps_triangle") || pressed("ps_cross"))
                return new(MagicAction.LeavePage, MenuSound.Leave);
            return new(MagicAction.Stay, sound);
        }
        if (MagicClass == 4)
        {
            var sound = MenuSound.None;
            if (step != 0 && teleportChoices.Count > 1)
            {
                Cursor = (Cursor + step + teleportChoices.Count) % teleportChoices.Count;
                sound = MenuSound.Change;
            }
            if (pressed("ps_circle") && teleportChoices.Count > 0)
                return new(MagicAction.Teleport, MenuSound.None, teleportChoices[Cursor]);
            if (pressed("ps_triangle") || pressed("ps_cross"))
            {
                MagicClass = -1;
                Cursor = 4;
                return new(MagicAction.Stay, MenuSound.Leave);
            }
            return new(MagicAction.Stay, sound);
        }
        var spells = classSpells(MagicClass);
        var spellSound = MenuSound.None;
        if (step != 0 && spells.Count > 1)
        {
            Cursor = (Cursor + step + spells.Count) % spells.Count;
            spellSound = MenuSound.Change;
        }
        if (pressed("ps_circle") && spells.Count > 0)
        {
            if (!spellCastable(spells[Cursor])) return new(MagicAction.Stay, MenuSound.Invalid);
            return new(MagicAction.CastSpell, MenuSound.Select, spells[Cursor]);
        }
        if (pressed("ps_triangle") || pressed("ps_cross"))
        {
            Cursor = MagicClass;
            MagicClass = -1;
            return new(MagicAction.Stay, MenuSound.Leave);
        }
        return new(MagicAction.Stay, spellSound);
    }
}

public enum ArtsAction { Stay, LeavePage, UseArt }

public readonly record struct ArtsStepResult(ArtsAction Action, MenuSound Sound = MenuSound.None, int ArtId = -1);

/// <summary>
/// Portable MENU1.PRG Break Arts page state machine: equipped category's reclaimed arts + View Arts
/// 10-category picker and usability check.
/// </summary>
public sealed class BreakArtsMenuState
{
    public int Category { get; set; }
    public bool ViewingCategories { get; set; }
    public int Cursor { get; set; }

    public static List<int> CategoryArts(int category, ICollection<int> reclaimedArts)
    {
        var list = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            int art = 184 + (category - 1) * 4 + i;
            if (reclaimedArts.Contains(art)) list.Add(art);
        }
        return list;
    }

    public static bool IsUsable(int art, bool drawn, int ashleyCategory, int ashleyHp, int artCost) =>
        drawn && (art - 184) / 4 + 1 == ashleyCategory && ashleyHp > artCost;

    public ArtsStepResult Step(
        Func<string, bool> pressed,
        int step,
        ICollection<int> reclaimedArts,
        Func<int, bool> artUsable)
    {
        if (ViewingCategories)
        {
            var sound = MenuSound.None;
            if (step != 0) { Cursor = (Cursor + step + 10) % 10; sound = MenuSound.Change; }
            if (pressed("ps_circle"))
            {
                Category = Cursor + 1;
                ViewingCategories = false;
                Cursor = CategoryArts(Category, reclaimedArts).Count;
                return new(ArtsAction.Stay, MenuSound.Select);
            }
            if (pressed("ps_triangle") || pressed("ps_cross"))
            {
                ViewingCategories = false;
                Cursor = CategoryArts(Category, reclaimedArts).Count;
                return new(ArtsAction.Stay, MenuSound.Leave);
            }
            return new(ArtsAction.Stay, sound);
        }
        var arts = CategoryArts(Category, reclaimedArts);
        int rows = arts.Count + 1;
        var artSound = MenuSound.None;
        if (step != 0) { Cursor = (Cursor + step + rows) % rows; artSound = MenuSound.Change; }
        if (pressed("ps_circle"))
        {
            if (Cursor == arts.Count)
            {
                ViewingCategories = true;
                Cursor = 0;
                return new(ArtsAction.Stay, MenuSound.Select);
            }
            if (!artUsable(arts[Cursor])) return new(ArtsAction.Stay, MenuSound.Invalid);
            return new(ArtsAction.UseArt, MenuSound.Select, arts[Cursor]);
        }
        if (pressed("ps_triangle") || pressed("ps_cross"))
            return new(ArtsAction.LeavePage, MenuSound.Leave);
        return new(ArtsAction.Stay, artSound);
    }
}
