// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.Vagrant.Field;

public enum StatusScreenSound { None, Change, Select, Leave, Invalid }

public enum StatusScreenAction { Stay, CloseMenu, LeavePage }

public readonly record struct StatusStepResult(
    StatusScreenAction Action,
    StatusScreenSound Sound,
    int FighterDelta = 0,
    int TurnYaw = 0,
    int TurnPitch = 0,
    int? NewSlot = null,
    int? NewStatPage = null,
    bool ResetChosenFromSlot = false);

/// <summary>
/// Portable MENU4 STATUS screen navigation state machine: limb/stat/block/icon cursor table,
/// limb defence page (AFFINITY/TYPE), equipment inspection stages (0 overview, 1 list, 2 detail),
/// fighter cycling (L1/R1), and L2+d-pad model rotation.
/// </summary>
public sealed class StatusScreenState
{
    private static readonly int[][] Moves =
    {
        new[] { 10, 1, 10, 0 }, new[] { 0, 2, 10, 1 }, new[] { 1, 3, 10, 2 }, new[] { 2, 4, 10, 3 }, new[] { 3, 5, 10, 4 }, new[] { 4, 6, 10, 5 },
        new[] { 5, 7, 13, 6 }, new[] { 6, 8, 13, 7 }, new[] { 7, 8, 13, 8 }, new[] { 9, 11, 9, 10 }, new[] { 10, 0, 9, 0 }, new[] { 9, 13, 11, 0 },
    };

    public int Chosen { get; set; }
    public int Icon { get; set; }
    public int DefencePage { get; set; } = -1;
    public int DefenceRow { get; set; }
    public int EquipStage { get; set; }

    public void Open()
    {
        Chosen = 0;
        Icon = 0;
        DefencePage = -1;
        DefenceRow = 0;
        EquipStage = 0;
    }

    public void Clamp(int limbCount, int iconCount)
    {
        if (Chosen < 6 && Chosen >= limbCount) Chosen = Math.Max(0, limbCount - 1);
        if (Chosen == 13 && iconCount == 0) Chosen = 6;
        Icon = Math.Clamp(Icon, 0, Math.Max(0, iconCount - 1));
    }

