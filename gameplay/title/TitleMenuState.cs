// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Imaging;
using Wol.Engine.PS1;

namespace Wol.Games.Vagrant.Title;

/// <summary>One horizontal scanline slice of a title menu word on the 512×448 display.</summary>
public readonly record struct TitleWordSlice(int DestX, int DestY, int SrcX, int SrcY, int Width, bool Opaque, float Scale);

/// <summary>The retail title wheel and its palette/motion rules, advanced at 30 Hz by TitleFlow.</summary>
public sealed class TitleMenuState
{
    public const int NewGame = 0, Continue = 1, Vibration = 2, Sound = 3, Mono = 4, VibrationOff = 5, VibrationOn = 6, Stereo = 7;
    /// <summary>The added Settings word, composed at install time from the disc's menu lettering.</summary>
    public const int Settings = 10;
    /// <summary>Words on the rotating wheel, in order. The retail wheel has the first four; Settings follows Sound.</summary>
    public static readonly int[] Wheel = { NewGame, Continue, Vibration, Sound, Settings };
    /// <summary>Retail palette table entries: menu words dark and lit, glow blue and gold.</summary>
    public const int Dark = 0, Lit = 1, GlowBlue = 2, Gold = 3;
    public const int Selected = 64;

    public enum Motion { Resting, Rising, Falling, Opened }

    /// <summary>One menu word. Byte-sized fields wrap as the retail eight-bit counters do.</summary>
    public sealed class Word
    {
        public bool Enabled;
        public Motion State;
        public int Brightness;
        public int Glow;
        public int Row;
        public int Target;
        public int GlowRow;
        public int Warmth;
        public readonly ushort[] Palette = new ushort[16];
        public int PaletteVersion;
    }

    private readonly Word[] _words = new Word[11];
    private readonly ushort[][] _palettes;
    public Word this[int index] => _words[index];
    public int Count => _words.Length;

    public TitleMenuState(ushort[][] palettes)
    {
        _palettes = palettes;
        for (int i = 0; i < _words.Length; i++) _words[i] = new Word();
        Reset();
    }

    /// <summary>Disables every word and restores the dark palette the title uploads for rows 384..391.</summary>
    public void Reset()
    {
        for (int i = 0; i < _words.Length; i++)
        {
            _words[i].Enabled = false;
            Array.Copy(_palettes[Dark], _words[i].Palette, 16);
            _words[i].PaletteVersion++;
        }
    }

    /// <summary>Starts a word fading in at <paramref name="row"/>.</summary>
    public void Show(int index, int row)
    {
        var word = _words[index];
        word.Enabled = true;
        word.State = Motion.Resting;
        word.Brightness = 0;
        word.Glow = 0;
        word.Row = row & 0xFF;
        word.Target = row & 0xFF;
        word.GlowRow = row & 0xFF;
        word.Warmth = 0;
    }

    /// <summary>Blends a word's palette from one retail palette toward another, in sixteenths.</summary>
    public void Recolour(int index, int sixteenths, int from, int to)
    {
        var palette = _words[index].Palette;
        ushort[] a = _palettes[from], b = _palettes[to];
        palette[0] = 0;
        for (int i = 1; i < 16; i++)
        {
            int Channel(int shift)
            {
                int start = (a[i] >> shift) & 31, end = (b[i] >> shift) & 31;
                return ((start * 16 + (end - start) * sixteenths) >> 4) & 31;
            }
            palette[i] = (ushort)(Channel(0) | (Channel(5) << 5) | (Channel(10) << 10) | 0x8000);
        }
        _words[index].PaletteVersion++;
    }

