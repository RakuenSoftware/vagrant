// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using Godot;

namespace Wol.Games.Vagrant.Runtime;

/// <summary>
/// The console's pad on a touch screen.
/// </summary>
/// <remarks>
/// A phone has no pad, so the player presses the console's buttons on the screen. Each button gives the
/// same action a controller's button gives, so the game reads a touched button as it reads a controller.
/// The pad appears when the screen is touched and gives way when a controller is used, so a player with
/// both sees only the one they are using.
/// </remarks>
public partial class TouchPad : Control
{
    /// <summary>Where each button sits, as a fraction of the screen: the centre and its radius.</summary>
    private static readonly (string Action, Vector2 Centre, float Radius)[] Layout =
    {
        // The directional pad, on the left.
        ("ps_up", new Vector2(0.13f, 0.50f), 0.055f),
        ("ps_down", new Vector2(0.13f, 0.66f), 0.055f),
        ("ps_left", new Vector2(0.07f, 0.58f), 0.055f),
        ("ps_right", new Vector2(0.19f, 0.58f), 0.055f),
        // The face buttons, in a diamond, on the right.
        ("ps_triangle", new Vector2(0.87f, 0.50f), 0.050f),
        ("ps_cross", new Vector2(0.87f, 0.66f), 0.050f),
        ("ps_square", new Vector2(0.81f, 0.58f), 0.050f),
        ("ps_circle", new Vector2(0.93f, 0.58f), 0.050f),
        // The shoulder buttons, along the top: the console's own pair, and the second pair the
        // game reads for the map screen and for walking while the button is held.
        ("ps_l1", new Vector2(0.26f, 0.10f), 0.045f),
        ("ps_r1", new Vector2(0.74f, 0.10f), 0.045f),
        ("ps_l2", new Vector2(0.17f, 0.10f), 0.038f),
        ("ps_r2", new Vector2(0.83f, 0.10f), 0.038f),
        // The pair of small buttons, along the bottom.
        ("ps_select", new Vector2(0.45f, 0.93f), 0.035f),
        ("ps_start", new Vector2(0.55f, 0.93f), 0.035f),
    };

    /// <summary>Each button's action, and the number of fingers on it.</summary>
    private readonly Dictionary<string, int> _held = new();

    /// <summary>Whether the pad is on the screen.</summary>
    public bool Showing => Visible;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        // The pad never takes a touch from the game's own panels.
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventScreenTouch touch:
                if (touch.Pressed) Press(ButtonAt(touch.Position));
                else Release(ButtonAt(touch.Position));
                ShowPad();
                break;
            case InputEventJoypadButton or InputEventJoypadMotion:
                HidePad();
                break;
        }
    }

    /// <summary>The action a touch at <paramref name="position"/> presses, or an empty string.</summary>
    private string ButtonAt(Vector2 position)
    {
        foreach ((string action, Vector2 centre, float radius) in Layout)
        {
            float reach = radius * Size.Y;
            if (position.DistanceTo(centre * Size) <= reach) return action;
        }
        return "";
    }

    /// <summary>Presses the button that gives <paramref name="action"/>, if there is one.</summary>
    private void Press(string action)
    {
        if (action.Length == 0) return;
        _held[action] = _held.GetValueOrDefault(action) + 1;
        Input.ActionPress(action);
        QueueRedraw();
    }

    /// <summary>Releases the button that gives <paramref name="action"/>, if it is held.</summary>
    private void Release(string action)
    {
        if (action.Length == 0 || !_held.TryGetValue(action, out int fingers)) return;
        if (--fingers > 0) return;
        _held.Remove(action);
        Input.ActionRelease(action);
        QueueRedraw();
    }

    /// <summary>Shows the pad, or takes it away.</summary>
    private void ShowPad()
    {
        if (Visible) return;
        Visible = true;
        QueueRedraw();
    }

    /// <summary>Takes the pad away, and lets go of every button it holds.</summary>
    private void HidePad()
    {
        if (!Visible) return;
        foreach (string action in _held.Keys) Input.ActionRelease(action);
        _held.Clear();
        Visible = false;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!Showing) return;
        foreach ((string action, Vector2 centre, float radius) in Layout)
        {
            float reach = radius * Size.Y;
            Vector2 at = centre * Size;
            bool held = _held.ContainsKey(action);
            // The button's shape: a circle for the round ones, a rounded square for the rest.
            var colour = new Color(1, 1, 1, held ? 0.55f : 0.28f);
            DrawCircle(at, reach, colour);
            DrawArc(at, reach, 0, Mathf.Tau, 32, new Color(1, 1, 1, 0.55f), 2.0f, true);
        }
    }
}
