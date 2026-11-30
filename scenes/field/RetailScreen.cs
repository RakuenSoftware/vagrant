// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine.Imaging;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// Godot <see cref="Control"/> presenter for a <see cref="Ps1GpuCanvas"/> screen (the HUD, menus, results and ending).
/// Uploads the canvas's 32-level transfer buffer and composites it over the viewport with the PlayStation transfer shader.
/// </summary>
public abstract partial class RetailScreen : Control
{
    protected const int FrameWidth = Ps1GpuCanvas.FrameWidth, FrameHeight = Ps1GpuCanvas.FrameHeight;

    protected readonly Ps1GpuCanvas Canvas = new();
    protected ushort[] Vram => Canvas.Vram;

    private Image? _image;
    private ImageTexture? _picture;
    private BackBufferCopy? _background;

    protected RetailScreen()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorRight = 1;
        AnchorBottom = 1;
        TextureFilter = TextureFilterEnum.Nearest;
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

    /// <summary>Draws the ordering table (DrawOTag), its last entry first, and uploads the frame to Godot.</summary>
    protected void EndFrame()
    {
        Canvas.EndFrame();
        int height = Canvas.ImageHeight;
        if (_image == null || _image.GetHeight() != height)
        {
            _image?.Dispose();
            _picture?.Dispose();
            _image = Image.CreateFromData(FrameWidth, height, false, Image.Format.Rgba8, Canvas.Pixels);
            _picture = ImageTexture.CreateFromImage(_image);
        }
        else
        {
            _image.SetData(FrameWidth, height, false, Image.Format.Rgba8, Canvas.Pixels);
            _picture!.Update(_image);
        }
        if (Material is not ShaderMaterial)
        {
            Material = new ShaderMaterial { Shader = new Shader { Code = CompositeShader } };
            _background = new BackBufferCopy { CopyMode = BackBufferCopy.CopyModeEnum.Disabled, ShowBehindParent = true };
            AddChild(_background);
        }
        var material = (ShaderMaterial)Material;
        material.SetShaderParameter("transfer", _picture);
        material.SetShaderParameter("levels", Canvas.Levels);
        material.SetShaderParameter("linear", GetViewport().UseHdr2D);
        _background!.CopyMode = Canvas.Levels == 1 ? BackBufferCopy.CopyModeEnum.Disabled : BackBufferCopy.CopyModeEnum.Viewport;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_picture == null) return;
        var (unit, offset) = FieldView.Pin(Size, 1);
        DrawTextureRect(_picture, new Rect2(offset, new Vector2(FrameWidth, FrameHeight) * unit), false);
    }

    private const string CompositeShader = @"shader_type canvas_item;
render_mode unshaded, blend_disabled;
uniform sampler2D screen : hint_screen_texture, repeat_disable, filter_nearest;
uniform sampler2D transfer : repeat_disable, filter_nearest;
uniform int levels = 1;
uniform bool linear = false;
void fragment() {
    ivec2 pixel = ivec2(clamp(floor(UV * vec2(320.0, 224.0)), vec2(0.0), vec2(319.0, 223.0)));
    ivec3 background = ivec3(0);
    if (levels != 1) {
        vec3 c = textureLod(screen, SCREEN_UV, 0.0).rgb;
        if (linear) c = mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
        background = ivec3(floor(clamp(c, vec3(0.0), vec3(1.0)) * 255.0 / 8.0));
    }
    vec3 result = vec3(texelFetch(transfer, pixel + ivec2(0, background.r * 224), 0).r,
                       texelFetch(transfer, pixel + ivec2(0, background.g * 224), 0).g,
                       texelFetch(transfer, pixel + ivec2(0, background.b * 224), 0).b);
    result = floor(result * 255.0 + 0.5);
    result = (result * 8.0 + floor(result / 4.0)) / 255.0;
    if (linear) result = mix(result / 12.92, pow((result + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), result));
    COLOR = vec4(result, 1.0);
}";
}
