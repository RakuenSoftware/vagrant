// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class EffectSimulationContracts
{
    public static void Check()
    {
        // Curve sampling wraps negative and positive ticks; id 0 returns 0.
        var curves = new[] { new[] { 10, 20, 30 } };
        if (EffectCurves.Sample(curves, 0, 5) != 0 || EffectCurves.Sample(curves, 1, 4) != 20 || EffectCurves.Sample(curves, 1, -1) != 30)
            throw new InvalidOperationException("EffectCurves.Sample wrapping mismatch.");

        // Cubic spline interpolates control points at u=0 (p1) and u=4096 (p2).
        if (EffectCurves.Cubic(0, 100, 200, 300, 0) != 100 || EffectCurves.Cubic(0, 100, 200, 300, 4096) != 200)
            throw new InvalidOperationException("EffectCurves.Cubic endpoint interpolation mismatch.");

        // Envelope linearly interpolates segments and returns -1 past the end.
        var envelopes = new[] { new[] { 4, 0, 0, 100 } };
        if (EffectCurves.Envelope(envelopes, 0, 0) != 0 || EffectCurves.Envelope(envelopes, 0, 2) != 50
            || EffectCurves.Envelope(envelopes, 0, 4) != 100 || EffectCurves.Envelope(envelopes, 0, 5) != -1)
            throw new InvalidOperationException("EffectCurves.Envelope interpolation/termination mismatch.");

        // Rotate: 1024 (quarter turn) around Y sends (0, 0, 1) to (1, 0, 0).
        var turned = EffectCurves.Rotate(new Vector3(0, 0, 1), new Vector3(0, 1024, 0));
        if (MathF.Abs(turned.X - 1f) > 0.01f || MathF.Abs(turned.Z) > 0.01f)
            throw new InvalidOperationException($"EffectCurves.Rotate quarter turn mismatch: {turned}.");

        // EffectShake: triggers channel 0, produces non-zero shake during envelope, and clears once envelope ends.
        var shake = new EffectShake();
        // mask=1 (ch0), env=0, gain=64, speed=32, jitter=0
        uint word = 1u | (0u << 4) | (64u << 9) | (32u << 17);
        shake.Trigger(word, curves, _ => 0);
        int Sin(int a) => (int)(MathF.Sin(a * MathF.Tau / 4096f) * 4096f);
        shake.Step(envelopes, curves, Sin, _ => 0); // time=0, v=0, phase->32
        shake.Step(envelopes, curves, Sin, _ => 0); // time=1, v=25, phase=32 (sin(1024)=4096)
        if (shake.Current.X <= 0f || shake.MostShake <= 0f)
            throw new InvalidOperationException($"EffectShake did not produce positive shake: {shake.Current}.");
        for (int i = 0; i < 6; i++) shake.Step(envelopes, curves, Sin, _ => 0);
        if (shake.Current != Vector4.Zero)
            throw new InvalidOperationException("EffectShake did not clear after envelope ended.");

        // EffectParticle physics + sprite program (frame 3 for 4 ticks, then loop, then stop).
        var programs = new[]
        {
            new uint[]
            {
                (0u << 28) | (1u << 24) | (4u << 16) | 3u, // frame 3, time 4, layer 1
                (3u << 28),                                 // stop
            },
        };
        var p = new EffectParticle { Mass = 4096, GravityScale = 4096, Force = new Vector3(1, 0, 0), Program = 0 };
        p.StepPhysics(new Vector3(0, 10, 0), dragNow: 0);
        if (MathF.Abs(p.Velocity.X - 1f) > 0.01f || MathF.Abs(p.Velocity.Y - 10f) > 0.01f || p.Position != p.Velocity)
            throw new InvalidOperationException($"EffectParticle.StepPhysics mismatch: pos={p.Position}, vel={p.Velocity}.");
        p.StepProgram(programs);
        if (p.Frame != 3 || p.Layer != 1 || p.Stopped)
            throw new InvalidOperationException("EffectParticle.StepProgram did not load frame 3.");
        p.StepProgram(programs); // TimeLeft 2 -> 0
        p.StepProgram(programs); // hits stop opcode 3
        if (!p.Stopped) throw new InvalidOperationException("EffectParticle.StepProgram did not stop on opcode 3.");

        // BuildSplineControls, EvaluatePath (linear & spline), SampleSpawnShape.
        var (c1, c2) = EffectCurves.BuildSplineControls(
            Vector3.Zero, new Vector3(0, 0, 256), reversed: false, packed: 0x0080, shape: 0x8800,
            a => (int)(MathF.Cos(a * MathF.Tau / 4096f) * 4096f),
            a => (int)(MathF.Sin(a * MathF.Tau / 4096f) * 4096f),
            () => 0);
        var linearMid = EffectCurves.EvaluatePath(
            Vector3.Zero, new Vector3(100, 0, 0), false, spline: false, easeMode: 0, curveId: 0,
            tick: 5, limit: 10, c1, c2, curves, a => (int)(MathF.Cos(a * MathF.Tau / 4096f) * 4096f));
        if (linearMid.X != 50) throw new InvalidOperationException($"EvaluatePath linear midpoint expected 50, got {linearMid.X}.");

        var boxPt = EffectCurves.SampleSpawnShape(1, new Vector3(10, 20, 30), 0f, surface: true, sides: 0,
            () => 0.75f, () => 0f, (lo, _) => lo);
        if (boxPt.X != 10f) throw new InvalidOperationException($"SampleSpawnShape surface box expected X=10, got {boxPt}.");

        // EffectScriptVm + EffectCameraMove + PickActorSound.
        var camMove = new EffectCameraMove();
        camMove.Start(Vector3.Zero, Vector3.Zero, Vector3.Zero, new Vector3(100, 0, 0), 2, returningHome: true);
        int Cos(int a) => (int)MathF.Round(MathF.Cos(a * MathF.Tau / 4096f) * 4096f);
        camMove.Step(Cos);
        camMove.Step(Cos);
        if (camMove.Current is not { } mid || MathF.Abs(mid.Target.X - 50f) > 2f)
            throw new InvalidOperationException($"EffectCameraMove midpoint expected ~50, got {camMove.Current}.");
        camMove.Step(Cos);
        if (camMove.Current != null)
            throw new InvalidOperationException("EffectCameraMove returningHome did not clear Current when done.");

        int lastSound = 4;
        int picked = EffectScriptVm.PickActorSound(4, ref lastSound, _ => 0);
        if (picked == 4 || picked < 4 || picked > 6)
            throw new InvalidOperationException($"PickActorSound did not avoid repeating last sound 4: got {picked}.");

        // Bytecode: op 16 (var[0]=7), op 32 (fire var[0]), op 35 (release), op 0 (yield to pc=9), op 3 (end).
        byte[] script = { 16, 0, 7, 0, 32, 0, 35, 0, 10, 0, 3 };
        int pc = 0; bool ended = false; var vars = new int[4];
        var host = new StubEffectHost();
        EffectScriptVm.Run(script, ref pc, ref ended, vars, true, new int[4], host);
        if (ended || pc != 10 || host.FiredEmitter != 7 || !host.Released)
            throw new InvalidOperationException($"EffectScriptVm tick 1 mismatch: pc={pc}, ended={ended}, fired={host.FiredEmitter}.");
        EffectScriptVm.Run(script, ref pc, ref ended, vars, true, new int[4], host);
        if (!ended) throw new InvalidOperationException("EffectScriptVm did not end on opcode 3.");

        Console.WriteLine("EFFECT_SIMULATION_CONTRACTS_OK: curves, cubic splines, anchor paths, spawn shapes, envelopes, GTE rotate, camera shake/move, particle physics/programs and EffectScriptVm without Godot");
    }

    private sealed class StubEffectHost : IEffectScriptHost
    {
        public int FiredEmitter = -1;
        public bool Released;
        public int Mode { get; set; }
        public int ParticleCount => 0;
        public int RendererCount => 0;
        public bool TimelineDone => true;
        public int PendingCount => 0;
        public void SpawnSibling(int pc) { }
        public void LoadTimeline(int index) { }
        public void ClearTimeline() { }
        public void RunTimeline(int childAt) { }
        public void InitAnchors() { }
        public void UpdateAnchors() { }
        public void TickRenderers() { }
        public void FireEmitter(int emitter) => FiredEmitter = emitter;
        public void TickParticles() { }
        public void UpdateForces() { }
        public void SetEmitterAnchors(int emitter, int a, int b, int c) { }
        public void OnReleased() => Released = true;
        public void DecrementParentChildren() { }
    }
}
