# Extracting the engine boundary

Vagrant owns Vagrant Story's rules, formats, game information and authoritative
state. wol-engine owns the game engine and Godot, including resource construction,
rendering, audio devices, input and platform integration. The intended destination
is game code that consumes plain .NET contracts and contains no Godot code.

## Current extraction

### Console separation (`WolEngine.Core` vs `WolEngine.PS1` vs `WolEngine.PS2`)

PlayStation 1 hardware surfaces live in their own portable assembly `WolEngine.PS1`
(`core/PS1/WolEngine.PS1.csproj` in `wol-engine`, imported via `WolEngine.PS1.props`), mirroring
`WolEngine.PS2` so a PS1 game never references PS2 surfaces and vice versa:
- `Wol.Engine.PS1.IPS1Disc` / `PlayStationDisc`: raw 2352-byte MODE2 disc reading and SHA-256 verification.
- `Wol.Engine.PS1.Ps1GpuCanvas`: software 1024×512 16-bit VRAM, TIM loader, reverse ordering table and 32-level transfer LUT rasterizer.
- `Wol.Engine.PS1.Ps1GteProjection`: PS1 GTE perspective clamping and GPU triangle-span culling.
- `Wol.Engine.PS1.Ps1Color`, `Ps1Tim`, `Ps1Exe`: 15-bit RGB555A1 colour conversion, TIM image parser/decoder, and PS-X EXE header/address mapper.

