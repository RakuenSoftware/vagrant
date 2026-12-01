// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine.Display;
using Wol.Engine.PS1;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// Godot <see cref="Control"/> presenter for a <see cref="Ps1GpuCanvas"/> screen (the HUD, menus, results and ending).
/// Delegates transfer-buffer upload and PlayStation 15-bit compositing to <see cref="GodotPs1Screen"/>.
/// </summary>
public abstract partial class RetailScreen : Control
{
    protected const int FrameWidth = Ps1GpuCanvas.FrameWidth, FrameHeight = Ps1GpuCanvas.FrameHeight;

    protected readonly Ps1GpuCanvas Canvas = new();
    protected ushort[] Vram => Canvas.Vram;
    private readonly GodotPs1Screen _screen = new() { PixelAspect = FieldView.PixelAspect, ShowBehindParent = true };
    private readonly GodotScreenOverlay _overlay = new();

    /// <summary>The portable <see cref="IPs1ScreenHost"/> backing this screen.</summary>
    protected IPs1ScreenHost ScreenHost => _screen;

    /// <summary>The portable <see cref="IScreenOverlay"/> backing this screen's 2D layers.</summary>
    protected GodotScreenOverlay Overlay => _overlay;

    protected RetailScreen()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorRight = 1;
        AnchorBottom = 1;
        TextureFilter = TextureFilterEnum.Nearest;
        AddChild(_screen);
        AddChild(_overlay);
    }

    protected void LoadImage(int x, int y, int width, int height, byte[] data, int at) => Canvas.LoadImage(x, y, width, height, data, at);
    protected void LoadTim(byte[] data, int at) => Canvas.LoadTim(data, at);
    protected void BeginFrame(int entries, bool black, int page, bool dither) => Canvas.BeginFrame(entries, black, page, dither);
    protected void Order(int entry, Action primitive) => Canvas.Order(entry, primitive);
    protected void DrawMode(int page, bool dither) => Canvas.DrawMode(page, dither);
    protected void DrawArea(int x, int y, int width, int height) => Canvas.DrawArea(x, y, width, height);
    protected void Sprite(int x, int y, int width, int height, int u, int v, int clut, int r, int g, int b, bool semi) => Canvas.Sprite(x, y, width, height, u, v, clut, r, g, b, semi);
    protected void Tile(int x, int y, int width, int height, int r, int g, int b, bool semi) => Canvas.Tile(x, y, width, height, r, g, b, semi);
    protected void Polygon(ReadOnlySpan<Ps1Corner> corners, int page, int clut, bool gouraud, bool semi) => Canvas.Polygon(corners, page, clut, gouraud, semi);

    /// <summary>Draws the ordering table (DrawOTag), its last entry first, and submits the frame through <see cref="IPs1ScreenHost"/>.</summary>
    protected void EndFrame()
    {
        Canvas.EndFrame();
        _screen.Present(FrameWidth, FrameHeight, Canvas.Levels, Canvas.Pixels);
    }
}
