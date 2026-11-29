// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wol.Engine.Flow;
using Wol.Engine.World;
using Wol.Games.Vagrant.Field;

internal static class EventInterpreterContracts
{
    public static void Check()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        var script = JsonNode.Parse("""
            [
              {"id":"main","start_action":"start_main","entry":"start","nodes":{
                "start":{"transitions":[{"automatic":true,"commands":[
                  {"type":"thread.start","args":{"event":"worker"}},
                  {"type":"thread.join","args":{"event":"worker"},"await":true}
                ],"to":"next"}]},
                "next":{"transitions":[{"automatic":true,"effects":[
                  {"op":"set","path":["flags","200"],"value":42}
                ],"commands":[{"type":"arrive","args":{"point":[7,-2,3]}}],"end":"complete"}]}
              }},
              {"id":"worker","start_action":"start_worker","entry":"start","nodes":{
                "start":{"transitions":[{"automatic":true,"commands":[
                  {"type":"wait","args":{"ticks":2},"await":true}
                ],"to":"draw"}]},
                "draw":{"transitions":[{"automatic":true,"commands":[
                  {"type":"draw","args":{"actor":"worker"},"await":true}
                ],"end":"complete"}]}
              }}
            ]
            """)!.AsArray();
        if (scene.Load("join", script) != "main" || scene.MainActive || host.Commands.Count != 0)
            throw new InvalidOperationException("Loading a scene started its script.");
        script.Clear();
        scene.Start();
        scene.Step();
        if (!scene.MainActive || host.Commands.Count != 0)
            throw new InvalidOperationException("An internal thread or clock command reached the host, or the delay elapsed early.");
        scene.Step();
        var draw = host.Commands[0];
        if (draw.Command.Type != "draw" || !draw.Receipt.Awaited || draw.Command.Args.GetProperty("actor").GetString() != "worker")
            throw new InvalidOperationException("The host did not receive the worker's awaited command and its retained arguments.");
        scene.Complete(draw.Receipt);
        scene.Step();
        if (!scene.MainActive || host.Commands.Count != 1)
            throw new InvalidOperationException("The thread join resolved before the worker's completion frame finished.");
        scene.Step();
        if (scene.MainActive || scene.Flags[200] != 42 || host.Commands.Count != 2 ||
            host.Commands[1].Command.Args.GetProperty("point")[1].GetInt32() != -2)
            throw new InvalidOperationException("The worker's completion did not resume the main scene with its original arguments.");