Shared engine host contracts live in `WolEngine.Core` and are implemented by `WolEngine` (Godot 4.7.2):
- `Wol.Engine.Display.IPs1ScreenHost` (`GodotPs1Screen`): PS1 32-level transfer-buffer upload and 15-bit semi-transparency compositing shader, consumed by `RetailScreen` and portable `EndingSession`.
- `Wol.Engine.Controls.TouchPad`, `Wol.Engine.Audio.AudioSettings`, `Wol.Engine.Display.FieldLighting`, `Wol.Engine.Models.CharacterQuality`, `Wol.Engine.Display.GameSettingsDialog`, `Wol.Engine.Models.BoneYawModifier`, `Wol.Engine.Models.RigNearProjector`, `Wol.Engine.Models.RoomNearFaceCuller`, `Wol.Engine.Models.PartHighlight`, and `Wol.Engine.Models.WireframeEllipsoid`: shared engine runtime owners loaded directly from `addons/wol_engine` with zero autoload wrapper files, zero duplicated settings UI, zero inline Godot shaders, and zero `ImmediateMesh` usage.
- `Wol.Engine.Host.IGameHost` / `IGameApp` / `WolGameAppAttribute` (`GodotGameHost`, `EngineRuntime.Initialize()`): shared engine application host merged from `wol-engine` `main` and extended with `UserDataRoot`, `CreateScreenOverlay(..., OverlayBlend)`, `CreateModelPreviewStage`, `OpenSettings(IReadOnlyList<PortableToggleOption>?)`, `GetAxis`, `IsActionJustPressed`, `ViewportSize`, and PS1 media/input/screen/audio factories (`PlayPs1StrVideo`, `PlayPs1XaAudio`, `StopPs1XaAudio`, `CreatePs1Screen`, `CreatePs1AudioSandbox`, `CreatePcmAudioOutput`, `AudioMono`, `IsActionPressed`, `SetJoyVibration`), anchored in Vagrant by `EngineBootstrap.cs` (`[assembly: WolGameApp(typeof(VagrantApp))]`, matching `saga`) and `scenes/startup/startup.tscn` attached directly to `GodotGameHost.cs`. `gameplay/runtime/VagrantApp.cs` owns disc verification, installation, package verification metadata, and directly hosts the 100% Godot-free `VagrantTitleController`, `VagrantFieldController`, and `VagrantEndingController` over `IGameHost`.
- `Wol.Engine.Display.IScreenOverlay` (`GodotScreenOverlay`, including layered `OverlayLayer` 2D commands with widescreen pinning and arbitrary textured quads), `Wol.Engine.Display.IModelPreviewStage` (`GodotModelPreviewStage` with `ShowActorCopy`), `Wol.Engine.UI.IUIOverlay` (`GodotUIOverlay`), `Wol.Engine.Audio.IAudioHost` (`GodotAudioHost`), and `Wol.Engine.World.IPortableFieldPresentation` (`GodotPortableFieldPresentation`, extended with 3D lines/triangles/textures, camera views, effect lighting, screen fades, unprojection, actor part highlights, range wireframe ellipsoids, 3D floating text, actor rig/animation/bone/equipment/shadow/near-projection, and room near-face culling).
- **Zero Godot in shipping runtime (matching `saga`)**: in `Release` / `ExportRelease`, `Vagrant.csproj` compiles only `EngineBootstrap.cs` (21 lines) + `Vagrant.Gameplay.csproj` (Godot-free, PS2-free, referencing only `System*`, `WolEngine.Core`, and `WolEngine.PS1`). All 2D UI screens (`SystemBoxPresenter`, `ResultsPresenter`, `MinimapPresenter`, `MapCanvasController`, `BattleHudController`, `MemoryCardController`, `TitleMenuPresenter`, `GadgetBagPresenter`, `MenuListPresenter`, `ItemMenuController`, `FieldMenuController`), 3D field/battle/actor/effect controllers (`VagrantFieldController`, `FieldBattleController<TActor>`, `FieldActor`, `FieldEffect`, `VagrantSoundDriver`), and title/ending controllers (`VagrantTitleController`, `VagrantEndingController`) live in `Vagrant.Gameplay`. Legacy Godot test harnesses (`FieldView`, `EventActor`, `FieldBattle`, `RetailContent`, `RetailScreen`, `SoundDriver`) live in `tests/harness/` and are excluded from `Release` / `ExportRelease`.
- `gameplay/runtime/VagrantApp.cs`, `gameplay/field/HudLetteringLayout.cs`, `gameplay/field/SystemBoxState.cs`, `gameplay/field/GadgetBagPresenter.cs`, `gameplay/field/MenuListPresenter.cs`, `gameplay/field/ItemMenuPresenter.cs`, `gameplay/field/FieldMenuPages.cs`, `gameplay/field/FieldMenuController.cs`, `gameplay/field/FieldEventPresenter.cs`, `gameplay/field/FieldInventory.cs`, `gameplay/field/SaveCardStore.cs`, `gameplay/field/MemoryCardPresenter.cs`, `gameplay/field/MinimapState.cs`, `gameplay/field/MapCanvasPresenter.cs`, `gameplay/battle/BattleHudPresenter.cs`, `gameplay/battle/BattleSession.cs`, `gameplay/battle/BattleNavGrid.cs`, `gameplay/field/ResultsRenderer.cs`, `gameplay/field/WeaponTrails.cs`, `gameplay/field/EffectGeometry.cs`, `gameplay/field/EffectController.cs`, `gameplay/field/DialogueBalloonGeometry.cs` (`RoomLightMap`), `gameplay/battle/EnemyController.cs`, `gameplay/battle/EnemyMovement.cs`, and `gameplay/ending/EndingSession.cs` own app lifecycle, 2D HUD/menu/map/results/title rendering, menu navigation & workshop/container/chest/equipment rules, field event command routing, room/door/crate/light-map/nav JSON loading, save serialization/restoration, combat enlistment/outcome/ability/strike/cast/sphere rules, weapon trails, visual effects, PLG renderers, balloon/light-map geometry, and enemy AI/movement over portable interfaces in Godot-free `Vagrant.Gameplay`.

`gameplay/installation/CharacterConversion.cs` now decodes SHP/WEP models and SEQ
animations in `Vagrant.Gameplay`, alongside the other portable content decoders.
It returns the shared `Wol.Engine.Models.RiggedModel` contract, with no Godot or
backend references. Retail bone lengths, texture decoding and pass selection,
mounts, limb metadata, animation scripts, root movement and clip timing stay here.

