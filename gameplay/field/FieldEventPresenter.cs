// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Flow;
using Wol.Engine.World;
using Wol.Games.Vagrant.Battle;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Godot-free host boundary for <see cref="FieldEventPresenter"/>, implemented by <c>FieldView</c>.
/// </summary>
public interface IFieldEventHost
{
    FieldInventory Inventory { get; }
    PlayRecord Record { get; }
    EventInterpreter Events { get; }
    RoomMechanics Mechanics { get; }
    RoomCollision Collision { get; }
    int Zone { get; }
    int Map { get; }
    bool HudShown { get; set; }
    int EnteredMarker { set; }
    bool Unmapped { set; }
    bool GameEnded { set; }
    int FlagValue(int flag);
    void SetFlag(int flag, int value);
    void Complete(in PresentationReceipt receipt);
    void WaitFor(in PresentationReceipt receipt, Func<bool> done);

    // Rules
    void Vibrate(byte[]? envelope);
    void ShowHud(bool visible);
    int HostileCount();
    void SuspendEnemies(bool suspended);
    void AssignAbilities();
    void ForgetEnemies(int zone, int map);
    void LoadOverlay(int overlay);
    bool OpenResults(in PresentationReceipt receipt);
    void RunEnding();

    // World
    void SetPlatformEnabled(int platform, bool on);
    void SetRoomGroupHidden(int group, bool hidden);
    void SwapRoomGroups(int first, int second);
    void SetWeatherDrift(bool on);
    void SetWeather(int type, int intensity, int direction, int strength, int frames);
    void PlayEventEffect(int effect, string actor);
    void StartEventEffectPart(int part);
    bool AllEffectsIdle();
    void StopAllEffects();
    void SetSkyVisible(bool visible);
    void SetSkyOffset(Vector2 offset);
    void SetSkyParallax(Vector2 parallax);

    // Actors
    bool SpawnActor(string actor, int character, int tileX, int tileZ, bool virtualActor);
    void SetActorFlags(string selector, int flags, int weapon);
    void SetNonPlayerActorsShown(bool shown);
    void SetActorLook(string selector, int speed, Vector3? point, string? target);
    bool DeleteActors(string selector);
    void AttachActor(string actor, string target, int bone);
    void TintActor(string actor, Vector3 color);
    void SetActorTrail(string actor, int part, bool on);
    void CollapseActors(string selector, bool animate);
    (int X, int Z)? ActorTile(string actor);
    (float Distance, float Facing)? MeasureActors(string actor, string target);
    void SetActorWeaponModel(string selector, bool own, string asset);
    void FaceActorToActor(string actor, string target, float speed);
    void MaterialiseActor(string actor, bool reappear);
    void RedrawPlayerWeapon(in PresentationReceipt receipt, bool drawn, int set);
    void WalkActorPath(string actor, int x, int z, bool snap);
    void FaceActorToTile(string actor, int tileX, int tileZ, float speed);
    void SetActorsWeaponMode(string selector, int mode);
    void RestoreActor(string actor);
    void SetActorsDefeated(string selector, bool defeated);

    // Audio
    bool MusicPlaying { get; }
    string MusicAsset { get; }
    void StartMusic(string asset, int volume, int? fadeInFrames);
    void FadeMusicVolume(int volume, int frames);
    void StopMusic(string? asset, bool waitForFade, in PresentationReceipt receipt);
    void HaltMusic();
    void SnapshotMusic();
    int MusicBar { get; }
    void PlaySound(string asset, int volume, int group);
    void StopAllSounds();
    void StopSoundGroup(int group, bool release);
    void StopResidentSound(int residentId);
    void StopSound(string sound);
    void SlideSoundGroup(int group, bool pan, int value, int frames);
    void SlideSound(string sound, bool pan, int value, int frames);
    void SetReverb(int value);
    void SetAmbientHeld(bool held);
    void MixActorSounds(string selector, int mode, int pan, int volume, int frames);
    void PlayRandomActorSound(string selector, IReadOnlyList<int> sounds);
}

/// <summary>
/// Portable dispatcher for Vagrant Story's typed field event commands (<see cref="EventRuleCommand"/>,
/// <see cref="EventWorldCommand"/>, <see cref="EventActorCommand"/>, <see cref="EventAudioCommand"/>),
/// owning all game-rule command semantics with zero Godot references.
/// </summary>
public sealed class FieldEventPresenter
{
    private readonly IFieldEventHost _host;

    public FieldEventPresenter(IFieldEventHost host) => _host = host;

