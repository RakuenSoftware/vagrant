// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Games.Vagrant.Battle;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// Godot renderer for the retail 320x240 field HUD (BATTLE.PRG 0x800CA2EC), backed by the portable
/// <see cref="BattleHudState"/> model.
/// </summary>
public sealed partial class BattleHud : RetailScreen
{
    private static readonly Vector2I[] Blocks = { new(10, 18), new(80, 18), new(10, 22) };
    private static readonly Vector2I[] Labels = { new(10, 10), new(80, 10), new(10, 26) };
    private static readonly int[] LabelWidths = { 16, 18, 26 }, LabelColumns = { 0x90, 0xA0, 0xB4 };
    private static readonly Color[] BarColours = { Color.Color8(0x2D, 0xE0, 0xCF), Color.Color8(0xDC, 0x78, 0x9F), Color.Color8(0x42, 0xCF, 0x34) };
    private static readonly Color Track = Color.Color8(0x00, 0x28, 0x40), Light = Color.Color8(0xFF, 0xF0, 0x9E);

    // The figure's pieces (0x800EBCEC, 0x800EBD14, 0x800EBD3C): standing, then with the weapon drawn.
    private static readonly Vector2I[] PieceAt = { new(8, 8), new(24, 8), new(16, 0), new(16, 8), new(8, 16), new(0, 8), new(24, 8), new(16, 0), new(16, 8), new(8, 16) };
    private static readonly Vector2I[] PieceSize = { new(12, 20), new(12, 18), new(12, 12), new(12, 14), new(28, 24), new(18, 20), new(16, 22), new(12, 12), new(12, 14), new(28, 24) };
    private static readonly Vector2I[] PieceSource = { new(0x10, 0xB8), new(0x20, 0xA0), new(0x00, 0xA0), new(0x00, 0xAC), new(0x2C, 0xA0), new(0x0C, 0xA0), new(0x20, 0xB8), new(0x00, 0xA0), new(0x00, 0xAC), new(0x2C, 0xA0) };
    private static readonly Color[] LimbColours = { Color.Color8(0x58, 0x00, 0x18), Color.Color8(0x70, 0x40, 0x00), Color.Color8(0x78, 0x70, 0x08), Color.Color8(0x20, 0x68, 0x18), Color.Color8(0x18, 0x70, 0x68) };
    private static readonly Vector2[] PointerPoints = { new(-8, -8), new(0, -11), new(7, -8), new(10, 0), new(7, 7), new(0, 10), new(-8, 7), new(-11, 0) };
    private static readonly Color[] GradeColours = { new(0, 1, 1), new(0.25f, 1, 0.75f), new(0.5f, 1, 0.5f), new(0.75f, 1, 0.25f), new(1, 1, 0) };
    private static readonly Rect2[] BalloonCorners = { new(-6, -22, 24, 23), new(-17, -22, 24, 23), new(-10, -29, 30, 30), new(-19, -29, 28, 30), new(-9, -16, 20, 13), new(-10, -16, 20, 13) };
    private static readonly Rect2[] BalloonTexels = { new(64, 16, 24, 23), new(64, 16, 24, 23), new(121, 17, 30, 30), new(121, 17, 30, 30), new(160, 17, 20, 13), new(160, 17, 20, 13) };
    private static readonly Vector2[] MarkOffsets = { new(-2, -16), new(-14, -16), new(0, -21), new(-7, -21) };
    private static readonly Color BarDark = Color.Color8(0x00, 0x04, 0x2C), BarLight = Color.Color8(0x00, 0x3C, 0x66);
    private static readonly Color ChosenLight = Color.Color8(0x18, 0x54, 0x7C), ChosenDark = Color.Color8(0x04, 0x0A, 0x30), Pointer = Color.Color8(0x78, 0x74, 0x7E);
    private static readonly Vector2[] ShortcutAt = { new(96, 109), new(70, 122), new(105, 122), new(80, 136), new(245, 109), new(213, 122), new(256, 122), new(222, 136) };
    private static readonly Vector2[] ShortcutButtons = { new(225, 108), new(216, 117), new(235, 117), new(225, 127) };
    private static readonly Color ShortcutGrey = Color.Color8(0x80, 0x80, 0x80);

    public BattleHudState State { get; } = new();