`gameplay/FieldContent.cs` owns verified-disc lookups, game tables, model and
texture decoding, animation selection, and cache preparation. It receives the
plain .NET `IAssetBackend` interface. Another engine can implement that interface
without referencing Godot: compile `RiggedModel`, encode/decode `RasterImage`,
and supply a stable artifact compatibility identity. Cached model/image bytes
are opaque to Vagrant. Backend identities have separate cache directories, so
switching engines neither reads incompatible bytes nor deletes compatible caches.
Animation sets return typed `RigClip` data, including timing and loop flags.

`GodotAssetBackend` owns Godot model artifacts, template lifetime and actor
instances. `RiggedModel3D` constructs resources and binds late animation clips.
Vagrant's host selects the character or weapon and requested animation set; it
no longer imports glTF or repairs backend material/animation resources. Retail
vertex-colour gain is explicit `RigSurface.ColourMultiplier` data from the game
decoder, rather than a hidden engine convention.

`gameplay/title/TitleFlow.cs` owns the title's 60 Hz clock, accumulated pad edges,
logo/movie/menu timing, options, idle demo selection, card-result decisions and
field handoffs. `TitleMenuState` owns the retail wheel, brightness, warmth, glow
and palette arithmetic. The Godot scene reads that same mutable state and owns
only resources and device/scene bindings; it no longer runs another title flow.

`ITitleHost` is a Vagrant-owned presentation port that any engine can implement.
It uses typed buttons, card results and simple playback/UI/lifecycle operations;
no Godot node, resource, Dictionary or save payload crosses it. It is intentionally
specific to Vagrant's title. Reusable renderer/device capabilities belong in
wol-engine; title timing, menu choices and demo locations remain game information.
The renderer-free title tests cover these decisions without disc or renderer.
The installed `title_sequence_contracts.tscn` still checks the real Godot host.
Its optional `--menu-only` argument stops after options, Settings and LOAD/cancel;
the default also runs both retail demos, interruption and New Game handoff.

## Field event interpreter

`gameplay/field/EventInterpreter.cs` loads translated field scripts and owns
the flags, thread control, clock waits, joins, skip interrupts and completion
ordering. It uses `FlowRuntime` and `IFlowPresentation<EventCommand>` from
`WolEngine.Core`. A host loads a scene, starts it, calls `Step` once per event
frame at 30 Hz and acknowledges awaited presentation commands with their
receipts. The interpreter routes cancellations and rejects receipts from old
runs. The portable checks run the same interpreter with an in-memory host.

The interpreter binds authored camera commands to typed records at load.
`WolEngine.Core` supplies the camera operation records with `System.Numerics`
positions, source-frame timing, and optional actor and bone identifiers.
Vagrant owns its pacing and lens rules and decides when to return the camera
to gameplay or carry it across a chained event.

`FieldView` implements the host interface and resolves camera actor and bone
identifiers at presentation time. Screen and picture commands bind at load.
The interpreter computes each credits wipe's row boundaries when the script
issues it. The renderer receives typed fades, echoes, filters and pictures.

Shared actor commands cover motion, animation, shaping, rim colour and waits.
Vagrant supplies the authored actor selector, timing and floor-placement
instruction. The host looks up the live actor, room floor and animation clip.
For a scripted room change, the interpreter queues a typed destination and
awaits the host's load acknowledgement when the event continues across it.

The interpreter owns game music slots and binds music, sound and actor audio
as typed commands, including waits for the current bar or a fade. The Godot
host applies the audio commands. Vagrant's verified-disc sound driver
(`gameplay/audio/VagrantSoundDriver.cs`) runs in `Vagrant.Gameplay` against
`WolEngine.Core`'s portable `IPs1AudioSandbox` and `IPcmAudioOutput` interfaces,
while wol-engine's `GodotPs1AudioSandbox` and `PcmStreamOutput` own the Godot
GDExtension and streamed PCM device.

