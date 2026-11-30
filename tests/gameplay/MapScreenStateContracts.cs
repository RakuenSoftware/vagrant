// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class MapScreenStateContracts
{
    public static void Check()
    {
        var middle = MapScreenState.ComputeMiddle(new[] { new Vector3(-20, -10, 0), new Vector3(40, 30, 60) });
        if (middle != new Vector3(10, 30, 30))
            throw new InvalidOperationException($"Unexpected room middle: {middle}.");

        var state = new MapScreenState();
        var rooms = new[]
        {
            new MapRoomNode(Next: 1, Prev: 2, Visited: true, Middle: new Vector3(0, 0, 0)),
            new MapRoomNode(Next: 2, Prev: 0, Visited: false, Middle: new Vector3(200, 0, 0)),
            new MapRoomNode(Next: 0, Prev: 1, Visited: true, Middle: new Vector3(160, 0, 0)),
        };
        var areas = new[] { 1, 4 };
        state.Open(fieldYaw: 512f);
        state.LoadArea(scene: 1, rooms, ashleyRoom: 0, enteredMarker: 2);
        if (state.Yaw != 1536f || state.Pitch != 568f || state.Distance != 768f || state.Chosen != 0)
            throw new InvalidOperationException("MapScreenState.Open/LoadArea did not initialize view.");

        // Step slides map in (+64/frame) and UI (+16/frame).
        var sounds = new List<int>();
        state.Step(_ => false, _ => false, areas, 512f, s => sounds.Add(s), null);
        if (state.Slide != -320 || state.UiSlide != -112 || state.Commands != 0)
            throw new InvalidOperationException($"Unexpected slide/UI state: slide={state.Slide}, ui={state.UiSlide}.");

        // R1 skips unvisited room 1 and lands on room 2, easing centre by 160/8 = 20 units.
        state.Step(b => b == "ps_r1", _ => false, areas, 512f, s => sounds.Add(s), null);
        if (state.Chosen != 2 || MathF.Abs(state.Centre.X - 20f) > 0.01f || !sounds.Contains(0xB))
            throw new InvalidOperationException($"R1 room stepping/easing failed: chosen={state.Chosen}, centre={state.Centre}.");

        // L2 + right/up rotates yaw and pitch; R2 + up zooms in.
        state.Step(_ => false, b => b is "ps_l2" or "ps_right" or "ps_up", areas, 512f, null, null);
        if (state.Commands != 3 || state.Yaw != 1600f || state.Pitch != 632f)
            throw new InvalidOperationException("L2 rotation failed.");
        state.Step(_ => false, b => b is "ps_r2" or "ps_up", areas, 512f, null, null);
        if (state.Commands != 2 || state.Distance != 752f)
            throw new InvalidOperationException("R2 zoom failed.");

        // Circle opens area picker; down + circle switches area and resets slide.
        int switched = -1;
        state.Step(b => b == "ps_circle", _ => false, areas, 512f, null, null);
        if (!state.Picking || state.Pick != 0) throw new InvalidOperationException("Circle did not open area picker.");
        state.Step(b => b == "ps_down", _ => false, areas, 512f, null, null);
        state.Step(b => b == "ps_circle", _ => false, areas, 512f, null, a => switched = a);
        if (state.Picking || switched != 4 || state.Slide != -384)
            throw new InvalidOperationException($"Area switch failed: picking={state.Picking}, switched={switched}, slide={state.Slide}.");

        // Start resets view; Cross exits with 1.
        state.Step(b => b == "ps_start", _ => false, areas, 512f, null, null);
        if (state.Chosen != 0 || state.Distance != 768f || state.PanX != 0f)
            throw new InvalidOperationException("Start did not reset map view.");
        int exit = state.Step(b => b == "ps_cross", _ => false, areas, 512f, null, null);
        if (exit != 1) throw new InvalidOperationException("Cross did not exit map screen.");

        // View transform puts the map origin at Z = Distance (768).
        var originView = state.View(Vector3.Zero);
        if (MathF.Abs(originView.Z - 768f) > 0.1f || MathF.Abs(originView.X) > 0.1f || MathF.Abs(originView.Y) > 0.1f)
            throw new InvalidOperationException($"Map origin did not project to (0, 0, 768): {originView}.");

        // Depth cue: 0 at <= 768, 1 at >= 3840.
        if (MapScreenState.DepthCueFactor(768f) != 0f || MapScreenState.DepthCueFactor(3840f) != 1f)
            throw new InvalidOperationException("DepthCueFactor boundary mismatch.");

        Console.WriteLine("MAP_SCREEN_STATE_CONTRACTS_OK: orbit, zoom, pan, room stepping, area picker, view math and depth cue without Godot");
    }
}
