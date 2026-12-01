// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Wol.Engine.PS1;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Ending;
using Wol.Games.Vagrant.Field;

internal static class ScreenContracts
{
    private sealed class MemoryPs1Screen : IPs1ScreenHost
    {
        public bool Visible { get; set; } = true;
        public int Presents { get; private set; }
        public int LastWidth { get; private set; }
        public int LastHeight { get; private set; }
        public int LastLevels { get; private set; }

        public void Present(int width, int height, int levels, ReadOnlySpan<byte> pixels)
        {
            Presents++;
            LastWidth = width;
            LastHeight = height;
            LastLevels = levels;
            if (pixels.Length < width * height * levels * 4)
                throw new InvalidOperationException("Transfer buffer smaller than declared dimensions.");
        }

        public void Clear() => Presents = 0;
    }

    private sealed class FakeOverlay : IScreenOverlay
    {
        public string? LastLayerId { get; private set; }
        public OverlayLayer? LastLayer { get; private set; }
        public int AtlasesRegistered { get; private set; }
        public void SetDefocusQuads(float w, float h, IReadOnlyList<OverlayQuad> q) { }
        public void ClearDefocusQuads() { }
        public void SetBitmapGlyphs(string id, RasterImage? a, float w, float h, IReadOnlyList<OverlayGlyph> g, Rgba32? o = null) { }
        public void ClearBitmapGlyphs() { }
        public void SetFade(Rgba32 c, float a) { }
        public void ClearFade() { }
        public void SetCircles(IReadOnlyList<OverlayCircle> c) { }
        public void ClearCircles() { }
        public void RegisterAtlas(string id, RasterImage img) => AtlasesRegistered++;
        public void SetLayer(string id, OverlayLayer layer) { LastLayerId = id; LastLayer = layer; }
        public void ClearLayer(string id) { if (LastLayerId == id) LastLayer = null; }
    }

    public static void Check()
    {
        CheckHudLetteringLayout();
        CheckSystemBoxState();
        CheckResultsRenderer();
        CheckEndingSession();
        CheckWeaponTrails();
        CheckOverlayPresenters();
        Console.WriteLine("SCREEN_CONTRACTS_OK: HudLetteringLayout, SystemBoxState, ResultsRenderer, EndingSession, WeaponTrails and 2D OverlayLayer presenters without Godot");
    }

    private static void CheckHudLetteringLayout()
    {
        var widths = new int[96];
        var columns = new int[96];
        var kerning = new int[26 * 26];
        widths['A' - 32] = 8; columns['A' - 32] = 10; // even -> row 76
        widths['V' - 32] = 9; columns['V' - 32] = 21; // odd  -> row 86, col 20
        kerning[('A' - 'A') * 26 + ('V' - 'A')] = 2;

        var layout = new HudLetteringLayout(widths, columns, kerning);
        var glyphs = new List<OverlayGlyph>();
        float end = layout.Layout("AV", 10f, 20f, new Rgba32(255, 255, 255, 255), glyphs);
        if (glyphs.Count != 2 || glyphs[0].SrcX != 10 || glyphs[0].SrcY != 76 || glyphs[1].SrcX != 20 || glyphs[1].SrcY != 86)
            throw new InvalidOperationException("HudLetteringLayout produced unexpected glyph atlas coordinates.");
        if (MathF.Abs(glyphs[1].DestX - 16f) > 1e-4f || MathF.Abs(end - 25f) > 1e-4f || MathF.Abs(layout.Width("AV") - 15f) > 1e-4f)
            throw new InvalidOperationException("HudLetteringLayout kerning or total width mismatch.");
    }

    private static void CheckSystemBoxState()
    {
        var box = new SystemBoxState();
        box.Open(3, 1, centred: true);
        if (box.BoxTop != 203 || box.BandTop != 200 || box.HeaderRect.Width != 33)
            throw new InvalidOperationException("SystemBoxState 3-line CAUTION layout mismatch.");
        if (!box.SetText("No target in range!") || box.SetText("No target in range!"))
            throw new InvalidOperationException("SystemBoxState.SetText change detection failed.");
        if (box.TextTop != 210 || box.LineBaselineY(0) != 222)
            throw new InvalidOperationException("SystemBoxState single-line header offset mismatch.");
        box.Open(4, 2, centred: false);
        if (box.BoxTop != 190 || MathF.Abs(box.LineX(100f) - 16f) > 1e-4f)
            throw new InvalidOperationException("SystemBoxState 4-line left-aligned layout mismatch.");
    }

