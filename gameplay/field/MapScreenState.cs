// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Wol.Games.Vagrant.Field;

/// <summary>Room topology and centre data needed by <see cref="MapScreenState"/>.</summary>
public readonly record struct MapRoomNode(int Next, int Prev, bool Visited, Vector3 Middle);

/// <summary>
/// Portable 30 Hz state machine, camera orbit/zoom/pan, room-stepping, area-picker and 3D view math for
/// Vagrant Story's area map screen (MENU/MENU5.PRG).
/// </summary>
public sealed class MapScreenState
{
    public const float Projection = 512f, CentreX = 144f, CentreY = 136f, FogNear = 768f;

    private readonly List<MapRoomNode> _rooms = new();

    public int Scene { get; private set; }
    public int Chosen { get; private set; }
    public int AshleyRoom { get; private set; } = -1;
    public int Entered { get; private set; } = -1;
    public int Frames { get; private set; }
    public int Slide { get; private set; } = -384;
    public int UiSlide { get; private set; } = -128;
    public Vector3 Centre { get; private set; }
    public float Yaw { get; private set; }
    public float Pitch { get; private set; } = 568f;
    public float Distance { get; private set; } = 768f;
    public float PanX { get; private set; }
    public float PanY { get; private set; }
    public bool Hidden { get; private set; }
    public int Commands { get; private set; } = 5;
    public bool Picking { get; private set; }
    public int Pick { get; private set; }

    /// <summary>Backdrop brightness as the map slides in (MENU5: (brightness + 128) / 2).</summary>
    public float BackdropShade => Slide < 0 ? 1f - 0.375f * (1f + Slide / 384f) : 0.625f;

    /// <summary>A room's middle: its x and z halfway across, its lowest y (MENU5 0x80105D2C).</summary>
    public static Vector3 ComputeMiddle(ReadOnlySpan<Vector3> points)
    {
        if (points.Length == 0) return Vector3.Zero;
        var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        var hi = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var p in points)
        {
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        return new Vector3(MathF.Truncate((lo.X + hi.X) / 2f), hi.Y, MathF.Truncate((lo.Z + hi.Z) / 2f));
    }

    /// <summary>Opens the map screen with MENU5's initial view angles and slide-in offsets.</summary>
    public void Open(float fieldYaw)
    {
        Yaw = 2048f - fieldYaw;
        Pitch = 568f;
        Distance = 768f;
        PanX = PanY = 0f;
        Slide = -384;
        UiSlide = -128;
        Frames = 0;
        Hidden = false;
        Picking = false;
        Commands = 5;
    }

    /// <summary>Loads an area's rooms and centres on Ashley's room, else the first visited room.</summary>
    public void LoadArea(int scene, IReadOnlyList<MapRoomNode> rooms, int ashleyRoom, int enteredMarker)
    {
        Scene = scene;
        _rooms.Clear();
        _rooms.AddRange(rooms);
        AshleyRoom = ashleyRoom;
        Entered = enteredMarker;
        int firstVisited = -1;
        for (int i = 0; i < _rooms.Count; i++)
            if (_rooms[i].Visited) { firstVisited = i; break; }
        Chosen = ashleyRoom >= 0 ? ashleyRoom : Math.Max(0, firstVisited);
        Centre = Chosen >= 0 && Chosen < _rooms.Count ? _rooms[Chosen].Middle : Vector3.Zero;
    }

