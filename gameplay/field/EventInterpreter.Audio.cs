// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Wol.Engine.World;

namespace Wol.Games.Vagrant.Field;

public abstract record EventAudioCommand : FieldCommand;

/// <summary>A resolved soundtrack asset. FadeInFrames is in source frames at 30 Hz.</summary>
public sealed record MusicStart(string Asset, int Volume, int? FadeInFrames) : EventAudioCommand;
public sealed record MusicVolume(int Volume, int Frames) : EventAudioCommand;
public sealed record MusicStop(string? Asset, bool WaitForFade) : EventAudioCommand;
public sealed record MusicHalt : EventAudioCommand;
public sealed record MusicSnapshot : EventAudioCommand;
public sealed record MusicBarWait(int Bar) : EventAudioCommand;
public sealed record SoundPlay(string Asset, int Volume, int Group) : EventAudioCommand;
public sealed record SoundStop(bool All, int? Group, bool Release, int? ResidentId, string Sound) : EventAudioCommand;
public sealed record SoundSlide(bool Pan, int? Group, string Sound, int Value, int Frames) : EventAudioCommand;
public sealed record SoundReverb(int Value) : EventAudioCommand;
public sealed record SoundAmbient(bool Held) : EventAudioCommand;
public sealed record ActorSound(string Selector, IReadOnlyList<int> Sounds) : EventAudioCommand;
public sealed record ActorMix(string Selector, int Mode, int Pan, int Volume, int Frames) : EventAudioCommand;

public sealed partial class EventInterpreter
{
    private enum MusicSlotOperation { Load, Play, Crossfade, Release, Stop }
    private sealed record MusicSlotCommand(int Slot, MusicSlotOperation Operation, string Asset = "", int Volume = 0, int Frames = 0)
        : FieldCommand;

    private readonly Dictionary<int, string> _musicSlots = new();

    /// <summary>Sets a game music slot. Slots persist across room and script loads until replaced or released.</summary>
    public void SetMusicSlot(int slot, string asset) => _musicSlots[slot] = asset;

    private static FieldCommand? BindAudio(string type, JsonElement args)
    {
        int? OptionalInt(string key) => args.TryGetProperty(key, out var value)
            ? value.TryGetInt32(out int whole) ? whole : (int)value.GetDouble() : null;
        int Int(string key, int fallback = 0) => OptionalInt(key) ?? fallback;
        bool Bool(string key) => args.TryGetProperty(key, out var value) && value.GetBoolean();
        string Text(string key) => args.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

        return type switch
        {
            "music.load" => new MusicSlotCommand(Int("slot"), MusicSlotOperation.Load, Asset: Text("music")),
            "music.play" => new MusicSlotCommand(Int("slot"), MusicSlotOperation.Play, Volume: Int("volume")),
            "music.crossfade" => new MusicSlotCommand(Int("slot"), MusicSlotOperation.Crossfade, Volume: Int("volume"), Frames: Int("fade_in")),
            "music.release" => new MusicSlotCommand(Int("slot"), MusicSlotOperation.Release),
            "music.stop" => new MusicSlotCommand(Int("slot"), MusicSlotOperation.Stop),
            "music.volume" => new MusicVolume(Int("volume"), Int("frames")),
            "music.halt" => new MusicHalt(),
            "music.snapshot" => new MusicSnapshot(),
            "music.bar" => new MusicBarWait(Int("bar")),
            "sound.play" => new SoundPlay(Text("sound"), Int("volume"), Int("group", -1)),
            "sound.stop" => new SoundStop(Bool("all"), OptionalInt("group"), Bool("release"), OptionalInt("id"), Text("sound")),
            "sound.volume" => new SoundSlide(false, OptionalInt("group"), Text("sound"), Int("volume"), Int("frames")),
            "sound.pan" => new SoundSlide(true, OptionalInt("group"), Text("sound"), Int("pan"), Int("frames")),
            "sound.reverb" => new SoundReverb(Int("value")),
            "sound.ambient" => new SoundAmbient(Bool("held")),
            "actor.sound" => new ActorSound(Text("actor"), Array.AsReadOnly(args.GetProperty("sounds").EnumerateArray().Select(sound => sound.GetInt32()).ToArray())),
            "actor.mix" => new ActorMix(Text("actor"), Int("mode"), Int("pan"), Int("volume"), Int("frames")),
            _ => null,
        };
    }

    private EventAudioCommand? ResolveMusicSlot(MusicSlotCommand command)
    {
        switch (command.Operation)
        {
            case MusicSlotOperation.Load:
                SetMusicSlot(command.Slot, command.Asset);
                return null;
            case MusicSlotOperation.Release:
                return _musicSlots.Remove(command.Slot, out var released) ? new MusicStop(released, false) : null;
        }

        string? asset = _musicSlots.GetValueOrDefault(command.Slot);
        if (command.Operation == MusicSlotOperation.Stop) return new MusicStop(asset, true);
        if (asset == null) return null;
        return command.Operation == MusicSlotOperation.Crossfade
            ? new MusicStart(asset, Math.Max(command.Volume, 1), command.Frames)
            : new MusicStart(asset, command.Volume, null);
    }
}