`gameplay/field/GameplayCamera.cs` owns the 30 Hz gameplay camera's octant
turning, near/far zoom, room-bounds clamping, action views and stick heading
in portable `System.Numerics` coordinates. `gameplay/field/FieldPlayer.cs`
owns 30 Hz on-foot locomotion (walking, running, wall sliding, climbing,
ledge grabs, jumping, ceiling bounces and falling) over the engine-agnostic
`IFieldActorBody` port. `gameplay/field/ResultsState.cs` owns MENUF/ENDING
score reckoning, rank thresholds, bonus reel selection and 30 Hz timing, while
`gameplay/ending/EndingPlayer.cs` owns the 60 Hz ENDING/ENDING.PRG credits
bytecode interpreter, 32-task scheduler, LZSS illustration unpacking, GTE
rippling title mesh and Start-skip fade over `Ps1GpuCanvas`.
`gameplay/field/WeatherState.cs` owns 30 Hz rain and ember simulation, while
`WolEngine.Core`'s `Ps1GpuCanvas` owns the reusable PlayStation 1 2D GPU
VRAM/ordering-table rasterizer behind `RetailScreen`.
`gameplay/field/RoomCollision.cs` owns the room's floor/ceiling heightmaps,
tile attributes (stairs, pits, diagonal/full blocking), enemy tile sampling
and A* pathfinding in portable `System.Numerics` coordinates.
`gameplay/field/RoomMechanics.cs` owns scripted room geometry groups, swinging
lids/doors and moving platforms/lifts. `gameplay/field/RoomCrates.cs` owns
crate and magnetic block lifting, placing, repulsion, pushing, breaking,
collapsing and stacked-crate falling. `gameplay/field/RoomConditions.cs` owns
room event trigger evaluation over `IRoomConditionContext`, and
`gameplay/field/PaletteTransforms.cs` owns 30 Hz retail palette fade math,
opcode 71 / hopper materialise sequences and felled-enemy death fades.
`gameplay/field/PlayRecord.cs` owns playthrough kill/attack counts, kill
streaks, heal bonuses, Break Art and Battle Ability progression, MAP% reckoning
and ENDING/MENUF clear title bits.
`gameplay/field/MinimapState.cs` owns the 30 Hz field minimap slide, blink,
drawn-weapon pulse and 50-degree perspective projection.
`gameplay/field/MemoryCardState.cs` owns the 30 Hz memory-card SAVE/LOAD
state machine, slide-stop animations, overwrite prompts and card-slot selection,
while `gameplay/field/SaveCardStore.cs` owns portable memory-card JSON persistence
(generation monotonicity, legacy fallback, version validation) and the ENDING
cleared-game New Game+ save transform.
`gameplay/field/MapScreenState.cs` owns the 30 Hz area-map screen (MENU5)
state machine, orbit/zoom/pan, visited-room stepping, area picker and 3D view math.
`gameplay/field/EffectSimulation.cs` and `gameplay/field/EffectRuntime.cs` own
visual-effect curve/envelope/cubic interpolation, 4-channel camera shake,
camera look-at moves (`EffectCameraMove`), particle physics, sprite-program
bytecode and the BATTLE.PRG effect script bytecode VM (`EffectScriptVm` over
`IEffectScriptHost`).
`gameplay/field/FieldInventory.cs` owns portable player items, stored items,
spells, arts, abilities, button bindings, visited rooms, permanent stat gains,
teleport eligibility and results-music selection, while
`gameplay/field/FieldSession.cs` owns the top-level 30 Hz field gameplay control
loop (event-to-control handoff, menu/shortcut/free-look/interact routing,
battle/game-over transitions, locomotion pace, traps, doors and pits) over
`IFieldHost`.
`gameplay/battle/BattleModels.cs`, `gameplay/battle/BattleResolver.cs`,
`gameplay/battle/BattleTargeting.cs` and `gameplay/battle/BattleSession.cs` own
the retail BATTLE.PRG combat data model (`BattleGear`, `BattleLimb`,
`BattleFighter`, `BattleShape`, `BattleOutcome`, `BattleResolution`), action
resolver (hit rolls, physical/magic/healing/trap formulas, limb splits, gear
wear/drift, status timers/settling, body collision and cost payment), spatial
targeting/AoE/32-step projectile line-of-fire raycasting over `IBattleRules`,
and the top-level 30 Hz combat phase machine (`BattleSession` over
`IBattleHost`), while `gameplay/battle/BattleNavGrid.cs` owns the 32×32 enemy AI
navigation map (tile attributes, pit flood-fill, crate stacks, trap/reserve
marks, walls, bounds and flyer ceiling).
`gameplay/battle/EnemyMind.cs` owns the BATTLE.PRG enemy AI record, AI-word
bit decoding (`ConfigureFromAiWord`), behaviour/order/body enums, planned moves,
scripted-walk cloning, body turning/twisting, flyer pacing and detour steering
state machine, `gameplay/battle/FinalFormBoss.cs` owns Guildenstern's final form
orbit/swoop/dive boss AI state machine, while `gameplay/battle/BattlePlanner.cs`
owns the BATTLE.PRG 3-pass enemy AI planner, scoring, reach/measure evaluator,
perception/view-cone/occlusion/spot selection, faction relation/reaction/conversion
rules, bearing/restore packing and token-telegraph rules over `IBattlePlannerRules`
(implemented by `FieldContent`). `gameplay/field/RetailText.cs`
owns retail string/number token substitution.
`gameplay/battle/BattleHudState.cs` owns the 30 Hz field battle HUD state machine
and layout rules (HP/MP/RISK bar lengths, limb health tiers, BATTLE MODE slide/pulse,
target part list slides, timing/chain/cue lifetimes, off-screen edge-pointer clamping,
status icon ordering, shortcut cluster slide and gear-change notice queue).
`gameplay/field/RoomTraps.cs` owns room trap reveal/clear state, 30 Hz floor
panel fade/animation timing and trap/save-circle step triggers.
`gameplay/field/ActorSoundMix.cs` owns retail actor sound-mix slides, head-turn
yaw math and SEQ clip script/movement/sound execution (`ActorClipScript`), while
`WolEngine.Core`'s `Ps1GteProjection` owns reusable PS1 GTE perspective clamping
and GPU triangle-span culling.
`gameplay/field/WorkshopRules.cs` owns gadget-bag category limits, Repair DP/PP
cost, MENUC combining attribute/type mixing and MAINMENU equipment ranking,
`gameplay/field/WeaponNamingState.cs` owns the MENU8 weapon-naming keyboard state
machine (20-char buffer, 9×14 grid, side commands, 8-frame entrance wait and
Yes/No/Cancel confirmation), `gameplay/field/StatusScreenState.cs` owns the
MENU4 STATUS screen cursor table, limb defence pages, equipment inspection stages,
fighter cycling and L2 model-rotation state machine, and
`gameplay/field/ReclaimState.cs` owns the MENU2 Break Art and Battle Ability
reclaim progression state machine, `gameplay/field/MagicAndArtsState.cs`
owns the MENU0 Magic/Teleport and MENU1 Break Arts selection state machines, and
`gameplay/field/ContainerMenuState.cs` owns the MENU/MENUD container transfer
and pending-queue state machine, and `gameplay/field/WorkshopMenuState.cs` owns
the MENU12/MENUC workshop SETUP/ASSEMBLE/COMBINE/REPAIR/RENAME state machine.

