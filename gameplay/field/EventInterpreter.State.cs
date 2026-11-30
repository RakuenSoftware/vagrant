// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public abstract record EventRuleCommand : FieldCommand;

public sealed record PadVibrate(byte[]? Envelope) : EventRuleCommand;
public sealed record HudVisibility(bool Visible) : EventRuleCommand;
public sealed record FlagItemCount(int Item, int Flag) : EventRuleCommand;
public sealed record BattleEnemyCount : EventRuleCommand;
public sealed record BattleSuspend(bool Suspended) : EventRuleCommand;
public sealed record AbilityLearn(int Action, bool Learn) : EventRuleCommand;
public sealed record EnemiesForget(int Zone, int Map) : EventRuleCommand;
public sealed record MapEntered(int Marker) : EventRuleCommand;
public sealed record MapUnvisited : EventRuleCommand;
public sealed record OverlayLoad(int Overlay) : EventRuleCommand;
public sealed record ResultsMenu(int Op, bool ShowResults, bool RecordTimeTrial) : EventRuleCommand;
public sealed record GameEnding : EventRuleCommand;

public sealed partial class EventInterpreter
{
    private sealed record FlagSet(int Flag, int Value) : FieldCommand;
    private sealed record FlagCombine(int Flag, int Other, int Operation) : FieldCommand;
    private sealed record TimerSet(bool Running, bool CountUp, int Hours, int Minutes, int Seconds) : FieldCommand;
    private sealed record TimerHold(bool Held) : FieldCommand;
    private sealed record FrameStepSet(int Blanks) : FieldCommand;
    private sealed record ResultsMenuRequest(int Op) : FieldCommand;

    private int _heldTimer, _timer, _timerTicks, _timerSeconds, _timerMinutes, _timerHours;
    private (PresentationReceipt Receipt, bool ClearFlag)? _pendingResults;

    /// <summary>
    /// The vertical blanks a retail frame takes ([0x8005E24C]): 2 (30 frames a second) unless an event's operation F1
    /// sets 4 (0x8007c36c takes only 2 or 4); a room's start puts it back to 2 (0x800742c4).
    /// </summary>
    public int FrameStep { get; set; } = 2;

    /// <summary>Count-downs are puzzles against the clock; count-ups time boss battles and are not shown.</summary>
    public (int Minutes, int Seconds, int Hundredths)? CountdownDisplay =>
        _timer != 2 ? null : _timerHours > 0 ? (59, 59, 99) : (_timerMinutes, _timerSeconds, _timerTicks * 5 / 3);

    public void SetFlag(int index, int value) => Flags[index] = value & 0xFF;

    /// <summary>
    /// Advances the puzzle timer by one 30 Hz frame and writes flags 0xA0..0xA3.
    /// Returns true when a countdown reaches zero and stops.
    /// </summary>
    public bool StepTimer()
    {
        if (_timer == 0) return false;
        if (_timer == 1)
        {
            if ((_timerTicks += 2) >= 60)
            {
                _timerTicks -= 60;
                if (++_timerSeconds >= 60)
                {
                    _timerSeconds = 0;
                    if (++_timerMinutes >= 60) { _timerMinutes = 0; _timerHours = Math.Min(127, _timerHours + 1); }
                }
            }
        }
        else if ((_timerTicks -= 2) < 0)
        {
            _timerTicks += 60;
            if (--_timerSeconds < 0)
            {
                _timerSeconds = 59;
                if (--_timerMinutes < 0)
                {
                    _timerMinutes = 59;
                    if (--_timerHours < 0) (_timerHours, _timerMinutes, _timerSeconds, _timerTicks) = (0, 0, 0, 0);
                }
            }
        }
        SetFlag(0xA0, _timerTicks * 5 / 3);
        SetFlag(0xA1, _timerSeconds);
        SetFlag(0xA2, _timerMinutes);
        SetFlag(0xA3, _timerHours);
        if (_timer == 2 && _timerTicks == 0 && _timerSeconds == 0 && _timerMinutes == 0 && _timerHours == 0)
        {
            _timer = 0;
            return true;
        }
        return false;
    }

