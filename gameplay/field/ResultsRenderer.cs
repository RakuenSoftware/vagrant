// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.Display;
using Wol.Engine.PS1;

namespace Wol.Games.Vagrant.Field;

/// <summary>One sprite entry from MENUF's sprite table (0x801091D8).</summary>
public readonly record struct ResultsSprite(int U, int V, int Width, int Height, int Page, int Clut);

/// <summary>One 24-bit RGB colour entry from MENUF's shade table (0x80109738).</summary>
public readonly record struct ResultsColour(int R, int G, int B);

/// <summary>Typed MENUF/ENDING visual tables consumed by <see cref="ResultsRenderer"/> without Godot.</summary>
public sealed record ResultsArtTables(
    ResultsSprite[] Sprites,
    ResultsColour[] Colours,
    int[][] Ranks,
    string PressText,
    string ButtonText)
{
    public static ResultsArtTables Load(JsonObject? tables)
    {
        var rawSprites = tables?["sprites"] as JsonArray;
        var sprites = new ResultsSprite[rawSprites?.Count ?? 0];
        for (int i = 0; i < sprites.Length; i++)
        {
            var s = rawSprites![i] as JsonArray;
            sprites[i] = new(s?[0]?.GetValue<int>() ?? 0, s?[1]?.GetValue<int>() ?? 0, s?[2]?.GetValue<int>() ?? 0,
                s?[3]?.GetValue<int>() ?? 0, s?[4]?.GetValue<int>() ?? 0, s?[5]?.GetValue<int>() ?? 0);
        }
        var rawColours = tables?["colours"] as JsonArray;
        var colours = new ResultsColour[rawColours?.Count ?? 0];
        for (int i = 0; i < colours.Length; i++)
        {
            var c = rawColours![i] as JsonArray;
            colours[i] = new(c?[0]?.GetValue<int>() ?? 0, c?[1]?.GetValue<int>() ?? 0, c?[2]?.GetValue<int>() ?? 0);
        }
        var rawRanks = tables?["ranks"] as JsonArray;
        var ranks = new int[rawRanks?.Count ?? 0][];
        for (int i = 0; i < ranks.Length; i++)
        {
            var words = rawRanks![i] as JsonArray;
            ranks[i] = new int[words?.Count ?? 0];
            for (int j = 0; j < ranks[i].Length; j++) ranks[i][j] = words![j]?.GetValue<int>() ?? 0;
        }
        return new ResultsArtTables(
            sprites,
            colours,
            ranks,
            tables?["press"]?.GetValue<string>() ?? "PRESS",
            tables?["button"]?.GetValue<string>() ?? "BUTTON");
    }
}

/// <summary>
/// Portable PS1 GPU renderer for the CONGRATULATIONS / ENDING results screen (MENU/MENUF.PRG, submenu 0).
/// Drives a <see cref="Ps1GpuCanvas"/> from <see cref="ResultsState"/> and <see cref="ResultsArtTables"/> with zero Godot references.
/// </summary>
public sealed class ResultsRenderer
{
    private const int FrameWidth = Ps1GpuCanvas.FrameWidth, FrameHeight = Ps1GpuCanvas.FrameHeight;
    private const int Congratulations = 22, Score = 18, Map = 21, Colon = 26, Comma = 10, Points = 20, Percent = 19;
    private const int RankTitle = 12, Bonus = 11, Plus = 24;
    private const int CongratulationsShade = 0, ScoreFade = 3, ScoreWipe = 5, MapFade = 7, MapWipe = 9, RankShade = 11, WordsShade = 13, BonusShade = 19;
    private const int ReelClut = 32754;

    private readonly Ps1GpuCanvas _canvas;
    private ResultsArtTables _art = new(Array.Empty<ResultsSprite>(), Array.Empty<ResultsColour>(), Array.Empty<int[]>(), "PRESS", "BUTTON");

    public ResultsArtTables Art => _art;

    public ResultsRenderer(Ps1GpuCanvas canvas) => _canvas = canvas;