Dialogue box definitions, number substitution, input waits and choice results
belong to the interpreter. It emits text and controls as portable
`DialogueText`, with box geometry and timing as typed data. The Godot host
projects anchors, shapes fonts, displays choices and reports their receipts.

Flag arithmetic (`flag.set`, `flag.combine`), puzzle timer state (`timer`,
`timer.hold`), frame step (`frame.step`), results-menu flag gates and
`actor.redraw`/`actor.path` script conditions run inside `EventInterpreter`.
All remaining actor lifecycle, room, tile, palette, weather, sky, effect and
field rule commands bind to typed `FieldCommand` records at load time;
`FieldView` no longer parses `JsonElement` or `GDictionary` event arguments.

The vendored wol-engine SDK matches `3ae30abd5a5be4ed11299419d007728c08effbfa`
(`runtime-3ae30abd5a5be4ed11299419d007728c08effbfa`), which includes the
portable flow runtime, field/camera/screen/dialogue/audio/imaging contracts,
`IAssetBackend`, `RiggedModel`, `GodotAssetBackend`, and `RiggedModel3D` on all
three desktop targets. `addons/wol_engine/VENDOR.json` records the qualified
upstream release and archive checksums; ordinary builds and preview CI use these
binaries directly.

For future contract changes, qualify and publish the engine change, then vendor
its three desktop SDKs with the existing release tool before merging/releasing
the consumer. Do not relabel old SDK binaries or edit their provenance manifests.
During development, set `WolEngineSdkRoot` to the local SDK directory. Its
`portable/` subdirectory supplies the matching Core assembly:

