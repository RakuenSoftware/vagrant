// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Imaging;
using Wol.Games.Vagrant.Field;

internal static class WeatherAndCanvasContracts
{
    public static void Check()
    {
        // Ps1GpuCanvas: verify ordering table (later entry draws first), opaque fill and additive semi-transparency.
        var canvas = new Ps1GpuCanvas();
        canvas.BeginFrame(entries: 2, black: true, page: 0x20, dither: false);
        canvas.Order(1, () => canvas.Tile(0, 0, 4, 4, 80, 0, 0, semi: false));
        canvas.Order(0, () => canvas.Tile(0, 0, 4, 4, 40, 0, 0, semi: true));
        canvas.EndFrame();
        // 80>>3 = 10, + 40>>3 = 5 => 15 on channel R at pixel (0, 0).
        if (canvas.Levels != 1 || canvas.Pixels[0] != 15 || canvas.Pixels[1] != 0)
            throw new InvalidOperationException($"Ps1GpuCanvas additive blend produced ({canvas.Pixels[0]}, {canvas.Pixels[1]}), expected (15, 0).");

        // WeatherState: rain drops fall downward (+Y) and embers (type 4) rise upward (-Y).
        var weather = new WeatherState();
        weather.Room(new WeatherRoomConfig(Type: 1, AreaX: 0, AreaZ: 0, AreaWidth: 1024, AreaHeight: 1024,
            IntensityLow: 4, IntensityHigh: 8, DirectionLow: 0, DirectionHigh: 0, PitchLow: 1024, PitchHigh: 1024,
            RateDirection: 3, RateIntensity: 3, RatePitch: 3));
        weather.Step();
        if (weather.Streaks.Count == 0 || weather.Streaks[0].Ember)
            throw new InvalidOperationException("Rain room did not emit non-ember streaks.");

        weather.Set(kind: 4, intensity: 4, direction: 0, pitch: 1024, frames: 0);
        weather.Step();
        if (weather.Streaks.Count == 0 || !weather.Streaks[0].Ember || weather.Streaks[0].Tail.Y <= weather.Streaks[0].Head.Y)
            throw new InvalidOperationException("Ember weather did not emit rising ember streaks.");

        weather.Clear();
        if (weather.Streaks.Count != 0)
            throw new InvalidOperationException("Clearing weather left streaks active.");

        Console.WriteLine("WEATHER_AND_CANVAS_CONTRACTS_OK: Ps1GpuCanvas VRAM/OT/blend and WeatherState rain/ember streaks");
    }
}
