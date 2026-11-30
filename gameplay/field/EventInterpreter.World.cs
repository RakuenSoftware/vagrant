// SPDX-License-Identifier: AGPL-3.0-only
using System.Numerics;
using System.Text.Json;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public abstract record EventWorldCommand : FieldCommand;

public sealed record RoomCutaway(bool Enabled) : EventWorldCommand;
public sealed record RoomFirstPerson(bool Enabled) : EventWorldCommand;
public sealed record RoomAnimation(int Index, bool Start) : EventWorldCommand;
public sealed record RoomPlatforms(bool? Frozen, int? Hold) : EventWorldCommand;
public sealed record RoomPlatform(int Platform, bool On) : EventWorldCommand;
public sealed record RoomGroup(int Group, bool Hidden) : EventWorldCommand;
public sealed record RoomSwapGroups(int First, int Second) : EventWorldCommand;
public sealed record TileBlock(int TileX, int TileZ, bool Blocked) : EventWorldCommand;
public sealed record PaletteTransform(string Scope, string Actor, int Op, Vector3 Delta, int Fade) : EventWorldCommand;
public sealed record WeatherDrift(bool On) : EventWorldCommand;
public sealed record WeatherSet(int Type, int Intensity, int Direction, int Strength, int Frames) : EventWorldCommand;
public sealed record SkyShow(bool Visible) : EventWorldCommand;
public sealed record SkyOffset(Vector2 Offset) : EventWorldCommand;
public sealed record SkyParallax(Vector2 Parallax) : EventWorldCommand;
public sealed record EffectPlay(string Actor, int Effect) : EventWorldCommand;
public sealed record EffectPart(int Part) : EventWorldCommand;
public sealed record EffectWait : EventWorldCommand;
public sealed record EffectStop : EventWorldCommand;

public sealed partial class EventInterpreter
{
    private static FieldCommand? BindWorld(string type, JsonElement args)
    {
        int Int(string key, int fallback = 0) => args.TryGetProperty(key, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : fallback;
        int? OptionalInt(string key) => args.TryGetProperty(key, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : null;
        float Float(string key, float fallback = 0) => args.TryGetProperty(key, out var value) ? value.GetSingle() : fallback;
        bool Bool(string key) => args.TryGetProperty(key, out var value) && value.GetBoolean();
        string Text(string key) => args.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

        switch (type)
        {
            case "room.cutaway": return new RoomCutaway(Bool("enabled"));
            case "room.first_person": return new RoomFirstPerson(Bool("enabled"));
            case "room.animation": return new RoomAnimation(Int("index"), Bool("start"));
            case "room.platforms":
                return new RoomPlatforms(OptionalInt("frozen") is int frozen ? frozen != 0 : null, OptionalInt("hold"));
            case "room.platform": return new RoomPlatform(Int("platform"), Bool("on"));
            case "room.group": return new RoomGroup(Int("group"), Bool("hidden"));
            case "room.swap_groups": return new RoomSwapGroups(Int("first"), Int("second"));
            case "tile.block":
            {
                var tile = args.GetProperty("tile");
                return new TileBlock(tile[0].GetInt32(), tile[1].GetInt32(), Bool("blocked"));
            }
            case "palette.transform":
            {
                var raw = args.GetProperty("delta");
                float unit = Float("unit", 31);
                var delta = new Vector3(raw[0].GetSingle(), raw[1].GetSingle(), raw[2].GetSingle()) / unit;
                return new PaletteTransform(Text("scope"), Text("actor"), Int("op"), delta, Int("fade"));
            }
            case "weather.drift": return new WeatherDrift(Bool("on"));
            case "weather.set": return new WeatherSet(Int("type"), Int("intensity"), Int("direction"), Int("strength", 1024), Int("frames"));
            case "sky.show": return new SkyShow(Bool("visible"));
            case "sky.offset": return new SkyOffset(new Vector2(Float("x"), Float("y")));
            case "sky.parallax": return new SkyParallax(new Vector2(Float("x"), Float("y")));
            case "effect.play": return new EffectPlay(Text("actor"), Int("effect"));
            case "effect.part": return new EffectPart(Int("part"));
            case "effect.wait": return new EffectWait();
            case "effect.stop": return new EffectStop();
            default: return null;
        }
    }
}
