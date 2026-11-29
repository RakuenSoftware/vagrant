// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Battle;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// Engine-agnostic host port for <see cref="FieldSession"/> (parallel to <see cref="Title.ITitleHost"/>):
/// owns scene/actor/UI/audio presentation while <see cref="FieldSession"/> drives the 30 Hz field control loop
/// (door transitions, event-to-control handoff, menu/shortcut/free-look/interact routing, battle + game-over
/// transitions, player pace/locomotion, gameplay camera, conditions, traps, doors, and pit falls).
/// </summary>
public interface IFieldHost
{
    bool Controlled { get; set; }
    bool Settled { get; }
    bool HasPlayer { get; }
    bool HasControl { get; }
    bool PlayerBusy { get; }
    bool CarryingCrate { get; }
    bool DoorActive { get; }
    bool LidWaiting { get; }
    bool MenuOpen { get; }
    bool EventChainPending { get; }
    bool GameplayCameraInEvent { get; }
    bool BattleBusy { get; }
    bool BattleDrawn { get; }
    bool BattleGameOver { get; }
    bool HasGameOverEvent { get; }
    bool HasBattle { get; }
    BattleFighter? Ashley { get; }
    Vector3 PlayerPosition { get; }
    bool OddFrame { get; }
    (int X, int Z) LastTile { get; set; }
    int SavePoint { set; }

    void StepDoor();
    void OpenGameOverLoad();
    void EnterPlayerControl();
    bool StepMenu(Func<string, bool> pressed);
    void FreezeActors(bool frozen);
    void OpenMenu();
    void StepGameplayCameraInEvent();
    void StepMessage();
    void StepAfterLid();
    void OfferDrops();
    void CheckReclaim();
    bool StepShortcuts();
    void SetLookAround(bool on);
    Vector2 ReadStick();
    bool ReadWalkHeld();
    int ReadCameraTurn();
    void HaltPlayer();
    void Interact();
    void StepBattle(Func<string, bool> pressed);
    void StartGameOverEvent();
    void ShowGameOverNotice();
    void StepPlayerLocomotion(float pace, Vector2 stick, bool walk, bool jump);
    void StepGameplayCamera(int turn, bool zoomPressed);
    void StepTimer();
    void CheckConditions(int kind);
    int PlatformLevelUnderPlayer();
    long TileAttributes(int x, int z, int level);
    void StepOnTrap((int X, int Z) tile);
    void EnterDoor((int X, int Z) tile, int level);
    bool HasFloorSupportUnderPlayer();
    void FallInPit();
}

/// <summary>
/// Portable 30 Hz field gameplay controller (parallel to <see cref="Title.TitleFlow"/>):
/// owns accumulated pad presses, zoom edge, free-look yaw/pitch, game-over event flags, and the
/// authoritative field control tick over <see cref="IFieldHost"/>.
/// </summary>
public sealed class FieldSession
{
    public HashSet<string> Presses { get; } = new(StringComparer.Ordinal);
    public bool ZoomPressed { get; set; }
    public bool LookAround { get; set; }
    public float LookYaw { get; set; }
    public float LookPitch { get; set; }
    public bool GameOverShown { get; set; }
    public bool GameOverEvent { get; set; }

    public void ResetRoom()
    {
        LookAround = false;
        Presses.Clear();
    }

    public static float PaceFor(BattleFighter? fighter) =>
        fighter == null ? 1f : (fighter.Status & 0x8010) != 0 ? 0.5f : fighter.Has(BattleStatus.Quicken) ? 1.25f : 1f;

