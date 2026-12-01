// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

public readonly record struct IntVector3(int X, int Y, int Z)
{
    public static IntVector3 operator +(IntVector3 a, IntVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
}

/// <summary>
/// A scripted geometry group animation (BATTLE.PRG 0x80092b04): position in 16ths of a map unit,
/// rotation in 4096ths of a turn, velocity/turning and damping.
/// </summary>
public sealed class RoomGroupScript
{
    public int Index, Group = -1, Pc, Counter, Bounces;
    public bool Running, Paused;
    public readonly List<(int Op, int[] Args)> Commands = new();
    public IntVector3 Position, Velocity, Rotation, Turning;
    public int Damping, TurnDamping;

    private static int Damp(int value, int damping) => value - value * damping / 16;

    private void Turn() => Rotation = new IntVector3((Rotation.X + Turning.X) & 0xFFF, (Rotation.Y + Turning.Y) & 0xFFF, (Rotation.Z + Turning.Z) & 0xFFF);

    public void Blast(int x, int y, int z, int reach, int damping)
    {
        int Axis(int position, int target)
        {
            int v = (short)(reach - Math.Abs(position / 16 - target));
            if (v <= 0) return 0;
            return (position - target * 16 >= 0 ? v : -v) / 4;
        }
        Velocity = new IntVector3(Axis(Position.X, x), Axis(Position.Y, y), Axis(Position.Z, z));
        Damping = damping + 1;
        Turning = new IntVector3((Velocity.X & 0x1F) - 16, (Velocity.Y & 0x3F) - 32, 0);
        TurnDamping = 0;
    }

    public bool Fall(Func<int, int, int, int> floor)
    {
        Position += Velocity;
        Turn();
        int ground = floor(Position.X / 16, Position.Y / 16, Position.Z / 16);
        if (ground < Position.Y / 16)
        {
            if (++Bounces >= 3 || Damping <= 0) { Bounces = 0; return false; }
            Position = Position with { Y = ground * 16 };
            Velocity = new IntVector3(Velocity.X / 2, Velocity.Y / -(Math.Abs(Damping) + 2), Velocity.Z / 2);
            Turning = new IntVector3(Turning.X / 2, Turning.Y / 2, Turning.Z / 2);
        }
        if (Damping != 0) Velocity = new IntVector3(Damp(Velocity.X, Damping), Velocity.Y, Damp(Velocity.Z, Damping));
        Velocity = Velocity with { Y = Velocity.Y + 16 };
        if (TurnDamping != 0) Turning = new IntVector3(Damp(Turning.X, TurnDamping), Damp(Turning.Y, TurnDamping), Damp(Turning.Z, TurnDamping));
        return true;
    }

    public void Drift()
    {
        Position += Velocity;
        Turn();
        if (Damping != 0) Velocity = new IntVector3(Damp(Velocity.X, Damping), Damp(Velocity.Y, Damping), Damp(Velocity.Z, Damping));
        if (TurnDamping != 0) Turning = new IntVector3(Damp(Turning.X, TurnDamping), Damp(Turning.Y, TurnDamping), Damp(Turning.Z, TurnDamping));
    }
}

/// <summary>A swinging geometry group (spring towards a target angle; settling reverses for the next start).</summary>
public sealed class RoomSwing
{
    public int Index, Group, Accel, Damping, Target, Start, Velocity, Angle, Speed;
    public string Axis = "y";
    public bool Running, Paused, Fresh, Pending;

    public void Settle()
    {
        Running = false;
        (Start, Target) = (Target, Start);
        Velocity = -Velocity;
        Accel = -Accel;
    }
}

/// <summary>A moving platform or lift (BATTLE.PRG 0x800f1ca0): its group, waypoints, legs, footprint and dip.</summary>
public sealed class MovingPlatform
{
    public int Group, Last, Target, Leg, Elapsed, DoorStop, Dip = 7;
    public long Attributes;
    public bool Off, Lift, Forward, Dwelling, Ridden;
    public Vector3 Position;
    public readonly List<(Vector3 Point, int Wait)> Waypoints = new();
    public readonly List<(Vector3 Velocity, int Frames)> Legs = new();
    public int MinX, MaxX, Top, MinZ, MaxZ;
    public bool HasFootprint;
}

/// <summary>
/// Authoritative 30 Hz room mechanics: scripted geometry groups, swinging doors/lids, and moving platforms/lifts.
/// </summary>
public sealed class RoomMechanics
{
    public static readonly int[] PlatformDip = { 8, 14, 16, 11, 7, 3, 1, 0 };

    public readonly List<RoomGroupScript> GroupScripts = new();
    public readonly List<RoomSwing> Swings = new();
    public readonly List<MovingPlatform> Platforms = new();

    public bool PlatformsFrozen { get; set; }
    public int PlatformHold { get; set; }

    public void Clear()
    {
        GroupScripts.Clear();
        Swings.Clear();
        Platforms.Clear();
        PlatformsFrozen = false;
        PlatformHold = 0;
    }

    public void LoadGroupScriptsFromJson(JsonArray? scripts, Func<int, IntVector3?>? initialPosition = null)
    {
        GroupScripts.Clear();
        if (scripts == null) return;
        foreach (var node in scripts)
        {
            if (node is not JsonObject record) continue;
            var groups = record["groups"] as JsonArray;
            int groupCount = groups?.Count ?? 0;
            for (int g = 0; g < Math.Max(1, groupCount); g++)
            {
                var script = new RoomGroupScript
                {
                    Index = record["index"]?.GetValue<int>() ?? 0,
                    Running = record["running"]?.GetValue<bool>() ?? false,
                    Group = g < groupCount ? groups![g]?.GetValue<int>() ?? -1 : -1,
                };
                if (record["commands"] is JsonArray commands)
                {
                    foreach (var cmdNode in commands)
                    {
                        if (cmdNode is not JsonObject entry) continue;
                        var list = entry["args"] as JsonArray;
                        var numbers = new int[list?.Count ?? 0];
                        for (int i = 0; i < numbers.Length; i++) numbers[i] = list![i]?.GetValue<int>() ?? 0;
                        script.Commands.Add((entry["op"]?.GetValue<int>() ?? 0, numbers));
                    }
                }
                if (initialPosition?.Invoke(script.Group) is { } pos) script.Position = pos;
                GroupScripts.Add(script);
            }
        }
    }

    public void LoadSwingsFromJson(JsonArray? swings, JsonArray? chests, Func<int, int> flagValue)
    {
        Swings.Clear();
        if (swings != null)
        {
            foreach (var node in swings)
            {
                if (node is not JsonObject record) continue;
                Swings.Add(new RoomSwing
                {
                    Index = record["index"]?.GetValue<int>() ?? 0,
                    Group = record["group"]?.GetValue<int>() ?? 0,
                    Axis = record["axis"]?.GetValue<string>() ?? "y",
                    Running = record["running"]?.GetValue<bool>() ?? false,
                    Fresh = true,
                    Accel = record["accel"]?.GetValue<int>() ?? 0,
                    Damping = record["damping"]?.GetValue<int>() ?? 0,
                    Target = record["target"]?.GetValue<int>() ?? 0,
                    Start = record["start"]?.GetValue<int>() ?? 0,
                    Velocity = record["velocity"]?.GetValue<int>() ?? 0,
                });
            }
        }
        if (chests != null)
        {
            foreach (var node in chests)
            {
                if (node is not JsonObject chest) continue;
                int index = chest["index"]?.GetValue<int>() ?? -1;
                if (index >= 0 && index < 0x40 && flagValue(0x3C0 + index) != 0)
                    OpenLid(chest["object"]?.GetValue<int>() ?? -1, true);
            }
        }
    }

    public void LoadPlatformsFromJson(JsonArray? platforms, int arrivalLevel)
    {
        Platforms.Clear();
        PlatformsFrozen = false;
        PlatformHold = 0;
        if (platforms != null)
        {
            static Vector3 ReadVec(JsonArray a) => new(a[0]?.GetValue<float>() ?? 0, a[1]?.GetValue<float>() ?? 0, a[2]?.GetValue<float>() ?? 0);
            foreach (var node in platforms)
            {
                if (node is not JsonObject record) continue;
                var platform = new MovingPlatform
                {
                    Group = record["group"]?.GetValue<int>() ?? 0,
                    Off = record["off"]?.GetValue<bool>() ?? false,
                    Lift = record["lift"]?.GetValue<bool>() ?? false,
                    Target = record["target"]?.GetValue<int>() ?? 0,
                    Forward = record["forward"]?.GetValue<bool>() ?? true,
                    Leg = record["leg"]?.GetValue<int>() ?? 0,
                    DoorStop = record["door_stop"]?.GetValue<int>() ?? 0,
                    Attributes = record["attributes"]?.GetValue<long>() ?? 0,
                    Position = record["start"] is JsonArray start ? ReadVec(start) : Vector3.Zero,
                };
                if (record["waypoints"] is JsonArray waypoints)
                    foreach (var wp in waypoints)
                        if (wp is JsonArray p && p.Count >= 4)
                            platform.Waypoints.Add((ReadVec(p), p[3]?.GetValue<int>() ?? 0));
                if (record["legs"] is JsonArray legs)
                    foreach (var lg in legs)
                        if (lg is JsonArray l && l.Count >= 4)
                            platform.Legs.Add((ReadVec(l), l[3]?.GetValue<int>() ?? 0));
                platform.Last = platform.Waypoints.Count - 1;
                if (record["footprint"] is JsonArray fp && fp.Count == 6)
                {
                    platform.HasFootprint = true;
                    (platform.MinX, platform.MaxX, platform.Top, platform.MinZ, platform.MaxZ) = (
                        fp[0]?.GetValue<int>() ?? 0, fp[1]?.GetValue<int>() ?? 0, fp[2]?.GetValue<int>() ?? 0,
                        fp[4]?.GetValue<int>() ?? 0, fp[5]?.GetValue<int>() ?? 0);
                }
                Platforms.Add(platform);
            }
        }
        ActivateArrivalPlatform(arrivalLevel);
    }

    public void ActivateArrivalPlatform(int arrivalLevel)
    {
        if (arrivalLevel < 2 || arrivalLevel - 2 >= Platforms.Count) return;
        var platform = Platforms[arrivalLevel - 2];
        int stop = platform.DoorStop;
        if (stop < 0 || stop >= platform.Waypoints.Count) return;
        platform.Off = false;
        platform.Position = platform.Waypoints[stop].Point;
        platform.Forward = stop < platform.Last;
        platform.Target = stop + (platform.Forward ? 1 : -1);
        platform.Leg = stop;
    }

    public void TriggerAnimation(int index, bool start)
    {
        foreach (var script in GroupScripts)
            if (script.Index == index)
            {
                if (start) { script.Running = true; script.Counter = 0; }
                else script.Paused = !script.Paused;
            }
        foreach (var swing in Swings)
            if (swing.Index == index)
            {
                if (start) { swing.Running = true; swing.Fresh = true; }
                else swing.Paused = !swing.Paused;
            }
    }

    public void OpenLid(int index, bool snap)
    {
        if (!snap)
            foreach (var script in GroupScripts)
                if (script.Index == index) { script.Pc = script.Counter = 0; script.Running = true; script.Paused = false; }
        foreach (var swing in Swings)
        {
            if (swing.Index != index) continue;
            if (!snap) { swing.Running = true; swing.Fresh = true; continue; }
            swing.Angle = swing.Target;
            swing.Pending = true;
            swing.Settle();
        }
    }

    public bool IsAnimationRunning(int index, int otherIndex = -1)
    {
        foreach (var swing in Swings) if ((swing.Index == index || swing.Index == otherIndex) && swing.Running) return true;
        foreach (var script in GroupScripts) if ((script.Index == index || script.Index == otherIndex) && script.Running) return true;
        return false;
    }

    public void StepGroupScripts(
        Func<int, int, int, int> floorHeight,
        Action<int, bool> setGroupHidden,
        Action<int> playRoomSound,
        Action<int> stopRoomSound,
        Action<int, Vector3, IntVector3> applyTransform)
    {
        foreach (var script in GroupScripts)
        {
            if (!script.Running || script.Paused) continue;
            for (int steps = 0; steps < 64 && script.Running; steps++)
            {
                if (script.Pc >= script.Commands.Count) { script.Running = false; break; }
                var (op, a) = script.Commands[script.Pc];
                int Arg(int i) => i < a.Length ? a[i] : 0;
                bool wait = false;
                switch (op)
                {
                    case 0:
                        script.Blast(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4));
                        break;
                    case 1:
                        script.Velocity = new IntVector3(Arg(0), Arg(1), Arg(2));
                        script.Damping = Arg(3);
                        script.Turning = new IntVector3(Arg(4), Arg(5), Arg(6));
                        script.TurnDamping = Arg(7);
                        break;
                    case 3: setGroupHidden(script.Group, true); break;
                    case 4: setGroupHidden(Arg(0), false); break;
                    case 10: setGroupHidden(Arg(0), true); break;
                    case 5:
                    {
                        bool moving = false;
                        if (Arg(1) == 1) moving = script.Fall(floorHeight);
                        else if (Arg(1) == 2) script.Drift();
                        if (Arg(0) == -32768) wait = moving;
                        else if (++script.Counter < Arg(0)) wait = true;
                        else script.Counter = 0;
                        break;
                    }
                    case 8:
                        script.Position = new IntVector3((Arg(0) & 0xFFFF) | Arg(1) << 16, (Arg(2) & 0xFFFF) | Arg(3) << 16, (Arg(4) & 0xFFFF) | Arg(5) << 16);
                        script.Rotation = new IntVector3(Arg(6) & 0xFFF, Arg(8) & 0xFFF, Arg(10) & 0xFFF);
                        break;
                    case 9:
                        TriggerAnimation(Arg(0), start: true);
                        break;
                    case 6:
                        playRoomSound(Arg(1));
                        break;
                    case 7:
                        stopRoomSound(Arg(1));
                        break;
                    case 11: script.Pc = Arg(0); continue;
                    case 12:
                        foreach (var other in GroupScripts)
                            if (other.Index == 0x40 + Arg(0)) { other.Pc = 0; other.Counter = 0; other.Running = true; }
                        break;
                }
                if (wait) break;
                script.Pc++;
            }
            applyTransform(script.Group, new Vector3(script.Position.X / 16f, script.Position.Y / 16f, script.Position.Z / 16f), script.Rotation);
        }
    }

    public void StepSwings(Func<int, bool> hasGroup, Action<RoomSwing> pose)
    {
        foreach (var swing in Swings)
        {
            if (swing.Pending && hasGroup(swing.Group)) { swing.Pending = false; pose(swing); }
            if (!swing.Running || swing.Paused) continue;
            if (swing.Fresh) { swing.Fresh = false; swing.Angle = swing.Start; swing.Speed = swing.Velocity; }
            swing.Angle += swing.Speed;
            swing.Speed += swing.Accel * 8;
            int apart = (swing.Angle - swing.Target) & 0xFFF;
            if (apart > 0x800) apart = 0x1000 - apart;
            bool settled = false;
            if (apart < Math.Abs(swing.Speed))
            {
                swing.Speed = -(swing.Speed >> Math.Clamp(swing.Damping, 0, 31));
                if (Math.Abs(swing.Speed) <= 32) { swing.Angle = swing.Target; settled = true; }
            }
            pose(swing);
            if (!settled) continue;
            swing.Settle();
        }
    }

    public (Vector3 Now, Vector3 Bound, int Waited, bool Off)? PlatformState(int index)
    {
        if (index < 0 || index >= Platforms.Count) return null;
        var platform = Platforms[index];
        var bound = platform.Waypoints.Count == 0 ? platform.Position : platform.Waypoints[Math.Clamp(platform.Target, 0, platform.Last)].Point;
        return (platform.Position + new Vector3(0, PlatformDip[platform.Dip], 0), bound, platform.Dwelling ? platform.Elapsed : -1, platform.Off);
    }

    public int PlatformUnder(Vector3 position)
    {
        for (int i = 0; i < Platforms.Count; i++)
        {
            var platform = Platforms[i];
            if (platform.Off || !platform.HasFootprint || platform.Waypoints.Count == 0) continue;
            float x = position.X - platform.Position.X, z = position.Z - platform.Position.Z;
            if (x >= platform.MinX && x <= platform.MaxX && z >= platform.MinZ && z <= platform.MaxZ &&
                Math.Abs(position.Y - (platform.Position.Y + platform.Top + PlatformDip[platform.Dip])) <= 16) return i;
        }
        return -1;
    }

    public float? PlatformTop(Vector3 position)
    {
        float? top = null;
        foreach (var platform in Platforms)
        {
            if (platform.Off || !platform.HasFootprint || platform.Waypoints.Count == 0) continue;
            float x = position.X - platform.Position.X, z = position.Z - platform.Position.Z;
            if (x < platform.MinX || x > platform.MaxX || z < platform.MinZ || z > platform.MaxZ) continue;
            float y = platform.Position.Y + platform.Top + PlatformDip[platform.Dip];
            if (y < position.Y - 256) continue;
            if (top == null || y < top) top = y;
        }
        return top;
    }

    public List<Vector3> PlatformPoints()
    {
        var points = new List<Vector3>();
        for (int i = 0; i < Platforms.Count; i++) if (PlatformState(i) is { Off: false } state) points.Add(state.Now);
        return points;
    }

    public void StepPlatforms(IFieldActorBody? ashley, Func<int, IEnumerable<IFieldActorBody>>? otherRiders, Action<int, Vector3> placeGroup)
    {
        if (PlatformsFrozen) return;
        if (PlatformHold > 0) { PlatformHold--; return; }
        for (int index = 0; index < Platforms.Count; index++)
        {
            var platform = Platforms[index];
            if (platform.Off || platform.Waypoints.Count < 2 || platform.Legs.Count == 0) continue;
            bool riding = false;
            if (ashley != null && platform.HasFootprint)
            {
                var pos = ashley.Position;
                float x = pos.X - platform.Position.X, z = pos.Z - platform.Position.Z;
                float top = platform.Position.Y + platform.Top + PlatformDip[platform.Dip];
                riding = x >= platform.MinX && x <= platform.MaxX && z >= platform.MinZ && z <= platform.MaxZ && Math.Abs(pos.Y - top) <= 16;
            }
            if (riding && !platform.Ridden && platform.Lift) platform.Dip = 0;
            platform.Ridden = riding;
            if (platform.Lift && !riding) continue;
            var before = platform.Position;
            var riders = otherRiders != null ? new List<IFieldActorBody>(otherRiders(index)) : null;
            if (platform.Dip < 7) platform.Dip++;
            if (!platform.Dwelling)
            {
                var (velocity, frames) = platform.Legs[platform.Leg % platform.Legs.Count];
                platform.Position += velocity;
                if (++platform.Elapsed >= frames)
                {
                    platform.Position = platform.Waypoints[Math.Clamp(platform.Target, 0, platform.Last)].Point;
                    platform.Elapsed = 0;
                    platform.Dwelling = true;
                    if (platform.Target == platform.DoorStop) platform.Attributes |= 1 << 14;
                }
            }
            else if (++platform.Elapsed >= platform.Waypoints[Math.Clamp(platform.Target, 0, platform.Last)].Wait)
            {
                int reached = platform.Target;
                platform.Elapsed = 0;
                platform.Dwelling = false;
                platform.Attributes &= ~(1 << 14);
                if (reached <= 0) platform.Forward = true;
                else if (reached >= platform.Last) platform.Forward = false;
                platform.Target = reached + (platform.Forward ? 1 : -1);
                platform.Leg = (platform.Leg + 1) % platform.Legs.Count;
            }
            var delta = platform.Position - before;
            if (riding && ashley != null) ashley.Position += delta;
            if (riders != null) foreach (var rider in riders) rider.Position += delta;
            placeGroup(platform.Group, platform.Position + new Vector3(0, PlatformDip[platform.Dip], 0));
        }
    }
}
