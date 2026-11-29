// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;
using Wol.Engine.Flow;
using Wol.Engine.World;
using Wol.Games.Vagrant.Installation;

namespace Wol.Games.Vagrant.Field;

[Flags]
public enum EventButtons : byte
{
    None = 0, L2 = 1, R2 = 2, L1 = 4, R1 = 8,
    Triangle = 0x10, Circle = 0x20, Cross = 0x40, Square = 0x80, All = 0xff,
}

public readonly record struct DialogueBoxLayout(int X, int Y, int Width, int Height, int Flags, string? Anchor = null, int? OpenFrames = null);

public abstract record EventDialogueCommand : FieldCommand;

public sealed record DialogueOpen(int Box, DialogueBoxLayout Layout, DialogueText? Text, bool Centered,
    int TallestPageLines, int FitWidth, int FitHeight) : EventDialogueCommand
{
    /// <summary>Sizes a box with no authored columns or lines after the host has projected its anchor.</summary>
    public DialogueBoxLayout Fit(DialogueBoxLayout layout) =>
        layout.Width > 10 && layout.Height > 4 ? layout
            : layout with { Width = FitWidth, Height = FitHeight, X = Math.Clamp(layout.X, 4, 316 - FitWidth) };

    public int TopPadding(int height) => Math.Max(2, (height - TallestPageLines * DialogueConversion.LineHeight) / 2);
}
public sealed record DialogueClose(int Box) : EventDialogueCommand;
public sealed record DialogueDuration(int Box, int Frames) : EventDialogueCommand;
public sealed record DialogueChoose(int Mask, int InitialIndex = 0) : EventDialogueCommand;
public sealed record DialogueSkipped(bool StopMusic) : EventDialogueCommand;

public sealed partial class EventInterpreter
{
    private enum DialogueMark { Control, Number, Centre, String }
    private readonly record struct AuthoredControl(DialogueMark Mark, DialogueToken Token, int Slot = 0, bool Hex = false);
    private sealed record DefineDialogueBox(int Box, DialogueBoxLayout Layout) : FieldCommand;
    private sealed record ShowDialogueText(int Box, string Text, AuthoredControl[] Controls, int FitWidth, int FitHeight) : FieldCommand;
    private sealed record DialogueNumber(int Slot, int Flag, int Mode) : FieldCommand;
    private sealed record ButtonWait(EventButtons Mask, int Ticks) : FieldCommand;

    private readonly Dictionary<int, DialogueBoxLayout> _dialogueBoxes = new();
    private readonly int[] _dialogueNumbers = new int[10];
    private PresentationReceipt? _dialogueChoice;
    private EventButtons _pressedButtons;

    public void PressButtons(EventButtons pressed) => _pressedButtons |= pressed;
    public void ClearButtons(EventButtons mask = EventButtons.All) => _pressedButtons &= ~mask;
    public bool IsButtonPressed(EventButtons mask) => (_pressedButtons & mask) != 0;

    public int DialogueBoxY(int box) => _dialogueBoxes.TryGetValue(box, out var layout) ? layout.Y : 0;

    /// <summary>Records the last projected anchor position for later script choices.</summary>
    public void PositionDialogueBox(int box, int x, int y)
    {
        if (_dialogueBoxes.TryGetValue(box, out var layout))
            _dialogueBoxes[box] = layout with { X = x, Y = y };
    }

    /// <summary>Stores the one-based choice only for the current, still pending dialogue receipt.</summary>
    public void CompleteDialogueChoice(PresentationReceipt receipt, int? index)
    {
        if (_dialogueChoice != receipt) return;
        _dialogueChoice = null;
        if (index is int selected) Flags[16] = (selected + 1) & 0xff;
        Complete(receipt);
    }

    private static FieldCommand? BindDialogue(string type, JsonElement args)
    {
        int Int(string key) => args.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
        return type switch
        {
            "text.box" => new DefineDialogueBox(Int("box"), new DialogueBoxLayout(Int("x"), Int("y"), Int("width"), Int("height"),
                Int("flags"), args.TryGetProperty("anchor", out var anchor) ? anchor.GetString() : null,
                args.TryGetProperty("open_frames", out var frames) ? frames.GetInt32() : null)),
            "text.show" => BindDialogueText(Int("box"), args.GetProperty("message")),
            "text.close" => new DialogueClose(Int("box")),
            "text.duration" => new DialogueDuration(Int("box"), Int("frames")),
            "text.integer" => new DialogueNumber(Int("slot"), Int("flag"), Int("mode")),
            "text.choose" => new DialogueChoose(Int("mask")),
            "wait.button" => new ButtonWait((EventButtons)Int("mask"), Int("ticks")),
            "event.skipped" => new DialogueSkipped(args.GetProperty("stop_music").GetBoolean()),
            _ => null,
        };
    }

