// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Display;
using Wol.Engine.PS1;

namespace Wol.Games.Vagrant.Ending;

/// <summary>
/// Portable 60 Hz clock and host coordinator for <see cref="EndingPlayer"/> over <see cref="IPs1ScreenHost"/>.
/// Runs ENDING/ENDING.PRG frames, submits each frame to the screen host, and signals completion when credits end.
/// </summary>
public sealed class EndingSession
{
    private readonly Ps1GpuCanvas _canvas;
    private readonly IPs1ScreenHost _screen;
    private readonly EndingPlayer _player;
    private double _time;
    private bool _start;

    public int Frames => _player.Frames;
    public bool CreditsFinished { get; private set; }

    public EndingSession(Ps1GpuCanvas canvas, IPs1ScreenHost screen, Action<string>? warn = null)
    {
        _canvas = canvas;
        _screen = screen;
        _player = new EndingPlayer(canvas, warn);
    }

    public void Load(byte[] program, byte[] executable, Func<int, byte[]> illustration) =>
        _player.Load(program, executable, illustration);

    /// <summary>Advances the 60 Hz credits clock by <paramref name="delta"/> seconds; returns true on the frame credits finish.</summary>
    public bool Advance(double delta, bool startPressed)
    {
        if (CreditsFinished) return false;
        _start |= startPressed;
        _time += delta;
        while (_time >= EndingPlayer.FrameTime && !CreditsFinished)
        {
            _time -= EndingPlayer.FrameTime;
            bool done = _player.Step(_start);
            _canvas.EndFrame();
            _screen.Present(Ps1GpuCanvas.FrameWidth, Ps1GpuCanvas.FrameHeight, _canvas.Levels, _canvas.Pixels);
            _start = false;
            if (done)
            {
                CreditsFinished = true;
                return true;
            }
        }
        return false;
    }
}
