// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Field;

public enum ReclaimSound { None, Change, Select, Leave }

public enum ReclaimEvent { None, ShowArt, ShowAllLearned, ShowAbility, Close }

public readonly record struct ReclaimResult(
    ReclaimEvent Event,
    ReclaimSound Sound = ReclaimSound.None,
    int Id = -1,
    bool ClearMessage = false);

/// <summary>
/// Portable MENU2.PRG actionUnlock state machine: Break Art reclaim message (stage 0),
/// CHAIN/DEFENSE kind choice (stage 1), remaining ability picker (stage 2),
/// and ability/all-learned message (stage 3) with 120-frame auto-dismiss.
/// </summary>
public sealed class ReclaimState
{
    public int Stage { get; private set; }
    public int Art { get; private set; }
    public int Kind { get; private set; }
    public int Wait { get; private set; }
    public int Cursor { get; set; }
    public bool AbilityDue { get; private set; }
    public List<int> Reclaimable { get; } = new();

    public static int ArtCategory(int art) => (art - 184) / 4 + 1;

    public ReclaimResult Open(int art, bool ability, Func<int, List<int>> remaining)
    {
        Art = art;
        AbilityDue = ability;
        Cursor = 0;
        if (art >= 0)
        {
            Stage = 0;
            Wait = 120;
            return new(ReclaimEvent.ShowArt, Id: art);
        }
        return BeginAbility(remaining, clearMessage: false);
    }

    public ReclaimResult Step(Func<string, bool> pressed, int step, Func<int, List<int>> remaining)
    {
        bool any = pressed("ps_circle") || pressed("ps_cross") || pressed("ps_triangle") || pressed("ps_square");
        switch (Stage)
        {
            case 0:
                if (any || --Wait <= 0)
                    return BeginAbility(remaining, clearMessage: true);
                return new(ReclaimEvent.None);
            case 1:
            {
                var sound = ReclaimSound.None;
                if (step != 0) { Cursor = 1 - Cursor; sound = ReclaimSound.Change; }
                if (pressed("ps_circle"))
                {
                    ChooseKind(Cursor, remaining);
                    return new(ReclaimEvent.None, ReclaimSound.Select);
                }
                return new(ReclaimEvent.None, sound);
            }
            case 2:
            {
                var sound = ReclaimSound.None;
                if (step != 0 && Reclaimable.Count > 1)
                {
                    Cursor = (Cursor + step + Reclaimable.Count) % Reclaimable.Count;
                    sound = ReclaimSound.Change;
                }
                if (pressed("ps_circle"))
                {
                    int id = Reclaimable[Cursor];
                    Stage = 3;
                    Wait = 120;
                    return new(ReclaimEvent.ShowAbility, ReclaimSound.Select, Id: id);
                }
                if ((pressed("ps_cross") || pressed("ps_triangle")) && remaining(1 - Kind).Count > 0)
                {
                    Stage = 1;
                    Cursor = Kind;
                    return new(ReclaimEvent.None, ReclaimSound.Leave);
                }
                return new(ReclaimEvent.None, sound);
            }
            case 3:
                if (any || --Wait <= 0)
                    return new(ReclaimEvent.Close, ClearMessage: true);
                return new(ReclaimEvent.None);
            default:
                return new(ReclaimEvent.None);
        }
    }

    private ReclaimResult BeginAbility(Func<int, List<int>> remaining, bool clearMessage)
    {
        if (!AbilityDue)
            return new(ReclaimEvent.Close, ClearMessage: clearMessage);
        bool chains = remaining(0).Count > 0, defenses = remaining(1).Count > 0;
        if (!chains && !defenses)
        {
            Stage = 3;
            Wait = 120;
            return new(ReclaimEvent.ShowAllLearned, ClearMessage: clearMessage);
        }
        if (chains && defenses)
        {
            Stage = 1;
            Cursor = 0;
            return new(ReclaimEvent.None, ClearMessage: clearMessage);
        }
        ChooseKind(chains ? 0 : 1, remaining);
        return new(ReclaimEvent.None, ClearMessage: clearMessage);
    }

    private void ChooseKind(int kind, Func<int, List<int>> remaining)
    {
        Kind = kind;
        Reclaimable.Clear();
        Reclaimable.AddRange(remaining(kind));
        Stage = 2;
        Cursor = 0;
    }
}
