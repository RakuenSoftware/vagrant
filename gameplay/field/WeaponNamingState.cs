// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.Vagrant.Field;

public enum WeaponNamingSound { None, Change, Select, Leave }

public enum WeaponNamingOutcome { Ongoing, Confirmed, Cancelled }

/// <summary>
/// Portable MENU8 weapon-naming keyboard state machine (0x80105314):
/// 20 character cells, 9x14 character grid, 4 side commands (OK, BS, DEL, INS),
/// 8-frame entrance wait, and 3-way Yes/No/Cancel confirmation prompt.
/// </summary>
public sealed class WeaponNamingState
{
    public const int MaxLength = 20;
    public const int GridColumns = 14;
    public const int GridRows = 9;

    private readonly char[] _letters = new char[MaxLength];
    public int Caret { get; private set; }
    public int Column { get; private set; }
    public int Row { get; private set; }
    public int Command { get; private set; } = -1;
    public int Answer { get; private set; } = -1;
    public int Wait { get; private set; }
    public string Candidate { get; private set; } = "";
    public string Value => new(_letters);

    public void Begin(string initialName)
    {
        Array.Fill(_letters, ' ');
        if (!string.IsNullOrEmpty(initialName))
            initialName.CopyTo(0, _letters, 0, Math.Min(initialName.Length, _letters.Length));
        Caret = 0;
        Column = 0;
        Row = 0;
        Command = -1;
        Answer = -1;
        Wait = 8;
        Candidate = "";
    }

    public (WeaponNamingOutcome Outcome, WeaponNamingSound Sound) Step(
        Func<string, bool> pressed,
        string[] grid,
        string fallbackName)
    {
        if (Wait > 0)
        {
            Wait--;
            return (WeaponNamingOutcome.Ongoing, WeaponNamingSound.None);
        }

        var sound = WeaponNamingSound.None;
        int vertical = (pressed("ps_down") ? 1 : 0) - (pressed("ps_up") ? 1 : 0);

        if (Answer >= 0)
        {
            if (vertical != 0)
            {
                Answer = (Answer + vertical + 3) % 3;
                sound = WeaponNamingSound.Change;
            }
            if (pressed("ps_cross"))
            {
                Answer = -1;
                return (WeaponNamingOutcome.Ongoing, WeaponNamingSound.Leave);
            }
            if (pressed("ps_circle"))
            {
                int picked = Answer;
                Answer = -1;
                if (picked == 0) return (WeaponNamingOutcome.Confirmed, WeaponNamingSound.Select);
                if (picked == 2) return (WeaponNamingOutcome.Cancelled, WeaponNamingSound.Select);
                return (WeaponNamingOutcome.Ongoing, WeaponNamingSound.Select);
            }
            return (WeaponNamingOutcome.Ongoing, sound);
        }

        int caret = (pressed("ps_r1") ? 1 : 0) - (pressed("ps_l1") ? 1 : 0);
        if (caret != 0)
        {
            Caret = (Caret + caret + MaxLength) % MaxLength;
            sound = WeaponNamingSound.Change;
        }

        bool insert = pressed("ps_triangle");
        bool delete = pressed("ps_square");
        bool back = pressed("ps_cross");
        bool confirm = pressed("ps_start");

        if (Command >= 0)
        {
            if (vertical != 0)
            {
                Command = (Command + vertical + 4) % 4;
                sound = WeaponNamingSound.Change;
            }
            if (pressed("ps_right"))
            {
                Row = Command == 3 ? 1 : 0;
                Column = 0;
                Command = -1;
                sound = WeaponNamingSound.Change;
            }
            else if (pressed("ps_circle"))
            {
                confirm |= Command == 0;
                back |= Command == 1;
                delete |= Command == 2;
                insert |= Command == 3;
            }
        }
        else
        {
            if (vertical != 0)
            {
                Row = (Row + vertical + GridRows) % GridRows;
                sound = WeaponNamingSound.Change;
            }
            if (pressed("ps_left"))
            {
                if (Column == 0) Command = Row == 0 ? 2 : 3;
                else Column--;
                sound = WeaponNamingSound.Change;
            }
            else if (pressed("ps_right"))
            {
                Column = (Column + 1) % GridColumns;
                sound = WeaponNamingSound.Change;
            }
            if (pressed("ps_circle"))
            {
                _letters[Caret] = grid[Row][Column];
                Caret = Math.Min(MaxLength - 1, Caret + 1);
                sound = WeaponNamingSound.Change;
            }
        }

        if (back && Caret > 0)
        {
            Caret--;
            delete = true;
        }
        if (delete)
        {
            for (int i = Caret; i < MaxLength - 1; i++) _letters[i] = _letters[i + 1];
            _letters[MaxLength - 1] = ' ';
            sound = WeaponNamingSound.Change;
        }
        if (insert)
        {
            for (int i = MaxLength - 1; i > Caret; i--) _letters[i] = _letters[i - 1];
            _letters[Caret] = ' ';
            sound = WeaponNamingSound.Change;
        }
        if (confirm)
        {
            Candidate = new string(_letters).TrimEnd();
            if (Candidate.Length == 0) Candidate = fallbackName;
            Answer = 0;
            sound = WeaponNamingSound.Select;
        }

        return (WeaponNamingOutcome.Ongoing, sound);
    }
}