    /// <summary>Loads RANK.DIS into the canvas's VRAM as MENUF does (palettes at (768, 511) with first two colours cleared, 3 pages at (832 + 64 i, 256)).</summary>
    public void Configure(byte[] rank, ResultsArtTables art)
    {
        for (int part = 0; part < 3; part++)
        {
            int at = part * 0x8220, image = at + 8 + BitConverter.ToInt32(rank, at + 8);
            if (part == 0)
            {
                var palettes = (byte[])rank.Clone();
                Array.Clear(palettes, at + 20, 4);
                _canvas.LoadImage(768, 511, 128, 1, palettes, at + 20);
            }
            _canvas.LoadImage(832 + 64 * part, 256, BitConverter.ToUInt16(rank, image + 8), 255, rank, image + 12);
        }
        _art = art;
    }

    /// <summary>Loads an ENDSCRnn.DIS TIM picture at (0, 256) in VRAM for ENDING.PRG's closing screen.</summary>
    public void LoadEndingPicture(byte[] picture)
    {
        var tim = Ps1Tim.Parse(picture);
        _canvas.LoadImage(0, 256, tim.VramWidth, tim.Height, picture, tim.PixelDataOffset);
    }

    /// <summary>Composes one frame of <paramref name="state"/> into the <see cref="Ps1GpuCanvas"/> ordering table.</summary>
    public void Compose(ResultsState state)
    {
        bool closing = state.Phase == 3;
        int Time(int start) => closing ? 8 - state.PhaseTimer : Math.Clamp(state.Timer - start, 0, 64);
        if (state.Ending)
        {
            _canvas.BeginFrame(2, true, 32, false);
            int shade = Math.Clamp(Time(0), 0, 64) * 2;
            for (int i = 0; i < 5; i++)
            {
                var corners = new Ps1Corner[] { new(i * 64, 8, 0, 0, shade, shade, shade), new(i * 64 + 64, 8, 64, 0, shade, shade, shade), new(i * 64, 232, 0, 224, shade, shade, shade), new(i * 64 + 64, 232, 64, 224, shade, shade, shade) };
                int page = (i + 16) | 0x180;
                if (shade > 0) _canvas.Order(1, () => _canvas.Polygon(corners, page, 0, false, false));
            }
        }
        else _canvas.BeginFrame(1, false, 0x0A, true);

        // CONGRATULATIONS (0x80104B8C).
        int t = Time(0);
        if (t > 0)
        {
            int x = 160 - ((Width(Congratulations) + Width(Congratulations + 1)) >> 1);
            Pop(Congratulations, x, 40, CongratulationsShade, t);
            Pop(Congratulations + 1, x + Width(Congratulations), 40, CongratulationsShade + 1, t);
        }

        // The score (0x80104DBC; fading out, 0x80104C40).
        t = Time(32);
        if (t > 0)
        {
            int x = 160 - ((Width(Score) + Width(Colon) + 2 * Width(Comma) + Width(Points) + 116) >> 1), edge = 160 + 8 * t, pair = closing ? ScoreFade : ScoreWipe;
            void Part(int index, int px, int py) { if (closing) Fade(index, px, py, pair, t); else Wipe(index, px, py, pair, edge); }
            string digits = Math.Clamp(closing ? state.Score : state.ShownScore, 0, 999999999).ToString("D9");
            Part(Score, x, 80);
            x += Width(Score);
            Part(Colon, x, 87);
            x += 2 + Width(Colon);
            for (int i = 0; i < 9; i++)
            {
                Part(digits[i] - '0', x, 83);
                x += 12;
                if (i is 2 or 5) { Part(Comma, x, 94); x += 3 + Width(Comma); }
            }
            Part(Points, x, 88);
        }

        // The map's percentage (0x8010516C; fading out, 0x80105020).
        t = Time(112);
        if (t > 0)
        {
            int x = 160 - ((Width(Map) + Width(Colon) + Width(Percent) + 38) >> 1), edge = 160 + 8 * t, pair = closing ? MapFade : MapWipe;
            void Part(int index, int px, int py) { if (closing) Fade(index, px, py, pair, t); else Wipe(index, px, py, pair, edge); }
            string percent = Math.Clamp(closing ? state.Percent : state.ShownPercent, 0, 999).ToString("D3");
            Part(Map, x, 102);
            x += Width(Map);
            Part(Colon, x, 109);
            x += 2 + Width(Colon);
            for (int i = 0; i < 3; i++, x += 12) Part(percent[i] - '0', x, 105);
            Part(Percent, x, 110);
        }

        // The rank's title (0x801053B0) and words (0x8010540C).
        Fade(RankTitle, 160 - (Width(RankTitle) >> 1), 138, RankShade, Time(192));
        t = Time(208);
        if (t > 0 && state.RankIndex < _art.Ranks.Length)
        {
            int[] words = _art.Ranks[state.RankIndex];
            int width = 0;
            foreach (int word in words) width += Width(word);
            int x = 160 - width / 2;
            foreach (int word in words)
            {
                Pop(word, x, 154, WordsShade, t);
                x += Width(word);
            }
        }

        // BONUS and its reel (0x801060A8); the ending's has none.
        t = state.Ending ? 0 : Time(272);
        if (t > 0)
        {
            int x = 130 - ((Width(Bonus) + Width(Colon) + Width(14) + Width(Plus) + 14) >> 1);
            Fade(Bonus, x, 190, BonusShade, t);
            x += Width(Bonus);
            Fade(Colon, x, 190, BonusShade, t);
            x += 2 + Width(Colon);
            int open = state.Speed >> 3;
            _canvas.Order(0, () => _canvas.DrawArea(0, 0, FrameWidth, FrameHeight));
            if (state.Phase < 2 && !closing)
            {
                int y = 198 + (state.Selection & 15);
                for (int k = 0; k < 3; k++, y -= 16)
                {
                    var (stat, amount) = state.Stop((state.Selection >> 4) + k - 1);
                    int at = x;
                    Lines(stat, at, y - 1);
                    at += Width(stat);
                    Lines(Plus, at, y + 4);
                    at += Width(Plus);
                    foreach (char digit in amount.ToString()) { Lines(digit - '0', at, y - 1); at += 12; }
                }
            }
            else
            {
                var (stat, amount) = state.Stop(state.Selection >> 4);
                int at = x;
                Landed(stat, at, 189, t);
                at += Width(stat);
                Landed(Plus, at, 194, t);
                at += Width(Plus);
                foreach (char digit in amount.ToString()) { Landed(digit - '0', at, 189, t); at += 12; }
            }
            _canvas.Order(0, () => _canvas.DrawArea(0, 190 - open, FrameWidth, open * 2 + 16));
        }
    }

