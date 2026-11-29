// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.Vagrant.Field;

public enum MemoryCardMotion { Off, Still, AlongX, Up, FromLeft }

public enum MemoryCardStage { Opening, Slots, Checking, Files, NoData, Back, Overwrite, Saving, Saved, Leaving, Fading }

public sealed class MemoryCardElement
{
    public MemoryCardMotion Motion = MemoryCardMotion.Still;
    public int X, Y, Width, Height = 12, Target, Inner, Outer, File = -1;
    public string Text = "";
    public bool Selected;
}

/// <summary>
/// Portable 30 Hz state machine and slide-stop animation for Vagrant Story's memory card SAVE/LOAD screens
/// (MENU7 / TITLE.PRG / container / game-over).
/// </summary>
public sealed class MemoryCardState
{
    /// <summary>The slide's steps toward the target, nearest first.</summary>
    public static readonly int[] Stops = { 0, 1, 2, 4, 8, 16, 32, 56, 80, 104, 128, 152, 176, 200, 224, 248 };

    /// <summary>How long the card is checked and the file written/loaded, in 30 Hz frames.</summary>
    public const int CheckFrames = 60, SaveFrames = 180, LoadFrames = 120;

    /// <summary>How long the memory cards are searched for this game's data ("Accessing MEMORY CARDs...").</summary>
    public const int AccessFrames = 246;

    // Retail resident menu sound ids (FieldView.MenuSelect / MenuLeave / MenuChange / MenuInvalid / MenuFileDone).
    public const int SoundSelect = 1, SoundLeave = 2, SoundChange = 3, SoundInvalid = 4, SoundFileDone = 7;

    private readonly MemoryCardElement?[] _elements = new MemoryCardElement?[10];
    private readonly int?[] _fileGenerations = new int?[5];

    public bool Open { get; private set; }
    public MemoryCardStage Stage { get; private set; }
    public int Card { get; private set; } = 1;
    public int Slot { get; private set; }
    public int Page { get; private set; }
    public int Frames { get; private set; }
    public int StageFrames { get; private set; }
    public int Confirm { get; private set; } = 1;
    public int Location { get; private set; }
    public int Result { get; private set; }
    public string Message { get; private set; } = "";
    public bool Saving { get; private set; } = true;
    public float FadeAlpha { get; private set; }
    public int ChosenFileIndex => Page + Slot;

    /// <summary>The 10 UI elements (0 header, 1-2 card slots, 3-4 YES/NO, 5-9 file rows).</summary>
    public MemoryCardElement?[] Elements => _elements;

    /// <summary>The screens' stage and whether everything has come to rest, for contracts.</summary>
    public string Showing => Open ? Stage + (Settled() ? "" : "*") : "";

    private bool _dismissed, _access, _fadeOut;

    /// <summary>Starts saving for <paramref name="location"/>; with <paramref name="access"/>, searches cards first.</summary>
    public void OpenSave(int location, bool access, Func<int, string> text)
    {
        Location = location;
        Begin(saving: true, access: access, fadeOut: false, text);
    }

    /// <summary>Starts loading; with <paramref name="fadeOut"/>, fades to black when leaving.</summary>
    public void OpenLoad(bool fadeOut, Func<int, string> text) =>
        Begin(saving: false, access: false, fadeOut: fadeOut, text);

    private void Begin(bool saving, bool access, bool fadeOut, Func<int, string> text)
    {
        Saving = saving;
        _access = access;
        _fadeOut = fadeOut;
        Array.Clear(_elements);
        Array.Clear(_fileGenerations);
        Slot = 0;
        Confirm = 1;
        Message = "";
        Frames = 0;
        Result = 0;
        FadeAlpha = 0f;
        var header = Add(0, 320, 34, 140, text(saving ? 0 : 2));
        header.Motion = MemoryCardMotion.AlongX;
        header.Target = 180;
        header.Inner = 8;
        header.Selected = true;
        Enter(MemoryCardStage.Opening);
        Open = true;
    }