    /// <summary>
    /// Steps one 30 Hz frame of the map screen. Returns 1 when Cross or Triangle exits back to the menu, 0 otherwise.
    /// </summary>
    public int Step(
        Func<string, bool> pressed,
        Func<string, bool> held,
        IReadOnlyList<int> visitedAreas,
        float fieldYaw,
        Action<int>? sound,
        Action<int>? onSwitchArea)
    {
        Frames++;
        if (Slide < 0) Slide = Math.Min(0, Slide + 64);
        if (UiSlide < 0) UiSlide = Math.Min(0, UiSlide + 16);

        if (Picking)
        {
            Commands = 5;
            int moved = (pressed("ps_down") ? 1 : 0) - (pressed("ps_up") ? 1 : 0);
            if (moved != 0 && visitedAreas.Count > 1)
            {
                Pick = (Pick + moved + visitedAreas.Count) % visitedAreas.Count;
                sound?.Invoke(MemoryCardState.SoundChange);
            }
            if (pressed("ps_circle") && Pick < visitedAreas.Count)
            {
                sound?.Invoke(MemoryCardState.SoundSelect);
                Picking = false;
                if (visitedAreas[Pick] != Scene)
                {
                    onSwitchArea?.Invoke(visitedAreas[Pick]);
                    Slide = -384;
                }
            }
            else if (pressed("ps_cross") || pressed("ps_triangle"))
            {
                sound?.Invoke(MemoryCardState.SoundLeave);
                Picking = false;
            }
            return 0;
        }

        if (pressed("ps_cross") || pressed("ps_triangle"))
        {
            sound?.Invoke(6);
            return 1;
        }
        if (pressed("ps_circle"))
        {
            sound?.Invoke(5);
            Picking = true;
            int idx = -1;
            for (int i = 0; i < visitedAreas.Count; i++)
                if (visitedAreas[i] == Scene) { idx = i; break; }
            Pick = Math.Max(0, idx);
            return 0;
        }
        if (pressed("ps_select")) Hidden = !Hidden;

        int was = Chosen;
        Commands = 0;
        if (held("ps_l2"))
        {
            Commands = 3;
            if (held("ps_left")) Yaw -= 64f;
            else if (held("ps_right")) Yaw += 64f;
            if (held("ps_down") && Pitch > 0f) Pitch -= 64f;
            else if (held("ps_up") && Pitch < 1024f) Pitch += 64f;
        }
        else if (held("ps_r2"))
        {
            Commands = 2;
            if (held("ps_up") && Distance > 512f) Distance -= 16f;
            else if (held("ps_down") && Distance < 1024f) Distance += 16f;
        }
        else if (pressed("ps_start"))
        {
            PanX = PanY = 0f;
            Distance = 768f;
            Pitch = 0x238;
            Yaw = 2048f - fieldYaw;
            Chosen = AshleyRoom >= 0 ? AshleyRoom : Chosen;
            Centre = Chosen >= 0 && Chosen < _rooms.Count ? _rooms[Chosen].Middle : Vector3.Zero;
        }
        else
        {
            if (held("ps_up") && PanY > -80f) PanY -= 4f;
            else if (held("ps_down") && PanY < 80f) PanY += 4f;
            if (held("ps_left") && PanX > -96f) PanX -= 4f;
            else if (held("ps_right") && PanX < 96f) PanX += 4f;
            if (!(held("ps_l1") && held("ps_r1")) && _rooms.Count > 0)
            {
                int step = pressed("ps_r1") ? 1 : pressed("ps_l1") ? -1 : 0;
                if (step != 0)
                {
                    int room = Chosen;
                    for (int n = 0; n < _rooms.Count; n++)
                    {
                        room = step > 0 ? _rooms[room].Next : _rooms[room].Prev;
                        if (room < 0 || room >= _rooms.Count) { room = Chosen; break; }
                        if (_rooms[room].Visited) break;
                    }
                    Chosen = room;
                    if (Chosen != was) sound?.Invoke(0xB);
                }
            }
        }

        // Ease centre toward chosen room's middle: 1/8 per frame, minimum 8 units.
        var target = Chosen >= 0 && Chosen < _rooms.Count ? _rooms[Chosen].Middle : Vector3.Zero;
        var left = target - Centre;
        static float Ease(float d) => MathF.Abs(d) < 8f ? d : MathF.Abs(d) > 128f ? MathF.Truncate(d / 8f) : MathF.Sign(d) * 8f;
        Centre += new Vector3(Ease(left.X), Ease(left.Y), Ease(left.Z));
        return 0;
    }

    /// <summary>The eye's view of a point (MENU5 0x80104558): yaw then pitch, about the eye on its sphere.</summary>
    public Vector3 View(Vector3 point)
    {
        float a = Yaw * MathF.Tau / 4096f, b = Pitch * MathF.Tau / 4096f;
        float sinA = MathF.Sin(a), cosA = MathF.Cos(a), sinB = MathF.Sin(b), cosB = MathF.Cos(b);
        var eye = new Vector3(sinA * Distance * cosB, -sinB * Distance, -cosA * Distance * cosB);
        var v = point - Centre - eye;
        var y = new Vector3(cosA * v.X + sinA * v.Z, v.Y, -sinA * v.X + cosA * v.Z);
        return new Vector3(y.X, cosB * y.Y - sinB * y.Z, sinB * y.Y + cosB * y.Z);
    }

    /// <summary>GTE depth-cue attenuation (0 at &lt;= FogNear, 1 at 5*FogNear).</summary>
    public static float DepthCueFactor(float z) =>
        Math.Clamp(1.25f * (1f - FogNear / MathF.Max(1f, z)), 0f, 1f);
}