    private static readonly Vector4 PromptTint = new(1f, 128f / 255f, 128f / 255f, 1f);
    private static readonly Vector4 CircleTint = new(0xF0 / 255f, 0x90 / 255f, 0xB0 / 255f, 1f);

    /// <summary>Composes the PRESS BUTTON prompt overlay into an <see cref="OverlayLayer"/>.</summary>
    public void ComposePrompt(OverlayLayer layer, ResultsState state, HudLetteringLayout? lettering, string labelsAtlasId)
    {
        layer.Clear();
        if (lettering == null || state.Slide <= 0 || state.Phase == 3) return;
        layer.Pin(OverlayPin.Center);
        float x = 214 + 288 - 6 * Math.Min(state.Slide, 48);
        int frame = state.Timer & 15;
        float bob = frame < 9 ? 193 + frame / 2 : 199 - frame / 4;
        layer.Sprite(labelsAtlasId, 32, 130, 16, 16, x, bob - 2, 16, 16, CircleTint);
        lettering.DrawTo(layer, labelsAtlasId, _art.PressText, x + 18, 187, PromptTint);
        lettering.DrawTo(layer, labelsAtlasId, _art.ButtonText, x + 18, 197, PromptTint);
    }

    private ResultsSprite Sprite(int index) =>
        index >= 0 && index < _art.Sprites.Length ? _art.Sprites[index] : default;

    private int Width(int index) => Sprite(index).Width;

