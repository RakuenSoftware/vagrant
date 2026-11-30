// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;
using Wol.Games.Vagrant.Field;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>Godot <see cref="Wol.Engine.World.FieldScene"/> line presenter for <see cref="WeatherState"/>.</summary>
public sealed class EventRain
{
    private readonly WeatherState _state = new();
    private readonly List<Wol.Engine.World.FieldLine> _lines = new();

    public bool Drifting { get => _state.Drifting; set => _state.Drifting = value; }
    public Wol.Engine.World.FieldScene? Scene;

    public void Room(GDictionary? weather)
    {
        if (weather == null) { _state.Room(null); Draw(); return; }
        var area = weather["area"].AsGodotArray();
        (int Low, int High) Range(string key)
        {
            if (weather.GetValueOrDefault(key).VariantType != Variant.Type.Array) return (0, 0);
            var range = weather[key].AsGodotArray();
            return (Math.Min(range[0].AsInt32(), range[1].AsInt32()), Math.Max(range[0].AsInt32(), range[1].AsInt32()));
        }
        var rates = weather.GetValueOrDefault("rates", new GArray()).AsGodotArray();
        int Rate(int i) => i < rates.Count ? rates[i].AsInt32() : 3;
        var intensity = Range("intensity");
        var direction = Range("direction");
        var pitch = Range("pitch");
        _state.Room(new WeatherRoomConfig(
            weather["type"].AsInt32(), area[0].AsInt32(), area[1].AsInt32(), area[2].AsInt32(), area[3].AsInt32(),
            intensity.Low, intensity.High, direction.Low, direction.High, pitch.Low, pitch.High,
            Rate(0), Rate(1), Rate(2)));
    }

    public void Set(int kind, int intensity, int direction, int pitch, int frames) => _state.Set(kind, intensity, direction, pitch, frames);

    public void Step()
    {
        _state.Step();
        Draw();
    }

    private void Draw()
    {
        _lines.Clear();
        foreach (var streak in _state.Streaks)
        {
            var head = new Vector3(streak.Head.X, streak.Head.Y, streak.Head.Z);
            var tail = new Vector3(streak.Tail.X, streak.Tail.Y, streak.Tail.Z);
            var (bright, dim) = streak.Ember ? (Color.Color8(192, 64, 64), Color.Color8(32, 8, 32)) : (Color.Color8(96, 96, 128), Color.Color8(32, 32, 100));
            float level = streak.Ember ? 1 : 0.5f;
            _lines.Add(new(EventActor.RetailSpace * head, EventActor.RetailSpace * tail, bright * level, dim * level));
        }
        Scene?.DrawLines("weather", System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_lines), true, FieldView.EffectLayer);
    }

    public void Clear() { _state.Clear(); Draw(); }
}
