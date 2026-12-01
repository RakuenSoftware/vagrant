// SPDX-License-Identifier: AGPL-3.0-only
using Godot;
using Wol.Engine.Audio;
using Wol.Games.Vagrant.Audio;

namespace Wol.Games.Vagrant.Runtime;

/// <summary>Godot scene host for <see cref="VagrantSoundDriver"/>.</summary>
public sealed partial class SoundDriver : Node
{
    private VagrantSoundDriver _driver = null!;
    private bool _reportedFailure;

    public string Failure => _driver.Failure;
    public bool MusicPlaying => _driver.MusicPlaying;
    public int MusicBar => _driver.MusicBar;
    public VagrantSoundDriver Inner => _driver;

    public override void _Ready() =>
        _driver = new VagrantSoundDriver(() => new GodotPs1AudioSandbox(), new PcmStreamOutput(this, VagrantSoundDriver.SampleRate, 0.15f));

    public override void _ExitTree() => _driver?.Dispose();

    public override void _Process(double delta)
    {
        if (_driver.Failure.Length != 0)
        {
            if (!_reportedFailure) { GD.PrintErr("Sound driver stopped: " + _driver.Failure); _reportedFailure = true; }
            return;
        }
        _driver.Advance(delta);
    }

    public void Boot(byte[] executable, byte[] wave0000, byte[] wave0005, byte[] wave0200, byte[] effects) =>
        _driver.Boot(executable, wave0000, wave0005, wave0200, effects);
    public void PlayMusic(byte[] sequence, byte[] bank, int volume) => _driver.PlayMusic(sequence, bank, volume);
    public void Stop() => _driver.Stop();
    public void Volume(int volume) => _driver.Volume(volume);
    public void PlaySound(string name, byte[] bank, int id, int group, int pan, int volume) => _driver.PlaySound(name, bank, id, group, pan, volume);
    public void PlayResident(int id, int group, int pan, int volume) => _driver.PlayResident(id, group, pan, volume);
    public void StopSounds(int group) => _driver.StopSounds(group);
    public void ReleaseEventBank() => _driver.ReleaseEventBank();
    public void Reverb(int value) => _driver.Reverb(value);
    public void PlaySequence(byte[] sequence) => _driver.PlaySequence(sequence);
    public void StopSequence() => _driver.StopSequence();
    public void Snapshot() => _driver.Snapshot();
    public void StopAllSounds() => _driver.StopAllSounds();
    public void StopSound(string bankName, byte[]? bank, int id) => _driver.StopSound(bankName, bank, id);
    public void SlideSound(string bankName, byte[]? bank, int id, bool pan, int value, int frames) => _driver.SlideSound(bankName, bank, id, pan, value, frames);
    public void SlideGroup(int group, bool pan, int value, int frames) => _driver.SlideGroup(group, pan, value, frames);
}