    private (ResultsColour Left, ResultsColour Right) Shade(int pair)
    {
        ResultsColour At(int i) => i >= 0 && i < _art.Colours.Length ? _art.Colours[i] : new(128, 128, 128);
        return (At(pair), At(pair + 1));
    }

    private void Quad(int index, int x, int y, ResultsColour left, ResultsColour right, bool glow)
    {
        var s = Sprite(index);
        int u1 = (s.U + s.Width) & 255, v1 = (s.V + s.Height) & 255;
        var corners = new Ps1Corner[]
        {
            new(x, y, s.U, s.V, left.R, left.G, left.B), new(x + s.Width, y, u1, s.V, right.R, right.G, right.B),
            new(x, y + s.Height, s.U, v1, left.R, left.G, left.B), new(x + s.Width, y + s.Height, u1, v1, right.R, right.G, right.B),
        };
        _canvas.Order(0, () => _canvas.Polygon(corners, glow ? s.Page | 0x20 : s.Page, glow ? s.Clut + 1 : s.Clut, true, true));
    }

    private static ResultsColour Times(ResultsColour c, Func<int, int> by) => new(by(c.R), by(c.G), by(c.B));

    private void Fade(int index, int x, int y, int pair, int t)
    {
        if (t <= 0) return;
        var (left, right) = Shade(pair);
        if (t < 8) Quad(index, x, y, Times(left, c => c * t >> 3), Times(right, c => c * t >> 3), true);
        else Quad(index, x, y, left, right, false);
    }

    private void Pop(int index, int x, int y, int pair, int t)
    {
        if (t <= 0) return;
        var (left, right) = Shade(pair);
        Func<int, int> by = t switch
        {
            < 8 => c => c * t >> 3,
            8 => _ => 192,
            9 => _ => 224,
            < 14 => c => (c * (t - 10) + (4 - (t - 10)) * 192) >> 2,
            _ => c => c,
        };
        Quad(index, x, y, Times(left, by), Times(right, by), t < 10);
    }

    private void Wipe(int index, int x, int y, int pair, int edge)
    {
        var s = Sprite(index);
        var (left, right) = Shade(pair);
        if (x + s.Width < edge - 64) { Quad(index, x, y, left, right, false); return; }
        if (x >= edge) return;
        for (int column = 0; column < s.Width; column += 12, x += 12)
        {
            int width = Math.Min(12, s.Width - column);
            int near = Math.Clamp(edge - x, 0, 64), far = Math.Clamp(edge - (x + width), 0, 64);
            int u0 = (s.U + column) & 255, u1 = (s.U + column + width) & 255, v1 = (s.V + s.Height) & 255;
            var corners = new Ps1Corner[]
            {
                new(x, y, u0, s.V, left.R * near >> 6, left.G * near >> 6, left.B * near >> 6),
                new(x + width, y, u1, s.V, right.R * far >> 6, right.G * far >> 6, right.B * far >> 6),
                new(x, y + s.Height, u0, v1, left.R * near >> 6, left.G * near >> 6, left.B * near >> 6),
                new(x + width, y + s.Height, u1, v1, right.R * far >> 6, right.G * far >> 6, right.B * far >> 6),
            };
            _canvas.Order(0, () => _canvas.Polygon(corners, s.Page | 0x20, s.Clut + 1, true, true));
        }
    }

    private void Flat(int index, int x, int y, int row, int rows, int page, int clut, int shade)
    {
        var s = Sprite(index);
        int u1 = (s.U + s.Width) & 255, v0 = (s.V + row) & 255, v1 = (s.V + row + rows) & 255;
        var corners = new Ps1Corner[]
        {
            new(x, y, s.U, v0, shade, shade, shade), new(x + s.Width, y, u1, v0, shade, shade, shade),
            new(x, y + rows, s.U, v1, shade, shade, shade), new(x + s.Width, y + rows, u1, v1, shade, shade, shade),
        };
        _canvas.Order(0, () => _canvas.Polygon(corners, page, clut, false, true));
    }