    private static void CheckResultsRenderer()
    {
        var canvas = new Ps1GpuCanvas();
        var renderer = new ResultsRenderer(canvas);
        var state = new ResultsState(() => 0x20);
        var reel = new (int, int)[16];
        for (int i = 0; i < 16; i++) reel[i] = (13, 2);
        state.Configure(new ResultsTables([10], [10], [0], [0L], [reel, reel, reel]));
        state.Open(12345, 50, 0, 100, 100, 100, ending: false);
        renderer.Compose(state);
        canvas.EndFrame();
        if (canvas.Levels < 1 || canvas.Pixels.Length != Ps1GpuCanvas.FrameWidth * canvas.ImageHeight * 4)
            throw new InvalidOperationException("ResultsRenderer failed to produce a valid PS1 canvas transfer buffer.");
    }

    private static void CheckEndingSession()
    {
        var canvas = new Ps1GpuCanvas();
        var screen = new MemoryPs1Screen();
        var session = new EndingSession(canvas, screen);
        // Advance 2 frames at 60 Hz against a loaded-empty EndingPlayer (no tasks -> immediately finishes after fade or runs frames).
        session.Advance(EndingPlayer.FrameTime * 2.5, startPressed: false);
        if (session.Frames != 2 || screen.Presents != 2 || screen.LastWidth != Ps1GpuCanvas.FrameWidth || screen.LastHeight != Ps1GpuCanvas.FrameHeight)
            throw new InvalidOperationException($"EndingSession presented {screen.Presents} frames (expected 2).");
    }

    private static void CheckWeaponTrails()
    {
        var trails = new WeaponTrails();
        trails.Add("ashley", 0x40, 128f, style: 17, rgb: (128, 64, 32));
        var quads = new List<TrailQuad>();
        for (int step = 0; step < 5; step++)
        {
            quads.Clear();
            trails.Step((_, _, len) => (new System.Numerics.Vector3(step * 10, 0, 0), new System.Numerics.Vector3(step * 10 - len, 0, 0)), quads);
        }
        if (quads.Count != 5 || !quads[0].Subtract || quads[0].Strip != 1)
            throw new InvalidOperationException($"WeaponTrails emitted {quads.Count} quads (expected 5, subtract=true, strip=1).");
        trails.EndAll();
        for (int i = 0; i < 9; i++)
        {
            quads.Clear();
            trails.Step((_, _, len) => (System.Numerics.Vector3.Zero, new System.Numerics.Vector3(-len, 0, 0)), quads);
        }
        if (trails.ActiveCount != 0)
            throw new InvalidOperationException("WeaponTrails did not retire ended trail after 8 frames.");
    }