    public StatusStepResult Step(
        Func<string, bool> pressed,
        Func<string, bool> held,
        bool hasFighter,
        bool isAshley,
        int limbCount,
        int iconCount,
        int fighterCount,
        int currentSlot,
        int currentStatPage,
        Func<int, bool> hasWornInSlot,
        Func<int, int> indexOfLimb)
    {
        if (pressed("ps_triangle"))
            return new(StatusScreenAction.CloseMenu, StatusScreenSound.Leave);

        if (EquipStage > 0)
        {
            if (EquipStage == 2)
            {
                int? nextPage = null;
                var sound = StatusScreenSound.None;
                if (pressed("ps_square")) { nextPage = (currentStatPage + 1) % 3; sound = StatusScreenSound.Change; }
                if (pressed("ps_cross")) { EquipStage = 1; sound = StatusScreenSound.Leave; }
                return new(StatusScreenAction.Stay, sound, NewStatPage: nextPage);
            }
            int moved = (pressed("ps_down") ? 1 : 0) - (pressed("ps_up") ? 1 : 0);
            int slot = currentSlot;
            int? newSlot = null;
            var eqSound = StatusScreenSound.None;
            if (moved != 0) { slot = (slot + moved + 8) % 8; newSlot = slot; eqSound = StatusScreenSound.Change; }
            if (pressed("ps_circle"))
            {
                if (hasWornInSlot(slot)) { EquipStage = 2; return new(StatusScreenAction.Stay, StatusScreenSound.Select, NewSlot: newSlot, NewStatPage: 0); }
                return new(StatusScreenAction.Stay, StatusScreenSound.Invalid, NewSlot: newSlot);
            }
            if (pressed("ps_cross"))
            {
                EquipStage = 0;
                return new(StatusScreenAction.Stay, StatusScreenSound.Leave, NewSlot: newSlot, ResetChosenFromSlot: true);
            }
            return new(StatusScreenAction.Stay, eqSound, NewSlot: newSlot);
        }

        if (pressed("ps_cross") && DefencePage < 0)
            return new(StatusScreenAction.LeavePage, StatusScreenSound.Leave);

        if (held("ps_l2"))
        {
            int yaw = (held("ps_right") ? 64 : 0) - (held("ps_left") ? 64 : 0);
            int pitch = (held("ps_down") ? 64 : 0) - (held("ps_up") ? 64 : 0);
            return new(StatusScreenAction.Stay, StatusScreenSound.None, TurnYaw: yaw, TurnPitch: pitch);
        }

        if (!hasFighter) return new(StatusScreenAction.Stay, StatusScreenSound.None);

        if (DefencePage < 0 && (pressed("ps_l1") || pressed("ps_r1")))
        {
            if (fighterCount > 1)
                return new(StatusScreenAction.Stay, StatusScreenSound.Change, FighterDelta: pressed("ps_r1") ? 1 : -1);
            return new(StatusScreenAction.Stay, StatusScreenSound.None);
        }

        if (DefencePage > 0)
        {
            if (pressed("ps_cross")) { DefencePage = -1; return new(StatusScreenAction.Stay, StatusScreenSound.Leave); }
            int was = Chosen, wasRow = DefenceRow;
            if (pressed("ps_l1")) Chosen = (Chosen + limbCount - 1) % Math.Max(1, limbCount);
            if (pressed("ps_r1")) Chosen = (Chosen + 1) % Math.Max(1, limbCount);
            int rows = DefencePage == 1 ? 7 : 3;
            DefenceRow = Math.Min(DefenceRow, rows - 1);
            if (pressed("ps_up")) DefenceRow = (DefenceRow + rows - 1) % rows;
            if (pressed("ps_down")) DefenceRow = (DefenceRow + 1) % rows;
            var defSound = StatusScreenSound.None;
            if (pressed("ps_square"))
            {
                DefencePage = 3 - DefencePage;
                DefenceRow = Math.Min(DefenceRow, (DefencePage == 1 ? 7 : 3) - 1);
                defSound = StatusScreenSound.Change;
            }
            if (Chosen != was || DefenceRow != wasRow) defSound = StatusScreenSound.Change;
            return new(StatusScreenAction.Stay, defSound);
        }

        var moveSound = StatusScreenSound.None;
        int direction = pressed("ps_up") ? 0 : pressed("ps_down") ? 1 : pressed("ps_left") ? 2 : pressed("ps_right") ? 3 : -1;
        if (direction >= 0)
        {
            int was = Chosen, wasIcon = Icon;
            if (Chosen == 13)
            {
                if (direction == 2 && Icon > 0) Icon--;
                else if (direction == 3 && Icon + 1 < iconCount) Icon++;
                else if (direction is 0 or 3) Chosen = 6;
            }
            else
            {
                int next = Moves[Chosen][direction];
                if (next < 6 && next >= limbCount) next = direction == 1 ? 6 : limbCount - 1;
                if (next == 13 && iconCount == 0) next = Chosen;
                if (next == 13) Icon = 0;
                Chosen = next;
            }
            if (Chosen != was || Icon != wasIcon) moveSound = StatusScreenSound.Change;
        }

        if (pressed("ps_square"))
        {
            if (Chosen < limbCount && isAshley) { DefencePage = 1; DefenceRow = 0; return new(StatusScreenAction.Stay, StatusScreenSound.Select); }
            return new(StatusScreenAction.Stay, StatusScreenSound.Invalid);
        }

        if (pressed("ps_circle"))
        {
            if (Chosen < limbCount && isAshley)
            {
                EquipStage = 1;
                return new(StatusScreenAction.Stay, StatusScreenSound.Select, NewSlot: 2 + indexOfLimb(Chosen));
            }
            return new(StatusScreenAction.Stay, StatusScreenSound.Invalid);
        }

        return new(StatusScreenAction.Stay, moveSound);
    }
}