    private void Lines(int index, int x, int y)
    {
        var s = Sprite(index);
        for (int row = 0; row < s.Height; row++, y++)
        {
            if (y >= 190 && y < 206) { Flat(index, x, y, row, 1, s.Page, ReelClut, 128); continue; }
            int shade = Math.Max(0, 128 - (y < 190 ? 189 - y : y - 206) * 16);
            Flat(index, x, y, row, 1, s.Page | 0x20, ReelClut + 1, shade);
            Flat(index, x, y, row, 1, s.Page | 0x40, ReelClut + 1, shade);
        }
    }

    private void Landed(int index, int x, int y, int t)
    {
        if (t <= 0) return;
        var s = Sprite(index);
        if (t < 8) Flat(index, x, y, 0, s.Height, s.Page | 0x20, ReelClut + 1, t * 16);
        else Flat(index, x, y, 0, s.Height, s.Page, ReelClut, 128);
    }
}

/// <summary>Portable presenter combining <see cref="ResultsState"/>, <see cref="ResultsRenderer"/>, and <see cref="Ps1GpuCanvas"/> over <see cref="IPs1ScreenHost"/> and <see cref="IScreenOverlay"/>.</summary>
public sealed class ResultsPresenter
{
    private readonly Ps1GpuCanvas _canvas = new();
    private readonly ResultsState _state = new();
    private readonly ResultsRenderer _renderer;
    private readonly IPs1ScreenHost? _screen;
    private readonly IScreenOverlay? _overlay;
    private readonly OverlayLayer _promptLayer;
    private readonly Action<bool>? _setVisible;
    private HudLetteringLayout? _lettering;

    public ResultsPresenter(IPs1ScreenHost? screen = null, IScreenOverlay? overlay = null, float visibleLines = 224f, float pixelAspect = 1f, Action<bool>? setVisible = null)
    {
        _screen = screen;
        _overlay = overlay;
        _setVisible = setVisible;
        _renderer = new ResultsRenderer(_canvas);
        _promptLayer = new OverlayLayer { VirtualWidth = 320f, VirtualHeight = visibleLines, PixelAspect = pixelAspect };
    }

    public Action<int>? Sound { get => _state.Sound; set => _state.Sound = value; }
    public Action<int>? StopSound { get => _state.StopSound; set => _state.StopSound = value; }
    public bool Showing => _state.Showing;
    public (int Stat, int Amount) Result => _state.Result;

    public void Configure(byte[] rank, JsonObject? tables, HudLetteringLayout? lettering)
    {
        _renderer.Configure(rank, ResultsArtTables.Load(tables));
        _state.Configure(ResultsTables.Load(tables));
        _lettering = lettering;
        _setVisible?.Invoke(false);
    }

    public long Reckon(int[] kills, int[] attacks, int maxChain, int clears, int timeTrials, long playMinutes, long streak, long other) =>
        _state.Reckon(kills, attacks, maxChain, clears, timeTrials, playMinutes, streak, other);

    public int Rank(long score, int titles) => _state.Rank(score, titles);

    public void Open(int score, int percent, int titles, int strength, int intelligence, int agility)
    {
        _state.Open(score, percent, titles, strength, intelligence, agility);
        _setVisible?.Invoke(true);
        Compose();
    }

    public void OpenEnding(byte[] picture, int score, int percent, int titles)
    {
        _renderer.LoadEndingPicture(picture);
        _state.Open(score, percent, titles, 0, 0, 0, ending: true);
        _setVisible?.Invoke(true);
        Compose();
    }

    public bool Step(bool circle)
    {
        if (!_state.Step(circle))
        {
            _setVisible?.Invoke(false);
            _overlay?.ClearLayer("results_prompt");
            return false;
        }
        Compose();
        return true;
    }

    private void Compose()
    {
        _renderer.Compose(_state);
        _canvas.EndFrame();
        _screen?.Present(Ps1GpuCanvas.FrameWidth, Ps1GpuCanvas.FrameHeight, _canvas.Levels, _canvas.Pixels);
        if (_overlay != null)
        {
            _renderer.ComposePrompt(_promptLayer, _state, _lettering, "labels");
            _overlay.SetLayer("results_prompt", _promptLayer);
        }
    }
}
