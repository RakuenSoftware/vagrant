// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.Vagrant.Field;

public enum WorkshopEvent
{
    None,
    Closed,
    ClearAssembly,
    ClearBlade,
    ClearGrip,
    ClearGemSlot,
    PickBlade,
    PickGrip,
    PickGem,
    CommitAssemble,
    PickCombineFirst,
    PreviewCombineSecond,
    CommitCombine,
    ClearCombineFirst,
    ClearCombineSecond,
    PickTarget,
    ClearTarget,
    AttachGem,
    RepairAll,
    Disassemble,
    RenameTarget,
}

public readonly record struct WorkshopStepResult(
    WorkshopEvent Event,
    MenuSound Sound = MenuSound.None,
    int Index = -1,
    bool RepairSound = false,
    bool CycleStatPage = false);

/// <summary>
/// Portable MENU12/MENUC workshop SETUP state machine: stages -1..14 covering ASSEMBLE WEAPONS,
/// ATTACH GEMS, DISASSEMBLE, RENAME, REPAIR and COMBINE navigation, back-stepping and confirmation.
/// </summary>
public sealed class WorkshopMenuState
{
    public const int Assemble = 0, AttachGems = 1, Disassemble = 2, Rename = 3, Repair = 4, Combine = 5;

    public int Stage { get; set; } = -1;
    public int Command { get; set; }
    public int Kind { get; set; }
    public int Cursor { get; set; }
    public int AssemblySlot { get; set; }
    public string Note { get; set; } = "";

    public static bool IsWorkshopOnly(int command) => command is Assemble or Repair or Combine;

    public void Open()
    {
        Stage = 0;
        Cursor = 0;
        Note = "";
    }

    public void Close()
    {
        Stage = -1;
    }