    private static void CheckOverlayPresenters()
    {
        var layer = new OverlayLayer { VirtualWidth = 320f, VirtualHeight = 224f };
        var widths = new int[96];
        var columns = new int[96];
        for (int i = 0; i < 96; i++) { widths[i] = 6; columns[i] = i * 2; }
        var lettering = new HudLetteringLayout(widths, columns, new int[26 * 26]);

        var box = new SystemBoxState();
        box.Open(3, 1, centred: true);
        box.SetText("Test");
        box.Compose(layer, "labels", "system");
        if (layer.Commands.Count < 6) throw new InvalidOperationException("SystemBoxState.Compose emitted too few commands.");

        var bag = new GadgetBagPresenter();
        bag.Configure(lettering, new GadgetBagWords("GADGET BAG", ["WEAPON", "BLADE", "GRIP", "SHIELD", "ARMOR", "GEM", "MISC"], "/", "GET", "ALL", "END"));
        bag.Set([new GadgetBagEntry("Fandango", 0, 0, 1, "Sword", 4)], 0, [1, 0, 0, 0, 0, 0, 0]);
        bag.Compose(layer, "labels", "cursor", "system");
        if (layer.Commands.Count < 10) throw new InvalidOperationException("GadgetBagPresenter.Compose emitted too few commands.");

        var menu = new MenuListPresenter();
        menu.Configure(lettering);
        menu.Set(["ITEMS", "STATUS"], 0, header: "COMMAND", help: "Pick one");
        menu.Compose(layer, "labels", "cursor", "system");
        if (layer.Commands.Count < 8) throw new InvalidOperationException("MenuListPresenter.Compose emitted too few commands.");

        var mcState = new MemoryCardState();
        mcState.OpenLoad(false, i => $"T{i}");
        var mcPresenter = new MemoryCardPresenter();
        mcPresenter.Compose(layer, mcState, new MemoryCardSlotSummary?[5], hasBackdrop: true, "NO DATA", "NEW SAVE");
        if (layer.Commands.Count < 6) throw new InvalidOperationException("MemoryCardPresenter.Compose emitted too few commands.");

        var minimap = new MinimapState();
        minimap.Set(true, 0f, true);
        minimap.Step30Hz();
        minimap.ComposeArea(layer, [new MinimapRoomData(true, [new(0, 0, 0), new(64, 0, 0), new(64, 0, 64), new(0, 0, 64)], [(0, 1)], [(0, 1), (1, 2)], [(0, 1, 2, 3)], [], [(0, 0, 0)])], -1, _ => true, "cursor");
        if (layer.Commands.Count < 5 || minimap.FrameColours().Length != 5)
            throw new InvalidOperationException("MinimapState.ComposeArea emitted too few commands.");

        var hudState = new BattleHudState();
        hudState.SetValues(120, 200, 40, 80, 10, true, [(100, 100), (100, 100), (100, 100), (100, 100), (100, 100)]);
        hudState.Step30Hz();
        var hudPresenter = new BattleHudPresenter();
        hudPresenter.Compose(layer, hudState, lettering, [new HudDamageNumber(new(160, 100), 42, 0)], null, null, false, true, false, false);
        if (layer.Commands.Count < 15) throw new InvalidOperationException("BattleHudPresenter.Compose emitted too few commands.");

        var mapState = new MapScreenState();
        mapState.Open(0f);
        mapState.LoadArea(1, [new MapRoomNode(0, 0, true, Vector3.Zero)], 0, -1);
        var mapPresenter = new MapCanvasPresenter();
        mapPresenter.Compose(
            layer,
            mapState,
            [new MapCanvasRoom("Wine Cellar", true, [new(-64, 0, -64), new(64, 0, -64), new(64, 0, 64), new(-64, 0, 64)], [], [(0, 1, 2, 3)], [(0, 1)], [], [(0, 0, 0)])],
            [1],
            ["", "Wine Cellar"],
            ["Unknown"],
            ["BACK", "NEXT", "ROTATION", "ZOOM", "MENU"],
            lettering,
            hasBackdrop: true);
        if (layer.Commands.Count < 15) throw new InvalidOperationException("MapCanvasPresenter.Compose emitted too few commands.");

        var itemMenu = new ItemMenuPresenter();
        itemMenu.Enter();
        itemMenu.Set("ITEMS", ItemMenuPresenter.Options, "OPTIONS", "1/8", [new ItemMenuRow("EQUIP", -1, -1, "Equip gear")], 0, true);
        itemMenu.Compose(layer, lettering, stageShown: true, hasDigits: true, s => s.Length * 6f, _ => null);
        if (layer.Commands.Count < 15) throw new InvalidOperationException("ItemMenuPresenter.Compose emitted too few commands.");

        var emitter = new int[0xCC];
        emitter[0x24] = 64; // extent.X low byte
        emitter[0x28] = 32; // extent.Y low byte
        var ring = EffectGeometry.Create("closed_ring", emitter, lifetime: 4, parameter: 0, Array.Empty<int[]>());
        ring.Record = 0;
        var ctx = new EffectRendererContext
        {
            Curves = Array.Empty<int[]>(),
            Frames = Array.Empty<int[][]>(),
            Programs = Array.Empty<uint[]>(),
            RecordBlend = _ => 1,
            RecordRect = _ => [0, 0, 16, 16],
            AtlasSize = new(256, 256),
            StandardColours = Array.Empty<int[]>(),
            Pages = new Dictionary<string, int>(),
            PageSize = _ => Vector2.One,
            RandomRange = (a, _) => a,
            RandomFloat = () => 0.5f,
        };
        EffectGeometry.Step(ring, ctx, () => Vector3.Zero, _ => Vector3.Zero, null, (_, _, _) => { });
        if (ring.Triangles.Count != 64 || !ring.Alive)
            throw new InvalidOperationException($"EffectGeometry closed_ring emitted {ring.Triangles.Count} triangles (expected 64).");

        // Portable screen controllers over IScreenOverlay (zero Godot).
        var battleOverlay = new FakeOverlay();
        var hudCtrl = new BattleHudController(battleOverlay, () => new Vector2(1280, 720), lettering, true, true, true, false, false, false);
        hudCtrl.Set(100, 200, 30, 80, 0, true, [(100, 100), (100, 100), (100, 100), (100, 100), (100, 100)]);
        if (battleOverlay.LastLayerId != "battle_hud" || battleOverlay.LastLayer == null || battleOverlay.LastLayer.Commands.Count < 10)
            throw new InvalidOperationException("BattleHudController did not submit battle_hud layer.");
        hudCtrl.Visible = false;
        if (battleOverlay.LastLayer != null) throw new InvalidOperationException("BattleHudController did not clear layer when hidden.");

        var mcOverlay = new FakeOverlay();
        var mcGlow = new FakeOverlay();
        var mcCtrl = new MemoryCardController<string>(mcOverlay, mcGlow, null, hasBackdrop: true, (_, _, _) => null);
        mcCtrl.OpenLoad(false);
        if (!mcCtrl.Open || mcOverlay.LastLayerId != "memory_card")
            throw new InvalidOperationException("MemoryCardController did not open and submit memory_card layer.");

        var palettes = new ushort[11][];
        for (int i = 0; i < palettes.Length; i++) palettes[i] = new ushort[16];
        var titleMenuState = new Wol.Games.Vagrant.Title.TitleMenuState(palettes);
        titleMenuState.Show(0, 64);
        var titlePlanes = new RasterImage[11];
        var titleGlows = new (float, float, float, float)[11];
        for (int i = 0; i < 11; i++) { titlePlanes[i] = new RasterImage(16, 16, RasterFormat.Luminance8, new byte[256]); titleGlows[i] = (0, 0, 16, 16); }
        var tg = new FakeOverlay();
        var to = new FakeOverlay();
        var ta = new FakeOverlay();
        var titlePresenter = new Wol.Games.Vagrant.Title.TitleMenuPresenter(titleMenuState, tg, to, ta, titlePlanes, titleGlows);
        if (to.LastLayerId != "title_opaque" || ta.LastLayerId != "title_additive" || tg.LastLayerId != "title_glow")
            throw new InvalidOperationException("TitleMenuPresenter did not submit all three title layers.");

        var cam = new GameplayCamera();
        cam.Place(Vector3.Zero);
        var camFrame = cam.ComputeCameraFrame(true, false, 64, 4096, false, 224f, 128f, null, true, new Vector3(0, 0, 0), 0f, 0f, 160f);
        if (camFrame.Eye.Y != -160f || camFrame.FovDegrees <= 10f)
            throw new InvalidOperationException($"GameplayCamera.ComputeCameraFrame produced unexpected frame: {camFrame}.");

        // Verify VagrantApp descriptor and installation gate without Godot.
        using var app = new Wol.Games.Vagrant.Runtime.VagrantApp();
        if (app.Descriptor.RequiredNativeClass != "NativePs1AudioSandbox"
            || app.Descriptor.ExtraNativeClasses is not { Length: 2 }
            || app.Descriptor.DisallowedDigests is not { Count: > 0 })
            throw new InvalidOperationException("VagrantApp.Descriptor missing PS1 native/package metadata.");
        if (app.IsInstalled(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vagrant_missing_" + Guid.NewGuid().ToString("N")), "", out string reason) || reason.Length == 0)
            throw new InvalidOperationException("VagrantApp.IsInstalled must reject a missing install root.");

        // Verify portable FieldActor retail-space math, facing, and sound mix without Godot.
        var actor = new FieldActor("slot:0", 0) { MapPosition = new Vector3(128, -256, 384), Facing = 1024 };
        var enginePos = Vector3.Transform(actor.MapPosition, FieldActor.RetailSpaceMatrix);
        var roundTrip = Vector3.Transform(enginePos, FieldActor.InverseRetailSpaceMatrix);
        if (Vector3.Distance(actor.MapPosition, roundTrip) > 0.001f)
            throw new InvalidOperationException($"FieldActor retail space round-trip mismatch: {roundTrip}.");
        actor.MixSounds(1, 32, 96, 2, 64, 127);
        actor.StepSounds();
        if (actor.SoundMode != 1)
            throw new InvalidOperationException("FieldActor sound mix did not preserve mode 1.");
        var gameplayAsm = typeof(Wol.Games.Vagrant.Runtime.VagrantApp).Assembly;
        if (typeof(VagrantFieldController).Assembly != gameplayAsm
            || typeof(Wol.Games.Vagrant.Battle.FieldBattleController<FieldActor>).Assembly != gameplayAsm)
            throw new InvalidOperationException("Portable field and battle controllers must live in Vagrant.Gameplay.");
        foreach (var asmRef in gameplayAsm.GetReferencedAssemblies())
            if (asmRef.Name is "GodotSharp" or "WolEngine" or "WolEngine.PS2")
                throw new InvalidOperationException($"Vagrant.Gameplay must not reference {asmRef.Name}.");
    }
}
