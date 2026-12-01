// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Wol.Engine.Imaging;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public readonly record struct WeatherRoomConfig(
    int Type, int AreaX, int AreaZ, int AreaWidth, int AreaHeight,
    int IntensityLow, int IntensityHigh, int DirectionLow, int DirectionHigh, int PitchLow, int PitchHigh,
    int RateDirection, int RateIntensity, int RatePitch);

public readonly record struct WeatherStreak(Vector3 Head, Vector3 Tail, bool Ember)
{
    public Rgba32 BrightColour => Ember ? new(192, 64, 64, 255) : new(48, 48, 64, 255);
    public Rgba32 DimColour => Ember ? new(32, 8, 32, 255) : new(16, 16, 50, 255);
}

/// <summary>
/// Authoritative 30 Hz room weather simulation (BATTLE.PRG 0x80090EEC): rain streaks falling through the room's
/// weather rectangle by wind direction/pitch/intensity, or embers (kind 4) rising, with optional drifting.
/// </summary>
public sealed class WeatherState
{
    private const int MaximumDrops = 128;
    private static readonly int[] DriftMasks = { 0xF, 0x1F, 0x3F, 0x7F };

    private readonly Vector3[] _drops = new Vector3[MaximumDrops];
    private readonly float[] _emberSpeeds = new float[MaximumDrops];
    private readonly Random _random = new(0x5a17);
    private readonly List<WeatherStreak> _streaks = new();
    private readonly List<PortableLine> _lines = new();
    private int _type, _capacity, _tick, _frames, _time;
    private float _intensity, _yaw, _pitch;
    private (float Intensity, float Yaw, float Pitch) _from, _to;
    private WeatherRoomConfig? _room;
    private int _areaX, _areaZ, _areaW, _areaH;
    private readonly int[] _steps = { 1, 1, 1 };

    /// <summary>Whether the weather wanders within the room's ranges (opcode 78 turns it off and on).</summary>
    public bool Drifting = true;

    public IReadOnlyList<WeatherStreak> Streaks => _streaks;

    public void PresentTo(IPortableFieldPresentation? field, float unitsPerMetre, uint layerMask)
    {
        if (field == null) return;
        _lines.Clear();
        float inv = 1f / unitsPerMetre;
        foreach (var s in _streaks)
        {
            var head = new Vector3(s.Head.X * inv, -s.Head.Y * inv, -s.Head.Z * inv);
            var tail = new Vector3(s.Tail.X * inv, -s.Tail.Y * inv, -s.Tail.Z * inv);
            _lines.Add(new PortableLine(head, tail, s.BrightColour, s.DimColour));
        }
        field.DrawLines("weather", CollectionsMarshal.AsSpan(_lines), additive: true, layerMask: layerMask);
    }

    public void Room(WeatherRoomConfig? weather)
    {
        _room = weather;
        _areaX = _areaZ = _areaW = _areaH = 0;
        _type = 0;
        _capacity = 0;
        _streaks.Clear();
        if (weather is not { } w) return;
        (_areaX, _areaZ, _areaW, _areaH) = (w.AreaX, w.AreaZ, w.AreaWidth, w.AreaHeight);
        Start(w.Type, w.IntensityLow, w.DirectionLow, w.PitchLow, 0);
    }

    public void LoadRoomFromJson(JsonObject? weather)
    {
        if (weather == null || weather["area"] is not JsonArray area || area.Count < 4) { Room(null); return; }
        (int Low, int High) Range(string key)
        {
            if (weather[key] is not JsonArray range || range.Count < 2) return (0, 0);
            int a = range[0]?.GetValue<int>() ?? 0, b = range[1]?.GetValue<int>() ?? 0;
            return (Math.Min(a, b), Math.Max(a, b));
        }
        var rates = weather["rates"] as JsonArray;
        int Rate(int i) => rates != null && i < rates.Count ? rates[i]?.GetValue<int>() ?? 3 : 3;
        var intensity = Range("intensity");
        var direction = Range("direction");
        var pitch = Range("pitch");
        Room(new WeatherRoomConfig(
            weather["type"]?.GetValue<int>() ?? 0,
            area[0]?.GetValue<int>() ?? 0, area[1]?.GetValue<int>() ?? 0, area[2]?.GetValue<int>() ?? 0, area[3]?.GetValue<int>() ?? 0,
            intensity.Low, intensity.High, direction.Low, direction.High, pitch.Low, pitch.High,
            Rate(0), Rate(1), Rate(2)));
    }