    private MemoryCardElement Add(int id, int x, int y, int width, string label) =>
        _elements[id] = new MemoryCardElement { X = x, Y = y, Width = width, Text = label };

    private void Enter(MemoryCardStage stage)
    {
        Stage = stage;
        StageFrames = 0;
    }

    /// <summary>Whether every element has come to rest.</summary>
    public bool Settled() =>
        Array.TrueForAll(_elements, e => e == null || e.Motion is MemoryCardMotion.Still or MemoryCardMotion.Off);

    private void Slide(int id, int target)
    {
        if (_elements[id] is not { } element) return;
        element.Motion = MemoryCardMotion.AlongX;
        element.Target = target;
    }

    private void BackToSlots(Action<int>? sound)
    {
        sound?.Invoke(SoundLeave);
        Slide(1, 320);
        Slide(2, 320);
        Slot = Card - 1;
        Message = "";
        Enter(MemoryCardStage.Back);
    }

    private void BeginSaving(Func<int, string> text)
    {
        Message = text(14);
        _dismissed = false;
        Enter(MemoryCardStage.Saving);
    }

    /// <summary>
    /// Steps one 30 Hz frame. Returns 0 while open, 1 once saved or loaded and closed, -1 when left without.
    /// </summary>
    /// <param name="readCardSlot">Returns the save generation for (card 1..2, slot 1..5), or null when empty.</param>
    /// <param name="writeCardSlot">Writes the save to (card 1..2, slot 1..5, location) and returns true on success.</param>
    /// <param name="onLoaded">Called when a load completes with the chosen (card 1..2, fileIndex 0..4).</param>
    public int Step(
        Func<string, bool> pressed,
        Func<int, string> text,
        Action<int>? sound,
        Func<int, int, int?> readCardSlot,
        Func<int, int, int, bool>? writeCardSlot,
        Action<int, int>? onLoaded = null)
    {
        if (!Open) return Result;
        Frames++;
        StageFrames++;
        int step = (pressed("ps_down") ? 1 : 0) - (pressed("ps_up") ? 1 : 0);
        switch (Stage)
        {
            case MemoryCardStage.Opening:
                if (!Settled()) break;
                if (_access)
                {
                    if (Message.Length == 0) { Message = text(22); StageFrames = 0; }
                    if (StageFrames < AccessFrames) break;
                    _access = false;
                    Message = "";
                }
                if (_elements[1] == null)
                {
                    var slot1 = Add(1, 320, 50, 126, text(4));
                    slot1.Motion = MemoryCardMotion.AlongX;
                    slot1.Target = 194;
                    var slot2 = Add(2, 320, 66, 126, text(5));
                    slot2.Motion = MemoryCardMotion.AlongX;
                    slot2.Target = 194;
                    break;
                }
                Message = text(6);
                Enter(MemoryCardStage.Slots);
                break;

            case MemoryCardStage.Slots:
                _elements[1 + Slot]!.Selected = true;
                _elements[2 - Slot]!.Selected = false;
                if (pressed("ps_cross"))
                {
                    sound?.Invoke(SoundLeave);
                    for (int i = 0; i < 3; i++) Slide(i, 320);
                    Message = "";
                    Enter(MemoryCardStage.Leaving);
                    Result = -1;
                    _dismissed = false;
                }
                else if (pressed("ps_circle"))
                {
                    sound?.Invoke(SoundSelect);
                    Card = 1 + Slot;
                    Message = text(7);
                    Slide(1 + Slot, 180);
                    _elements[1 + Slot]!.Inner = 1;
                    Slide(2 - Slot, 320);
                    Enter(MemoryCardStage.Checking);
                }
                else if (step != 0)
                {
                    Slot = 1 - Slot;
                    sound?.Invoke(SoundChange);
                }
                break;

            case MemoryCardStage.Checking:
                if (!Settled()) break;
                if (Card == 2 && _elements[2]!.Y > 50)
                {
                    _elements[2]!.Motion = MemoryCardMotion.Up;
                    _elements[2]!.Target = 50;
                    break;
                }
                if (StageFrames < CheckFrames) break;
                for (int i = 0; i < 5; i++)
                {
                    _fileGenerations[i] = readCardSlot(Card, i + 1);
                    var file = Add(5 + i, 64, 72 + 40 * i, 256, "");
                    file.File = i;
                    file.Height = 32;
                }
                Page = 0;
                Slot = 0;
                if (!Saving)
                {
                    int newest = -1;
                    for (int i = 0; i < 5; i++)
                        if (_fileGenerations[i] is int gen && (newest < 0 || gen > _fileGenerations[newest]!.Value)) newest = i;
                    if (newest < 0)
                    {
                        for (int i = 5; i < 10; i++) _elements[i] = null;
                        Message = text(9);
                        Enter(MemoryCardStage.NoData);
                        break;
                    }
                    (Page, Slot) = newest == 4 ? (2, 2) : newest == 0 ? (0, 0) : (newest - 1, 1);
                }
                for (int i = 0; i < 5; i++) _elements[5 + i]!.Y = 72 + 40 * (i - Page);
                Message = text(12);
                Enter(MemoryCardStage.Files);
                break;

            case MemoryCardStage.NoData:
                if (!(pressed("ps_circle") || pressed("ps_cross") || pressed("ps_triangle") || pressed("ps_square"))) break;
                BackToSlots(sound);
                break;

            case MemoryCardStage.Files:
            {
                int chosen = Page + Slot;
                if (pressed("ps_cross"))
                {
                    for (int i = 5; i < 10; i++) _elements[i] = null;
                    BackToSlots(sound);
                    break;
                }
                if (pressed("ps_circle") && !Saving)
                {
                    if (_fileGenerations[chosen].HasValue)
                    {
                        sound?.Invoke(SoundSelect);
                        Message = text(15);
                        Enter(MemoryCardStage.Saving);
                    }
                    else sound?.Invoke(SoundInvalid);
                    break;
                }
                if (pressed("ps_circle"))
                {
                    sound?.Invoke(SoundSelect);
                    _elements[5 + chosen]!.Selected = true;
                    if (!_fileGenerations[chosen].HasValue) BeginSaving(text);
                    else
                    {
                        Confirm = 1;
                        Add(3, -126, 18, 126, text(36)).Motion = MemoryCardMotion.FromLeft;
                        Add(4, -126, 34, 126, text(37)).Motion = MemoryCardMotion.FromLeft;
                        Message = text(33);
                        Enter(MemoryCardStage.Overwrite);
                    }
                    break;
                }
                if (step < 0) { if (Slot == 0) { if (Page > 0) Page--; } else Slot--; }
                if (step > 0) { if (Slot == 2) { if (Page < 2) Page++; } else Slot++; }
                if (Page + Slot != chosen) sound?.Invoke(SoundChange);
                for (int i = 0; i < 5; i++)
                {
                    _elements[5 + i]!.Y = 72 + 40 * (i - Page);
                    _elements[5 + i]!.Selected = i == Page + Slot;
                }
                break;
            }

            case MemoryCardStage.Overwrite:
                if (!Settled()) break;
                _elements[3]!.Selected = Confirm == 0;
                _elements[4]!.Selected = Confirm == 1;
                if (pressed("ps_circle") || pressed("ps_cross"))
                {
                    bool yes = pressed("ps_circle") && Confirm == 0;
                    sound?.Invoke(yes ? SoundSelect : SoundLeave);
                    Slide(3, -126);
                    Slide(4, -126);
                    _elements[3]!.Motion = _elements[4]!.Motion = MemoryCardMotion.FromLeft;
                    if (yes) BeginSaving(text);
                    else { Message = text(12); Enter(MemoryCardStage.Files); }
                }
                else if (step != 0)
                {
                    Confirm = 1 - Confirm;
                    sound?.Invoke(SoundChange);
                }
                break;

            case MemoryCardStage.Saving when !Saving:
                if (StageFrames == LoadFrames)
                {
                    onLoaded?.Invoke(Card, Page + Slot);
                    Message = text(17);
                    Result = 1;
                    _dismissed = false;
                    Enter(MemoryCardStage.Saved);
                }
                break;

            case MemoryCardStage.Saving:
                if (StageFrames == SaveFrames && writeCardSlot != null)
                {
                    int chosen = Page + Slot;
                    bool saved = writeCardSlot(Card, chosen + 1, Location);
                    if (saved) _fileGenerations[chosen] = readCardSlot(Card, chosen + 1);
                    Message = text(saved ? 16 : 10);
                    Result = saved ? 1 : -1;
                    sound?.Invoke(saved ? SoundFileDone : SoundInvalid);
                    Enter(MemoryCardStage.Saved);
                }
                break;

            case MemoryCardStage.Saved:
                if (pressed("ps_circle") || pressed("ps_cross") || pressed("ps_triangle") || pressed("ps_square")) _dismissed = true;
                if (StageFrames > 16 && (_dismissed || StageFrames >= 150))
                {
                    if (!Saving && Result > 0) { Enter(MemoryCardStage.Fading); break; }
                    Open = false;
                    return Result;
                }
                break;

            case MemoryCardStage.Fading:
                FadeAlpha = MathF.Min(1f, StageFrames * 8f / 255f);
                if (StageFrames > 30) { Open = false; return Result; }
                break;

            case MemoryCardStage.Back:
                if (!Settled()) break;
                _elements[1] = _elements[2] = null;
                Enter(MemoryCardStage.Opening);
                break;

            case MemoryCardStage.Leaving:
                if (!Settled()) break;
                if (_fadeOut) { Enter(MemoryCardStage.Fading); break; }
                Open = false;
                return Result;
        }
        Animate();
        return 0;
    }

