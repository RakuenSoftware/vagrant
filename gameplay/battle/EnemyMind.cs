// SPDX-License-Identifier: AGPL-3.0-only
using System.Numerics;

namespace Wol.Games.Vagrant.Battle;

/// <summary>BATTLE.PRG enemy behaviour routines (0x800F1790) plus Guildenstern's final form (0x800e7f8c).</summary>
public enum EnemyBehaviour { Fighter, KeepsDistance, FollowsAlly, Escort, PackHunter, Bodyguard, Patroller, ScaredEscort, Berserk, None, FinalForm }

/// <summary>High-level movement order the AI gives an enemy's body (0x800deefc).</summary>
public enum EnemyOrder { Stand, Turn, Path, Away, Fly }

/// <summary>Low-level body command posted by the movement engine (0x80075554).</summary>
public enum EnemyBodyCommand { Stand, Turn, Walk, Leap, Warp, Fly, Glide, Land, Rise }

/// <summary>
/// One move an enemy has planned (BATTLE.PRG's 20-byte AI plan entry at +0x2f0, built by 0x800dd918).
/// </summary>
public sealed class EnemyPlanEntry
{
    public int Score, Action, Slot, Index, Limb, Horizon, Weight;
    public BattleFighter Target = null!;
    public EnemyPlanEntry Copy() => (EnemyPlanEntry)MemberwiseClone();
}

/// <summary>
/// Portable BATTLE.PRG enemy AI record (0x484 bytes, 0x800f5878): perception/relations, token/telegraph state,
/// behaviour/chase/patrol/wander/flee/unstick state, movement orders, detour/leap/fly/jump/twist state, and
/// scripted walk cloning (<see cref="Walker"/>).
/// </summary>
public sealed class EnemyMind
{
    // Perception and relations
    public uint[] Relations = new uint[16];
    public uint[] Distances = new uint[16];
    public int Height, Head, Radius = 63;
    public uint SightSquared, HearingSquared;
    public int ConeCosine = -4096;
    public int Sightings;

    // AI flags and behaviour
    public bool BlindSight, SearchesLost, KeepsFacing, Forgets, Defends, Retaliates, Avenges, Convertible;
    public int FleeRule;
    public bool Retreating;
    public bool Converted;
    public int Conversions;
    public EnemyBehaviour Behaviour = EnemyBehaviour.Fighter;
    public EnemyBehaviour? Calmed;
    public int Group, LeaderGroup = -1, Leader = 16;
    public int State = 7, Phase = 3;

    // Token, icons, and voice cues
    public int Token, Refractory, AfterRelease;
    public int Shown, Icon, IconTimer;
    public int VoiceLockout, Cue;
    public EnemyBodyCommand LastCommand;

    // Movement profiles and chase/stuck/flee memory
    public int Moves, ReachBonus, TurnSpeed, DefaultTurn = 128;
    public int FlagsA, FlagsB, SpeedA, SpeedB, HopReach;
    public int ChaseTarget = 16, Stop, Band, LastStop, LastChaseTarget = 16, Unchanged, SearchTimer;
    public bool LastFlag, FaceLatch, Searching;
    public (int X, int Z) LastKnown, TargetHalf;
    public (int X, int Z) Tile = (-1, -1);
    public int SameTile = 2700, Cycle;
    public bool Stuck, Still;
    public (int X, int Z)? Memory;
    public int MemoryTarget = 16, MemoryTimer;
    public (int X, int Z) MemoryTargetTile;
    public int Unstick, UnstickFace = 16;
    public int[] UnstickDirections = new int[4];
    public int FleeTimer;
    public (int X, int Z) Threat;
    public byte[] RingX = new byte[8], RingZ = new byte[8];
    public int RingIndex, RingFill, Pause;
    public int Mode;
    public (int X, int Z) TurnGoal = (-1, -1);
    public bool TurnLatch;
    public float TurnAngle;
    public (int Ticks, int Kind)[] Looks = new (int, int)[8];
    public bool Protecting, Lost;
    public int Intercept;
    public bool Held, Skip, Refreshed;