    public bool PresentRule(in PresentationReceipt receipt, EventRuleCommand command)
    {
        switch (command)
        {
            case PadVibrate vibrate:
                _host.Vibrate(vibrate.Envelope);
                return true;
            case HudVisibility hud:
                _host.HudShown = hud.Visible;
                _host.ShowHud(hud.Visible);
                if (hud.Awaited) _host.Complete(receipt);
                return true;
            case FlagItemCount count:
                _host.SetFlag(count.Flag, _host.Inventory.ItemCount(count.Item));
                _host.Complete(receipt);
                return true;
            case BattleEnemyCount:
                _host.SetFlag(0xB1, _host.HostileCount());
                return true;
            case BattleSuspend suspend:
                _host.SuspendEnemies(suspend.Suspended);
                return true;
            case AbilityLearn learn:
            {
                bool known = _host.Inventory.Abilities.Contains(learn.Action);
                if (learn.Learn)
                {
                    if (!known)
                    {
                        _host.Inventory.Abilities.Add(learn.Action);
                        _host.AssignAbilities();
                    }
                    _host.SetFlag(0xB1, known ? 0 : 1);
                }
                else _host.SetFlag(0xB1, known ? 1 : 0);
                _host.Complete(receipt);
                return true;
            }
            case EnemiesForget forget:
                _host.ForgetEnemies(forget.Zone, forget.Map);
                return true;
            case MapEntered entered:
                _host.EnteredMarker = entered.Marker;
                return true;
            case MapUnvisited:
                _host.Unmapped = true;
                _host.Inventory.Visited.Remove((_host.Zone, _host.Map));
                return true;
            case OverlayLoad overlay:
                _host.LoadOverlay(overlay.Overlay);
                return true;
            case ResultsMenu results:
                if (results.RecordTimeTrial && _host.Record.TimeTrials.Count < 8)
                    _host.Record.TimeTrials.Add(_host.Zone * 256 + _host.Map);
                if (!results.ShowResults || !_host.OpenResults(receipt))
                {
                    if (results.Awaited) _host.Complete(receipt);
                }
                return true;
            case GameEnding:
                _host.GameEnded = true;
                _host.Record.Clears = Math.Min(99, _host.FlagValue(0) + 1);
                _host.RunEnding();
                return true;
            default:
                return false;
        }
    }

    public bool PresentWorld(in PresentationReceipt receipt, EventWorldCommand command)
    {
        switch (command)
        {
            case RoomAnimation animation:
                _host.Mechanics.TriggerAnimation(animation.Index, animation.Start);
                return true;
            case RoomPlatforms platforms:
                if (platforms.Frozen is bool frozen) _host.Mechanics.PlatformsFrozen = frozen;
                if (platforms.Hold is int hold) _host.Mechanics.PlatformHold = hold;
                return true;
            case RoomPlatform platform:
                _host.SetPlatformEnabled(platform.Platform, platform.On);
                return true;
            case RoomGroup group:
                _host.SetRoomGroupHidden(group.Group, group.Hidden);
                return true;
            case RoomSwapGroups swap:
                _host.SwapRoomGroups(swap.First, swap.Second);
                return true;
            case TileBlock block:
                _host.Collision.BlockTile(block.TileX, block.TileZ, block.Blocked);
                return true;
            case WeatherDrift drift:
                _host.SetWeatherDrift(drift.On);
                return true;
            case WeatherSet weather:
                _host.SetWeather(weather.Type, weather.Intensity, weather.Direction, weather.Strength, weather.Frames);
                return true;
            case EffectPlay play:
                _host.PlayEventEffect(play.Effect, play.Actor);
                return true;
            case EffectPart part:
                _host.StartEventEffectPart(part.Part);
                return true;
            case EffectWait:
                _host.WaitFor(receipt, _host.AllEffectsIdle);
                return true;
            case EffectStop:
                _host.StopAllEffects();
                return true;
            case SkyShow sky:
                _host.SetSkyVisible(sky.Visible);
                return true;
            case SkyOffset offset:
                _host.SetSkyOffset(offset.Offset);
                return true;
            case SkyParallax parallax:
                _host.SetSkyParallax(parallax.Parallax);
                return true;
            default:
                return false;
        }
    }

