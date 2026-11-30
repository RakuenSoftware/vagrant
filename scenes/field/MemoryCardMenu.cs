// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using GDictionary = Godot.Collections.Dictionary;
using Wol.Games.Vagrant.Field;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// Godot renderer for the memory card SAVE/LOAD screens, driven by <see cref="MemoryCardState"/> in
/// <c>Vagrant.Gameplay</c>.
/// </summary>
public sealed partial class MemoryCardMenu : RetailScreen
{
    // Bar colours: a slot's or file's (blue) and a header's (teal), each a bright and a dark end.
    private static readonly Color BlueBright = Color.Color8(0, 65, 107), BlueDark = Color.Color8(0, 5, 51);
    private static readonly Color TealBright = Color.Color8(25, 130, 108), TealDark = Color.Color8(1, 40, 38);
    private static readonly Color Dim = Color.Color8(80, 110, 170);

    public const int AccessFrames = MemoryCardState.AccessFrames;

    private readonly MemoryCardState _state = new();
    private FieldView? _view;
    public Action<int>? Sound;
    private ColorRect _shade = null!;
    private Control _glow = null!;
    private Texture2D? _pictures, _digits, _words, _labels, _cursor, _backdrop;
    private Font? _font;
    private Godot.Collections.Array _strings = new();

    /// <summary>The save the screens loaded, once they return 1 from loading.</summary>
    public GDictionary? Loaded { get; private set; }
    /// <summary>A cleared record supplied by the ending, saved through the same card screens.</summary>
    public GDictionary? SaveData;
    private readonly GDictionary?[] _files = new GDictionary?[5];