    // Orders and targets
    public int FaceTarget = 16;
    public Vector3? FacePoint;
    public (int X, int Z) Goal;
    public bool Run;
    public float Heading, TurnTo, TurnRate = 128;
    public EnemyOrder Order;
    public (int X, int Y, int Z) FlyTo;
    public bool NeverRemembers;
    public EnemyPlanEntry? Executing;
    public int Saved = -1;
    public int Dormant;

    // Wander, spots, patrol, and fallback
    public (int X, int Z) Home;
    public int HomeRadius, MoveFrames, IdleFrames, Chance;
    public int WanderCount, WanderState, WanderHeading = -1, Stall, WalkSteps;
    public (int X, int Z) WalkTile;
    public bool UsesSpots;
    public (int X, int Z) Spot;
    public int Route, PatrolTurns, PatrolPoint, PatrolStep = 1, PatrolTimer;
    public EnemyPlanEntry? Fallback;

    // Step/detour/body/jump/flyer/twist movement state (FieldMovement)
    public int StepReach = 1, StepHeight, Shuns, Girth = 63;
    public bool Descends, CrossesZones, Wary, Away, Nearer, Wades, Grounded;
    public int Zone, Passage;
    public bool Closing;
    public uint Detour;
    public (int X, int Z) DetourTile = (-1, -1);
    public int DetourStarts, LeapHold;
    public bool DetourRun;
    public EnemyBodyCommand Command;
    public int Direction;
    public (int X, int Z) LeapTile;
    public Vector3 Course;
    public Vector3 Bound;
    public (int X, int Z)? Nudged;
    public int Riding;
    public (int X, int Z, int Platform)? Dock;
    public bool Airborne;
    public int Aground, Pose = -1;
    public int Settling, SettleFrames, SettleFacing;
    public (int X, int Y, int Z) SettleLeft;
    public Vector3 SettleTo;
    public bool Settled;
    public int Jump, JumpWait, JumpFrames, JumpMode, JumpX, JumpZ, JumpSet, JumpMarks;
    public (int X, int Y, int Z) JumpStep;
    public int Twist, Pitch, TwistMode = -2, PitchTarget, TwistTarget, TwistRate = 30;
    public int? Glance;
    public bool Twists;
    public int TurnFrames, TurnLeft;
    public bool BodyTurn;
    public int Code, CodeValue;
    public bool Posted;
    public bool TurningInPlace;
    public EnemyMind? Script;
    public (int X, int Z) ScriptPoint;
    public bool Beside;
    public (int X, int Z)? Aimed;
    public bool Raised, Plain;
    public bool Routes;

    /// <summary>The point it walks or hops by (+0x17c, +0x180): the same words as a flyer's course across.</summary>
    public (int X, int Z) GoalPoint
    {
        get => ((int)Course.X, (int)Course.Z);
        set => Course = new Vector3(value.X, Course.Y, value.Z);
    }

    /// <summary>
    /// A record for a scripted walk (BATTLE.PRG 0x800e51c8): clones this record with step height 320, reach 3,
    /// zone routing enabled, no detour, and its scripted walk pointing to itself.
    /// </summary>
    public EnemyMind Walker()
    {
        var r = (EnemyMind)MemberwiseClone();
        r.Relations = (uint[])Relations.Clone();
        r.Distances = (uint[])Distances.Clone();
        r.UnstickDirections = (int[])UnstickDirections.Clone();
        r.RingX = (byte[])RingX.Clone();
        r.RingZ = (byte[])RingZ.Clone();
        r.Looks = ((int, int)[])Looks.Clone();
        (r.StepHeight, r.StepReach, r.Routes, r.Detour) = (320, 3, true, 0);
        r.Script = r;
        return r;
    }
}