    private static FieldCommand? BindState(string type, JsonElement args)
    {
        int Int(string key) => args.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
        bool Bool(string key) => args.TryGetProperty(key, out var value) && value.GetBoolean();
        switch (type)
        {
            case "flag.set": return new FlagSet(Int("flag"), Int("value"));
            case "flag.combine": return new FlagCombine(Int("flag"), Int("other"), Int("operation"));
            case "flag.item": return new FlagItemCount(Int("item"), Int("flag"));
            case "timer":
            {
                var time = args.GetProperty("time");
                return new TimerSet(Bool("running"), Bool("count_up"), time[0].GetInt32(), time[1].GetInt32(), time[2].GetInt32());
            }
            case "timer.hold": return new TimerHold(Bool("held"));
            case "frame.step": return new FrameStepSet(Int("blanks"));
            case "pad.vibrate":
            {
                if (Int("pattern") < 0) return new PadVibrate(null);
                var values = args.GetProperty("envelope");
                var envelope = new byte[values.GetArrayLength()];
                int i = 0;
                foreach (var entry in values.EnumerateArray()) envelope[i++] = (byte)entry.GetInt32();
                return new PadVibrate(envelope);
            }
            case "hud.show": return new HudVisibility(Bool("visible"));
            case "battle.count": return new BattleEnemyCount();
            case "battle.suspend": return new BattleSuspend(Bool("suspended"));
            case "ability.learn": return new AbilityLearn(Int("action"), Bool("learn"));
            case "enemies.forget": return new EnemiesForget(Int("zone"), Int("map"));
            case "map.entered": return new MapEntered(Int("marker"));
            case "map.unvisited": return new MapUnvisited();
            case "overlay.load": return new OverlayLoad(Int("overlay"));
            case "menu.results": return new ResultsMenuRequest(Int("op"));
            case "game.ending": return new GameEnding();
            default: return null;
        }
    }

    private void CombineFlag(FlagCombine combine)
    {
        int a = combine.Flag, b = combine.Other, left = Flags[a], right = Flags[b];
        switch (combine.Operation)
        {
            case 0: SetFlag(a, left + right); break;
            case 1: SetFlag(a, left - right); break;
            case 2: SetFlag(a, left * right); break;
            case 3: if (right != 0) SetFlag(a, left / right); break;
            case 4: if (right != 0) SetFlag(a, left % right); break;
            case 5: SetFlag(a, left & right); break;
            case 6: SetFlag(a, left | right); break;
            case 7: SetFlag(a, right); break;
            case 8: SetFlag(a, Math.Abs(left - right)); break;
            case 9: SetFlag(a, right); SetFlag(b, left); break;
        }
    }

    private void SetTimer(TimerSet set)
    {
        _timer = !set.Running ? 0 : set.CountUp ? 1 : 2;
        (_timerHours, _timerMinutes, _timerSeconds, _timerTicks) = _timer == 2
            ? (set.Hours, set.Minutes, set.Seconds, 0) : (0, 0, 0, 0);
    }

    private void HoldTimer(bool held)
    {
        if (held) { if (_timer != 0) { _heldTimer = _timer; _timer = 0; } }
        else if (_heldTimer != 0) { _timer = _heldTimer; _heldTimer = 0; }
    }

    private ResultsMenu ResolveResults(ResultsMenuRequest request, in PresentationReceipt receipt)
    {
        // State flag 0xB6 names MENUF's screen; 0xAB below 3 (the opening) shows none of them.
        int op = request.Op;
        bool recordTrial = false;
        if (op is >= 10 and <= 12) SetFlag(0xB6, new[] { 6, 4, 5 }[op - 10]);
        else if (op == 13) SetFlag(0xB6, 1);
        else if (op == 14 && Flags[0xB6] == 1)
        {
            SetFlag(0xB6, 2);
            recordTrial = true;
        }
        // A press from before the screen opened is not one it takes.
        ClearButtons(EventButtons.Circle);
        bool showResults = op is not (13 or 15) && Flags[0xAB] >= 3 && Flags[0xB6] == 0;
        if (receipt.Awaited) _pendingResults = (receipt, op is not (13 or 15));
        return new ResultsMenu(op, showResults, recordTrial) { Awaited = request.Awaited, FrameRate = request.FrameRate };
    }
}
