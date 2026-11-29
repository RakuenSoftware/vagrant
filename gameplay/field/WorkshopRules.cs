// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Portable retail workshop and gadget-bag rules: bag categories/limits, Repair DP/PP cost, MENUC combining
/// attribute/type mixing, and MAINMENU equipment class/affinity ranking.
/// </summary>
public static class WorkshopRules
{
    /// <summary>Retail bag limits per category: WEAPON, BLADE, GRIP, SHIELD, ARMOR, GEM, MISC.</summary>
    public static readonly int[] BagLimits = { 8, 16, 16, 8, 16, 48, 64 };

    /// <summary>Maps an inventory entry kind string to its bag category index (0..6).</summary>
    public static int BagCategory(string kind) => kind switch
    {
        "weapon" or "weapons" => 0,
        "blade" or "blades" => 1,
        "grip" or "grips" => 2,
        "shield" => 3,
        "armour" => 4,
        "gem" => 5,
        _ => 6,
    };

    /// <summary>
    /// Retail Repair (MENUC.PRG): restores DP to <paramref name="maxDp"/> at a cost of 1 PP per 100 DP restored
    /// (clamped to 0). Returns whether any repair was needed.
    /// </summary>
    public static (int NewDp, int NewPp, bool Repaired) Repair(int dp, int maxDp, int pp)
    {
        if (dp >= maxDp) return (dp, pp, false);
        return (maxDp, Math.Max(0, pp - (maxDp - dp) / 100), true);
    }

    /// <summary>
    /// Mixes two pieces' type values (MENUC 0x8010b150): types 1..3 are the sum times a weight in tenths (the second
    /// weight when both pieces' strongest type matches), clamped to [-100, 100]; type 0 stays the first piece's.
    /// </summary>
    public static int[] MixTypes(IReadOnlyList<int> a, IReadOnlyList<int> b, IReadOnlyList<int> weights)
    {
        int At(IReadOnlyList<int> list, int i) => i < list.Count ? list[i] : 0;
        int topA = 1, topB = 1, bestA = -128, bestB = -128;
        for (int i = 1; i < 4; i++)
        {
            if (At(a, i) > bestA) { bestA = At(a, i); topA = i; }
            if (At(b, i) > bestB) { bestB = At(b, i); topB = i; }
        }
        int weight = weights[topA == topB ? 1 : 0];
        var mixed = new int[4];
        mixed[0] = At(a, 0);
        for (int i = 1; i < 4; i++) mixed[i] = Math.Clamp((At(a, i) + At(b, i)) * weight / 10, -100, 100);
        return mixed;
    }

    /// <summary>
    /// Mixes two pieces' class or affinity values (MENUC 0x8010ae38): any value matching the pair's highest (or else
    /// lowest) stays; the rest are their sum times the positional weight in tenths, clamped to [-100, 100].
    /// </summary>
    public static int[] MixAttributes(
        IReadOnlyList<int> a,
        IReadOnlyList<int> b,
        int count,
        IReadOnlyList<int> positions,
        IReadOnlyList<int> weights)
    {
        int At(IReadOnlyList<int> list, int i) => i < list.Count ? list[i] : 0;
        int highest = -128, lowest = 127, topA = 0, topB = 0, bestA = -128, bestB = -128;
        for (int i = 0; i < count; i++)
        {
            if (At(a, i) > bestA) { bestA = At(a, i); topA = i; }
            highest = Math.Max(highest, At(a, i));
            lowest = Math.Min(lowest, At(a, i));
        }
        for (int i = 0; i < count; i++)
        {
            if (At(b, i) > bestB) { bestB = At(b, i); topB = i; }
            highest = Math.Max(highest, At(b, i));
            lowest = Math.Min(lowest, At(b, i));
        }
        int weight = weights[positions[topA * count + topB]];
        int length = Math.Max(a.Count, count);
        var mixed = new int[length];
        for (int i = 0; i < length; i++)
        {
            if (i >= count) { mixed[i] = At(a, i); continue; }
            int p = At(a, i), q = At(b, i);
            if (p == highest || q == highest) mixed[i] = highest;
            else if (p == lowest || q == lowest) mixed[i] = lowest;
            else mixed[i] = Math.Clamp((p + q) * weight / 10, -100, 100);
        }
        return mixed;
    }