    public WorkshopStepResult Step(
        Func<string, bool> pressed,
        int step,
        int rowCount,
        Func<int, bool> isRowGreyed,
        bool hasBlade,
        bool hasGrip,
        int assemblyGemCount,
        bool bagWeaponsFull,
        string bagFullNote,
        Func<int> targetHolderIndex)
    {
        if (Stage == 10)
        {
            if (pressed("ps_triangle"))
            {
                Stage = 0;
                Cursor = Assemble;
                return new(WorkshopEvent.ClearAssembly, MenuSound.Leave);
            }
            if (pressed("ps_cross"))
            {
                if (Cursor == 0) return new(WorkshopEvent.ClearBlade, MenuSound.Leave);
                if (Cursor == 1) return new(WorkshopEvent.ClearGrip, MenuSound.Leave);
                if (Cursor - 2 < assemblyGemCount) return new(WorkshopEvent.ClearGemSlot, MenuSound.Leave, Cursor - 2);
                Stage = 0;
                Cursor = Assemble;
                return new(WorkshopEvent.None, MenuSound.Leave);
            }
            if (pressed("ps_start"))
            {
                if (hasBlade && hasGrip) { Stage = 14; Cursor = 1; return new(WorkshopEvent.None, MenuSound.Select); }
                return new(WorkshopEvent.None, MenuSound.Invalid);
            }
        }
        if ((Stage is >= 7 and <= 9 || Stage is >= 11 and <= 13) && pressed("ps_square"))
            return new(WorkshopEvent.None, MenuSound.Change, CycleStatPage: true);
        if (Stage == 5)
        {
            if (pressed("ps_circle") || pressed("ps_cross") || pressed("ps_triangle"))
            {
                Stage = 0;
                Cursor = Repair;
                return new(WorkshopEvent.None, MenuSound.Leave);
            }
            return new(WorkshopEvent.None);
        }

        var moveSound = MenuSound.None;
        if (rowCount > 1 && step != 0)
        {
            Cursor = (Cursor + step + rowCount) % rowCount;
            Note = "";
            moveSound = MenuSound.Change;
        }
        if (pressed("ps_triangle") || pressed("ps_cross"))
        {
            Note = "";
            switch (Stage)
            {
                case 0: Stage = -1; return new(WorkshopEvent.Closed, MenuSound.Leave);
                case 1: Stage = 0; Cursor = Command; return new(WorkshopEvent.None, MenuSound.Leave);
                case 2: Stage = Command == Rename ? 0 : 1; Cursor = Command == Rename ? Rename : Kind; return new(WorkshopEvent.None, MenuSound.Leave);
                case 4 when Command == Repair: Stage = 0; Cursor = Repair; return new(WorkshopEvent.None, MenuSound.Leave);
                case 11: case 12: case 13: case 14: Stage = 10; Cursor = AssemblySlot; return new(WorkshopEvent.None, MenuSound.Leave);
                case 6: Stage = 0; Cursor = Combine; return new(WorkshopEvent.None, MenuSound.Leave);
                case 7: Stage = 6; Cursor = Kind; return new(WorkshopEvent.ClearCombineFirst, MenuSound.Leave);
                case 8: Stage = 7; Cursor = 0; return new(WorkshopEvent.ClearCombineFirst, MenuSound.Leave);
                case 9: Stage = 8; Cursor = 0; return new(WorkshopEvent.ClearCombineSecond, MenuSound.Leave);
                default: Stage = 2; Cursor = Math.Max(0, targetHolderIndex()); return new(WorkshopEvent.ClearTarget, MenuSound.Leave);
            }
        }
        if (!pressed("ps_circle") || rowCount == 0) return new(WorkshopEvent.None, moveSound);
        int chosen = Math.Min(Cursor, rowCount - 1);
        if (isRowGreyed(chosen)) return new(WorkshopEvent.None, MenuSound.Invalid);

        Note = "";
        switch (Stage)
        {
            case 0:
                Command = chosen;
                if (chosen is AttachGems or Disassemble) { Stage = 1; Cursor = 0; return new(WorkshopEvent.None, MenuSound.Select); }
                if (chosen == Rename) { Stage = 2; Kind = 0; Cursor = 0; return new(WorkshopEvent.None, MenuSound.Select); }
                if (chosen == Repair) { Stage = 4; Cursor = 0; return new(WorkshopEvent.None, MenuSound.Select); }
                if (chosen == Combine) { Stage = 6; Cursor = 0; return new(WorkshopEvent.ClearCombineFirst, MenuSound.Select); }
                if (chosen == Assemble)
                {
                    if (bagWeaponsFull) { Note = bagFullNote; return new(WorkshopEvent.None, MenuSound.Invalid); }
                    Stage = 10;
                    Cursor = 0;
                    return new(WorkshopEvent.ClearAssembly, MenuSound.Select);
                }
                return new(WorkshopEvent.None, MenuSound.Select);
            case 10:
                AssemblySlot = chosen;
                if (chosen == 2 + assemblyGemCount) { Stage = 14; Cursor = 1; }
                else { Stage = chosen == 0 ? 11 : chosen == 1 ? 12 : 13; Cursor = 0; }
                return new(WorkshopEvent.None, MenuSound.Select);
            case 11:
                Stage = 10; Cursor = 0;
                return new(WorkshopEvent.PickBlade, MenuSound.Select, chosen);
            case 12:
                Stage = 10; Cursor = 1;
                return new(WorkshopEvent.PickGrip, MenuSound.Select, chosen);
            case 13:
                Stage = 10; Cursor = AssemblySlot;
                return new(WorkshopEvent.PickGem, MenuSound.Select, chosen);
            case 14:
                if (chosen == 0) { Stage = 0; Cursor = Assemble; return new(WorkshopEvent.CommitAssemble, MenuSound.Select); }
                if (chosen == 1) { Stage = 10; Cursor = AssemblySlot; return new(WorkshopEvent.None, MenuSound.Select); }
                Stage = 0; Cursor = Assemble;
                return new(WorkshopEvent.ClearAssembly, MenuSound.Select);
            case 1:
                Kind = chosen; Stage = 2; Cursor = 0;
                return new(WorkshopEvent.None, MenuSound.Select);
            case 6:
                Kind = chosen; Stage = 7; Cursor = 0;
                return new(WorkshopEvent.None, MenuSound.Select);
            case 7:
                Stage = 8; Cursor = 0;
                return new(WorkshopEvent.PickCombineFirst, MenuSound.Select, chosen);
            case 8:
                return new(WorkshopEvent.PreviewCombineSecond, MenuSound.Select, chosen);
            case 9:
                if (chosen == 0) { Stage = 7; Cursor = 0; return new(WorkshopEvent.CommitCombine, MenuSound.Select); }
                if (chosen == 1) { Stage = 8; Cursor = 0; return new(WorkshopEvent.ClearCombineSecond, MenuSound.Select); }
                Stage = 6; Cursor = Kind;
                return new(WorkshopEvent.ClearCombineFirst, MenuSound.Select);
            case 2:
                if (Command == AttachGems) { Stage = 3; Cursor = 0; return new(WorkshopEvent.PickTarget, MenuSound.Select, chosen); }
                if (Command == Disassemble) { Stage = 4; Cursor = 1; return new(WorkshopEvent.PickTarget, MenuSound.Select, chosen); }
                return new(WorkshopEvent.RenameTarget, MenuSound.Select, chosen);
            case 3:
                Stage = 2; Cursor = Math.Max(0, targetHolderIndex());
                return new(WorkshopEvent.AttachGem, MenuSound.Select, chosen);
            case 4:
                if (Command == Repair)
                {
                    if (chosen == 0) { Stage = 5; Cursor = 0; return new(WorkshopEvent.RepairAll, MenuSound.Select, RepairSound: true); }
                    Stage = 0; Cursor = Repair;
                    return new(WorkshopEvent.None, MenuSound.Select);
                }
                Stage = 2; Cursor = 0;
                return new(chosen == 0 ? WorkshopEvent.Disassemble : WorkshopEvent.ClearTarget, MenuSound.Select);
            default:
                return new(WorkshopEvent.None, MenuSound.Select);
        }
    }
}
