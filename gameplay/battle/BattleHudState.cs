// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// A queued gear-change notice in the field HUD (BATTLE.PRG popups of kind 7): waits a turn of 21 frames for each
/// earlier notice, then displays for 61 frames in the lower-left corner, lifting older notices 10 rows.
/// </summary>
public sealed class BattleHudNotice
{
    public float PieceX, PieceY, PieceW, PieceH;
    public float ValueX, ValueY, ValueW, ValueH;
    public bool Raised;
    public float R, G, B, A;
    public int Wait, Age, Lift;
}

/// <summary>
/// Engine-agnostic state and layout rules for the retail 320x240 field battle HUD (BATTLE.PRG 0x800CA2EC):
/// HP/MP/RISK bars, limb health states, BATTLE MODE slide/pulse, target part list slides, timing/chain labels,
/// chain cue clamping, damage digit drop, off-screen telegraph edge-pointer octants, status icon ordering,
/// shortcut cluster slide, and gear-change notice queue.
/// </summary>
public sealed class BattleHudState
{
    public static readonly int[] RowSteps = { 0, 1, 2, 4, 8, 16, 32, 56, 80, 104, 128, 152, 176, 200, 224, 248 };
    public static readonly int[] SlideIn = { 64, 16, 4, 1 };
    public static readonly string[] Grades = { "TOO   FAST!", "FAST!", "", "SLOW!", "TOO   SLOW!" };
    public static readonly string[] Praise = { "COOL!", "GOOD!", "EXCELLENT!", "RIGHT   ON!", "PERFECT!", "WELL   TIMED!", "NICE!", "GREAT!" };

    public static readonly IReadOnlyDictionary<int, int> StatusColumns = new Dictionary<int, int>
    {
        [BattleStatus.Degenerate] = 16,
        [BattleStatus.Herakles] = 32,
        [BattleStatus.Psychodrain] = 48,
        [BattleStatus.Enlighten] = 64,
        [BattleStatus.Leadbones] = 80,
        [BattleStatus.Invigorate] = 96,
    };

    public int Hp { get; private set; }
    public int MaxHp { get; private set; }
    public int Mp { get; private set; }
    public int MaxMp { get; private set; }
    public int Risk { get; private set; }
    public bool Drawn { get; private set; }

    private readonly int[] _limbs = { 4, 4, 4, 4, 4 };
    public IReadOnlyList<int> Limbs => _limbs;

    public bool Covered { get; set; }
    public bool FigureHidden { get; set; }
    public bool BannerHidden { get; set; }
    public bool Acting { get; set; }
    public (int Minutes, int Seconds, int Hundredths)? Timer { get; set; }

    public int Slide { get; private set; }
    public int Pulse { get; private set; }
    public int SlideFrames { get; private set; }

    public IReadOnlyList<string>? Parts { get; private set; }
    public int Chosen { get; private set; }
    public IReadOnlyList<string>? LeftParts { get; private set; }
    public int LeftChosen { get; private set; } = -1;

    public (float X, float Y)? CueAt { get; private set; }
    public int CueFrames { get; private set; }
    public (int Grade, int Word, int Age)? Timing { get; private set; }
    public (int Count, int Age)? Chains { get; private set; }

    public string[]? Shortcuts { get; private set; }
    public bool[] ShortcutUsable { get; private set; } = Array.Empty<bool>();
    public int ShortcutFrames { get; private set; }

    private int[] _statuses = Array.Empty<int>();
    public IReadOnlyList<int> Statuses => _statuses;

    private readonly List<BattleHudNotice> _notices = new();
    private int _noticeClock;
    public IReadOnlyList<BattleHudNotice> Notices => _notices;
    public int NoticesShown => _notices.Count(n => n.Wait < 0);

    /// <summary>Retail limb health tier (BATTLE.PRG 0x800C9E5C): 0 (&lt;2 HP), 1 (&lt;25%), 2 (&lt;75%), 3 (&lt;100%), 4 (full).</summary>
    public static int LimbState(int hp, int most) =>
        hp < 2 ? 0 : 4 * hp < most ? 1 : 4 * hp < 3 * most ? 2 : hp < most ? 3 : 4;

    /// <summary>Retail bar fill length in pixels: ceil(value * 64 / most), clamped to [0, 64] (0x800C99DC).</summary>
    public static int BarLength(int value, int most) =>
        most <= 0 || value <= 0 ? 0 : Math.Min(64, (value * 64 + most - 1) / most);