    private Texture2D? _digits, _labels, _banner, _emotes, _pointer;
    private Runtime.HudLettering? _lettering;
    private int _ticks;
    private Vector3? _aimedAt;
    private Func<Vector3, Vector2?>? _aimProject;
    private List<(Vector3 Head, int Kind, int Side)> _balloons = new();
    private Func<Vector3, Vector2?>? _project;
    private List<(Vector3 At, int Value, int Age)> _numbers = new();
    private Func<Vector3, Vector2?>? _numberProject;

    public int Hp => State.Hp;
    public int MaxHp => State.MaxHp;
    public int Mp => State.Mp;
    public int MaxMp => State.MaxMp;
    public int Risk => State.Risk;

    public Texture2D? ChainCue { get; set; }
    public Texture2D? StatusPage;
    public Texture2D? NoticePage;

    public void Configure(Texture2D? digits, Texture2D? labels, Texture2D? banner, Texture2D? emotes, Runtime.HudLettering? lettering, Texture2D? pointer = null)
    {
        _emotes = emotes;
        _pointer = pointer;
        _digits = digits;
        _labels = labels;
        _banner = banner;
        _lettering = lettering;
    }

    public void Set(int hp, int maxHp, int mp, int maxMp, int risk, bool drawn, IReadOnlyList<(int Hp, int MaxHp)> limbs)
    {
        if (State.SetValues(hp, maxHp, mp, maxMp, risk, drawn, limbs)) QueueRedraw();
    }

    public bool Covered { get => State.Covered; set { State.Covered = value; QueueRedraw(); } }
    public bool FigureHidden { get => State.FigureHidden; set { State.FigureHidden = value; QueueRedraw(); } }
    public bool BannerHidden { get => State.BannerHidden; set { State.BannerHidden = value; QueueRedraw(); } }
    public bool Acting { get => State.Acting; set { if (State.Acting == value) return; State.Acting = value; QueueRedraw(); } }

    public (int Minutes, int Seconds, int Hundredths)? Timer
    {
        get => State.Timer;
        set { if (State.Timer != value) { State.Timer = value; QueueRedraw(); } }
    }

    public void Targets(List<string>? parts, int chosen, List<string>? left = null, int leftChosen = -1)
    {
        State.SetTargets(parts, chosen, left, leftChosen);
        QueueRedraw();
    }

    public void AimedAt(Vector3? point, Func<Vector3, Vector2?>? project)
    {
        _aimedAt = point;
        _aimProject = project;
        QueueRedraw();
    }

    public void Cue(Vector3 head, int frames, Func<Vector3, Vector2?> project)
    {
        if (project(head) is not { } point) return;
        var (scale, origin) = FieldView.Pin(GetViewportRect().Size, 1);
        var rounded = ((point - origin) / scale).Round();
        State.SetCue(rounded.X, rounded.Y, frames);
        QueueRedraw();
    }

    public void Timing(int grade, int word) { State.SetTiming(grade, word); QueueRedraw(); }
    public void Chains(int count) { State.SetChains(count); QueueRedraw(); }
    public void StepLabels() { State.StepLabels(); QueueRedraw(); }

    public void Numbers(List<(Vector3 At, int Value, int Age)> numbers, Func<Vector3, Vector2?> project)
    {
        _numbers = numbers;
        _numberProject = project;
        QueueRedraw();
    }

    public void Balloons(List<(Vector3 Head, int Kind, int Side)> balloons, Func<Vector3, Vector2?> project)
    {
        _balloons = balloons;
        _project = project;
        QueueRedraw();
    }

    public void Shortcuts(string[]? names, bool[] usable, int frames)
    {
        if (State.SetShortcuts(names, usable, frames)) QueueRedraw();
    }

    public void ShowStatuses(uint statuses)
    {
        if (State.SetStatuses(statuses)) QueueRedraw();
    }

    public void AddNotice(Rect2 piece, Rect2 value, bool raised, Color colour) =>
        State.AddNotice(piece.Position.X, piece.Position.Y, piece.Size.X, piece.Size.Y,
            value.Position.X, value.Position.Y, value.Size.X, value.Size.Y,
            raised, colour.R, colour.G, colour.B, colour.A);

    public int NoticesShown => State.NoticesShown;