    /// <summary>Advances brightness, motion, warmth and glow once.</summary>
    public void Step()
    {
        for (int i = 0; i < _words.Length; i++)
        {
            var word = _words[i];
            if (!word.Enabled) continue;
            word.Brightness = Math.Min(word.Brightness + 8, 128);
            switch (word.State)
            {
                case Motion.Resting:
                    if (word.Brightness != 128 || word.Row != Selected) break;
                    word.GlowRow = word.Row;
                    if (word.Warmth < 16)
                    {
                        word.Glow = (word.Warmth * 16) & 0xFF;
                        word.Warmth = Math.Min(word.Warmth + 4, 16);
                    }
                    break;
                case Motion.Rising:
                    word.Row = (word.Row - 4) & 0xFF;
                    if (word.Row == word.Target) word.State = Motion.Resting;
                    break;
                case Motion.Falling:
                    word.Row = (word.Row + 4) & 0xFF;
                    if (word.Row == word.Target) word.State = Motion.Resting;
                    break;
            }
            if (word.State != Motion.Opened) Recolour(i, word.Warmth, Dark, Lit);
            if (word.Warmth != 0 && word.Row != Selected) word.Warmth--;
            if (word.Glow != 0)
            {
                if (word.GlowRow != word.Row)
                {
                    word.Glow = (word.Glow - 16) & 0xFF;
                    word.GlowRow = (word.GlowRow + (word.GlowRow < word.Row ? 2 : -2)) & 0xFF;
                }
                else if (word.Warmth == 16 && word.Glow > 128)
                {
                    word.Glow = (word.Glow - 16) & 0xFF;
                }
            }
        }
    }

    public const int DisplayTop = 16;

    /// <summary>Rasterizes a palette-indexed title word (<paramref name="indices"/> luminance plane) through its current 15-bit PS1 palette.</summary>
    public RasterImage RasterizeWord(int index, RasterImage indices)
    {
        var palette = _words[index].Palette;
        var rgba = new RasterImage(indices.Width, indices.Height, RasterFormat.Rgba8);
        for (int y = 0; y < indices.Height; y++)
            for (int x = 0; x < indices.Width; x++)
            {
                int texel = indices.Pixels[y * indices.Width + x];
                ushort colour = palette[texel];
                rgba.SetPixel(x, y, texel == 0 || colour == 0 ? default : Ps1Color.ToRgba32(colour));
            }
        return rgba;
    }

    /// <summary>Computes the visible scanline slices of word <paramref name="index"/> in the 512×448 title display.</summary>
    public void CollectWordSlices(int index, bool opaqueLayer, ICollection<TitleWordSlice> destination)
    {
        var word = _words[index];
        if (!word.Enabled) return;
        int x = word.State == Motion.Opened ? 192 : word.Row + 128, source = 0, width = 128;
        if (x < 176) { source = 176 - x; width = x - 48; x = 176; }
        if (x + width > 336) width = 336 - x;
        if (width <= 0) return;
        for (int j = 0; j < 32; j++)
        {
            int row = j + word.Row;
            int band = (row >> 5) & 3;
            if (band == 0) continue;
            bool opaque;
            int level;
            if (word.State == Motion.Opened || band == 2)
            {
                opaque = word.Brightness == 128;
                level = word.Brightness;
            }
            else
            {
                opaque = false;
                level = band == 1 ? (word.Brightness * (row - 32)) >> 5 : (word.Brightness * (127 - row)) >> 5;
            }
            if (opaqueLayer != opaque) continue;
            destination.Add(new TitleWordSlice(x, row + 240 - DisplayTop, source, j, width, opaque, opaque ? 1f : level / 128f));
        }
    }

}

/// <summary>
/// Portable presenter for <see cref="TitleMenuState"/> over three <see cref="Wol.Engine.Display.IScreenOverlay"/> layers
/// (glow, opaque, additive) in the 512x448 title viewport.
/// </summary>
public sealed class TitleMenuPresenter
{
    public const float PanelX = 176f;
    public const float PanelY = 256f - TitleMenuState.DisplayTop;
    public const float PanelW = 160f;
    public const float PanelH = 128f;

    private readonly TitleMenuState _state;
    private readonly Wol.Engine.Display.IScreenOverlay _glowOverlay;
    private readonly Wol.Engine.Display.IScreenOverlay _opaqueOverlay;
    private readonly Wol.Engine.Display.IScreenOverlay _additiveOverlay;
    private readonly IReadOnlyList<RasterImage> _indexPlanes;
    private readonly IReadOnlyList<(float X, float Y, float W, float H)> _glowRects;
    private readonly int[] _paletteVersions;
    private readonly List<TitleWordSlice> _slices = new(32);
    private readonly Wol.Engine.Display.OverlayLayer _glowLayer = new() { VirtualWidth = 512f, VirtualHeight = 448f, PixelAspect = 1f };
    private readonly Wol.Engine.Display.OverlayLayer _opaqueLayer = new() { VirtualWidth = 512f, VirtualHeight = 448f, PixelAspect = 1f };
    private readonly Wol.Engine.Display.OverlayLayer _additiveLayer = new() { VirtualWidth = 512f, VirtualHeight = 448f, PixelAspect = 1f };

