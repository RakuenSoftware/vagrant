// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Field;

public enum ContainerAction { Stay, Close, EnterAccess, OpenSave, LoadEntries, CommitTransfer }

public readonly record struct ContainerStepResult(
    ContainerAction Action,
    MenuSound Sound = MenuSound.None,
    bool DiscardSound = false,
    bool ClearSystemBox = false);

/// <summary>
/// Portable MENU/MENUD container transfer state machine: check prompt (-1), card access wait (-2),
/// top menu REMOVE/STORE/OK (0), category &amp; picked list with action popup (1), transfer confirmation (2),
/// and leave save prompt (3).
/// </summary>
public sealed class ContainerMenuState
{
    public const int PickedCategory = 7;

    public int Stage { get; private set; }
    public int Category { get; private set; }
    public int Confirm { get; private set; }
    public int AccessFramesElapsed { get; private set; }
    public int ActionCursor { get; private set; } = -1;
    public string Refusal { get; private set; } = "";
    public bool Storing { get; private set; }
    public int Cursor { get; set; }
    public List<int> Pending { get; } = new();

    public void Open()
    {
        Stage = -1;
        Category = 0;
        ActionCursor = -1;
        Refusal = "";
        Pending.Clear();
        Cursor = 0;
    }

    public ContainerStepResult Step(
        Func<string, bool> pressed,
        int step,
        int accessFramesLimit,
        Func<int, List<int>> candidatesForCategory,
        Func<int, (string Refusal, bool Removed)> tryDiscard)
    {
        if (Stage == -1)
        {
            var sound = MenuSound.None;
            if (step != 0) { Cursor = 1 - Cursor; sound = MenuSound.Change; }
            if (pressed("ps_circle") && Cursor == 0)
            {
                Stage = -2;
                AccessFramesElapsed = 0;
                return new(ContainerAction.EnterAccess, MenuSound.Select, ClearSystemBox: true);
            }
            if (pressed("ps_circle") || pressed("ps_triangle") || pressed("ps_cross"))
                return new(ContainerAction.Close, MenuSound.Leave, ClearSystemBox: true);
            return new(ContainerAction.Stay, sound);
        }
        if (Stage == -2)
        {
            if (++AccessFramesElapsed < accessFramesLimit) return new(ContainerAction.Stay);
            Stage = 0;
            Cursor = 0;
            return new(ContainerAction.Stay);
        }
        if (Stage == 3)
        {
            var sound = MenuSound.None;
            if (step != 0) { Cursor = 1 - Cursor; sound = MenuSound.Change; }
            if (pressed("ps_circle") && Cursor == 0)
                return new(ContainerAction.OpenSave, MenuSound.Select);
            if (pressed("ps_circle") || pressed("ps_triangle") || pressed("ps_cross"))
                return new(ContainerAction.Close, MenuSound.Leave);
            return new(ContainerAction.Stay, sound);
        }
        if (Stage == 0)
        {
            if (step != 0) Cursor = (Cursor + step + 3) % 3;
            if (pressed("ps_circle"))
            {
                if (Cursor == 2)
                {
                    Stage = 3;
                    Cursor = 0;
                    return new(ContainerAction.Stay, MenuSound.Select);
                }
                Storing = Cursor == 1;
                Stage = 1;
                Category = PickedCategory;
                ActionCursor = -1;
                Pending.Clear();
                Cursor = 0;
                return new(ContainerAction.LoadEntries);
            }
            if (pressed("ps_triangle") || pressed("ps_cross"))
            {
                Stage = 3;
                Cursor = 0;
                return new(ContainerAction.Stay, MenuSound.Select);
            }
            return new(ContainerAction.Stay);
        }
        if (Stage == 2)
        {
            if (step != 0) Confirm = 1 - Confirm;
            if (pressed("ps_circle") && Confirm == 0)
            {
                Stage = 0;
                Cursor = Storing ? 1 : 0;
                return new(ContainerAction.CommitTransfer);
            }
            if (pressed("ps_circle") || pressed("ps_cross") || pressed("ps_triangle"))
                Stage = 1;
            return new(ContainerAction.Stay);
        }

        var candidates = Category == PickedCategory ? new List<int>(Pending) : candidatesForCategory(Category);
        if (ActionCursor >= 0)
        {
            var sound = MenuSound.None;
            if (step != 0) { ActionCursor = (ActionCursor + step + 3) % 3; Refusal = ""; sound = MenuSound.Change; }
            if (pressed("ps_triangle") || pressed("ps_cross"))
            {
                ActionCursor = -1;
                Refusal = "";
                return new(ContainerAction.Stay, MenuSound.Leave);
            }
            if (pressed("ps_circle") && candidates.Count > 0)
            {
                int selected = candidates[Math.Min(Cursor, candidates.Count - 1)];
                if (ActionCursor == 1)
                {
                    var (refusal, removed) = tryDiscard(selected);
                    Refusal = refusal;
                    if (refusal.Length > 0) return new(ContainerAction.Stay, MenuSound.Invalid);
                    if (removed)
                        for (int picked = 0; picked < Pending.Count; picked++)
                            if (Pending[picked] > selected) Pending[picked]--;
                    ActionCursor = -1;
                    Cursor = Math.Max(0, Math.Min(Cursor, candidatesForCategory(Category).Count - 1));
                    return new(ContainerAction.Stay, DiscardSound: true);
                }
                if (ActionCursor == 0) Pending.Add(selected);
                ActionCursor = -1;
                Cursor = Math.Max(0, Math.Min(Cursor, candidatesForCategory(Category).Count - 1));
                return new(ContainerAction.Stay, MenuSound.Select);
            }
            return new(ContainerAction.Stay, sound);
        }

        int across = (pressed("ps_right") || pressed("ps_r1") ? 1 : 0) - (pressed("ps_left") || pressed("ps_l1") ? 1 : 0);
        if (across != 0) { Category = (Category + across + 8) % 8; Cursor = 0; }
        if (candidates.Count > 0 && step != 0) Cursor = (Cursor + step + candidates.Count) % candidates.Count;
        if (pressed("ps_circle") && candidates.Count > 0)
        {
            if (Category == PickedCategory)
            {
                Pending.RemoveAt(Math.Min(Cursor, candidates.Count - 1));
                Cursor = Math.Max(0, Math.Min(Cursor, Pending.Count - 1));
            }
            else { ActionCursor = 0; Refusal = ""; }
        }
        else if (pressed("ps_triangle"))
        {
            Pending.Clear();
            Stage = 0;
            Cursor = Storing ? 1 : 0;
        }
        else if (pressed("ps_cross"))
        {
            if (Pending.Count > 0) { Stage = 2; Confirm = 0; }
            else { Stage = 0; Cursor = Storing ? 1 : 0; }
        }
        return new(ContainerAction.Stay);
    }
}
