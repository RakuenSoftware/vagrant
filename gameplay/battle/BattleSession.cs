// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.Vagrant.Battle;

/// <summary>Retail BATTLE.PRG top-level combat phase.</summary>
public enum BattlePhase { Free, Drawing, Sheathing, Sphere, Striking, Dying, Over, Casting }

/// <summary>
/// Engine-agnostic host port for <see cref="BattleSession"/>: owns actor/HUD/effect bindings
/// while <see cref="BattleSession"/> drives the 30 Hz combat phase machine and action lifecycle.
/// </summary>
public interface IBattleHost
{
    BattleFighter? Ashley { get; }
    bool AshleyAnimWaiting { get; }
    bool EnemyCastOrReleaseActive { get; }
    int TargetableHostileCount { get; }
    void StepNumbers();
    void StepClocks(bool openingSphere);
    void ShowRange(bool shown);
    void BeginDrawOrSheathe(BattlePhase phase);
    void OpenSphere();
    void SetAshleyAnimationSet(string set);
    void StepSphere();
    void PulseHighlight();
    void StepStrike();
    void StepCast();
    void EmbodyEnemies();
    void OnActionEnded();
    void Replan();
    void StepBalloons(bool sphereOpen);
    void StepEnemiesAndCast();
    void StepEnemyRelease();
    void StepRange();
    void ShowWeapons();
    void ShowStatus();
    void StepActing();
}

/// <summary>
/// Portable 30 Hz combat phase state machine (BATTLE.PRG main battle loop): weapon draw/sheathe,
/// sphere pause, strike/cast/dying/over transitions, enemy body-before-AI ordering, and replanning
/// on action completion or hostile-count changes.
/// </summary>
public sealed class BattleSession
{
    public BattlePhase Phase { get; set; } = BattlePhase.Free;
    public bool Drawn { get; set; }
    public int Frames { get; set; }
    public int Stagger { get; set; }
    public int EmptySphere { get; set; }
    public bool WasActing { get; set; }
    public int HostileCount { get; set; } = -1;

    public bool GameOver => Phase == BattlePhase.Over;
    public bool Paused => Phase == BattlePhase.Sphere;
    public bool Busy => Phase != BattlePhase.Free || Stagger > 0;

    /// <summary>Ashley's weapon shows from partway into draw (&lt;40 frames left) until partway into sheathe (&gt;35 frames left).</summary>
    public bool AshleyWeaponVisible => Phase switch
    {
        BattlePhase.Drawing => Frames < 40,
        BattlePhase.Sheathing => Frames > 35,
        _ => Drawn,
    };

    /// <summary>Advances the battle session by one 30 Hz frame.</summary>
    public void Step(Func<string, bool> pressed, IBattleHost host)
    {
        var ashley = host.Ashley;
        if (ashley == null) return;
        host.StepNumbers();
        if (Stagger > 0) Stagger--;

        host.StepClocks(Phase == BattlePhase.Free && Drawn && !ashley.Has(BattleStatus.Paralysis) && pressed("ps_circle"));

        switch (Phase)
        {
            case BattlePhase.Free:
                if (EmptySphere > 0 && --EmptySphere == 0) host.ShowRange(false);
                if (ashley.Has(BattleStatus.Paralysis)) break;
                if (pressed("ps_circle"))
                {
                    if (!Drawn) host.BeginDrawOrSheathe(BattlePhase.Drawing);
                    else host.OpenSphere();
                }
                else if (Drawn && pressed("ps_cross"))
                    host.BeginDrawOrSheathe(BattlePhase.Sheathing);
                break;
            case BattlePhase.Drawing:
            case BattlePhase.Sheathing:
                if (--Frames > 0 && host.AshleyAnimWaiting) break;
                Drawn = Phase == BattlePhase.Drawing;
                ashley.Drawn = Drawn;
                ashley.Set = Drawn ? ashley.BattleSet : "base";
                host.SetAshleyAnimationSet(ashley.Set);
                Phase = BattlePhase.Free;
                break;
            case BattlePhase.Sphere:
                host.StepSphere();
                host.PulseHighlight();
                break;
            case BattlePhase.Striking:
                host.StepStrike();
                break;
            case BattlePhase.Dying:
                if (--Frames <= 0) Phase = BattlePhase.Over;
                break;
            case BattlePhase.Casting:
                host.StepCast();
                break;
        }

        if (Phase is BattlePhase.Free or BattlePhase.Drawing or BattlePhase.Sheathing && !ashley.Dead)
            host.EmbodyEnemies();

        bool acting = Phase is BattlePhase.Striking or BattlePhase.Casting || host.EnemyCastOrReleaseActive;
        int hostile = host.TargetableHostileCount;
        if (!acting && WasActing) host.OnActionEnded();
        else if (!acting && hostile != HostileCount) host.Replan();
        WasActing = acting;
        if (!acting) HostileCount = hostile;

        host.StepBalloons(Phase == BattlePhase.Sphere);
        if (Phase is BattlePhase.Free or BattlePhase.Drawing or BattlePhase.Sheathing)
            host.StepEnemiesAndCast();
        host.StepEnemyRelease();
        host.StepRange();
        host.ShowWeapons();
        host.ShowStatus();
        host.StepActing();
    }
}
