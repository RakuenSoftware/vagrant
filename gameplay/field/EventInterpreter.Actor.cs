// SPDX-License-Identifier: AGPL-3.0-only
using System.Numerics;
using System.Text.Json;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public abstract record EventActorCommand : FieldCommand;

public sealed record ActorSpawn(string Actor, int Character, int TileX, int TileZ, bool Virtual = false) : EventActorCommand;
public sealed record ActorDelete(string Actor) : EventActorCommand;
public sealed record ActorFlags(string Actor, int Flags, int Weapon) : EventActorCommand;
public sealed record ActorsShown(bool Shown) : EventActorCommand;
public sealed record ActorLook(string Actor, string? Target, Vector3? Point, int Speed) : EventActorCommand;
public sealed record ActorAttach(string Actor, string Target, int Bone) : EventActorCommand;
public sealed record ActorTint(string Actor, Vector3 Color) : EventActorCommand;
public sealed record ActorTrail(string Actor, int Part, bool On) : EventActorCommand;
public sealed record ActorMaterialise(string Actor, int State) : EventActorCommand;
public sealed record ActorFaceActor(string Actor, string Target, float Speed) : EventActorCommand;
public sealed record ActorFaceTile(string Actor, int TileX, int TileZ, float Speed) : EventActorCommand;
public sealed record ActorPath(string Actor, int X, int Z, bool Snap = false) : EventActorCommand;
public sealed record ActorTileFlags(string Actor, int Flag) : EventActorCommand;
public sealed record ActorMeasure(string Actor, string Target, int Unit, int Flag, bool Bearing) : EventActorCommand;
public sealed record ActorCollapse(string Actor, bool Animate) : EventActorCommand;
public sealed record ActorWeaponModel(string Actor, bool Own, string Asset) : EventActorCommand;
public sealed record ActorWeaponMode(string Actor, int Mode) : EventActorCommand;
public sealed record ActorRedraw(bool Drawn, int Set) : EventActorCommand;
public sealed record ActorRestore(string Actor) : EventActorCommand;
public sealed record ActorDefeated(string Actor, bool Defeated) : EventActorCommand;

public sealed partial class EventInterpreter
{
    private static FieldCommand? BindActor(string type, JsonElement args)
    {
        static Vector3 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        Vector3? OptionalPoint(string key) => args.TryGetProperty(key, out var value) ? Point(value) : null;
        float? OptionalFloat(string key) => args.TryGetProperty(key, out var value) ? value.GetSingle() : null;
        float Float(string key) => OptionalFloat(key) ?? 0;
        int Int(string key, int fallback = 0) => args.TryGetProperty(key, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : fallback;
        bool? OptionalBool(string key) => args.TryGetProperty(key, out var value) ? value.GetBoolean() : null;
        bool Bool(string key) => OptionalBool(key) ?? false;
        string Text(string key) => args.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
        string? OptionalText(string key) => args.TryGetProperty(key, out var value) ? value.GetString() : null;

        if (type == "actors.shown") return new ActorsShown(Bool("shown"));
        string actor = Text("actor");
        switch (type)
        {
            case "actor.turn":
                return new ActorTurn(actor, Float("heading"), Int("direction"), OptionalFloat("frames"), Float("frames_per_turn"));
            case "actor.glide":
                return new ActorGlide(actor, Point(args.GetProperty("destination")), Bool("relative"), Float("frames_per_unit"));
            case "actor.walk":
                return new ActorWalkTo(actor, Point(args.GetProperty("destination")), Bool("relative"),
                    OptionalFloat("heading"), Float("frames_per_unit"), Float("frames_per_turn"));
            case "actor.play":
            case "actor.queue":
                return new ActorClip(actor, Text("clip"), type == "actor.queue", OptionalBool("loop"),
                    Float("blend_seconds"), Float("start_seconds"));
            case "actor.shape":
                return new ActorReshape(actor, OptionalPoint("angles"), Bool("relative"),
                    Float("frames_per_turn"), OptionalPoint("scale"), Float("frames"));
            case "actor.sway":
                return new ActorSway(actor, Int("period"));
            case "actor.rim":
                return new ActorRimCommand(actor, OptionalPoint("offset") ?? Vector3.Zero, Float("push"),
                    OptionalPoint("tint") is { } tint ? new Vector4(tint, 1) : null);
            case "actor.wait":
                return new ActorWait(actor, (ActorActivity)Int("activity"));
            case "actor.spawn":
            {
                var tile = args.GetProperty("tile");
                return new ActorSpawn(actor, Int("character"), tile[0].GetInt32(), tile[1].GetInt32(), Bool("virtual"));
            }
            case "actor.delete":
                return new ActorDelete(actor);
            case "actor.flags":
                return new ActorFlags(actor, Int("flags"), Int("weapon", 2));
            case "actor.look":
                return new ActorLook(actor, OptionalText("target"), OptionalPoint("point"), Int("speed") is 0 ? 0x1000 : Int("speed"));
            case "actor.attach":
                return new ActorAttach(actor, Text("target"), Int("bone"));
            case "actor.tint":
                return new ActorTint(actor, Point(args.GetProperty("color")));
            case "actor.trail":
                return new ActorTrail(actor, Int("part"), Bool("on"));
            case "actor.materialise":
                return new ActorMaterialise(actor, Int("state"));
            case "actor.face_actor":
                return new ActorFaceActor(actor, Text("target"), Float("speed"));
            case "actor.face_tile":
            {
                var tile = args.GetProperty("tile");
                return new ActorFaceTile(actor, tile[0].GetInt32(), tile[1].GetInt32(), Float("speed"));
            }
            case "actor.path":
            {
                var point = args.GetProperty("position");
                return new ActorPath(actor, point[0].GetInt32(), point[1].GetInt32());
            }
            case "actor.tile_flags":
                return new ActorTileFlags(actor, Int("flag"));
            case "actor.measure":
                return new ActorMeasure(actor, Text("target"), Int("unit"), Int("flag"), Bool("bearing"));
            case "actor.collapse":
                return new ActorCollapse(actor, Bool("animate"));
            case "actor.weapon_model":
                return new ActorWeaponModel(actor, Bool("own"), Text("asset"));
            case "actor.weapon":
                return new ActorWeaponMode(actor, Int("mode"));
            case "actor.redraw":
                return new ActorRedraw(Bool("drawn"), Int("set"));
            case "actor.restore":
                return new ActorRestore(actor);
            case "actor.defeated":
                return new ActorDefeated(actor, Bool("defeated"));
            default:
                return null;
        }
    }
}
