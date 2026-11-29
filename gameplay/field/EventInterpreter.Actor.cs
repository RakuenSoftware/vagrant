// SPDX-License-Identifier: AGPL-3.0-only
using System.Numerics;
using System.Text.Json;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public sealed partial class EventInterpreter
{
    private static ActorCommand? BindActor(string type, JsonElement args)
    {
        static Vector3 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        Vector3? OptionalPoint(string key) => args.TryGetProperty(key, out var value) ? Point(value) : null;
        float? OptionalFloat(string key) => args.TryGetProperty(key, out var value) ? value.GetSingle() : null;
        float Float(string key) => OptionalFloat(key) ?? 0;
        int Int(string key) => args.TryGetProperty(key, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : 0;
        bool? OptionalBool(string key) => args.TryGetProperty(key, out var value) ? value.GetBoolean() : null;
        string Text(string key) => args.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

        string actor = Text("actor");
        return type switch
        {
            "actor.turn" => new ActorTurn(actor, Float("heading"), Int("direction"), OptionalFloat("frames"), Float("frames_per_turn")),
            "actor.glide" => new ActorGlide(actor, Point(args.GetProperty("destination")), OptionalBool("relative") ?? false, Float("frames_per_unit")),
            "actor.walk" => new ActorWalkTo(actor, Point(args.GetProperty("destination")), OptionalBool("relative") ?? false,
                OptionalFloat("heading"), Float("frames_per_unit"), Float("frames_per_turn")),
            "actor.play" or "actor.queue" => new ActorClip(actor, Text("clip"), type == "actor.queue", OptionalBool("loop"),
                Float("blend_seconds"), Float("start_seconds")),
            "actor.shape" => new ActorReshape(actor, OptionalPoint("angles"), OptionalBool("relative") ?? false,
                Float("frames_per_turn"), OptionalPoint("scale"), Float("frames")),
            "actor.sway" => new ActorSway(actor, Int("period")),
            "actor.rim" => new ActorRimCommand(actor, OptionalPoint("offset") ?? Vector3.Zero, Float("push"),
                OptionalPoint("tint") is { } tint ? new Vector4(tint, 1) : null),
            "actor.wait" => new ActorWait(actor, (ActorActivity)Int("activity")),
            _ => null,
        };
    }
}