    /// <summary>
    /// Ranks an equipment piece's 13 combined totals (6 classes + 7 affinities; MAINMENU 0x800fa598):
    /// Rank is runner-up / 10 clamped to 0..10; Tier is 0 (&lt;50), 1 (50..94), or 2 (&gt;=95); Dominant is the highest index.
    /// </summary>
    public static (int Rank, int Tier, int Dominant) RankEquipment(ReadOnlySpan<int> totals)
    {
        int highest = int.MinValue, runnerUp = int.MinValue, which = 0;
        for (int i = 0; i < totals.Length; i++)
        {
            if (totals[i] > highest) { runnerUp = highest; highest = totals[i]; which = i; }
            else if (totals[i] > runnerUp) runnerUp = totals[i];
        }
        int rank = Math.Clamp(runnerUp / 10, 0, 10);
        int tier = highest < 50 ? 0 : highest < 95 ? 1 : 2;
        return (rank, tier, which);
    }

    /// <summary>
    /// Computes the MENUC combining table indices for two pieces (blade+blade, shield+shield, or armour+armour).
    /// Returns (Table, ResultCell, MaterialCell, IdOffset), or null if the pair cannot be combined.
    /// </summary>
    public static (string Table, int ResultCell, int MaterialCell, int IdOffset)? CombineCells(
        string kindA, int idA, int matA, int catA,
        string kindB, int idB, int matB, int catB)
    {
        bool blades = kindA is "blade" or "blades", pieces = kindA is "armour" or "shield";
        bool shields = idA is >= 127 and <= 142;
        if (blades ? kindB is not ("blade" or "blades") : !pieces || kindB is not ("armour" or "shield") || shields != (idB is >= 127 and <= 142))
            return null;
        if (blades)
        {
            int cell = Math.Clamp(idA, 0, 95) * 96 + Math.Clamp(idB, 0, 95);
            int matCell = (matA - 3) * 500 + catA * 50 + (matB - 3) * 10 + catB;
            return ("blades", cell, matCell, 0);
        }
        int indexA = idA - 126, indexB = idB - 126;
        int pCell = shields ? indexA * 17 + indexB : (indexA - 16) * 65 + (indexB - 16);
        int pMatCell = shields ? matA * 8 + matB : matA * 128 + (catA - 2) * 32 + matB * 4 + (catB - 2);
        return (shields ? "shields" : "armour", pCell, pMatCell, 126);
    }

    /// <summary>
    /// The grip family a blade takes, by its category: 1 for daggers/swords/great swords,
    /// 2 for axes/maces/great axes/staves/heavy maces, 3 for polearms, 4 for crossbows.
    /// </summary>
    public static int GripFamily(int bladeCategory) => bladeCategory switch
    {
        1 or 2 or 3 => 1,
        4 or 5 or 6 or 7 => 2,
        8 => 3,
        9 => 4,
        _ => 0,
    };

    /// <summary>Whether a grip of <paramref name="gripCategory"/> fits a blade of <paramref name="bladeCategory"/>.</summary>
    public static bool Fits(int bladeCategory, int gripCategory) => GripFamily(bladeCategory) == gripCategory;

    /// <summary>Whether a blade category is two-handed (preventing simultaneous shield equip).</summary>
    public static bool IsTwoHanded(int bladeCategory) => bladeCategory is 3 or 5 or 6 or 7 or 8 or 9;

    /// <summary>Whether a workshop of <paramref name="workshopKind"/> works <paramref name="material"/> (MENUC 0x8010BB30).</summary>
    public static bool WorkshopWorks(int workshopKind, int material, IReadOnlyList<int> workshopMaterialMasks) =>
        workshopKind > 0 && workshopKind < workshopMaterialMasks.Count && ((workshopMaterialMasks[workshopKind] >> material) & 1) != 0;

    /// <summary>MENU0 0x80102a68: 15 MP plus the step costs between <paramref name="current"/> and <paramref name="destination"/>.</summary>
    public static int TeleportCost(int current, int destination, IReadOnlyList<int> stepCosts)
    {
        int cost = 15;
        int from = Math.Min(current, destination), to = Math.Max(current, destination);
        for (int i = from; i < to && i < stepCosts.Count; i++) cost += stepCosts[i];
        return cost;
    }
}