```sh
dotnet build -m:1 -p:WolEngineSdkRoot=/path/to/sdk
dotnet run --project tests/gameplay/GameplayContracts.csproj -p:WolEngineSdkRoot=/path/to/sdk
godot-dotnet --headless --path . res://tests/animation_script_contracts.tscn
# Compile the scripts from the player's verified disc image.
godot-dotnet --headless --path . res://tests/event_contracts.tscn -- --disc=/path/to/disc.cue
# Exercise an actual field skip and room handoff through the Godot adapter.
godot-dotnet --headless --fixed-fps 60 --audio-driver Dummy --path . res://tests/field_contracts.tscn -- --install-root=/path/to/installation --room=3,0 --at=9,4 --skip
# This integration check needs the player's verified installation.
godot-dotnet --headless --path . res://tests/title_sequence_contracts.tscn -- --install-root=/path/to/installation
```

Use the qualified editor/API for that SDK and its normal resource identities
under `addons/wol_engine`. The portable checks use a renderer-free backend and
need no installation or disc.
An optional `--disc=/path/to/disc.cue` (or `--installation=/path`) argument tests
real verified content, cold/warm caches, typed late clips and backend cache
isolation. It never supplies fallback content to the game. The headless engine
integration verifies model instances, material preservation and clip binding.

## Other consumers inspected

| Consumer | Existing boundary | Work still needed |
| --- | --- | --- |
| Wildside | `gameplay/Wild2.Gameplay.csproj` separates installation, formats and sound decoding from the backend. | `runtime/field/FieldRoomView.cs`, `FieldCameraRig.cs`, sound output and title/menu presentation still use Godot. |
| Xeno | Typed game state and shared flow execution are established; offline disc translation remains game-owned. | `Xeno.csproj` still compiles engine sources into the host; scene bindings and presentation expose Godot. |
| Saga | Its pinned portable core is already a separate assembly. | `installation/TitleConversion.cs`, `SystemSounds.cs`, `runtime/RetailContent.cs` and title presentation still mix content with Godot construction. |

All four need the same ownership rule. They can share model/device/presentation
contracts while keeping their formats, rules and information in their own games.
They do not need a universal game class or title-specific code inside wol-engine.

## Completed Vagrant boundaries

1. Title, ending, field, battle, menus, effects, actors, and audio all run in
   `Vagrant.Gameplay` over `WolEngine.Core` + `WolEngine.PS1` with zero Godot
   references in the shipping runtime (`EngineBootstrap.cs` + `Vagrant.Gameplay.csproj`).
2. Legacy Godot-hosted integration test harnesses live under `tests/harness/` and
   are excluded from `Release` / `ExportRelease` builds.
3. Next: vendor the published `wol-engine` PS1 SDK release into `addons/wol_engine`
   and progressively migrate remaining Godot integration tests in `tests/` directly
   onto `VagrantApp` / `VagrantFieldController`.