    /// <summary>Updates Ashley's HUD values and limb states; returns true if anything changed.</summary>
    public bool SetValues(int hp, int maxHp, int mp, int maxMp, int risk, bool drawn, IReadOnlyList<(int Hp, int MaxHp)> limbs)
    {
        bool changed = hp != Hp || maxHp != MaxHp || mp != Mp || maxMp != MaxMp || risk != Risk || drawn != Drawn;
        (Hp, MaxHp, Mp, MaxMp, Risk, Drawn) = (hp, maxHp, mp, maxMp, risk, drawn);
        for (int i = 0; i < _limbs.Length && i < limbs.Count; i++)
        {
            int state = LimbState(limbs[i].Hp, limbs[i].MaxHp);
            changed |= state != _limbs[i];
            _limbs[i] = state;
        }
        return changed;
    }

    /// <summary>Sets the right/left target part lists and selected indices; resets slide animation when newly opening.</summary>
    public void SetTargets(IReadOnlyList<string>? parts, int chosen, IReadOnlyList<string>? left = null, int leftChosen = -1)
    {
        if (Parts == null && LeftParts == null) SlideFrames = 0;
        Parts = parts;
        Chosen = chosen;
        LeftParts = left;
        LeftChosen = leftChosen;
    }

    /// <summary>Horizontal slide offset for a target part list row at the current slide frame.</summary>
    public static float RowSlide(int row, int frames) => RowSteps[Math.Clamp(7 + 2 * row - 2 * frames, 0, 15)];

    /// <summary>Top Y coordinate of the first part row, centred on line 122.</summary>
    public float PartsFirstRow() =>
        MathF.Round(122 - 5.5f * Math.Max(Parts?.Count ?? 0, LeftParts?.Count ?? 0));

    /// <summary>Holds the chain cue's first screen position and adds <paramref name="frames"/> to its lifetime.</summary>
    public void SetCue(float x, float y, int frames)
    {
        CueAt ??= (x, y);
        CueFrames += frames;
    }

    /// <summary>Computes the cue's retail draw position, bringing heads above y 40 down and across (0x800970BC).</summary>
    public (float X, float Y)? CueDrawPosition()
    {
        if (CueAt is not var (x, y)) return null;
        if (y < 40)
        {
            float d = 40 - y;
            y = 40 + d;
            x += x + d < 288 ? d : -d;
        }
        return (x, y);
    }

    /// <summary>Records a timing grade (0..4) and praise word index (0..7).</summary>
    public void SetTiming(int grade, int word) => Timing = (grade, word, 0);

    /// <summary>Records the current chain link count.</summary>
    public void SetChains(int count) => Chains = (count, 0);

    /// <summary>Ages timing labels (46 frames), chain counter (91 frames), and chain cue by one frame (0x800941FC).</summary>
    public void StepLabels()
    {
        if (Timing is { } t) Timing = t.Age + 1 >= 46 ? null : (t.Grade, t.Word, t.Age + 1);
        if (Chains is { } c) Chains = c.Age + 1 >= 91 ? null : (c.Count, c.Age + 1);
        if (CueFrames > 0 && --CueFrames == 0) CueAt = null;
    }

    public static float TimingSlide(int age, int end, bool enter) =>
        age < 4 && enter ? SlideIn[age] : age > end - 4 ? SlideIn[Math.Clamp(end - age, 0, 3)] : 0;

    public static string TimingText(int grade, int word) => grade == 2 ? Praise[word] : Grades[grade];

    public static string ChainsText(int count) => count == 1 ? "1 CHAIN" : $"{count} CHAINS";

    /// <summary>Vertical drop offset for damage digit <paramref name="digitIndex"/> at <paramref name="age"/> frames.</summary>
    public static float DigitDrop(int age, int digitIndex) => Math.Clamp(6 - (age - digitIndex * 2), 0, 6);

    /// <summary>
    /// Clamps an off-screen enemy telegraph (kind 4) to the screen margin and returns its edge-pointer octant index
    /// (0..7 clockwise from top, or -1 if on-screen).
    /// </summary>
    public static (bool Offscreen, float X, float Y, int OctantIndex) ClampEdgePointer(float x, float y)
    {
        int flags = 0;
        if (x < 16) { x = 16; flags = 1; }
        if (x > 304) { x = 304; flags |= 2; }
        if (flags != 0) { if (y < 40) { y = 40; flags |= 4; } }
        else if (y < 8) { y = 40; flags = 4; }
        if (y > 208) { y = 208; flags |= 8; }
        if (flags == 0) return (false, x, y, -1);
        int index = flags switch { 4 => 0, 6 => 1, 2 => 2, 10 => 3, 8 => 4, 9 => 5, 1 => 6, 5 => 7, _ => -1 };
        return (true, x, y, index);
    }