        var selfRestart = JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","repeatable":true,"entry":"start","nodes":{
              "start":{"transitions":[
                {"automatic":true,"when":{"path":["flags","200"],"op":"eq","value":42},
                 "effects":[{"op":"set","path":["flags","200"],"value":43}],
                 "commands":[{"type":"thread.start","args":{"event":"main"}}],"to":"abandoned"},
                {"automatic":true,"commands":[{"type":"restarted","args":{}}],"end":"complete"}
              ]},
              "abandoned":{"transitions":[{"automatic":true,"commands":[{"type":"abandoned","args":{}}],"end":"complete"}]}
            }}]
            """)!.AsArray();
        scene.Load("restart", selfRestart);
        scene.Start();
        if (!scene.MainActive || host.Commands.Count != 2)
            throw new InvalidOperationException("A self-restart continued the old thread or ran immediately.");
        scene.Step();
        if (scene.MainActive || host.Commands.Count != 3 || host.Commands[^1].Command.Type != "restarted")
            throw new InvalidOperationException($"The thread did not restart after its event frame (instruction {scene.MainInstruction}, flag {scene.Flags[200]}, host commands {host.Commands.Count}, last {host.Commands[^1].Command.Type}).");

        var skippable = JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start",
              "interrupts":[{"when":{"path":["skip"],"op":"eq","value":0},"to":"fixup"}],
              "nodes":{
                "start":{"transitions":[{"automatic":true,"commands":[
                  {"type":"skip.section","args":{"open":true}},
                  {"type":"skip.request","args":{}},
                  {"type":"draw","args":{"skip":0},"await":true}
                ],"to":"normal"}]},
                "normal":{"transitions":[{"automatic":true,"commands":[{"type":"normal","args":{}}],"end":"complete"}]},
                "fixup":{"transitions":[{"automatic":true,"commands":[{"type":"fixup","args":{}}],"end":"complete"}]}
              }
            }]
            """)!.AsArray();
        scene.Load("skip", skippable);
        scene.Start();
        var skipped = host.Commands[^1].Receipt;
        if (host.Commands.Count != 4 || !scene.Skippable || !scene.SkipRequested)
            throw new InvalidOperationException("Opening or requesting a skip escaped the interpreter.");
        scene.Skip();
        if (scene.MainActive || scene.Skippable || scene.SkipRequested || scene.Skips != 1 ||
            host.Cancelled.Count != 1 || host.Cancelled[0] != skipped || host.Commands[^1].Command.Type != "fixup")
            throw new InvalidOperationException("The skip did not cancel the pending host receipt and take the script's fix-up.");

        scene.Load("skip", new JsonArray());
        scene.Start();
        var replacement = host.Commands[^1].Receipt;
        scene.Complete(skipped);
        scene.Step();
        if (!scene.MainActive || host.Commands[^1].Receipt != replacement)
            throw new InvalidOperationException("A stale receipt advanced a new run of the cached scene.");
        scene.Unload();
        if (scene.Loaded || host.Cancelled.Count != 2 || host.Cancelled[1] != replacement)
            throw new InvalidOperationException("Unloading the script retained its outstanding host wait.");

        CheckCamera();
        CheckScreen();
        CheckActors();
        CheckRoomTransitions();
        CheckAudio();
        CheckDialogue();
        CheckStateAndRules();
        CheckWorld();
        Console.WriteLine("EVENT_INTERPRETER_CONTRACTS_OK: source ticks, thread join and restart, flags, skip, cancellation and stale receipts");
    }

    private static void CheckCamera()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.Load("camera", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start",
              "interrupts":[{"when":{"path":["skip"],"value":2},"to":"fixup"}],
              "nodes":{
                "start":{"transitions":[{"automatic":true,"commands":[
                  {"type":"skip.section","args":{"open":true}},
                  {"type":"camera.stage","args":{"part":"eye","position":[2.5,-3,4],"frame_rate":30}},
                  {"type":"camera.guide","args":{"path":"orbit","frames":200,"heading_ease":4,"height_ease":7,
                    "direction":-1,"pace":"both","pace_frames":{"eye":400,"target":200}}},
                  {"type":"camera.guide","args":{"path":"actor","part":"eye","actor":"slot:2","bone":65,"offset":[1,2,3]}},
                  {"type":"camera.stage_bone","args":{"channel":"eye","actor":"id:3","bone":8,"offset":[80,-40,0],"local":true}},
                  {"type":"camera.lens","args":{"property":"far","value":5}},
                  {"type":"camera.wait","args":{"mask":131,"skip":2},"await":true}
                ],"end":"complete"}]},
                "fixup":{"transitions":[{"automatic":true,"commands":[
                  {"type":"camera.return","args":{"immediate":true}}
                ],"end":"complete"}]}
              }
            }]
            """)!.AsArray());
        scene.Start();
        if (host.Commands.Count != 6 || !scene.MainActive ||
            host.Commands.Exists(item => item.Command.Args.ValueKind != JsonValueKind.Undefined))
            throw new InvalidOperationException("A camera command retained JSON or its wait did not suspend the flow.");

        if (host.Commands[0].Command.Field is not CameraStage { Part: CameraPart.Eye, FrameRate: 30 } stage ||
            stage.Position != new Vector3(2.5f, -3f, 4f) ||
            host.Commands[1].Command.Field is not CameraGuide { Part: CameraPart.Target, Path: CameraPathKind.Orbit,
                Frames: 200, HeadingEase: 4, HeightEase: 7, Direction: -1, DistanceScale: 1 } ||
            host.Commands[1].Command.Pace is not { } pace || pace.Frames(8, 4) != 127 || pace.Frames(0, 0) != 1 ||
            host.Commands[2].Command.Field is not CameraGuide { Path: CameraPathKind.Actor, Actor: "slot:2", Bone: 65 } follow ||
            follow.Offset != new Vector3(1, 2, 3) ||
            host.Commands[3].Command.Field is not CameraStageBone { Part: CameraPart.Eye, Actor: "id:3", Bone: 8, Local: true } bone ||
            bone.Offset != new Vector3(80, -40, 0) ||
            host.Commands[4].Command.Field is not CameraLens { Near: false, Distance: 640 } ||
            host.Commands[5].Command.Field is not CameraStillWait { Mask: 131, Awaited: true })
            throw new InvalidOperationException("A bound camera command lost its coordinate, actor, timing or lens data.");

        scene.Skip();
        if (scene.MainActive || host.Cancelled.Count != 1 || host.Cancelled[0] != host.Commands[5].Receipt ||
            host.Commands[^1].Command.Field is not CameraReturn { Immediate: true })
            throw new InvalidOperationException("Skipping an awaited camera command did not retire its receipt and return the camera.");
        host.Commands.Clear();
        scene.Load("camera_handoff", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start","nodes":{
              "start":{"transitions":[{"automatic":true,"commands":[
                {"type":"camera.gameplay","args":{"on":true}},
                {"type":"camera.return","args":{"immediate":true}},
                {"type":"camera.return","args":{"yaw":1024,"distance":1536}},
                {"type":"camera.return","args":{"automatic":true}}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (!scene.GameplayCameraInEvent || host.Commands.Count != 1 ||
            host.Commands[0].Command.Field is not CameraReturn { Automatic: false, Immediate: false, Yaw: 1024, Distance: 1536 })
            throw new InvalidOperationException("The gameplay camera did not suppress the first explicit and final automatic handoffs.");

        host.Commands.Clear();
        scene.Load("camera_chain", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start","nodes":{
              "start":{"transitions":[{"automatic":true,"commands":[
                {"type":"event.chain","args":{"event":"next"}},
                {"type":"camera.return","args":{"automatic":true}},
                {"type":"camera.wait","args":{"mask":3},"await":true}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (scene.GameplayCameraInEvent || !scene.ChainPending || scene.TakeChainedEvent() != null ||
            host.Commands.Count != 1 || host.Commands[0].Command.Field is not CameraStillWait)
            throw new InvalidOperationException("A chained event became available early or the camera returned between scenes.");
        scene.BeginRoom(resume: false, continueEvent: true);
        scene.Complete(host.Commands[0].Receipt);
        scene.Step();
        if (scene.TakeChainedEvent() != "event_next" || scene.ChainPending)
            throw new InvalidOperationException("The chained event did not carry through the room change or was delivered twice.");

        Console.WriteLine("CAMERA_EVENT_CONTRACTS_OK: typed commands, pacing, actor bones, lens, wait cancellation and chained handoffs");
    }

    private static void CheckScreen()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        var script = JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"begin","nodes":{
              "begin":{"transitions":[{"automatic":true,"commands":[
                {"type":"screen.echo","args":{"reset":true,"preset":true,"tint":[1.125,1.125,1.125],
                  "offset":[0,0.01],"depth":64}},
                {"type":"picture.set","args":{"layer":1,"position":[4,-2],"scale":1,"brightness":128,"blend":"wipe"}},
                {"type":"screen.fade","args":{"mode":"subtract","rate":0.125,"frame_rate":30},"await":true}
              ],"to":"done"}]},
              "done":{"transitions":[{"automatic":true,"commands":[{"type":"picture.clear","args":{}}],"end":"complete"}]}
            }}]
            """)!.AsArray();
        scene.Load("screen", script);
        scene.Start();
        if (host.Commands.Count != 3 || !scene.MainActive ||
            host.Commands.Exists(item => item.Command.Args.ValueKind != JsonValueKind.Undefined) ||
            host.Commands[0].Command.Field is not ScreenEchoCommand { Reset: true, Preset: true, Enabled: null, Scale: null, Depth: 64 } echo ||
            echo.Tint != new Vector3(1.125f) || echo.Offset != new Vector2(0, 0.01f) ||
            host.Commands[1].Command.Field is not PictureSet { Layer: 1, Blend: ScreenPictureBlend.Wipe, Brightness: 128 } wipe ||
            wipe.Position != new Vector2(4, -2) || wipe.Rows.Length != 240 ||
            Array.Exists(wipe.Rows, row => row < -192 || row > 832) ||
            host.Commands[2].Command.Field is not ScreenFade { Mode: ScreenFadeMode.Subtract, Out: true, Awaited: true, FrameRate: 30, Rate: 0.125f })
            throw new InvalidOperationException("Screen commands lost typed options, wipe rows or the awaited fade.");

        scene.Complete(host.Commands[2].Receipt);
        scene.Step();
        if (scene.MainActive || host.Commands[^1].Command.Field is not PictureClear)
            throw new InvalidOperationException("Completing the fade did not resume the screen sequence.");

        scene.Load("screen", script);
        scene.Start();
        if (host.Commands[^2].Command.Field is not PictureSet next || ReferenceEquals(wipe.Rows, next.Rows))
            throw new InvalidOperationException("A new wipe reused the cached command's rows.");
        Console.WriteLine("SCREEN_EVENT_CONTRACTS_OK: typed echo, picture wipe and awaited fade");
    }

    private static void CheckActors()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.Load("actors", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"entry","nodes":{
              "entry":{"transitions":[{"automatic":true,"commands":[
                {"type":"actor.walk","args":{"actor":"slot:1","destination":[4,0,-2],"ground":true,
                  "frames_per_unit":16,"frames_per_turn":32,"frame_rate":30}},
                {"type":"actor.queue","args":{"actor":"id:2","clip":"base_4","loop":false,"start_seconds":0.25}},
                {"type":"actor.shape","args":{"actor":"slot:1","angles":[-1,2,3],"relative":true,"frames_per_turn":4}},
                {"type":"actor.rim","args":{"actor":"slot:1","tint":[0.5,0.25,1],"push":2}},
                {"type":"actor.sway","args":{"actor":"side:4","period":12}},
                {"type":"actor.wait","args":{"actor":"slot:1","activity":36},"await":true}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (!scene.MainActive || host.Commands.Count != 6 ||
            host.Commands.Exists(item => item.Command.Args.ValueKind != JsonValueKind.Undefined) ||
            !host.Commands[0].Command.PlaceActorOnFloor ||
            host.Commands[0].Command.Field is not ActorWalkTo { Actor: "slot:1", Heading: null, FrameRate: 30,
                FramesPerUnit: 16, FramesPerTurn: 32, Relative: false } walk || walk.Destination != new Vector3(4, 0, -2) ||
            host.Commands[1].Command.Field is not ActorClip { Actor: "id:2", Clip: "base_4", Queue: true, Loop: false, StartSeconds: 0.25f } ||
            host.Commands[2].Command.Field is not ActorReshape { Relative: true, Scale: null, FramesPerTurn: 4 } pose ||
            pose.Angles != new Vector3(-1, 2, 3) ||
            host.Commands[3].Command.Field is not ActorRimCommand { Push: 2 } rim || rim.Tint != new Vector4(0.5f, 0.25f, 1, 1) ||
            host.Commands[4].Command.Field is not ActorSway { Actor: "side:4", Period: 12 } ||
            host.Commands[5].Command.Field is not ActorWait { Awaited: true, Activity: ActorActivity.Routing | ActorActivity.Animating })
            throw new InvalidOperationException("Actor commands lost their selectors, coordinates, clip options, or wait flags.");
        scene.Complete(host.Commands[^1].Receipt);
        scene.Step();
        if (scene.MainActive) throw new InvalidOperationException("Completing the actor wait did not resume the scene.");

        host.Commands.Clear();
        scene.Flags[172] = 0;
        scene.Load("actor_lifecycle", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"entry","nodes":{
              "entry":{"transitions":[{"automatic":true,"commands":[
                {"type":"actor.spawn","args":{"actor":"slot:2","character":5,"tile":[3,4]}},
                {"type":"actor.flags","args":{"actor":"slot:2","flags":71,"weapon":1}},
                {"type":"actors.shown","args":{"shown":false}},
                {"type":"actor.look","args":{"actor":"slot:2","target":"slot:0","speed":0}},
                {"type":"actor.attach","args":{"actor":"slot:2","target":"slot:0","bone":6}},
                {"type":"actor.tint","args":{"actor":"slot:2","color":[16,8,4]}},
                {"type":"actor.trail","args":{"actor":"slot:2","part":1,"on":true}},
                {"type":"actor.materialise","args":{"actor":"slot:2","state":2}},
                {"type":"actor.face_actor","args":{"actor":"slot:2","target":"slot:0","speed":12}},
                {"type":"actor.face_tile","args":{"actor":"slot:2","tile":[7,9],"speed":-1}},
                {"type":"actor.path","args":{"actor":"slot:2","position":[256,384]}},
                {"type":"actor.tile_flags","args":{"actor":"slot:2","flag":40},"await":true},
                {"type":"actor.measure","args":{"actor":"slot:2","target":"slot:0","unit":64,"flag":44,"bearing":true},"await":true},
                {"type":"actor.collapse","args":{"actor":"slot:2","animate":true}},
                {"type":"actor.weapon_model","args":{"actor":"slot:2","own":false,"asset":"weapon_01"}},
                {"type":"actor.weapon","args":{"actor":"slot:2","mode":1}},
                {"type":"actor.restore","args":{"actor":"slot:2"}},
                {"type":"actor.defeated","args":{"actor":"slot:2","defeated":true}},
                {"type":"actor.delete","args":{"actor":"slot:2"}},
                {"type":"actor.redraw","args":{"drawn":true,"set":1},"await":true}
              ],"to":"after_skip"}]},
              "after_skip":{"transitions":[{"automatic":true,"commands":[
                {"type":"skip.request","args":{}},
                {"type":"actor.path","args":{"actor":"slot:0","position":[512,640]}},
                {"type":"actor.redraw","args":{"drawn":false,"set":2},"await":true}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (host.Commands.Count != 19 ||
            host.Commands[0].Command.Field is not ActorSpawn { Actor: "slot:2", Character: 5, TileX: 3, TileZ: 4, Virtual: false } ||
            host.Commands[1].Command.Field is not ActorFlags { Flags: 71, Weapon: 1 } ||
            host.Commands[2].Command.Field is not ActorsShown { Shown: false } ||
            host.Commands[3].Command.Field is not ActorLook { Target: "slot:0", Point: null, Speed: 0x1000 } ||
            host.Commands[4].Command.Field is not ActorAttach { Target: "slot:0", Bone: 6 } ||
            host.Commands[5].Command.Field is not ActorTint tint || tint.Color != new Vector3(16, 8, 4) ||
            host.Commands[6].Command.Field is not ActorTrail { Part: 1, On: true } ||
            host.Commands[7].Command.Field is not ActorMaterialise { State: 2 } ||
            host.Commands[8].Command.Field is not ActorFaceActor { Target: "slot:0", Speed: 12 } ||
            host.Commands[9].Command.Field is not ActorFaceTile { TileX: 7, TileZ: 9, Speed: -1 } ||
            host.Commands[10].Command.Field is not ActorPath { X: 256, Z: 384, Snap: false } ||
            host.Commands[11].Command.Field is not ActorTileFlags { Flag: 40, Awaited: true } ||
            host.Commands[12].Command.Field is not ActorMeasure { Target: "slot:0", Unit: 64, Flag: 44, Bearing: true, Awaited: true } ||
            host.Commands[13].Command.Field is not ActorCollapse { Animate: true } ||
            host.Commands[14].Command.Field is not ActorWeaponModel { Own: false, Asset: "weapon_01" } ||
            host.Commands[15].Command.Field is not ActorWeaponMode { Mode: 1 } ||
            host.Commands[16].Command.Field is not ActorRestore { Actor: "slot:2" } ||
            host.Commands[17].Command.Field is not ActorDefeated { Defeated: true } ||
            host.Commands[18].Command.Field is not ActorDelete { Actor: "slot:2" })
            throw new InvalidOperationException("Actor lifecycle commands did not bind cleanly or actor.redraw escaped when flag 172 was 0.");
        scene.Flags[172] = 1;
        scene.Complete(host.Commands[11].Receipt);
        scene.Complete(host.Commands[12].Receipt);
        scene.Step();
        if (host.Commands.Count != 21 ||
            host.Commands[19].Command.Field is not ActorPath { X: 512, Z: 640, Snap: true } ||
            host.Commands[20].Command.Field is not ActorRedraw { Drawn: false, Set: 2, Awaited: true })
            throw new InvalidOperationException("Skip snap on actor.path or active actor.redraw did not reach the host.");
        scene.Complete(host.Commands[20].Receipt);
        scene.Step();
        if (scene.MainActive) throw new InvalidOperationException("Completing actor.redraw did not finish the scene.");
        Console.WriteLine("ACTOR_EVENT_CONTRACTS_OK: typed movement, animation, body, rim, lifecycle, selectors and waits");
    }

    private static void CheckRoomTransitions()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        var script = JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start",
              "interrupts":[{"when":{"path":["skip"],"value":1},"to":"fixup"}],
              "nodes":{
                "start":{"transitions":[{"automatic":true,"commands":[
                  {"type":"skip.section","args":{"open":true}},
                  {"type":"field.transition","args":{"zone":0,"map":12,"tile":[5,8],"level":2,"facing":3072,"flags":5,"skip":1},"await":true}
                ],"to":"next"}]},
                "next":{"transitions":[{"automatic":true,"commands":[{"type":"arrive","args":{}}],"end":"complete"}]},
                "fixup":{"transitions":[{"automatic":true,"end":"complete"}]}
              }
            }]
            """)!.AsArray();
        scene.Load("transition", script);
        scene.Start();
        if (!scene.MainActive || !scene.TransitionPending || host.Commands.Count != 0 ||
            scene.TakeRoomTransition() is not { Room: { Zone: 0, Map: 12, TileX: 5, TileZ: 8, Level: 2,
                Facing: 3072, HalfStep: true, ContinueEvent: true }, Receipt: { } receipt } ||
            scene.TakeRoomTransition() != null)
            throw new InvalidOperationException("A continuing room load lost its arrival data or was issued twice.");

        scene.BeginRoom(resume: false, continueEvent: true);
        scene.Step();
        if (!scene.MainActive || host.Commands.Count != 0)
            throw new InvalidOperationException("The scene resumed before the host acknowledged the room load.");
        scene.Complete(receipt);
        scene.Step();
        if (scene.MainActive || host.Commands.Count != 1 || host.Commands[0].Command.Type != "arrive")
            throw new InvalidOperationException("The room-load receipt did not resume the original scene.");

        scene.Load("transition", script);
        scene.Start();
        scene.Skip();
        if (scene.MainActive || scene.TransitionPending || scene.TakeRoomTransition() != null || host.Cancelled.Count != 0)
            throw new InvalidOperationException("Skipping the internal room load left a transition queued.");
        Console.WriteLine("ROOM_TRANSITION_CONTRACTS_OK: typed arrival, one-shot load, acknowledgement and skip cancellation");
    }

    private static void CheckAudio()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.SetMusicSlot(3, "zone_music");
        scene.BeginRoom(resume: false);
        scene.Load("audio", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start","nodes":{
              "start":{"transitions":[{"automatic":true,"commands":[
                {"type":"music.play","args":{"slot":3,"volume":100}},
                {"type":"music.load","args":{"slot":2,"music":"next_music"}},
                {"type":"music.crossfade","args":{"slot":2,"volume":0,"fade_in":8,"fade_out":5}},
                {"type":"music.release","args":{"slot":2}},
                {"type":"music.play","args":{"slot":2,"volume":127}},
                {"type":"sound.play","args":{"sound":"resident_02_p160","volume":96}},
                {"type":"sound.pan","args":{"group":2,"pan":48,"frames":5}},
                {"type":"sound.stop","args":{"group":3,"release":true}},
                {"type":"actor.sound","args":{"actor":"side:4","sounds":[4,7]}},
                {"type":"music.bar","args":{"bar":12},"await":true}
              ],"to":"next"}]},
              "next":{"transitions":[{"automatic":true,"commands":[
                {"type":"music.stop","args":{"slot":2},"await":true}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (!scene.MainActive || host.Commands.Count != 8 ||
            host.Commands.Exists(item => item.Command.Args.ValueKind != JsonValueKind.Undefined) ||
            host.Commands[0].Command.Field is not MusicStart { Asset: "zone_music", Volume: 100, FadeInFrames: null } ||
            host.Commands[1].Command.Field is not MusicStart { Asset: "next_music", Volume: 1, FadeInFrames: 8 } ||
            host.Commands[2].Command.Field is not MusicStop { Asset: "next_music", WaitForFade: false } ||
            host.Commands[3].Command.Field is not SoundPlay { Asset: "resident_02_p160", Volume: 96, Group: -1 } ||
            host.Commands[4].Command.Field is not SoundSlide { Pan: true, Group: 2, Value: 48, Frames: 5 } ||
            host.Commands[5].Command.Field is not SoundStop { Group: 3, Release: true } ||
            host.Commands[6].Command.Field is not ActorSound { Selector: "side:4" } actor ||
            actor.Sounds.Count != 2 || actor.Sounds[0] != 4 || actor.Sounds[1] != 7 ||
            host.Commands[7].Command.Field is not MusicBarWait { Bar: 12, Awaited: true })
            throw new InvalidOperationException("Audio commands lost their music slots, sound selectors, or bar wait.");

        scene.Complete(host.Commands[^1].Receipt);
        scene.Step();
        if (!scene.MainActive || host.Commands.Count != 9 ||
            host.Commands[^1].Command.Field is not MusicStop { Asset: null, WaitForFade: true, Awaited: true })
            throw new InvalidOperationException("Releasing the music slot lost the subsequent stop's awaited acknowledgement.");
        scene.Complete(host.Commands[^1].Receipt);
        scene.Step();
        if (scene.MainActive) throw new InvalidOperationException("Completing music waits did not resume the scene.");
        Console.WriteLine("AUDIO_EVENT_CONTRACTS_OK: typed music slots, sound controls, actor sounds and receipts");
    }

    private static void CheckDialogue()
    {
        using var unicode = JsonDocument.Parse("""{"text":"A𐐷B","tokens":[{"type":"pause","offset":2,"ticks":4}]}""");
        var text = DialogueText.Load(unicode.RootElement);
        if (!text.Utf16Offsets.SequenceEqual([0, 1, 3, 4]) || text.Tokens[0] != new DialogueToken(DialogueTokenKind.Pause, 2, 4))
            throw new InvalidOperationException("The portable text treats a Unicode scalar as multiple reveal positions.");

        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.Flags[40] = 42;
        scene.Load("dialogue", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"entry","nodes":{
              "entry":{"transitions":[{"automatic":true,"commands":[
                {"type":"text.box","args":{"box":1,"x":12,"y":20,"width":10,"height":4,"flags":1,"anchor":"slot:2"}},
                {"type":"text.duration","args":{"box":1,"frames":6}},
                {"type":"text.integer","args":{"slot":0,"flag":40,"mode":0}},
                {"type":"text.show","args":{"box":1,"message":{"text":"A\nBC","tokens":[
                  {"type":"number","offset":1,"slot":0,"hex":false},
                  {"type":"page","offset":2},{"type":"centre","offset":2}
                ]}}},
                {"type":"wait.button","args":{"mask":32,"ticks":4},"await":true}
              ],"to":"choose"}]},
              "choose":{"transitions":[{"automatic":true,"commands":[
                {"type":"text.choose","args":{"mask":2},"await":true}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Flags[17] = 2;
        scene.PressButtons(EventButtons.Circle);
        scene.Start();
        if (!scene.MainActive || host.Commands.Count != 2 ||
            host.Commands[0].Command.Field is not DialogueDuration { Box: 1, Frames: 6 } ||
            host.Commands[1].Command.Field is not DialogueOpen { Box: 1, Centered: true, TallestPageLines: 1,
                Layout: { Anchor: "slot:2", OpenFrames: 6 }, Text: { Text: "A42\nBC" } authored } show ||
            authored.Tokens[0] != new DialogueToken(DialogueTokenKind.Page, 4) ||
            show.Fit(show.Layout) is not { Width: 34, Height: 30 })
            throw new InvalidOperationException("Dialogue lost its authored box, substitution, timing, or page token.");
        scene.Step();
        scene.PressButtons(EventButtons.Cross);
        scene.Step();
        if (host.Commands.Count != 2)
            throw new InvalidOperationException("A stale or unrelated pad edge advanced the wait.");
        scene.PressButtons(EventButtons.Circle);
        scene.Step();
        if (host.Commands.Count != 3 || host.Commands[2].Command.Field is not DialogueChoose { Mask: 2, InitialIndex: 1, Awaited: true })
            throw new InvalidOperationException("The matching pad edge did not take the scene to the typed choice.");

        var receipt = host.Commands[2].Receipt;
        scene.CompleteDialogueChoice(receipt with { Sequence = receipt.Sequence + 1 }, 3);
        if (scene.Flags[16] != 0) throw new InvalidOperationException("A stale choice mutated the game flag.");
        scene.CompleteDialogueChoice(receipt, 0);
        scene.Step();
        if (scene.MainActive || scene.Flags[16] != 1)
            throw new InvalidOperationException("The choice did not store its one-based result and resume the scene.");

        scene.Load("dialogue", new JsonArray());
        scene.Start();
        for (int i = 0; i < 4; i++) scene.Step();
        if (host.Commands[^1].Command.Field is not DialogueChoose)
            throw new InvalidOperationException("The button timeout did not advance the scene.");
        var cancelled = host.Commands[^1].Receipt;
        int beforeCancel = scene.Flags[16];
        scene.Unload();
        scene.CompleteDialogueChoice(cancelled, 5);
        if (scene.Flags[16] != beforeCancel || host.Cancelled.Count != 1 || host.Cancelled[0] != cancelled)
            throw new InvalidOperationException("A cancelled dialogue choice stayed active.");
        Console.WriteLine("DIALOGUE_EVENT_CONTRACTS_OK: typed layout, numbers, controls, button edges and timeouts, choice receipts");
    }

    private static void CheckStateAndRules()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.Flags[0xAB] = 3;
        var script = JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"start","nodes":{
              "start":{"transitions":[{"automatic":true,"commands":[
                {"type":"flag.set","args":{"flag":32,"value":10}},
                {"type":"flag.set","args":{"flag":33,"value":3}},
                {"type":"flag.combine","args":{"flag":32,"other":33,"operation":0},"await":true}
              ],"to":"swap"}]},
              "swap":{"transitions":[{"automatic":true,"commands":[
                {"type":"flag.combine","args":{"flag":32,"other":33,"operation":9},"await":true},
                {"type":"frame.step","args":{"blanks":4}},
                {"type":"timer","args":{"running":true,"count_up":false,"time":[0,0,1]}},
                {"type":"timer.hold","args":{"held":true}},
                {"type":"pad.vibrate","args":{"pattern":1,"envelope":[40,0]}},
                {"type":"pad.vibrate","args":{"pattern":-1,"envelope":[]}},
                {"type":"hud.show","args":{"visible":true}},
                {"type":"flag.item","args":{"item":12,"flag":34},"await":true},
                {"type":"battle.count","args":{}},
                {"type":"battle.suspend","args":{"suspended":true}},
                {"type":"ability.learn","args":{"action":7,"learn":true},"await":true},
                {"type":"enemies.forget","args":{"zone":9,"map":4}},
                {"type":"map.entered","args":{"marker":2}},
                {"type":"map.unvisited","args":{}},
                {"type":"overlay.load","args":{"overlay":5}},
                {"type":"menu.results","args":{"op":13},"await":true}
              ],"to":"trial"}]},
              "trial":{"transitions":[{"automatic":true,"commands":[
                {"type":"menu.results","args":{"op":14},"await":true}
              ],"to":"results"}]},
              "results":{"transitions":[{"automatic":true,"commands":[
                {"type":"menu.results","args":{"op":0},"await":true}
              ],"to":"end"}]},
              "end":{"transitions":[{"automatic":true,"commands":[
                {"type":"timer.hold","args":{"held":false}},
                {"type":"game.ending","args":{}}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray();
        scene.Load("state", script);
        scene.Start();
        if (scene.Flags[32] != 13 || scene.Flags[33] != 3 || host.Commands.Count != 0)
            throw new InvalidOperationException("Flag set/combine did not stay inside the interpreter.");
        scene.Step();
        if (scene.Flags[32] != 3 || scene.Flags[33] != 13 || scene.FrameStep != 4)
            throw new InvalidOperationException("Flag swap or frame step did not apply.");
        if (scene.CountdownDisplay != null)
            throw new InvalidOperationException("Held timer still reported an active countdown.");
        if (host.Commands[0].Command.Field is not PadVibrate { Envelope: [40, 0] } ||
            host.Commands[1].Command.Field is not PadVibrate { Envelope: null } ||
            host.Commands[2].Command.Field is not HudVisibility { Visible: true } ||
            host.Commands[3].Command.Field is not FlagItemCount { Item: 12, Flag: 34, Awaited: true } ||
            host.Commands[4].Command.Field is not BattleEnemyCount ||
            host.Commands[5].Command.Field is not BattleSuspend { Suspended: true } ||
            host.Commands[6].Command.Field is not AbilityLearn { Action: 7, Learn: true, Awaited: true } ||
            host.Commands[7].Command.Field is not EnemiesForget { Zone: 9, Map: 4 } ||
            host.Commands[8].Command.Field is not MapEntered { Marker: 2 } ||
            host.Commands[9].Command.Field is not MapUnvisited ||
            host.Commands[10].Command.Field is not OverlayLoad { Overlay: 5 })
            throw new InvalidOperationException("State/rule commands did not bind to typed records.");
        if (scene.Flags[0xB6] != 1 || host.Commands.Count != 11)
            throw new InvalidOperationException("Time-attack start (op 13) did not set flag 0xB6 internally without opening results.");
        scene.Complete(host.Commands[3].Receipt);
        scene.Complete(host.Commands[6].Receipt);
        scene.Step();
        if (host.Commands.Count != 12 || host.Commands[11].Command.Field is not ResultsMenu { Op: 14, ShowResults: false, RecordTimeTrial: true } || scene.Flags[0xB6] != 2)
            throw new InvalidOperationException("Time-attack end (op 14) did not request trial recording.");
        scene.Complete(host.Commands[11].Receipt);
        scene.Step();
        if (scene.Flags[0xB6] != 0 || host.Commands.Count != 13 || host.Commands[12].Command.Field is not ResultsMenu { Op: 0, ShowResults: true, RecordTimeTrial: false })
            throw new InvalidOperationException("Completing op 14 did not clear flag 0xB6 or open the results screen.");
        scene.Complete(host.Commands[12].Receipt);
        scene.Step();
        if (scene.MainActive || host.Commands[^1].Command.Field is not GameEnding)
            throw new InvalidOperationException("Resuming after results did not unhold the timer and emit GameEnding.");
        if (scene.CountdownDisplay != (0, 1, 0))
            throw new InvalidOperationException("Resumed countdown did not preserve its authored time.");
        bool expired = false;
        for (int i = 0; i < 30; i++) expired |= scene.StepTimer();
        if (!expired || scene.CountdownDisplay != null || scene.Flags[0xA1] != 0)
            throw new InvalidOperationException("Countdown timer did not expire after 30 frames.");
        scene.BeginRoom(resume: false);
        if (scene.FrameStep != 2) throw new InvalidOperationException("BeginRoom did not reset FrameStep to 2.");
        Console.WriteLine("STATE_RULE_EVENT_CONTRACTS_OK: flags, timer, frame step, vibration, HUD, results and game rules");
    }

    private static void CheckWorld()
    {
        var host = new Host();
        var scene = new EventInterpreter(host);
        scene.Load("world", JsonNode.Parse("""
            [{"id":"main","start_action":"start_main","entry":"entry","nodes":{
              "entry":{"transitions":[{"automatic":true,"commands":[
                {"type":"room.cutaway","args":{"enabled":true}},
                {"type":"room.first_person","args":{"enabled":true}},
                {"type":"room.animation","args":{"index":3,"start":true}},
                {"type":"room.platforms","args":{"frozen":1}},
                {"type":"room.platforms","args":{"hold":12}},
                {"type":"room.platform","args":{"platform":2,"on":false}},
                {"type":"room.group","args":{"group":5,"hidden":true}},
                {"type":"room.swap_groups","args":{"first":1,"second":4}},
                {"type":"tile.block","args":{"tile":[6,7],"blocked":true}},
                {"type":"palette.transform","args":{"scope":"room","op":2,"delta":[31,0,-31],"fade":10}},
                {"type":"weather.drift","args":{"on":true}},
                {"type":"weather.set","args":{"type":1,"intensity":8,"direction":2,"frames":16}},
                {"type":"sky.show","args":{"visible":true}},
                {"type":"sky.offset","args":{"x":12,"y":-4}},
                {"type":"sky.parallax","args":{"x":128,"y":-256}},
                {"type":"effect.play","args":{"actor":"slot:0","effect":42}},
                {"type":"effect.part","args":{"part":1}},
                {"type":"effect.wait","args":{},"await":true},
                {"type":"effect.stop","args":{}}
              ],"end":"complete"}]}
            }}]
            """)!.AsArray());
        scene.Start();
        if (host.Commands.Count != 19 ||
            host.Commands.Exists(item => item.Command.Args.ValueKind != JsonValueKind.Undefined) ||
            host.Commands[0].Command.Field is not RoomCutaway { Enabled: true } ||
            host.Commands[1].Command.Field is not RoomFirstPerson { Enabled: true } ||
            host.Commands[2].Command.Field is not RoomAnimation { Index: 3, Start: true } ||
            host.Commands[3].Command.Field is not RoomPlatforms { Frozen: true, Hold: null } ||
            host.Commands[4].Command.Field is not RoomPlatforms { Frozen: null, Hold: 12 } ||
            host.Commands[5].Command.Field is not RoomPlatform { Platform: 2, On: false } ||
            host.Commands[6].Command.Field is not RoomGroup { Group: 5, Hidden: true } ||
            host.Commands[7].Command.Field is not RoomSwapGroups { First: 1, Second: 4 } ||
            host.Commands[8].Command.Field is not TileBlock { TileX: 6, TileZ: 7, Blocked: true } ||
            host.Commands[9].Command.Field is not PaletteTransform { Scope: "room", Op: 2, Fade: 10 } pal || pal.Delta != new Vector3(1, 0, -1) ||
            host.Commands[10].Command.Field is not WeatherDrift { On: true } ||
            host.Commands[11].Command.Field is not WeatherSet { Type: 1, Intensity: 8, Direction: 2, Strength: 1024, Frames: 16 } ||
            host.Commands[12].Command.Field is not SkyShow { Visible: true } ||
            host.Commands[13].Command.Field is not SkyOffset skyOff || skyOff.Offset != new Vector2(12, -4) ||
            host.Commands[14].Command.Field is not SkyParallax skyPar || skyPar.Parallax != new Vector2(128, -256) ||
            host.Commands[15].Command.Field is not EffectPlay { Actor: "slot:0", Effect: 42 } ||
            host.Commands[16].Command.Field is not EffectPart { Part: 1 } ||
            host.Commands[17].Command.Field is not EffectWait { Awaited: true } ||
            host.Commands[18].Command.Field is not EffectStop)
            throw new InvalidOperationException("Room, palette, weather, sky or effect commands did not bind cleanly.");
        scene.Complete(host.Commands[17].Receipt);
        scene.Step();
        if (scene.MainActive) throw new InvalidOperationException("Completing effect.wait did not finish the scene.");
        Console.WriteLine("WORLD_EVENT_CONTRACTS_OK: room, tile, palette, weather, sky and effect commands");
    }

    private sealed class Host : IFlowPresentation<EventCommand>
    {
        public readonly List<(PresentationReceipt Receipt, EventCommand Command)> Commands = new();
        public readonly List<PresentationReceipt> Cancelled = new();

        public void Present(in PresentationReceipt receipt, in EventCommand command) => Commands.Add((receipt, command));
        public void Cancel(in PresentationReceipt receipt) => Cancelled.Add(receipt);
    }
}
