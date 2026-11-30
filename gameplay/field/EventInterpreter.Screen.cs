// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public sealed record ScreenTransition(int Effect, int Speed) : FieldCommand;
public sealed record ScreenFrame(bool Enabled) : FieldCommand;

public sealed partial class EventInterpreter
{
    private readonly Random _screenRandom = new();

    private static FieldCommand? BindScreen(string type, JsonElement args)
    {
        bool Bool(string name, bool fallback = false) => args.TryGetProperty(name, out var value) ? value.GetBoolean() : fallback;
        bool? OptionalBool(string name) => args.TryGetProperty(name, out var value) ? value.GetBoolean() : null;
        int Int(string name) => args.TryGetProperty(name, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : 0;
        float Float(string name) => args.TryGetProperty(name, out var value) ? value.GetSingle() : 0;
        float? OptionalFloat(string name) => args.TryGetProperty(name, out var value) ? value.GetSingle() : null;
        string? Text(string name) => args.TryGetProperty(name, out var value) ? value.GetString() : null;
        static Vector2 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle());

        return type switch
        {
            "screen.fade" => new ScreenFade(Text("mode") switch
            {
                "subtract" => ScreenFadeMode.Subtract,
                "add" => ScreenFadeMode.Add,
                _ => ScreenFadeMode.Mix,
            }, Bool("out", true), Float("rate")),
            "screen.blank" => new ScreenBlank(Bool("blank")),
            "screen.wait" => new ScreenFadeWait(),
            "screen.echo" => new ScreenEchoCommand
            {
                Reset = Bool("reset"), Preset = Bool("preset"), Enabled = OptionalBool("enabled"), StopFrames = Float("stop_frames"),
                Blend = Text("blend") switch
                {
                    "add" => ScreenEchoBlend.Add,
                    "subtract" => ScreenEchoBlend.Subtract,
                    "quarter_add" => ScreenEchoBlend.QuarterAdd,
                    null => null,
                    _ => ScreenEchoBlend.Half,
                },
                Scale = args.TryGetProperty("scale", out var scale) ? Point(scale) : null,
                Tint = args.TryGetProperty("tint", out var tint) ? new Vector3(tint[0].GetSingle(), tint[1].GetSingle(), tint[2].GetSingle()) : null,
                Offset = args.TryGetProperty("offset", out var offset) ? Point(offset) : null,
                Trail = OptionalBool("trail"), Depth = OptionalFloat("depth"), Turn = OptionalFloat("turn"),
                Ease = Int("ease"), Frames = Float("frames"),
            },
            "screen.warp" => new ScreenWarp(Float("scale"), Float("falloff"), Int("ease"), Float("frames"), Bool("unless_busy")),
            "screen.scanlines" => new ScreenScanlines(Float("amount"), Float("period_frames")),
            "screen.glow" => new ScreenGlowTo(Float("depth")),
            "screen.filters_off" => new ScreenFiltersOff(),
            "screen.transition" => new ScreenTransition(Int("effect"), Int("speed")),
            "screen.frame" => new ScreenFrame(Bool("on")),
            "picture.set" => new PictureSet(Int("layer"), Text("blend") switch
            {
                "add_until_full" => ScreenPictureBlend.AddUntilFull,
                "quarter_add" => ScreenPictureBlend.QuarterAdd,
                "wipe" => ScreenPictureBlend.Wipe,
                _ => ScreenPictureBlend.Over,
            }, Point(args.GetProperty("position")), Float("scale"), Float("brightness"), Bool("behind"),
                args.TryGetProperty("rows", out var rows) ? rows.EnumerateArray().Select(row => row.GetInt32()).ToArray() : []),
            "picture.ease" => new PictureEase(Int("layer"), Point(args.GetProperty("position")), Float("scale"),
                Float("brightness"), Int("ease"), Float("frames")),
            "picture.wait" => new PictureWait(),
            "picture.clear" => new PictureClear(),
            _ => null,
        };
    }

    private PictureSet DrawWipe(PictureSet picture)
    {
        // Each row of the credits' wipe follows a sine as its angle steps toward random targets.
        var rows = new int[240];
        int angle = _screenRandom.Next(512), target = _screenRandom.Next(1024);
        for (int y = 0; y < rows.Length; y++)
        {
            rows[y] = (int)(Math.Sin(angle * Math.Tau / 4096) * 4096) / 8 + 320;
            int step = _screenRandom.Next(256) - 64, next = _screenRandom.Next(1024);
            if (target < angle) { angle -= step; if (angle >= target) target = next; }
            else { angle += step; if (angle >= target) target = next; }
            if (angle < 0) { angle = 128; target = _screenRandom.Next(1024); }
        }
        return picture with { Rows = rows };
    }
}
