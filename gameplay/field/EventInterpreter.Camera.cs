// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using System.Text.Json;
using Wol.Engine.World;
using Wol.Games.Vagrant.Installation;

namespace Wol.Games.Vagrant.Field;

public sealed record CameraStageBone(CameraPart Part, string Actor, int Bone, Vector3 Offset, bool Local) : FieldCommand;
public sealed record CameraLens(bool Near, int Distance) : FieldCommand;
public sealed record CameraPitch(float Pitch) : FieldCommand;
internal sealed record CameraGameplay(bool Enabled) : FieldCommand;
public sealed record CameraReturn(bool Automatic, bool Immediate, int Yaw, int Distance) : FieldCommand;

/// <summary>The authored speeds of a paced guide, in source frames per thousand map units.</summary>
public readonly record struct CameraGuidePace(CameraPart Part, int? EyeFrames, int? TargetFrames, bool Both, int Fallback)
{
    /// <summary>Resolves the duration from current-to-staged camera distances in field units.</summary>
    public int Frames(float eyeDistance, float targetDistance)
    {
        // Retail truncates each component to a byte before averaging and starts even a zero-length move.
        int eye = (int)((EyeFrames ?? Fallback) * (eyeDistance * MapConversion.UnitsPerMetre) / 1000) & 0xff;
        int target = (int)((TargetFrames ?? Fallback) * (targetDistance * MapConversion.UnitsPerMetre) / 1000) & 0xff;
        int frames = Both && EyeFrames.HasValue && TargetFrames.HasValue ? (eye + target) >> 1
            : Part == CameraPart.Eye ? eye : target;
        return Math.Max(1, frames);
    }
}

public sealed partial class EventInterpreter
{
    private bool _returnSuppressed, _skipReturn;

    public bool GameplayCameraInEvent { get; private set; }

    private bool AllowsCameraReturn(CameraReturn handoff)
    {
        if (handoff.Automatic) return !_returnSuppressed && !ChainPending;
        // An event which switched to the gameplay camera passes over its next explicit handoff.
        if (_skipReturn)
        {
            _skipReturn = false;
            return false;
        }
        _returnSuppressed = true;
        return true;
    }

    private static FieldCommand? BindCamera(string type, JsonElement args, out CameraGuidePace? pace)
    {
        float Float(string key, float fallback = 0) => args.TryGetProperty(key, out var value) ? value.GetSingle() : fallback;
        static int Whole(JsonElement value) => value.TryGetInt32(out int integer) ? integer : (int)value.GetDouble();
        int Int(string key, int fallback = 0) => args.TryGetProperty(key, out var value) ? Whole(value) : fallback;
        bool Bool(string key) => args.TryGetProperty(key, out var value) && value.GetBoolean();
        string Text(string key) => args.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
        static Vector3 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        CameraPart part = Text("part") == "eye" ? CameraPart.Eye : CameraPart.Target;
        FieldCommand? camera = type switch
        {
            "camera.stage" => new CameraStage(part, Point(args.GetProperty("position"))),
            "camera.snap" => new CameraSnap(part),
            "camera.guide" => new CameraGuide(part, Text("path") switch
            {
                "radius" => CameraPathKind.Radius,
                "orbit" => CameraPathKind.Orbit,
                "turn" => CameraPathKind.Turn,
                "follow" => CameraPathKind.Follow,
                "actor" => CameraPathKind.Actor,
                _ => CameraPathKind.Line,
            }, Int("ease"), Float("frames", 1))
            {
                HeadingEase = Int("heading_ease"), DistanceEase = Int("distance_ease"), HeightEase = Int("height_ease"),
                Direction = Int("direction"), Turn = Float("turn"), DistanceScale = Float("distance_scale", 1),
                EndHeight = Float("end_height"), Actor = Text("actor"), Bone = args.TryGetProperty("bone", out var bone) ? Whole(bone) : null,
                Offset = args.TryGetProperty("offset", out var offset) ? Point(offset) : Vector3.Zero,
            },
            "camera.wait" => new CameraStillWait(Int("mask")),
            "camera.roll" => new CameraRollTo(Float("angle"), Int("direction"), Int("ease"), Float("frames")),
            "camera.projection" => new CameraProjectionTo(Float("value"), Int("ease"), Float("frames")),
            "camera.shake" => new CameraShake(Int("cycles"), Float("amplitude"), Point(args.GetProperty("eye_axes")),
                Point(args.GetProperty("target_axes")), (CameraShakeEnvelope)(Int("envelope") & 3), Float("frames")),
            "camera.anchor" => new CameraAnchorTo(Text("actor")),
            "camera.momentum" => new CameraMomentumOf(Bool("eye"), Bool("target")),
            "camera.stop" => new CameraStop(),
            "camera.curve" => new CameraCurveSet(Int("slot"), (CameraEaseShape)(Int("shape") & 3), Int("power")),
            "camera.stage_bone" => new CameraStageBone(Text("channel") == "eye" ? CameraPart.Eye : CameraPart.Target,
                Text("actor"), Int("bone"), Point(args.GetProperty("offset")), Bool("local")),
            "camera.lens" => Text("property") == "near"
                ? new CameraLens(true, Int("value", 64) is var near && near != 0 ? near : 64)
                : new CameraLens(false, Int("value", 32) is var far && far != 0 ? far * 128 : 4096),
            "camera.pitch" => new CameraPitch(Float("pitch")),
            "camera.gameplay" => new CameraGameplay(Bool("on")),
            "camera.return" => new CameraReturn(Bool("automatic"), Bool("immediate"), Int("yaw", -1), Int("distance")),
            _ => null,
        };

        pace = null;
        if (camera is CameraGuide && args.TryGetProperty("pace", out var mode))
        {
            var frames = args.GetProperty("pace_frames");
            pace = new CameraGuidePace(part, frames.TryGetProperty("eye", out var eye) ? Whole(eye) : null,
                frames.TryGetProperty("target", out var target) ? Whole(target) : null, mode.GetString() == "both", Int("frames"));
        }
        return camera;
    }
}