    /// <summary>Opcode 77: the weather's kind and intensity (0-15), its wind direction and fall angle, over some frames.</summary>
    public void Set(int kind, int intensity, int direction, int pitch, int frames) => Start(kind, intensity, direction, pitch, frames);

    public void Clear()
    {
        _type = 0;
        _capacity = 0;
        _room = null;
        _streaks.Clear();
    }

    private void Start(int kind, int intensity, int direction, int pitch, int frames)
    {
        if (kind != _type || _capacity == 0)
        {
            _type = kind;
            int tiles = Math.Max(0, _areaW / 128) * Math.Max(0, _areaH / 128);
            _capacity = kind == 0 || _areaW <= 0 || _areaH <= 0 ? 0 : Math.Clamp(tiles / (kind == 4 ? 2 : 4), 4, MaximumDrops);
            for (int i = 0; i < _capacity; i++) Respawn(i, true);
        }
        _from = (_intensity, _yaw, _pitch);
        _to = (intensity, direction, pitch);
        _tick = 0;
        _frames = frames;
        if (frames == 0) (_intensity, _yaw, _pitch) = _to;
    }

    private float NextRange(float min, float max) => min + (float)_random.NextDouble() * (max - min);

    private void Respawn(int i, bool anywhere)
    {
        float x = _areaX + NextRange(0, Math.Max(1, _areaW));
        float z = _areaZ + NextRange(0, Math.Max(1, _areaH));
        float y = _type == 4 ? NextRange(512, 1024) : anywhere ? NextRange(-2560, 0) : NextRange(-2560, -2048);
        _drops[i] = new Vector3(x, y, z);
        _emberSpeeds[i] = (_random.Next(0, 16) + 8) * 2;
    }

    /// <summary>Advances one 30 Hz frame of weather and refreshes <see cref="Streaks"/>.</summary>
    public void Step()
    {
        _time++;
        if (_tick < _frames)
        {
            _tick++;
            float t = _tick / (float)_frames;
            _intensity = _from.Intensity + (_to.Intensity - _from.Intensity) * t;
            _yaw = _from.Yaw + (_to.Yaw - _from.Yaw) * t;
            _pitch = _from.Pitch + (_to.Pitch - _from.Pitch) * t;
        }
        else if (Drifting && _room is { } room) Drift(room);

        float scale = Math.Clamp(_intensity * 6, 12, 90), speed = scale * 1.75f;
        static float Unit(float a) => a * MathF.Tau / 4096f;
        var wind = new Vector3(MathF.Sin(Unit(_yaw)) * MathF.Cos(Unit(_pitch)), MathF.Sin(Unit(_pitch)), -MathF.Cos(Unit(_yaw)) * MathF.Cos(Unit(_pitch))) * speed;
        int active = _type == 0 ? 0 : Math.Min(_capacity, Math.Max((int)(_intensity * 8), 4));
        _streaks.Clear();
        for (int i = 0; i < active; i++)
        {
            if (_type == 4)
            {
                _drops[i].Y -= _emberSpeeds[i];
                if (_drops[i].Y < -1024) Respawn(i, false);
                _streaks.Add(new WeatherStreak(_drops[i], _drops[i] + new Vector3(0, 192, 0), Ember: true));
            }
            else
            {
                _drops[i] += wind;
                if (_drops[i].Y > 0) Respawn(i, false);
                _streaks.Add(new WeatherStreak(_drops[i], _drops[i] - wind, Ember: false));
            }
        }
    }

    private void Drift(WeatherRoomConfig room)
    {
        int Mask(int rate) => DriftMasks[Math.Clamp(rate, 0, 3)];
        void Walk(ref float value, int low, int high, int rate, int step, int offset)
        {
            if (((_time + offset) & Mask(rate)) != 0) return;
            if (_random.Next(0, 8) < 3) _steps[step] = -_steps[step];
            value = Math.Clamp(value + _steps[step], low, high);
        }
        Walk(ref _yaw, room.DirectionLow, room.DirectionHigh, room.RateDirection, 0, 0);
        Walk(ref _pitch, room.PitchLow, room.PitchHigh, room.RatePitch, 2, 30);
        Walk(ref _intensity, room.IntensityLow, room.IntensityHigh, room.RateIntensity, 1, 60);
    }
}