    /// <summary>Runs one 30 Hz field control tick over <paramref name="host"/>.</summary>
    public void StepControl(IFieldHost host)
    {
        if (host.DoorActive) { host.StepDoor(); return; }
        if (!host.Controlled && host.Settled && GameOverEvent)
        {
            GameOverEvent = false;
            host.OpenGameOverLoad();
            return;
        }
        if (!host.Controlled && host.Settled && host.HasPlayer)
        {
            host.Controlled = true;
            Presses.Clear();
            host.EnterPlayerControl();
        }
        if (!host.Controlled && host.MenuOpen)
        {
            host.StepMenu(Presses.Contains);
            Presses.Clear();
            return;
        }
        if (host.GameplayCameraInEvent && !host.Controlled && host.HasPlayer)
            host.StepGameplayCameraInEvent();

        if (!host.Controlled || !host.HasPlayer || !host.HasControl)
        {
            Presses.Clear();
            host.StepMessage();
            return;
        }

        host.StepMessage();
        if (host.LidWaiting) { host.StepAfterLid(); Presses.Clear(); return; }

        host.OfferDrops();
        if (!host.MenuOpen)
        {
            host.CheckReclaim();
            if (host.MenuOpen) host.FreezeActors(true);
        }
        if (host.MenuOpen)
        {
            if (!host.StepMenu(Presses.Contains) || !host.MenuOpen) host.FreezeActors(false);
            Presses.Clear();
            return;
        }
        if (host.StepShortcuts()) { Presses.Clear(); return; }

        if (Presses.Contains("ps_triangle") && host.HasBattle && !host.BattleBusy && !host.PlayerBusy)
        {
            Presses.Clear();
            host.HaltPlayer();
            host.FreezeActors(true);
            host.OpenMenu();
            return;
        }

        if (LookAround)
        {
            if (Presses.Contains("ps_start") || Presses.Contains("ps_cross") || Presses.Contains("ps_triangle"))
            {
                LookAround = false;
                host.SetLookAround(false);
            }
            else
            {
                var look = host.ReadStick();
                LookYaw = ((LookYaw - look.X * 32f) % 4096f + 4096f) % 4096f;
                LookPitch = Math.Clamp(LookPitch - look.Y * 24f, -0x300, 0x300);
            }
            Presses.Clear();
            return;
        }
        if (Presses.Contains("ps_start") && host.HasBattle && !host.BattleDrawn && !host.BattleBusy && !host.PlayerBusy && !host.CarryingCrate)
        {
            Presses.Clear();
            host.HaltPlayer();
            LookAround = true;
            host.SetLookAround(true);
            return;
        }

        if (Presses.Contains("ps_cross") && host.HasBattle && !host.BattleDrawn && !host.BattleBusy && !host.PlayerBusy)
        {
            Presses.Remove("ps_cross");
            host.Interact();
            if (!host.Controlled || host.EventChainPending) { Presses.Clear(); return; }
        }

        if (host.HasBattle)
        {
            host.StepBattle(button => !host.PlayerBusy && Presses.Contains(button));
            if (host.BattleGameOver && !GameOverShown)
            {
                GameOverShown = true;
                if (host.HasGameOverEvent) { GameOverEvent = true; host.StartGameOverEvent(); }
                else host.ShowGameOverNotice();
            }
        }

        bool jumpPressed = Presses.Contains("ps_square") && !host.BattleBusy;
        Presses.Clear();

        if (!host.BattleBusy && !host.BattleGameOver)
        {
            var fighter = host.Ashley;
            var stick = fighter?.Has(BattleStatus.Paralysis) == true ? Vector2.Zero : host.ReadStick();
            host.StepPlayerLocomotion(PaceFor(fighter), stick, host.ReadWalkHeld() || host.CarryingCrate, jumpPressed && !host.CarryingCrate);
        }

        host.StepGameplayCamera(host.ReadCameraTurn(), ZoomPressed);
        ZoomPressed = false;
        if (host.OddFrame) host.StepTimer();
        host.CheckConditions(0x20);

        var pos = host.PlayerPosition;
        var tile = ((int)MathF.Floor(pos.X / 128f), (int)MathF.Floor(pos.Z / 128f));
        int platformLevel = host.PlatformLevelUnderPlayer();
        long attributes = host.TileAttributes(tile.Item1, tile.Item2, platformLevel >= 2 ? platformLevel : 0);
        if ((attributes & 1L << 13) != 0) host.CheckConditions(0x02);
        if ((tile != host.LastTile || platformLevel >= 2) && host.Controlled)
        {
            host.LastTile = tile;
            host.SavePoint = 0;
            if (host.Controlled && (attributes & 1L << 16) != 0) host.StepOnTrap(tile);
            if (host.Controlled && (attributes & 1L << 14) != 0) host.EnterDoor(tile, platformLevel >= 2 ? platformLevel : 0);
        }
        if (host.Controlled && (attributes & 1L << 17) != 0 && pos.Y > 16f && !host.HasFloorSupportUnderPlayer())
            host.FallInPit();
    }
}