    public void Configure(Wol.Games.Vagrant.Runtime.RetailContent content, FieldView? view)
    {
        _view = view;
        if (view != null) Sound = view.MenuSound;
        Texture2D? Page(string name)
        {
            try { return content.ScreenTexture(name); }
            catch (System.IO.IOException) { return null; }
        }
        if (content.Has("memory_card")) _strings = content.Data("memory_card")["strings"].AsGodotArray();
        _pictures = Page("memory_card_pictures");
        _digits = Page("hud_digits");
        _words = Page("hud_page_848");
        _labels = Page("hud_labels");
        _cursor = Page("hud_cursor");
        if (view == null) _backdrop = Page("item_menu_backdrop");
        _font = content.Has("system_font") ? content.BitmapFont("system_font") : null;
        _glow = new Control { Name = "Glow", MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1, Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add } };
        _glow.Draw += DrawGlow;
        AddChild(_glow);
        _shade = new ColorRect { Name = "Shade", Color = new Color(0, 0, 0, 0), MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1 };
        AddChild(_shade);
        Visible = false;
    }

    public bool Open => Visible;
    public string Showing => Visible ? _state.Showing : "";

    private string Text(int index) => SystemBox.Entry(_strings, index);

    public void OpenSave(int location, bool access = false)
    {
        Array.Clear(_files);
        _shade.Color = new Color(0, 0, 0, 0);
        _state.OpenSave(location, access, Text);
        Visible = true;
        QueueRedraw();
    }

    public void OpenLoad(bool fadeOut)
    {
        Loaded = null;
        Array.Clear(_files);
        _shade.Color = new Color(0, 0, 0, 0);
        _state.OpenLoad(fadeOut, Text);
        Visible = true;
        QueueRedraw();
    }

    public int Step(Func<string, bool> pressed)
    {
        if (!Visible) return _state.Result;
        int result = _state.Step(
            pressed,
            Text,
            Sound,
            readCardSlot: (card, slot) =>
            {
                var file = FieldView.ReadCardFile(card, slot);
                _files[slot - 1] = file;
                return file?.GetValueOrDefault("generation", 0).AsInt32();
            },
            writeCardSlot: _view != null || SaveData != null
                ? (card, slot, location) =>
                    (_view != null ? _view.SaveGame(card, slot, location) : FieldView.WriteCardFile(card, slot, location, SaveData!)) == Error.Ok
                : null,
            onLoaded: (_, fileIndex) => Loaded = _files[fileIndex]);
        _shade.Color = new Color(0, 0, 0, _state.FadeAlpha);
        if (!_state.Open)
        {
            Visible = false;
            return result;
        }
        QueueRedraw();
        return 0;
    }

    private static Color BarColour(int outer, int inner)
    {
        var bright = BlueBright.Lerp(TealBright, inner / 8f);
        var dark = BlueDark.Lerp(TealDark, inner / 8f);
        return bright.Lerp(dark, outer / 8f);
    }

    private void Side(CanvasItem item, int side)
    {
        var (unit, offset) = FieldView.Pin(Size, side);
        item.DrawSetTransform(offset, 0, unit);
    }

    private void Print(string text, float x, float y, Color? colour = null)
    {
        if (_font == null || text.Length == 0) return;
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++) DrawString(_font, new Vector2(x, y + 12 + 13 * i), lines[i], HorizontalAlignment.Left, -1, 12, colour ?? Colors.White);
    }

    private void Digits(int value, int places, float x, float y)
    {
        for (int divisor = (int)Math.Pow(10, places - 1); divisor > 0; divisor /= 10, x += 5)
            FieldView.Sprite(this, _digits, new Rect2(value / divisor % 10 * 6, 0, 6, 10), new Vector2(x, y), Vector2.One);
    }

    public override void _Draw()
    {
        if (!Visible) return;
        _glow.QueueRedraw();
        if (_backdrop != null)
        {
            var (scale, centre) = FieldView.Pin(Size, 1);
            DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black);
            DrawSetTransform(centre, 0, scale);
            DrawTextureRectRegion(_backdrop, new Rect2(64, 0, 192, 240), new Rect2(0, 0, 192, 240));
        }
        var elements = _state.Elements;
        for (int id = 0; id < elements.Length; id++)
        {
            if (elements[id] is not { } e || e.Motion == MemoryCardMotion.Off) continue;
            if (e.File >= 0 && (e.Y < 72 || e.Y > 152)) continue;
            Side(this, e.File >= 0 ? 1 : id is 3 or 4 ? 0 : 2);
            FieldView.Band(this, new Vector2(e.X + 2, e.Y + 2), new Vector2(e.X + 2 + e.Width, e.Y + 2 + e.Height), new Color(0, 0, 0, 0.5f), new Color(0, 0, 0, 0.5f), Vector2.One);
            FieldView.Band(this, new Vector2(e.X, e.Y), new Vector2(e.X + e.Width, e.Y + e.Height), BarColour(8 - e.Outer, e.Inner), BarColour(e.Outer, e.Inner), Vector2.One);
            Print(e.Text, e.X + 6, e.Y);
            if (e.File >= 0) DrawFile(e);
        }

        var (unit, middle) = FieldView.Pin(Size, 1);
        DrawSetTransform(new Vector2(0, middle.Y), 0, new Vector2(Size.X / 320, unit.Y));
        for (int i = 1; i < 4; i++) DrawRect(new Rect2(0, 187 - i, 320, 1), new Color(0, 0, 0, 1 - i * 0.25f));
        DrawRect(new Rect2(0, 187, 320, 60), Colors.Black);
        Side(this, 0);
        FieldView.Sprite(this, _labels, new Rect2(64, 145, 33, 7), new Vector2(10, 181), Vector2.One);
        if (CursorAt() is { } at)
        {
            int pulse = _state.Frames & 15;
            float bright = 1 + (pulse switch { 0 => 0, 1 => 56, 2 => 112, _ => 128 - 8 * pulse }) / 128f;
            Side(this, _state.Stage == MemoryCardStage.Overwrite ? 0 : _state.Stage == MemoryCardStage.Slots ? 2 : 1);
            FieldView.Sprite(this, _cursor, new Rect2(32, 48, 16, 16), at, Vector2.One, new Color(bright, bright, bright));
        }
        Side(this, 0);
        Print(_state.Message, 16, 192);
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawGlow()
    {
        int chosen = _state.ChosenFileIndex;
        if (!Visible || chosen > 4 || _state.Elements[5 + chosen] is not { } e) return;
        float y = e.Y;
        if (y < 72 || y > 152) return;
        Side(_glow, 1);
        if (_state.Stage == MemoryCardStage.Saving)
        {
            float front = 64 + (320 + 16 - 64) * _state.StageFrames / (float)(_state.Saving ? MemoryCardState.SaveFrames : MemoryCardState.LoadFrames);
            var pink = _state.Saving ? Color.Color8(255, 0, 127) : Color.Color8(224, 255, 0);
            FieldView.Band(_glow, new Vector2(Math.Max(64, front - 48), y), new Vector2(front, y + 32), Colors.Black, pink, Vector2.One);
            FieldView.Band(_glow, new Vector2(front, y), new Vector2(front + 16, y + 32), pink, Colors.Black, Vector2.One);
        }
        else if (_state.Stage == MemoryCardStage.Saved && _state.StageFrames <= 16 && _state.Result > 0)
        {
            int k = _state.StageFrames - 1;
            int c = k switch { 0 => 56, 1 => 112, _ => Math.Max(0, 120 - 8 * k) };
            var flash = _state.Saving ? Color.Color8((byte)c, 0, (byte)(c / 2)) : Color.Color8((byte)(c - c / 8), (byte)c, 0);
            FieldView.Band(_glow, new Vector2(64, y - 8), new Vector2(320, y), Colors.Black, flash, Vector2.One, true);
            FieldView.Band(_glow, new Vector2(64, y), new Vector2(320, y + 32), flash, flash, Vector2.One, true);
            if (y + 32 < 184) FieldView.Band(_glow, new Vector2(64, y + 32), new Vector2(320, Math.Min(184, y + 40)), flash, flash.Lerp(Colors.Black, Math.Min(8, 184 - y - 32) / 8f), Vector2.One, true);
        }
        _glow.DrawSetTransform(Vector2.Zero);
    }

    private Vector2? CursorAt() => _state.Stage switch
    {
        MemoryCardStage.Slots => new Vector2(180, (_state.Slot + 2) * 16 + 10),
        MemoryCardStage.Files => new Vector2(24, _state.Slot * 40 + 62),
        MemoryCardStage.Overwrite when _state.Settled() => new Vector2(0, _state.Confirm * 16 + 10),
        _ => null,
    };

    private void DrawFile(MemoryCardElement e)
    {
        var save = _files[e.File];
        float x = e.X, y = e.Y;
        int location = save == null ? _state.Saving ? -1 : -5 : save.GetValueOrDefault("location", 0).AsInt32() - 1;
        if (location >= 48) location = -3;
        var cell = location < 0 ? new Vector2(0, (~location) * 32) : new Vector2(64 * (1 + (location >> 3 & 1) + 2 * (location >> 4 & 3)), (location & 7) * 32);
        float shade = (128 - (8 - e.Outer) * 8) / 128f;
        FieldView.Sprite(this, _pictures, new Rect2(cell, new Vector2(64, 32)), new Vector2(x - 64, y), Vector2.One, new Color(shade, shade, shade));
        FieldView.Sprite(this, _digits, new Rect2(242, 0, 13, 8), new Vector2(x - 22, y), Vector2.One);
        Digits(e.File + 1, 2, x - 9, y);
        if (save == null) Print(Text(_state.Saving ? 20 : 19), x + 6, y + 10, _state.Saving ? null : Dim);
        else
        {
            Print(Text(save.GetValueOrDefault("location", 0).AsInt32() + 41), x + 6, y + 4);
            float line = y + 4;
            FieldView.Sprite(this, _words, new Rect2(224, 120, 17, 8), new Vector2(172, line), Vector2.One);
            FieldView.Sprite(this, _digits, new Rect2(248, 8, 3, 8), new Vector2(189, line), Vector2.One);
            int map = save.GetValueOrDefault("map_percent", 0).AsInt32();
            Digits(map, map == 100 ? 3 : 2, 192, line);
            FieldView.Sprite(this, _labels, new Rect2(170, 76, 10, 10), new Vector2(map == 100 ? 207 : 202, line - 1), Vector2.One);
            FieldView.Sprite(this, _words, new Rect2(128, 56, 22, 8), new Vector2(217, line), Vector2.One);
            FieldView.Sprite(this, _digits, new Rect2(248, 8, 3, 8), new Vector2(239, line), Vector2.One);
            Digits(save.GetValueOrDefault("save_count", 0).AsInt32(), 4, 242, line);
            FieldView.Sprite(this, _words, new Rect2(224, 112, 26, 8), new Vector2(267, line), Vector2.One);
            FieldView.Sprite(this, _digits, new Rect2(248, 8, 3, 8), new Vector2(293, line), Vector2.One);
            Digits(save.GetValueOrDefault("clear_count", 0).AsInt32(), 2, 296, line);
            line += 13;
            long seconds = save.GetValueOrDefault("frames", 0).AsInt64() / 60;
            int hours = (int)Math.Min(100, seconds / 3600);
            FieldView.Sprite(this, _words, new Rect2(104, 56, 19, 8), new Vector2(240, line), Vector2.One);
            Digits(hours, hours == 100 ? 3 : 2, hours == 100 ? 263 : 268, line);
            FieldView.Sprite(this, _digits, new Rect2(248, 8, 3, 8), new Vector2(279, line), Vector2.One);
            Digits((int)(seconds / 60 % 60), 2, 282, line);
            FieldView.Sprite(this, _digits, new Rect2(248, 8, 3, 8), new Vector2(293, line), Vector2.One);
            Digits((int)(seconds % 60), 2, 296, line);
            Gauge(88, line, 0, save.GetValueOrDefault("hp", 0).AsInt32(), save.GetValueOrDefault("max_hp", 0).AsInt32());
            Gauge(158, line, 1, save.GetValueOrDefault("mp", 0).AsInt32(), save.GetValueOrDefault("max_mp", 0).AsInt32());
        }
    }

    private void Gauge(float x, float y, int stat, int value, int maximum)
    {
        int fill = maximum > 0 ? (value * 64 + maximum - 1) / maximum : 0;
        var colour = stat == 0 ? Color.Color8(45, 224, 207) : Color.Color8(220, 120, 159);
        var near = colour.Lerp(Color.Color8(255, 240, 158), fill / 64f);
        DrawRect(new Rect2(x, y + 8, 66, 5), Color.Color8(0, 40, 64));
        if (fill > 0) FieldView.Band(this, new Vector2(x + 1, y + 9), new Vector2(x + 1 + fill, y + 12), near, colour, Vector2.One);
        FieldView.Sprite(this, _labels, stat == 0 ? new Rect2(144, 0, 16, 9) : new Rect2(160, 0, 18, 9), new Vector2(x, y), Vector2.One);
        int valueDigits = value.ToString().Length, maximumDigits = maximum.ToString().Length;
        float at = x + 1 - valueDigits * 6 + 55 - maximumDigits * 5;
        foreach (char digit in value.ToString()) { FieldView.Sprite(this, _digits, new Rect2((digit - '0') * 8 + 64, 0, 7, 12), new Vector2(at, y - 1), Vector2.One); at += 6; }
        FieldView.Sprite(this, _digits, new Rect2(32, 9, 5, 7), new Vector2(at + 1, y), Vector2.One);
        at += 6;
        foreach (char digit in maximum.ToString()) { FieldView.Sprite(this, _digits, new Rect2((digit - '0') * 6, 0, 6, 10), new Vector2(at, y), Vector2.One); at += 5; }
    }
}