    public override void _PhysicsProcess(double delta)
    {
        if ((++_ticks & 1) != 0) return;
        if (State.Step30Hz()) QueueRedraw();
    }

    private Vector2 Unit => FieldView.Pin(Size, 0).Unit;

    private void DrawTimingLabels()
    {
        if (_labels == null) return;
        DrawSetTransform(FieldView.Pin(Size, 0).Offset);
        if (State.Timing is { } t)
        {
            string text = BattleHudState.TimingText(t.Grade, t.Word);
            float x = 44 - BattleHudState.TimingSlide(t.Age, 45, true) - _lettering!.Width(text) / 2;
            _lettering!.Draw(this, text, new Vector2(x, 48), Unit, GradeColours[t.Grade]);
        }
        if (State.Chains is { } c)
        {
            string text = BattleHudState.ChainsText(c.Count);
            float x = 44 - BattleHudState.TimingSlide(c.Age, 90, c.Count == 1) - _lettering!.Width(text) / 2;
            _lettering!.Draw(this, text, new Vector2(x, 64), Unit, new Color(1.25f, 0.5f, 0.125f));
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawCue()
    {
        if (ChainCue == null || State.CueDrawPosition() is not var (x, y)) return;
        var (scale, origin) = FieldView.Pin(GetViewportRect().Size, 1);
        DrawSetTransform(origin, 0, scale);
        DrawTextureRect(ChainCue, new Rect2(x - 11, y - 32, 22, 32), false, new Color(240 / 128f, 64 / 128f, 32 / 128f));
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawNumbers()
    {
        if (_digits == null || _numberProject == null || _numbers.Count == 0) return;
        var (scale, origin) = FieldView.Pin(GetViewportRect().Size, 1);
        DrawSetTransform(origin, 0, scale);
        foreach (var (at, value, age) in _numbers)
        {
            if (_numberProject(at) is not { } point) continue;
            var centre = ((point - origin) / scale).Round();
            string text = value.ToString();
            float left = centre.X - (text.Length * 6 + 1) / 2;
            for (int i = 0; i < text.Length; i++)
            {
                int digit = text[i] - '0';
                float drop = BattleHudState.DigitDrop(age, i);
                DrawTextureRectRegion(_digits, new Rect2(new Vector2(left + i * 6, centre.Y - 6 - drop), new Vector2(7, 12)), new Rect2(64 + 8 * digit, 0, 7, 12));
            }
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawBalloons()
    {
        if (_emotes == null || _project == null || _balloons.Count == 0) return;
        var (scale, origin) = FieldView.Pin(GetViewportRect().Size, 1);
        DrawSetTransform(origin, 0, scale);
        foreach (var (head, kind, side) in _balloons)
        {
            if (_project(head) is not { } at) continue;
            var point = ((at - origin) / scale).Round();
            if (kind == 4)
            {
                var (offscreen, px, py, index) = BattleHudState.ClampEdgePointer(point.X, point.Y);
                if (offscreen)
                {
                    point = new Vector2(px, py);
                    if (index >= 0 && _pointer != null)
                    {
                        var size = _pointer.GetSize();
                        Vector2 Uv(float u, float v) => new(u / size.X, v / size.Y);
                        DrawPrimitive(new[] { point + PointerPoints[index], point + PointerPoints[(index + 2) & 7], point + PointerPoints[(index + 4) & 7], point + PointerPoints[(index + 6) & 7] },
                            new[] { Colors.White, Colors.White, Colors.White, Colors.White }, new[] { Uv(48, 48), Uv(64, 48), Uv(64, 64), Uv(48, 64) }, _pointer);
                    }
                    continue;
                }
            }
            if (kind == 7)
            {
                DrawTextureRectRegion(_emotes, new Rect2(point + new Vector2(0, -22), new Vector2(7, 12)), new Rect2(183, 17, 7, 12));
                continue;
            }
            int shape = kind == 4 ? 2 + side : kind == 6 ? 4 + side : side;
            var corners = BalloonCorners[shape];
            var texels = BalloonTexels[shape];
            var target = new Rect2(point + corners.Position, corners.Size);
            if (side == 1) target = new Rect2(target.Position + new Vector2(target.Size.X, 0), new Vector2(-target.Size.X, target.Size.Y));
            DrawTextureRectRegion(_emotes, target, texels);
            if (kind <= 5)
            {
                var mark = MarkOffsets[kind == 4 ? shape : side];
                var region = kind <= 3 ? new Rect2(90, 18, 5, 5) : kind == 4 ? new Rect2(152, 17, 7, 12) : new Rect2(152, 32, 16, 16);
                for (int k = 0; k < (kind <= 3 ? kind : 1); k++)
                {
                    int dx = kind <= 3 ? k * 6 : kind == 5 ? 2 : 0, dy = kind == 5 ? -3 : 0;
                    var (mx, my) = BattleHudState.PackedOffset((int)point.X, (int)point.Y, (int)mark.X, (int)mark.Y, dx, dy);
                    DrawTextureRectRegion(_emotes, new Rect2(new Vector2(mx, my), region.Size), region);
                }
            }
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void Parts()
    {
        var unit = Unit;
        float first = State.PartsFirstRow();
        var parts = State.Parts;
        for (int i = 0; parts != null && i < parts.Count; i++)
        {
            float top = first + 11 * i;
            bool chosen = i == State.Chosen;
            float dx = BattleHudState.RowSlide(i, State.SlideFrames);
            var (left, right) = chosen ? (ChosenLight, ChosenDark) : (BarDark, BarLight);
            var corners = new[] { new Vector2(248 + dx, top) * unit, new Vector2(320 + dx, top) * unit, new Vector2(320 + dx, top + 8) * unit, new Vector2(248 + dx, top + 8) * unit };
            DrawPolygon(corners, new[] { left, right, right, left });
            if (chosen && dx == 0)
            {
                DrawLine(new Vector2(226, top + 4) * unit, new Vector2(248, top + 4) * unit, Pointer, Math.Max(1, unit.Y));
                if (_aimedAt is { } aim && _aimProject?.Invoke(aim) is { } point)
                    DrawLine(new Vector2(226, top + 4) * unit, point - FieldView.Pin(Size, 2).Offset, Pointer, Math.Max(1, unit.Y));
            }
            Letter(parts[i], new Vector2(256 + dx, top - 1));
        }
        var leftParts = State.LeftParts;
        if (leftParts == null || _labels == null) return;
        DrawSetTransform(FieldView.Pin(Size, 0).Offset);
        for (int i = 0; i < leftParts.Count; i++)
        {
            float top = first + 11 * i;
            bool chosen = i == State.LeftChosen;
            float dx = -BattleHudState.RowSlide(i, State.SlideFrames);
            var (outer, inner) = chosen ? (ChosenLight, ChosenDark) : (BarLight, BarDark);
            var corners = new[] { new Vector2(0 + dx, top) * unit, new Vector2(72 + dx, top) * unit, new Vector2(72 + dx, top + 8) * unit, new Vector2(0 + dx, top + 8) * unit };
            DrawPolygon(corners, new[] { outer, inner, inner, outer });
            if (chosen && dx == 0)
            {
                DrawLine(new Vector2(72, top + 4) * unit, new Vector2(94, top + 4) * unit, Pointer, Math.Max(1, unit.Y));
                if (_aimedAt is { } aim && _aimProject?.Invoke(aim) is { } point)
                    DrawLine(new Vector2(94, top + 4) * unit, point - FieldView.Pin(Size, 0).Offset, Pointer, Math.Max(1, unit.Y));
            }
            float width = _lettering!.Width(leftParts[i]);
            _lettering!.Draw(this, leftParts[i], new Vector2(64 - width + dx, top - 1), unit);
        }
    }

    private void DrawShortcuts()
    {
        var shortcuts = State.Shortcuts;
        if (shortcuts == null || _labels == null) return;
        var unit = Unit;
        float slide = State.ShortcutSlide;
        DrawSetTransform(FieldView.Pin(Size, 1).Offset);
        FieldView.Sprite(this, _labels, new Rect2(184, 160, 31, 30), new Vector2(72 - slide, 110), Unit);
        for (int b = 0; b < 4; b++) FieldView.Sprite(this, _labels, new Rect2(16 * b, 128, 16, 16), ShortcutButtons[b] + new Vector2(slide, 0), Unit, MenuList.ButtonTints[b]);
        for (int i = 0; i < 8 && i < shortcuts.Length; i++)
        {
            string name = shortcuts[i];
            if (name.Length == 0) continue;
            float dx = i < 4 ? -slide : slide;
            var tint = i < State.ShortcutUsable.Length && State.ShortcutUsable[i] ? Colors.White : ShortcutGrey;
            var at = ShortcutAt[i] + new Vector2(dx, 0);
            if (i % 4 is 0 or 2)
            {
                DrawRect(new Rect2(new Vector2(at.X - 4, at.Y + 4) * unit, unit * 1.5f), tint);
                _lettering!.Draw(this, name, at, unit, tint);
            }
            else
            {
                float width = _lettering!.Width(name);
                _lettering!.Draw(this, name, new Vector2(at.X - width, at.Y), unit, tint);
                DrawRect(new Rect2(new Vector2(at.X + 2, at.Y + 4) * unit, unit * 1.5f), tint);
            }
        }
    }

    private void DrawStatuses()
    {
        if (StatusPage == null) return;
        var statuses = State.Statuses;
        for (int i = 0; i < statuses.Count; i++)
            FieldView.Sprite(this, StatusPage, new Rect2(BattleHudState.StatusColumns[statuses[i]], 16, 16, 16), new Vector2(169 + 16 * i, 8), Unit);
    }

    private void DrawNotices()
    {
        if (NoticePage == null || _digits == null) return;
        var unit = Unit;
        foreach (var n in State.Notices)
        {
            if (n.Wait >= 0) continue;
            var colour = new Color(n.R, n.G, n.B, n.A);
            float y = 172 - n.Lift, x = 8;
            FieldView.Sprite(this, NoticePage, new Rect2(n.PieceX, n.PieceY, n.PieceW, n.PieceH), new Vector2(x, y), unit, colour);
            x += 2 + n.PieceW;
            FieldView.Sprite(this, NoticePage, new Rect2(n.ValueX, n.ValueY, n.ValueW, n.ValueH), new Vector2(x, y), unit, colour);
            x += 2 + n.ValueW;
            FieldView.Sprite(this, NoticePage, new Rect2(n.Raised ? 128 : 120, 208, 8, 8), new Vector2(x, y - 1), unit, colour);
            x += 2 + 5;
            FieldView.Sprite(this, _digits, new Rect2(6, 0, 6, 10), new Vector2(x, y - 1), unit, colour);
        }
    }

    public override void _Draw()
    {
        DrawBalloons();
        DrawNumbers();
        DrawCue();
        DrawTimingLabels();
        if (State.Timer is { } time && _labels != null)
        {
            DrawSetTransform(FieldView.Pin(Size, 1).Offset);
            Letter($"{time.Minutes:d2}:{time.Seconds:d2}:{time.Hundredths:d2}", new Vector2(128, 200));
        }
        if (_digits == null || _labels == null || State.MaxHp == 0 || State.Acting) return;
        DrawSetTransform(FieldView.Pin(Size, 0).Offset);
        DrawNotices();
        if (State.Risk != 0) Block(2, State.Risk, 100);
        else Letter("RISK  ZERO", new Vector2(12, 22));
        Block(1, State.Mp, State.MaxMp);
        Block(0, State.Hp, State.MaxHp);
        DrawStatuses();
        DrawSetTransform(FieldView.Pin(Size, 2).Offset);
        if (State.Parts != null || State.LeftParts != null) Parts();
        DrawShortcuts();
        DrawSetTransform(FieldView.Pin(Size, 0).Offset);
        for (int i = 4; i >= 0 && State.Parts == null && State.LeftParts == null && !State.FigureHidden; i--)
        {
            int piece = i + (State.Drawn ? 5 : 0);
            var tint = LimbColours[State.Limbs[i]];
            FieldView.Sprite(this, _digits, new Rect2(PieceSource[piece], PieceSize[piece]), new Vector2(8, 184) + PieceAt[piece], Unit, new Color(tint.R * 2, tint.G * 2, tint.B * 2));
        }
        if (State.Slide > 0 && _banner != null && !State.Covered && !State.BannerHidden)
        {
            var (r, g, b) = State.BannerTint();
            DrawSetTransform(FieldView.Pin(Size, 2).Offset);
            FieldView.Sprite(this, _banner, new Rect2(0, 0, 73, 10), new Vector2(236, State.BannerY), Unit, new Color(r, g, b));
        }
        DrawSetTransform(Vector2.Zero);
    }

    private void Block(int i, int value, int most) => Block(this, _labels!, _digits!, i, value, most, Unit);

    public static void Block(CanvasItem canvas, Texture2D labels, Texture2D digits, int i, int value, int most, Vector2 unit, bool known = true)
    {
        canvas.DrawTextureRectRegion(labels, new Rect2((Vector2)Labels[i] * unit, new Vector2(LabelWidths[i], 9) * unit), new Rect2(LabelColumns[i], 0, LabelWidths[i], 9));
        if (!known)
        {
            var at = i == 2 ? new Vector2(Blocks[i].X + 54, Blocks[i].Y + 3) : new Vector2(Blocks[i].X + 56, Blocks[i].Y - 8);
            if (i != 2)
            {
                for (int k = 0; k < 3; k++) { canvas.DrawTextureRectRegion(digits, new Rect2(at * unit, new Vector2(6, 9) * unit), new Rect2(228, 0, 6, 9)); at.X -= 5; }
                canvas.DrawTextureRectRegion(digits, new Rect2((at + new Vector2(0, 2)) * unit, new Vector2(5, 10) * unit), new Rect2(32, 11, 5, 10));
                at.X -= 7;
            }
            at.Y -= 1;
            for (int k = 0; k < 3; k++) { canvas.DrawTextureRectRegion(digits, new Rect2(at * unit, new Vector2(7, 10) * unit), new Rect2(234, 0, 7, 10)); at.X -= 6; }
            Bar(canvas, Blocks[i], 1, 1, BarColours[i], unit);
            return;
        }
        if (i == 2)
        {
            var at = new Vector2(Blocks[i].X + 54, Blocks[i].Y + 3);
            int number = Math.Max(0, value);
            do
            {
                canvas.DrawTextureRectRegion(digits, new Rect2(at * unit, new Vector2(7, 12) * unit), new Rect2(64 + 8 * (number % 10), 0, 7, 12));
                at.X -= 6;
                number /= 10;
            }
            while (number != 0);
            Bar(canvas, Blocks[i], value, most, BarColours[i], unit);
        }
        else Reading(canvas, digits, Blocks[i], value, most, BarColours[i], unit);
    }

    public static void Reading(CanvasItem canvas, Texture2D digits, Vector2I at, int value, int most, Color colour, Vector2 unit)
    {
        void Number(int kind, Vector2 to, int number)
        {
            number = Math.Max(0, number);
            do
            {
                int digit = number % 10;
                FieldView.Sprite(canvas, digits, kind == 0 ? new Rect2(6 * digit, 0, 6, 10) : new Rect2(64 + 8 * digit, 0, 7, 12), to, unit);
                to.X -= 5 + kind;
                number /= 10;
            }
            while (number != 0);
        }
        float x = at.X + 56 - 5 * Math.Max(1, Math.Max(0, most).ToString().Length);
        Number(1, new Vector2(x - 7, at.Y - 10), value);
        FieldView.Sprite(canvas, digits, new Rect2(32, 11, 5, 10), new Vector2(x, at.Y - 8 + 2), unit);
        Number(0, new Vector2(at.X + 56, at.Y - 8), most);
        Bar(canvas, at, value, most, colour, unit);
    }

    private static void Bar(CanvasItem canvas, Vector2I at, int value, int most, Color colour, Vector2 unit)
    {
        canvas.DrawRect(new Rect2(at * unit, new Vector2(66, 5) * unit), Track);
        int length = BattleHudState.BarLength(value, most);
        if (length <= 0) return;
        var left = colour.Lerp(Light, length / 64f);
        var start = new Vector2(at.X + 1, at.Y + 1);
        var corners = new[] { start * unit, (start + new Vector2(length, 0)) * unit, (start + new Vector2(length, 3)) * unit, (start + new Vector2(0, 3)) * unit };
        canvas.DrawPolygon(corners, new[] { left, colour, colour, left });
    }

    public static Color HpColour => BarColours[0];
    public static Color MpColour => BarColours[1];

    private void Letter(string text, Vector2 at) => _lettering!.Draw(this, text, at, Unit);
}