    public TitleMenuPresenter(
        TitleMenuState state,
        Wol.Engine.Display.IScreenOverlay glowOverlay,
        Wol.Engine.Display.IScreenOverlay opaqueOverlay,
        Wol.Engine.Display.IScreenOverlay additiveOverlay,
        IReadOnlyList<RasterImage> indexPlanes,
        IReadOnlyList<(float X, float Y, float W, float H)> glowRects)
    {
        _state = state;
        _glowOverlay = glowOverlay;
        _opaqueOverlay = opaqueOverlay;
        _additiveOverlay = additiveOverlay;
        _indexPlanes = indexPlanes;
        _glowRects = glowRects;
        _paletteVersions = new int[state.Count];
        Array.Fill(_paletteVersions, -1);
        Redraw();
    }

    public void Redraw()
    {
        _glowLayer.Clear();
        _opaqueLayer.Clear();
        _additiveLayer.Clear();
        _glowLayer.Pin(Wol.Engine.Display.OverlayPin.Stretch);
        _opaqueLayer.Pin(Wol.Engine.Display.OverlayPin.Stretch);
        _additiveLayer.Pin(Wol.Engine.Display.OverlayPin.Stretch);

        for (int i = _state.Count - 1; i >= 0; i--)
        {
            var word = _state[i];
            if (!word.Enabled) continue;

            if (word.Glow > 0 && i < _glowRects.Count)
            {
                var (gx, gy, gw, gh) = _glowRects[i];
                float placeX = word.State == TitleMenuState.Motion.Opened ? gx + 64f : gx + word.GlowRow;
                float placeY = gy + word.GlowRow - TitleMenuState.DisplayTop;
                float left = MathF.Max(placeX, PanelX);
                float top = MathF.Max(placeY, PanelY);
                float right = MathF.Min(placeX + gw, PanelX + PanelW);
                float bottom = MathF.Min(placeY + gh, PanelY + PanelH);
                if (right > left && bottom > top)
                {
                    float scale = word.Glow / 128f;
                    _glowLayer.Sprite($"glow_{i}", left - placeX, top - placeY, right - left, bottom - top,
                        left, top, right - left, bottom - top, new System.Numerics.Vector4(scale, scale, scale, 1f));
                }
            }

            bool needOpaque = false, needAdditive = false;
            _slices.Clear();
            _state.CollectWordSlices(i, true, _slices);
            if (_slices.Count > 0) needOpaque = true;
            int opaqueCount = _slices.Count;
            _state.CollectWordSlices(i, false, _slices);
            if (_slices.Count > opaqueCount) needAdditive = true;
            if (!needOpaque && !needAdditive) continue;

            if (_paletteVersions[i] != word.PaletteVersion && i < _indexPlanes.Count)
            {
                var raster = _state.RasterizeWord(i, _indexPlanes[i]);
                _opaqueOverlay.RegisterAtlas($"word_{i}", raster);
                _additiveOverlay.RegisterAtlas($"word_{i}", raster);
                _paletteVersions[i] = word.PaletteVersion;
            }

            string atlasId = $"word_{i}";
            for (int sIdx = 0; sIdx < _slices.Count; sIdx++)
            {
                var s = _slices[sIdx];
                var target = sIdx < opaqueCount ? _opaqueLayer : _additiveLayer;
                target.Sprite(atlasId, s.SrcX, s.SrcY, s.Width, 1f, s.DestX, s.DestY, s.Width, 1f,
                    new System.Numerics.Vector4(s.Scale, s.Scale, s.Scale, 1f));
            }
        }

        _glowOverlay.SetLayer("title_glow", _glowLayer);
        _opaqueOverlay.SetLayer("title_opaque", _opaqueLayer);
        _additiveOverlay.SetLayer("title_additive", _additiveLayer);
    }
}
