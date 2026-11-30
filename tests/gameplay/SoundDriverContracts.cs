// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Audio;
using Wol.Games.Vagrant.Audio;

internal static class SoundDriverContracts
{
    public static void Check()
    {
        var sandbox = new FakeSandbox();
        var output = new FakeOutput { HasDevice = false };
        using var driver = new VagrantSoundDriver(() => sandbox, output);
        driver.Boot([1, 2], [3], [4], [5], [6]);
        if (!sandbox.Loaded || sandbox.SpuWrites.Count != 1 || sandbox.SpuWrites[0] != (0x1AA / 2, 0xC000))
            throw new InvalidOperationException("Sound driver boot did not initialize the sandbox and SPU control.");

        driver.PlayMusic([10, 11], [12, 13], 100);
        sandbox.Words[0x80037820] = 0x80040000;
        sandbox.Words[0x80040004] = 1;
        sandbox.Words[0x80040000 + 124] = 7;
        if (!driver.MusicPlaying || driver.MusicBar != 7)
            throw new InvalidOperationException("Sound driver did not report music playback or bar from sandbox RAM.");

        // 1/60s at 240 Hz is 4 ticks (735 stereo frames at 44100 Hz).
        driver.Advance(1.0 / 60.0);
        if (sandbox.RenderedFrames != 735)
            throw new InvalidOperationException($"Expected 735 rendered frames for 1/60s, got {sandbox.RenderedFrames}.");

        driver.PlayResident(3, 1, 128, 90);
        driver.PlayResident(4, 1, 128, 90);
        // Group 1 rotates voices 1..6 (bits 1<<1, 1<<2).
        int firstVoice = sandbox.Calls[^2].Args[1], secondVoice = sandbox.Calls[^1].Args[1];
        if (firstVoice != (1 << 1) || secondVoice != (1 << 2))
            throw new InvalidOperationException("Group 1 one-shot voices did not rotate across voices 1..6.");

        driver.Stop();
        if (driver.MusicPlaying || driver.MusicBar != -1)
            throw new InvalidOperationException("Stopping music did not clear playback state.");
        Console.WriteLine("SOUND_DRIVER_CONTRACTS_OK: portable PS1 audio sandbox boot, 240 Hz clock, music bar and voice rotation");
    }

    private sealed class FakeSandbox : IPs1AudioSandbox
    {
        public bool Loaded;
        public int RenderedFrames;
        public readonly List<(int Reg, int Value)> SpuWrites = new();
        public readonly List<(long Address, int[] Args)> Calls = new();
        public readonly Dictionary<long, long> Words = new();

        public bool LoadExecutable(byte[] executable) => Loaded = executable.Length > 0;
        public void AddReturn(long address, int value) { }
        public void AddSpuTransfer(long setAddress, long writeSpu, int value) { }
        public int Call(long address, int[] arguments, long budget) { Calls.Add((address, arguments)); return 0; }
        public string GetLastError() => "";
        public void WriteMemory(long address, byte[] data) { }
        public long ReadWord(long address) => Words.GetValueOrDefault(address);
        public void SpuWrite(int register, int value) => SpuWrites.Add((register, value));
        public byte[] Render(int frames) { RenderedFrames += frames; return new byte[frames * 4]; }
        public void Dispose() { }
    }

    private sealed class FakeOutput : IPcmAudioOutput
    {
        public bool HasDevice { get; init; }
        public bool CanPushFrames(int count) => true;
        public bool PushFrames(ReadOnlySpan<byte> samples) => true;
    }
}