    public bool PresentEventActor(in PresentationReceipt receipt, EventActorCommand command, out bool failed)
    {
        failed = false;
        switch (command)
        {
            case ActorSpawn spawn:
                failed = !_host.SpawnActor(spawn.Actor, spawn.Character, spawn.TileX, spawn.TileZ, spawn.Virtual);
                return true;
            case ActorFlags flags:
                _host.SetActorFlags(flags.Actor, flags.Flags, flags.Weapon);
                return true;
            case ActorsShown shown:
                _host.SetNonPlayerActorsShown(shown.Shown);
                return true;
            case ActorLook look:
                _host.SetActorLook(look.Actor, look.Speed, look.Point, look.Target);
                return true;
            case ActorDelete delete:
                failed = !_host.DeleteActors(delete.Actor);
                return true;
            case ActorAttach attach:
                _host.AttachActor(attach.Actor, attach.Target, attach.Bone);
                return true;
            case ActorTint tint:
                _host.TintActor(tint.Actor, tint.Color);
                return true;
            case ActorTrail trail:
                _host.SetActorTrail(trail.Actor, trail.Part, trail.On);
                return true;
            case ActorCollapse collapse:
                _host.CollapseActors(collapse.Actor, collapse.Animate);
                return true;
            case ActorTileFlags tileFlags:
            {
                var tile = _host.ActorTile(tileFlags.Actor);
                var values = tile is { } p ? new[] { p.X, 0, p.Z } : new[] { 0xFF };
                for (int i = 0; i < values.Length; i++) _host.SetFlag(tileFlags.Flag + i, values[i]);
                _host.Complete(receipt);
                return true;
            }
            case ActorMeasure measure:
            {
                if (_host.MeasureActors(measure.Actor, measure.Target) is { } m)
                {
                    int distance = (int)(m.Distance / measure.Unit);
                    _host.SetFlag(measure.Flag, measure.Bearing ? Math.Min(255, distance) : distance);
                    if (measure.Bearing) _host.SetFlag(measure.Flag + 1, (int)((((m.Facing % 4096f) + 4096f) % 4096f) / 16f));
                }
                _host.Complete(receipt);
                return true;
            }
            case ActorWeaponModel weaponModel:
                _host.SetActorWeaponModel(weaponModel.Actor, weaponModel.Own, weaponModel.Asset);
                if (weaponModel.Awaited) _host.Complete(receipt);
                return true;
            case ActorFaceActor faceActor:
                _host.FaceActorToActor(faceActor.Actor, faceActor.Target, faceActor.Speed);
                return true;
            case ActorMaterialise materialise:
                if (materialise.State is 1 or 2) _host.MaterialiseActor(materialise.Actor, materialise.State == 2);
                return true;
            case ActorRedraw redraw:
                _host.RedrawPlayerWeapon(receipt, redraw.Drawn, redraw.Set);
                return true;
            case ActorPath path:
                _host.WalkActorPath(path.Actor, path.X, path.Z, path.Snap);
                return true;
            case ActorFaceTile faceTile:
                _host.FaceActorToTile(faceTile.Actor, faceTile.TileX, faceTile.TileZ, faceTile.Speed);
                return true;
            case ActorWeaponMode weapon:
                _host.SetActorsWeaponMode(weapon.Actor, weapon.Mode);
                return true;
            case ActorRestore restore:
                _host.RestoreActor(restore.Actor);
                return true;
            case ActorDefeated defeated:
                _host.SetActorsDefeated(defeated.Actor, defeated.Defeated);
                return true;
            default:
                return false;
        }
    }

    public bool PresentAudio(in PresentationReceipt receipt, EventAudioCommand command)
    {
        switch (command)
        {
            case MusicStart start:
                if (start.FadeInFrames is int duration) _host.StartMusic(start.Asset, start.Volume, duration);
                else if (start.Asset != _host.MusicAsset || !_host.MusicPlaying) _host.StartMusic(start.Asset, start.Volume, null);
                return true;
            case MusicVolume volume:
                if (_host.MusicPlaying) _host.FadeMusicVolume(volume.Volume, volume.Frames);
                return true;
            case MusicStop stop:
                _host.StopMusic(stop.Asset, stop.WaitForFade, receipt);
                return true;
            case MusicHalt:
                _host.HaltMusic();
                return true;
            case MusicSnapshot:
                _host.SnapshotMusic();
                return true;
            case MusicBarWait bar:
                _host.WaitFor(receipt, () => _host.MusicBar is var at && (at < 0 || at >= bar.Bar));
                return true;
            case SoundPlay sound:
                _host.PlaySound(sound.Asset, sound.Volume, sound.Group);
                return true;
            case SoundStop { All: true }:
                _host.StopAllSounds();
                return true;
            case SoundStop { Group: int group } stop:
                _host.StopSoundGroup(group, stop.Release);
                return true;
            case SoundStop { ResidentId: int resident }:
                _host.StopResidentSound(resident);
                return true;
            case SoundStop stop:
                _host.StopSound(stop.Sound);
                return true;
            case SoundSlide { Group: int group } slide:
                _host.SlideSoundGroup(group, slide.Pan, slide.Value, slide.Frames);
                return true;
            case SoundSlide slide:
                _host.SlideSound(slide.Sound, slide.Pan, slide.Value, slide.Frames);
                return true;
            case SoundReverb reverb:
                _host.SetReverb(reverb.Value);
                return true;
            case SoundAmbient ambient:
                _host.SetAmbientHeld(ambient.Held);
                return true;
            case ActorMix mix:
                _host.MixActorSounds(mix.Selector, mix.Mode, mix.Pan, mix.Volume, mix.Frames);
                return true;
            case ActorSound sound:
                _host.PlayRandomActorSound(sound.Selector, sound.Sounds);
                return true;
            default:
                return false;
        }
    }
}