    /// <summary>
    /// Retail packed 16-bit screen coordinate addition (0x80095c18), where an X borrow past zero carries into Y.
    /// </summary>
    public static (int X, int Y) PackedOffset(int baseX, int baseY, int markX, int markY, int dx, int dy)
    {
        int word = unchecked((baseY << 16 | baseX & 0xFFFF)
            + (markY << 16 | markX & 0xFFFF)
            + (dy << 16 | dx & 0xFFFF));
        return ((short)word, (short)(word >> 16));
    }

    /// <summary>Updates the shortcut menu state; returns true if anything changed.</summary>
    public bool SetShortcuts(string[]? names, bool[] usable, int frames)
    {
        if (names == null && Shortcuts == null) return false;
        (Shortcuts, ShortcutUsable, ShortcutFrames) = (names, usable, frames);
        return true;
    }

    public float ShortcutSlide => RowSteps[Math.Clamp(11 - ShortcutFrames, 0, 15)];

    /// <summary>Updates active HUD status icons from a combatant's status bitfield; returns true if changed.</summary>
    public bool SetStatuses(uint statuses)
    {
        var shown = new List<int>();
        foreach (int status in StatusColumns.Keys)
            if ((statuses >> BattleStatus.Bit(status) & 1) != 0)
                shown.Add(status);
        shown.Sort();
        if (shown.SequenceEqual(_statuses)) return false;
        _statuses = shown.ToArray();
        return true;
    }

    /// <summary>Queues a gear-change notice with wait equal to the current queue length.</summary>
    public void AddNotice(
        float pieceX, float pieceY, float pieceW, float pieceH,
        float valueX, float valueY, float valueW, float valueH,
        bool raised, float r, float g, float b, float a = 1f)
    {
        _notices.Add(new BattleHudNotice
        {
            PieceX = pieceX, PieceY = pieceY, PieceW = pieceW, PieceH = pieceH,
            ValueX = valueX, ValueY = valueY, ValueW = valueW, ValueH = valueH,
            Raised = raised, R = r, G = g, B = b, A = a,
            Wait = _notices.Count,
        });
    }

    /// <summary>Advances the gear-change notice queue by one 30 Hz frame; returns true if notices are active.</summary>
    public bool StepNotices()
    {
        if (_notices.Count == 0) return false;
        if (++_noticeClock >= 21)
        {
            _noticeClock = 0;
            for (int i = 0; i < _notices.Count; i++)
            {
                if (_notices[i].Wait < 0 || --_notices[i].Wait != -1) continue;
                for (int older = 0; older < i; older++) _notices[older].Lift += 10;
            }
        }
        for (int i = _notices.Count - 1; i >= 0; i--)
            if (_notices[i].Wait < 0 && ++_notices[i].Age >= 61) _notices.RemoveAt(i);
        return true;
    }

    /// <summary>Advances all 30 Hz HUD animations (notices, part list slide, BATTLE MODE slide/pulse); returns true if redraw needed.</summary>
    public bool Step30Hz()
    {
        bool redraw = StepNotices();
        if ((Parts != null || LeftParts != null) && SlideFrames < 16)
        {
            SlideFrames++;
            redraw = true;
        }
        int prevSlide = Slide;
        if (Drawn && Slide < 4) { Slide++; Pulse = 0; }
        else if (!Drawn && Slide > 0) Slide--;
        else if (Slide > 0) Pulse += 128;
        if (Slide > 0 || prevSlide != Slide) redraw = true;
        return redraw;
    }

    /// <summary>Vertical Y position of the BATTLE MODE banner on the 320x240 screen.</summary>
    public float BannerY => Slide * 3 - 4;

    /// <summary>BATTLE MODE banner RGB tint (half-grey plus pulsing red over half a turn, 0x800CA388).</summary>
    public (float R, float G, float B) BannerTint()
    {
        int word = 0x404040 + (int)(MathF.Sin((Pulse & 2047) * (MathF.PI * 2f) / 4096f) * 4096f) / 32;
        return ((word & 255) / 128f, ((word >> 8) & 255) / 128f, ((word >> 16) & 255) / 128f);
    }
}
