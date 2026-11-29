// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class ConditionsAndPaletteContracts
{
    public static void Check()
    {
        // 1. RoomConditions: flag compare (op 3), tile rect (op 2), hostile count store (op 5), negation, local/global naming.
        var conditions = new RoomConditions();
        // op 3: B(0) = 0x20 (==) | (flag >> 6), B(1) = (flag & 0x3F) << 2, B(2) = value.
        // For flag 5 == 7: B(0) = 0x20, B(1) = 5 << 2 = 20, B(2) = 7.
        conditions.Load([
            new RoomCondition(Types: 0x20, EventId: 3, Local: true, Tests: [
                new RoomConditionTest(Op: 2, Bytes: [4, 5, 2, 2], Negate: false),
                new RoomConditionTest(Op: 3, Bytes: [0x20, 20, 7], Negate: false),
            ]),
            new RoomCondition(Types: 0x08, EventId: 42, Local: false, Tests: [
                new RoomConditionTest(Op: 5, Bytes: [4, 0, 0], Negate: true),
            ]),
        ]);
        var ctx = new FakeContext { AshleyTile = (5, 6), HostileCount = 0 };
        ctx.Flags[5] = 7;
        if (conditions.Evaluate(zone: 3, map: 1, type: 0x20, ctx) != "event_z003_m01_l3")
            throw new InvalidOperationException("RoomConditions did not trigger matching local event.");
        if (conditions.Evaluate(zone: 3, map: 1, type: 0x08, ctx) != "event_evt0042")
            throw new InvalidOperationException("RoomConditions did not trigger negated hostile-count global event.");

        // 2. PaletteTransforms: op 6 (greyscale + offset) over fade=4 (8 frames), and op 8 (restore to identity).
        var palettes = new PaletteTransforms();
        var state = palettes.Transform("room", op: 6, delta: new Vector3(0.5f, 0, 0), fade: 4);
        if (state.Frames != 8 || state.Scale != 1)
            throw new InvalidOperationException($"Expected 8-frame fade starting at scale 1, got {state.Frames} / {state.Scale}.");
        for (int i = 0; i < 8; i++) palettes.Step((_, _) => { });
        if (state.Scale != 0 || state.Grey != 1 || state.Offset != new Vector3(0.5f, 0, 0))
            throw new InvalidOperationException($"Palette op 6 did not finish at greyscale + offset ({state.Scale}, {state.Grey}, {state.Offset}).");
        palettes.Transform("room", op: 8, delta: Vector3.Zero, fade: 0);
        if (!state.Identity)
            throw new InvalidOperationException("Palette op 8 with fade 0 did not restore identity immediately.");

        // 3. StepMaterialise: appear (9 -> 10 -> 11) and vanish (6 -> 7 -> 8).
        var baseLight = new Vector3(128, 128, 128);
        var appear = new PaletteState();
        var s = PaletteTransforms.StepMaterialise(appear, 9, 0, baseLight);
        if (s.Mode != 10 || !s.SetTinted || s.Light != new Vector3(255, 255, 255) || appear.Floor != Vector3.One)
            throw new InvalidOperationException("Materialise mode 9 did not set white floor and full light.");
        for (int i = 0; i < 16 && !s.Done; i++) s = PaletteTransforms.StepMaterialise(appear, s.Mode, s.Frames, baseLight);
        if (!s.Done || s.HideActor || appear.Floor != Vector3.Zero)
            throw new InvalidOperationException("Materialise appear did not complete cleanly at mode 11.");

        var vanish = new PaletteState();
        s = (6, 0, false, false, false, null);
        for (int i = 0; i < 40 && !s.Done; i++) s = PaletteTransforms.StepMaterialise(vanish, s.Mode, s.Frames, baseLight);
        if (!s.Done || !s.HideActor || vanish.Add || vanish.Offset != Vector3.Zero)
            throw new InvalidOperationException("Materialise vanish did not hide actor and reset palette at mode 8.");

        // 4. StepDeathFade: warm drain to blue at frame 16, done at frame 24.
        var (midLight, midDone) = PaletteTransforms.StepDeathFade(baseLight, 16);
        var (endLight, endDone) = PaletteTransforms.StepDeathFade(baseLight, 24);
        if (midDone || midLight.X != 0 || midLight.Y != 0 || midLight.Z != 128 || !endDone || endLight != Vector3.Zero)
            throw new InvalidOperationException("StepDeathFade warm/cool drain mismatch.");

        Console.WriteLine("CONDITIONS_AND_PALETTE_CONTRACTS_OK: room event triggers, 30 Hz palette fades, materialise and death fade without Godot");
    }

    private sealed class FakeContext : IRoomConditionContext
    {
        public int[] Flags { get; } = new int[EventInterpreter.FlagCount];
        public (int X, int Z) AshleyTile { get; set; }
        public bool StandingStill { get; set; } = true;
        public int HostileCount { get; set; }
        public string ResolveActor(int value) => "slot:" + (value & 0x1F);
        public bool IsActorVisible(string id) => true;
        public int? HitPointPercent(string id) => 100;
        public bool IsActorMarked(string id) => false;
    }
}