    private void Animate()
    {
        foreach (var e in _elements)
        {
            if (e == null) continue;
            e.Outer = e.Selected ? 8 : Math.Max(0, e.Outer - 1);
            if (!Saving && e.File >= 0 && !_fileGenerations[e.File].HasValue) e.Outer = 0;
            if ((e.Inner & 7) != 0) e.Inner++;
            switch (e.Motion)
            {
                case MemoryCardMotion.AlongX when e.X < e.Target:
                    e.X = Math.Min(e.Target, e.X + 32);
                    if (e.X == e.Target) e.Motion = MemoryCardMotion.Still;
                    break;
                case MemoryCardMotion.AlongX:
                {
                    int j = 1;
                    while (j < Stops.Length && e.Target + Stops[j] < e.X) j++;
                    e.X = e.Target + Stops[j - 1];
                    e.Width = Math.Max(e.Width, 320 - e.X);
                    if (e.X == e.Target) e.Motion = MemoryCardMotion.Still;
                    break;
                }
                case MemoryCardMotion.Up:
                {
                    int j = 1;
                    while (j < Stops.Length && e.Target + Stops[j] < e.Y) j++;
                    e.Y = e.Target + Stops[j - 1];
                    if (e.Y == e.Target) e.Motion = MemoryCardMotion.Still;
                    break;
                }
                case MemoryCardMotion.FromLeft when e.X < e.Target:
                {
                    int j = 1;
                    while (j < Stops.Length && e.X < -Stops[j]) j++;
                    e.X = -Stops[j - 1];
                    if (e.X == 0) e.Motion = MemoryCardMotion.Still;
                    break;
                }
                case MemoryCardMotion.FromLeft:
                    e.X = Math.Max(e.Target, e.X - 32);
                    if (e.X == e.Target) e.Motion = MemoryCardMotion.Still;
                    break;
            }
        }
    }
}
