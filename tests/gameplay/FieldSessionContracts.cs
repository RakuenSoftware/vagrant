// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Battle;
using Wol.Games.Vagrant.Field;

internal static class FieldSessionContracts
{
    public static void Check()
    {
        var session = new FieldSession();
        var host = new StubFieldHost();

        // Settled event hands control to player.
        host.Settled = true;
        host.HasPlayer = true;
        host.HasControl = true;
        host.HasBattle = true;
        host.Ashley = new BattleFighter();
        session.StepControl(host);
        if (!host.Controlled || !host.EnteredControl)
            throw new InvalidOperationException("FieldSession did not hand off to player control when settled.");

        // Triangle opens menu and freezes actors.
        session.Presses.Add("ps_triangle");
        session.StepControl(host);
        if (!host.OpenedMenu || !host.Frozen)
            throw new InvalidOperationException("FieldSession Triangle did not open menu and freeze actors.");

        // Start enters free-look; stick updates LookYaw/LookPitch; Cross exits free-look.
        session.Presses.Add("ps_start");
        session.StepControl(host);
        if (!session.LookAround) throw new InvalidOperationException("FieldSession Start did not enter free-look.");
        host.Stick = new Vector2(1, -1);
        session.StepControl(host);
        if (session.LookYaw != 4064f || session.LookPitch != 24f)
            throw new InvalidOperationException($"FieldSession free-look yaw/pitch mismatch: {session.LookYaw}, {session.LookPitch}.");
        session.Presses.Add("ps_cross");
        session.StepControl(host);
        if (session.LookAround) throw new InvalidOperationException("FieldSession Cross did not exit free-look.");

        // PaceFor: slow/numbness -> 0.5, Quicken -> 1.25, normal -> 1.0.
        var f = new BattleFighter();
        if (FieldSession.PaceFor(f) != 1f) throw new InvalidOperationException("Default pace should be 1.");
        f.Status = 0x10;
        if (FieldSession.PaceFor(f) != 0.5f) throw new InvalidOperationException("Slow pace should be 0.5.");
        f.Status = 1u << BattleStatus.Bit(BattleStatus.Quicken);
        if (FieldSession.PaceFor(f) != 1.25f) throw new InvalidOperationException("Quicken pace should be 1.25.");

        // Tile attributes trigger trap (bit 16), door (bit 14), and pit fall (bit 17 + Y > 16).
        host.PlayerPosition = new Vector3(256 + 64, 32, 128 + 64);
        host.Attributes = (1L << 16) | (1L << 14) | (1L << 17);
        session.StepControl(host);
        if (!host.SteppedTrap || !host.EnteredDoor || !host.FellInPit)
            throw new InvalidOperationException("FieldSession did not trigger trap, door and pit from tile attributes.");

        // BattleGameOver starts EVT0000 and, once settled, opens LOAD screen.
        host.Attributes = 0;
        host.BattleGameOver = true;
        host.HasGameOverEvent = true;
        session.StepControl(host);
        if (!host.StartedGameOver || !session.GameOverEvent)
            throw new InvalidOperationException("FieldSession did not start game-over event.");
        host.Controlled = false;
        host.Settled = true;
        session.StepControl(host);
        if (!host.OpenedGameOverLoad || session.GameOverEvent)
            throw new InvalidOperationException("FieldSession did not open game-over LOAD screen once settled.");

        Console.WriteLine("FIELD_SESSION_CONTRACTS_OK: IFieldHost control handoff, menu, free-look, pace, traps/doors/pits and game-over flow without Godot");
    }

    private sealed class StubFieldHost : IFieldHost
    {
        public bool EnteredControl, OpenedMenu, Frozen, SteppedTrap, EnteredDoor, FellInPit, StartedGameOver, OpenedGameOverLoad;
        public Vector2 Stick;
        public long Attributes;
        public bool Controlled { get; set; }
        public bool Settled { get; set; }
        public bool HasPlayer { get; set; }
        public bool HasControl { get; set; }
        public bool PlayerBusy => false;
        public bool CarryingCrate => false;
        public bool DoorActive => false;
        public bool LidWaiting => false;
        public bool MenuOpen => false;
        public bool EventChainPending => false;
        public bool GameplayCameraInEvent => false;
        public bool BattleBusy => false;
        public bool BattleDrawn => false;
        public bool BattleGameOver { get; set; }
        public bool HasGameOverEvent { get; set; }
        public bool HasBattle { get; set; }
        public BattleFighter? Ashley { get; set; }
        public Vector3 PlayerPosition { get; set; }
        public bool OddFrame => true;
        public (int X, int Z) LastTile { get; set; } = (-1, -1);
        public int SavePoint { set { } }
        public void StepDoor() { }
        public void OpenGameOverLoad() => OpenedGameOverLoad = true;
        public void EnterPlayerControl() => EnteredControl = true;
        public bool StepMenu(Func<string, bool> pressed) => false;
        public void FreezeActors(bool frozen) => Frozen = frozen;
        public void OpenMenu() => OpenedMenu = true;
        public void StepGameplayCameraInEvent() { }
        public void StepMessage() { }
        public void StepAfterLid() { }
        public void OfferDrops() { }
        public void CheckReclaim() { }
        public bool StepShortcuts() => false;
        public void SetLookAround(bool on) { }
        public Vector2 ReadStick() => Stick;
        public bool ReadWalkHeld() => false;
        public int ReadCameraTurn() => 0;
        public void HaltPlayer() { }
        public void Interact() { }
        public void StepBattle(Func<string, bool> pressed) { }
        public void StartGameOverEvent() => StartedGameOver = true;
        public void ShowGameOverNotice() { }
        public void StepPlayerLocomotion(float pace, Vector2 stick, bool walk, bool jump) { }
        public void StepGameplayCamera(int turn, bool zoomPressed) { }
        public void StepTimer() { }
        public void CheckConditions(int kind) { }
        public int PlatformLevelUnderPlayer() => 1;
        public long TileAttributes(int x, int z, int level) => Attributes;
        public void StepOnTrap((int X, int Z) tile) => SteppedTrap = true;
        public void EnterDoor((int X, int Z) tile, int level) => EnteredDoor = true;
        public bool HasFloorSupportUnderPlayer() => false;
        public void FallInPit() => FellInPit = true;
    }
}