    private static ShowDialogueText BindDialogueText(int box, JsonElement message)
    {
        string text = message.GetProperty("text").GetString()!;
        var controls = new List<AuthoredControl>();
        if (message.TryGetProperty("tokens", out var tokens))
            foreach (var token in tokens.EnumerateArray())
            {
                int Int(string key) => token.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
                int offset = Int("offset");
                string? name = token.GetProperty("type").GetString();
                switch (name)
                {
                    case "number":
                        controls.Add(new(DialogueMark.Number, new(default, offset), Int("slot"), token.GetProperty("hex").GetBoolean()));
                        break;
                    case "centre":
                        controls.Add(new(DialogueMark.Centre, new(default, offset)));
                        break;
                    case "string":
                        controls.Add(new(DialogueMark.String, new(default, offset)));
                        break;
                    default:
                        controls.Add(new(DialogueMark.Control, DialogueToken.Load(token)));
                        break;
                }
            }

        var lines = text.Split('\n');
        int longest = 1;
        foreach (string line in lines) longest = Math.Max(longest, line.Length);
        return new ShowDialogueText(box, text, controls.ToArray(), Math.Min(304, longest * 12 + 10), lines.Length * DialogueConversion.LineHeight + 4);
    }

    private DialogueOpen ResolveDialogue(ShowDialogueText command)
    {
        var layout = _dialogueBoxes.GetValueOrDefault(command.Box, new DialogueBoxLayout(16, 136, 288, 56, 0));
        if (!command.Awaited && command.Text.Length == 0 && command.Controls.Length == 0)
            return new DialogueOpen(command.Box, layout, null, false, 1, command.FitWidth, command.FitHeight)
            {
                FrameRate = command.FrameRate,
            };

        bool centered = false, systemBox = (layout.Flags & 15) == 4;
        string text = command.Text;
        int shift = 0;
        var controls = new List<DialogueToken>();
        var pageStarts = new List<int> { 0 };
        foreach (var control in command.Controls)
        {
            int offset = control.Token.Offset + shift;
            switch (control.Mark)
            {
                case DialogueMark.Number:
                    int number = _dialogueNumbers[control.Slot];
                    string written = control.Hex ? number.ToString("X") : number.ToString();
                    text = text.Insert(Math.Min(offset, text.Length), written);
                    shift += written.Length;
                    break;
                case DialogueMark.Centre:
                    centered = true;
                    break;
                case DialogueMark.String:
                    // System messages with no substitution table leave string placeholders empty.
                    if (!systemBox) throw new ArgumentException("A dialogue balloon has an unbound string slot.");
                    break;
                case DialogueMark.Control:
                    if (systemBox) break;
                    if (control.Token.Kind == DialogueTokenKind.Page) pageStarts.Add(offset);
                    controls.Add(control.Token with { Offset = offset });
                    break;
            }
        }
        pageStarts.Add(text.Length);
        int tallest = 1;
        for (int page = 0; page + 1 < pageStarts.Count; page++)
        {
            int start = Math.Min(pageStarts[page], text.Length), end = Math.Clamp(pageStarts[page + 1], start, text.Length);
            tallest = Math.Max(tallest, text[start..end].TrimEnd('\n').Split('\n').Length);
        }
        return new DialogueOpen(command.Box, layout, new DialogueText(text, controls.ToArray()), centered, tallest, command.FitWidth, command.FitHeight)
        {
            Awaited = command.Awaited,
            FrameRate = command.FrameRate,
        };
    }

    private void ReadDialogueNumber(DialogueNumber number)
    {
        int low = Flags[number.Flag], high = Flags[number.Flag + 1];
        _dialogueNumbers[number.Slot % 10] = number.Mode switch
        {
            1 => (sbyte)low, 2 => low | high << 8, 3 => (short)(low | high << 8), _ => low,
        };
    }
}
