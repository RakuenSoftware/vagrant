// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Runtime;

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
    /// Decodes the 32-bit retail BATTLE.PRG AI word (0x800e5a9c / 0x800e6178) into senses, temper flags,
    /// wander pace, step limits, trap shunning, and hop reach. Returns the decoded faction (bits 21..22).
    /// </summary>
    public int ConfigureFromAiWord(
        uint ai,
        int actorIndex,
        int girth,
        (int Flags, int Speed) profileA,
        (int Flags, int Speed) profileB,
        bool hasProfiles,
        FieldContent field)
    {
        var (sight, cone, rate) = field.Senses(ai);
        Radius = actorIndex == 0 ? 40 : Math.Min(girth, 62);
        SightSquared = sight;
        HearingSquared = Math.Min(sight, 0x240000u);
        ConeCosine = field.Cos(cone / 2 * 4096 / 360);
        DefaultTurn = girth > 128 ? 32 : 128;
        KeepsFacing = (ai >> 7 & 1) != 0;
        SearchesLost = (ai >> 13 & 1) != 0;
        BlindSight = (ai >> 15 & 1) != 0;
        Forgets = (ai >> 23 & 1) != 0;
        Defends = (ai >> 24 & 1) != 0;
        Retaliates = (ai >> 25 & 1) != 0;
        Avenges = (ai >> 26 & 1) != 0;
        Convertible = (ai >> 27 & 1) != 0;
        FleeRule = (int)(ai >> 28 & 3);
        (MoveFrames, IdleFrames, Chance) = field.WanderPace(ai);
        TurnSpeed = DefaultTurn * rate >> 4;
        if (hasProfiles)
        {
            (FlagsA, SpeedA) = (profileA.Flags, profileA.Speed * 9 / 10);
            (FlagsB, SpeedB) = (profileB.Flags, profileB.Speed * 9 / 10);
        }
        Moves = FlagsA | FlagsB;
        StepReach = (int)(ai >> 10 & 3) + 1;
        StepHeight = (ai >> 8 & 3) switch { 1 => 130, 2 => 258, 3 => 514, _ => 0 };
        Shuns = (Moves & 0xC0) != 0 ? 0 : (ai >> 30) switch { 0 => 4, 1 => 5, 2 => 5, _ => 7 };
        Girth = girth > 128 ? girth : Radius;
        ReachBonus = Math.Max(SpeedA, SpeedB);
        HopReach = (FlagsA & 8) != 0 ? SpeedA << 7 : (FlagsB & 8) != 0 ? SpeedB << 7 : 0;
        if ((long)(HopReach - 64) * (HopReach - 64) > SightSquared) HopReach = field.Root(SightSquared) - 64;
        return (int)(ai >> 21 & 3);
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

    /// <summary>Squared distance between two tiles in tile units (BATTLE.PRG 0x800e45f4).</summary>
    public static int Apart((int X, int Z) a, (int X, int Z) b) =>
        (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

    /// <summary>
    /// Whether a step from <paramref name="from"/> to <paramref name="to"/> in direction <paramref name="d"/> is
    /// lawful (BATTLE.PRG 0x800d96c8): 1 yes, 0 no, -1 too near the target it chases.
    /// </summary>
    public int StepLegal(
        (int X, int Z) from,
        (int X, int Z) to,
        int d,
        BattleNavGrid nav,
        Func<int, int> ahead,
        (int X, int Z)? chaseTargetPos)
    {
        if (Grounded || (uint)to.X >= (uint)nav.Width || (uint)to.Z >= (uint)nav.Depth) return 0;
        int a = nav.Cell(to);
        if ((a & 0x30) != 0 || !CrossesZones && (a & 15) != Zone) return 0;
        int dx = to.X - from.X, dz = Math.Abs(to.Z - from.Z), dy = nav.FloorOf(to) - nav.FloorOf(from);
        bool reach = true;
        if (dx < 2 && dz < 2)
        {
            if (ahead(d) != 0) return 0;
            if (!Wary && dy > 0) reach = false;
        }
        if (reach)
        {
            if (dx + dz > StepReach) return 0;
            int h = (Moves & 0xF8) != 0 ? 8192 : StepHeight;
            if (Wary && dy > h || dy < -h) return 0;
        }
        if (!Nearer) return 1;
        if (Mode == 1 && chaseTargetPos is var (tx, tz))
        {
            long ex = to.X * 128 + 64 - (tx & 0xFFFF), ez = to.Z * 128 + 64 - (tz & 0xFFFF), stop = Stop - 96;
            if (ex * ex + ez * ez < stop * stop) return -1;
        }
        return Apart(to, Goal) < Apart(Tile, Goal) ? 1 : 0;
    }

    /// <summary>A leap across a drop ahead in a walled room (BATTLE.PRG 0x800e49d8).</summary>
    public (int X, int Z)? LeapAcross(
        (int X, int Z) ahead,
        int d,
        int n,
        BattleNavGrid nav,
        Func<(int X, int Z), (int X, int Z), int, int> legal,
        Func<(int X, int Z), int> tileFree)
    {
        if (nav.Walls == null) return null;
        int low = nav.RawFloor(ahead);
        if (low < 0) return null;
        low = low << 17 >> 17;
        if (!(nav.FloorOf(Tile) < low) || n == 0) return null;
        int last = Math.Max(n - 1, 1);
        for (int k = 1; k <= last; k++)
        {
            var q = (ahead.X + k * BattleNavGrid.Directions[d].X, ahead.Z + k * BattleNavGrid.Directions[d].Z);
            if (nav.FloorOf(q) >= low) continue;
            return legal(Tile, q, d) > 0 && tileFree(q) > 0 ? q : null;
        }
        return null;
    }

    /// <summary>A leap over consecutive pit tiles (BATTLE.PRG 0x800db93c): 1 leap tile, 2 taken, 0 none.</summary>
    public ((int X, int Z) Tile, int Kind) LeapOverPit(
        (int X, int Z) n,
        int e,
        BattleNavGrid nav,
        Func<(int X, int Z), (int X, int Z), int, int> legal,
        Func<(int X, int Z), int> tileFree)
    {
        if ((nav.Cell(n) & 0x20) == 0) return (n, 0);
        int k = 0;
        var q = n;
        do { q = BattleNavGrid.Step(q, e); k++; } while ((nav.Cell(q) & 0x20) != 0);
        if (k >= Math.Min(StepReach, 3)) return (q, 0);
        int r = legal(Tile, q, e);
        if (r != 1) return (q, r < 0 ? 2 : 0);
        int v = tileFree(q);
        return (q, v > 0 ? 1 : v < 0 ? 2 : 0);
    }

    /// <summary>A climb or pit-leap in blocked directions (BATTLE.PRG 0x800d8400): 1 leap tile, 2 taken, 0 none.</summary>
    public ((int X, int Z) Tile, int Kind) StepClimb(
        int a,
        int b,
        int h,
        BattleNavGrid nav,
        Func<(int X, int Z), (int X, int Z), int, int> legal,
        Func<(int X, int Z), int> tileFree)
    {
        if (Grounded) return (default, 0);
        int[] ways;
        if (a == b) ways = new[] { h };
        else
        {
            int q = (h & 0xFFF) >> 10;
            if ((h & 0x3FF) > 512) q = (q + 1) & 3;
            ways = new[] { 2 * q, a == 2 * q ? b : a };
        }
        foreach (int e in ways)
        {
            var n = BattleNavGrid.Step(Tile, e & 7);
            int r = legal(Tile, n, e & 7);
            if (r > 0)
            {
                int v = tileFree(n);
                return v > 0 ? (n, 1) : v < 0 ? (n, 2) : (default, 0);
            }
            if (r < 0) return (n, 2);
            var (over, kind) = LeapOverPit(n, e & 7, nav, legal, tileFree);
            if (kind != 0) return (over, kind);
        }
        return (default, 0);
    }

    /// <summary>Angle difference wrapped to [-2048, 2048] (BATTLE.PRG 0x800a9eb4, 0x800aa850).</summary>
    public static int WrapAngle(int d)
    {
        d = (short)d;
        if (d > 2048) d -= 4096;
        if (d < -2048) d += 4096;
        return d;
    }

    /// <summary>Sets upper-body twist target and rate if the model supports twisting (0x8009fc60).</summary>
    public void SetTwist(int mode, int pitch, int twist, int rate)
    {
        if (!Twists) return;
        (TwistMode, PitchTarget, TwistTarget, TwistRate) = (mode, pitch, twist, rate);
    }

    /// <summary>Advances upper-body twist/pitch by one frame; returns whether HeldYaw should be updated and its value.</summary>
    public (bool Update, int? HeldYaw) StepTwist(int pose, float currentFacing)
    {
        if (!Twists) return (false, null);
        int ty = 0, tp = 0;
        if (TwistMode == -2 && Twist == 0 && Pitch == 0) return (true, null);
        if (TwistMode != -2)
        {
            int a = pose >= 100 ? pose - 100 : pose;
            bool shown = Airborne ? a is >= 8 and <= 34 : a is 0 or 1 or 6 or 13 or 14 or 17 or 18;
            if (shown)
            {
                (tp, ty) = TwistMode == -3 ? (PitchTarget, TwistTarget - ((int)MathF.Round(currentFacing) & 0xFFF)) : (PitchTarget, TwistTarget);
                static int Within(int v) { v = (short)v; v = v >= 2048 ? v - 4096 : v < -2048 ? v + 4096 : v; return Math.Clamp(v, -800, 800); }
                ty = Within(ty);
                tp = Within(tp);
            }
        }
        int r = TwistRate;
        Twist += Math.Clamp(ty - Twist, -r, r);
        Pitch += Math.Clamp(tp - Pitch, -r, r);
        return (true, Twist == 0 ? null : Twist);
    }

    /// <summary>
    /// Arms a body turn (BATTLE.PRG 0x800aa984) and returns the new facing (changed immediately when frames == 0).
    /// </summary>
    public float AimTurn(float currentFacing, int delta, int frames, int rate)
    {
        TurnLeft = delta;
        if (frames == -1)
        {
            long p = (long)Math.Abs(delta) * rate;
            frames = (int)(p >> 12) + ((p & 0xFFF) != 0 ? 1 : 0);
        }
        TurnFrames = frames;
        if (frames != 0) return currentFacing;
        int v = (short)((int)MathF.Round(currentFacing) + delta);
        int rem = v - v / 4096 * 4096;
        return rem < 0 ? rem + 4096 : rem;
    }

    /// <summary>Advances a body turn by one frame (BATTLE.PRG 0x800b002c) and returns the new facing.</summary>
    public float StepTurn(float currentFacing)
    {
        if (TurnFrames == 0) return currentFacing;
        int step = (short)TurnLeft / TurnFrames;
        TurnLeft -= step;
        TurnFrames--;
        return ((int)MathF.Round(currentFacing) + step) & 0xFFF;
    }

    /// <summary>Flyer speed and command code from movement profiles (BATTLE.PRG 0x800e4764).</summary>
    public (int Speed, int Code)? Pace()
    {
        if (Run)
        {
            if ((FlagsA & 0x20) != 0) return (SpeedA, 10);
            if ((FlagsB & 0x20) != 0) return (SpeedB, 10);
            if ((FlagsA & 0x10) != 0) return (SpeedA, 9);
            if ((FlagsB & 0x10) != 0) return (SpeedB, 9);
            return null;
        }
        if ((FlagsA & 0x10) != 0) return (SpeedA, 9);
        if ((FlagsB & 0x10) != 0) return (SpeedB, 9);
        if ((FlagsA & 0x20) != 0) return (SpeedA, 10);
        if ((FlagsB & 0x20) != 0) return (SpeedB, 10);
        return null;
    }

    /// <summary>The side a detour keeps (bit 4): +1 or -1.</summary>
    public static int DetourSide(uint w) => (w & 0x10) != 0 ? 1 : -1;

    /// <summary>Free cardinals bitmask (BATTLE.PRG 0x800e3d5c): 0 as bit 3, 2 as 2, 4 as 1, 6 as 0.</summary>
    public static int Around(Func<int, bool> isFree) =>
        (isFree(0) ? 8 : 0) | (isFree(2) ? 4 : 0) | (isFree(4) ? 2 : 0) | (isFree(6) ? 1 : 0);

    /// <summary>Begins a detour (BATTLE.PRG 0x800e3ddc).</summary>
    public uint BeginDetour(Func<int, bool> isFree, Func<int, int> roll, Action onLook)
    {
        DetourRun = Run;
        uint w = Detour;
        if ((w >> 5 & 0x7F) == 0 || (w & 0x10000) != 0 || Away)
        {
            w &= ~0x10000u;
            w = w & ~0x10u | (uint)roll(2) << 4;
            onLook();
        }
        w &= 0xFFC30FFF;
        return w | (uint)Around(isFree) << 18;
    }

    /// <summary>Commits a detour direction (BATTLE.PRG 0x800e3cdc); 5 consecutive starts on one tile pauses 120 frames.</summary>
    public uint CommitDetour(uint w, int d)
    {
        DetourStarts = Tile == DetourTile ? DetourStarts + 1 : 0;
        if (DetourStarts >= 5) { Pause = 120; DetourStarts = 0; }
        DetourTile = Tile;
        LeapHold = 0;
        return w & ~0xFEEu | (uint)(d & 7) << 1 | 126u << 5;
    }

    /// <summary>Lays the crossing line for a one-way detour (row or column one past toward goal).</summary>
    public void LayDetour(uint w, int way)
    {
        int x = 0, z = 0;
        if ((way & 2) != 0) z = Tile.Z + (Tile.Z < Goal.Z ? 1 : 0);
        else x = Tile.X + (Tile.X < Goal.X ? 1 : 0);
        Detour = w & 0x3FFFFF | (uint)((x | z << 5) & 0x3FF) << 22 | 1;
    }

    /// <summary>Ends a detour (BATTLE.PRG 0x800e4bb8), keeping 30 frames so its side holds.</summary>
    public void EndDetour() => Detour = Detour & ~0x0FE1u | 0x3C0;

    /// <summary>Starts a detour when both cardinals about the heading are blocked (BATTLE.PRG 0x800e3eac).</summary>
    public bool DetourBoth(int c1, int c0, Func<int, bool> isFree, Func<int, int> roll, Action onLook)
    {
        uint w = BeginDetour(isFree, roll, onLook);
        int t = 2 * DetourSide(w), d = ((c1 + t) & 7) == c0 ? c0 + t : c0 + 4;
        if (!isFree(d & 7))
        {
            d = (int)(w >> 1 & 7) + t;
            if (!isFree(d & 7)) { Detour = w; return false; }
        }
        w = CommitDetour(w, d);
        int z = Tile.Z != Goal.Z ? Tile.Z + (Tile.Z < Goal.Z ? 1 : 0) : 0;
        int x = Tile.X != Goal.X ? Tile.X + (Tile.X < Goal.X ? 1 : 0) : 0;
        Detour = w & 0x3FFFFF | (uint)z << 27 | (uint)x << 22 | 1;
        return true;
    }

    /// <summary>Starts a detour when one cardinal is free (BATTLE.PRG 0x800e3ff4).</summary>
    public bool DetourOne(int d, int side, Func<int, bool> isFree, Func<int, int> roll, Action onLook)
    {
        uint w = BeginDetour(isFree, roll, onLook);
        int s = DetourSide(w), way = d;
        if (s != side)
        {
            way = (d + 4) & 7;
            if (!isFree(way))
            {
                way = (way - 2 * s) & 7;
                if (!isFree(way)) { Detour = w; return false; }
            }
        }
        LayDetour(CommitDetour(w, way), way);
        return true;
    }

    /// <summary>Starts a detour when an exact cardinal heading is blocked (BATTLE.PRG 0x800e40f0).</summary>
    public bool DetourExact(int cardinal, Func<int, bool> isFree, Func<int, int> roll, Action onLook)
    {
        uint w = BeginDetour(isFree, roll, onLook);
        int s = DetourSide(w), way = (cardinal - 2 * s) & 7;
        if (!isFree(way))
        {
            way = (way + 4) & 7;
            if (!isFree(way))
            {
                way = (cardinal + 4) & 7;
                if (!isFree(way)) { Detour = w; return false; }
            }
        }
        LayDetour(CommitDetour(w, way), way);
        return true;
    }

    /// <summary>
    /// Follows an active detour (BATTLE.PRG 0x800e2f5c): returns 5 to step along direction, 14 to leap, or -1 when ended.
    /// </summary>
    public int FollowDetour(
        int k,
        int posX,
        int posZ,
        BattleNavGrid nav,
        Func<int, bool> isFree,
        Func<int, EnemyMind?> aheadMind,
        Func<(int X, int Z), (int X, int Z), int, int> legal,
        Func<(int X, int Z), int> tileFree,
        Func<int, int> roll)
    {
        uint w = Detour;
        Nearer = false;
        Run = DetourRun;
        if ((w >> 5 & 0x7F) == 0) { Detour = w; return -1; }
        int d = (int)(w >> 1 & 7), s = DetourSide(w), wall = (d - 2 * s) & 7;
        if (aheadMind(wall) is { } other && (other.Moves & 0x30) == 0 && other.Pause == 0) other.Pause = roll(4) + 4;
        if (!Away && (w & 0x20000) == 0 && !isFree(d))
        {
            var n = BattleNavGrid.Step(Tile, d);
            if (legal(Tile, n, d) == 0 || tileFree(n) <= 0)
            {
                w |= 0x20000;
                w ^= 0x10;
                w &= 0xFFFF0FFF;
                d = (d + 4) & 7;
                w = w & ~0xEu | (uint)d << 1;
                s = DetourSide(w);
            }
        }
        int lx = (int)(w >> 15 & 0xF80), lz = (int)(w >> 27) << 7;
        int x = (short)posX, z = (short)posZ, gx = Goal.X * 128 + 64, gz = Goal.Z * 128 + 64;
        if (!Away)
        {
            var side = BattleNavGrid.Step(Tile, wall);
            if ((nav.Cell(side) >> k & 1) != 0 || !nav.InBounds(side))
            {
                FaceLatch = false;
                Searching = false;
                Detour = w | 0x10000;
                return -1;
            }
            if (lz > 0 && (gz < lz && z < lz || lz < gz && lz < z)) { Detour = w; return -1; }
            if (lx > 0 && (gx < lx && x < lx || lx < gx && lx < x)) { Detour = w; return -1; }
        }
        else
        {
            if (lz > 0 && (lz < gz && z < lz || gz < lz && lz < z)) { Detour = w; return -1; }
            if (lx > 0 && (lx < gx && x < lx || gx < lx && lx < x)) { Detour = w; return -1; }
        }
        int free = Around(isFree);
        if (free == (int)(w >> 18 & 15)) { Detour = w; return 5; }
        w = w & 0xFFC3FFFF | (uint)free << 18;
        s = DetourSide(w);
        if (isFree((d - 3 * s) & 7) && isFree((d - 2 * s) & 7))
        {
            if ((Moves & 0x30) == 0 && Pause == 0) Pause = roll(4) + 4;
            Detour = w | 0x10000;
            return -1;
        }
        uint taken = ((w >> 12) | 1u << (int)(w >> 2 & 3)) & 15;
        w = w & 0xFFFF0FFF | taken << 12;
        if (taken == 15) { Detour = w | 0x10000; return -1; }
        int way = (d - 2 * s) & 7;
        for (int i = 0; i < 4; i++, way = (way + 2 * s) & 7)
        {
            if (isFree(way))
            {
                if (way != d) w |= 0x20000;
                Detour = w & ~0xEu | (uint)way << 1;
                return 5;
            }
            var n = BattleNavGrid.Step(Tile, way);
            if (legal(Tile, n, way) != 0 && tileFree(n) > 0)
            {
                LeapTile = n;
                if (way != d) w |= 0x20000;
                Detour = w & ~0xEu | (uint)way << 1;
                return 14;
            }
        }
        Detour = w;
        return -1;
    }

    /// <summary>Sets the movement mode (BATTLE.PRG 0x800db4ac), resetting mode-specific latches and look-around.</summary>
    public void SetMode(int mode)
    {
        if (mode == Mode) return;
        if (mode == 1)
        {
            Searching = false;
            ChaseTarget = 0;
            SearchTimer = 0;
            FaceLatch = false;
            Band = 0;
        }
        if (mode == 6) { TurnLatch = false; TurnGoal = (-1, -1); }
        Mode = mode;
        Looks[mode] = (0, 0);
    }

    /// <summary>Looks about (BATTLE.PRG 0x800e4180): returns true while still looking.</summary>
    public bool LookAround(int chance, int kind, int slot, Func<int, int> roll)
    {
        var (ticks, held) = Looks[slot];
        if (ticks == 0)
        {
            if (kind == 3 || chance < roll(128)) return false;
            ticks = kind switch { 0 => 20, 1 => 70, 2 => 24, _ => 1 };
            held = kind;
        }
        Looks[slot] = (ticks - 1, held);
        if (kind is not (1 or 2)) return false;
        Glance = kind == 2 ? ticks < 11 ? 0 : 1280 : ticks >= 53 ? 800 : ticks >= 18 ? -800 : 0;
        Order = EnemyOrder.Stand;
        Command = EnemyBodyCommand.Stand;
        return ticks >= 2;
    }

    /// <summary>Updates the wander stall timer (60 frames while still on one tile).</summary>
    public void StepStall()
    {
        if (!Still) Stall = 60;
        else if (Stall != 0) Stall--;
    }

    /// <summary>One step of the wander random walk (BATTLE.PRG 0x800e1bb8): -1 none, 0 continuing, 1 finished.</summary>
    public int RandomWalk((int X, int Z) from, int radius, Func<(int X, int Z), bool> walkable, Func<int, int> roll)
    {
        if (radius == 0) return -1;
        if (WalkSteps == 0) WalkTile = from;
        var free = new System.Collections.Generic.List<int>();
        for (int d = 0; d < 8; d += 2)
            if (walkable(BattleNavGrid.Step(WalkTile, d))) free.Add(d);
        if (free.Count == 0) return -1;
        int k = roll(4096) % free.Count;
        if ((short)WanderHeading > 0 && free[k] == ((WanderHeading + 4) & 7)) k = roll(4096) % free.Count;
        WalkTile = BattleNavGrid.Step(WalkTile, free[k]);
        WalkSteps++;
        WanderHeading = free[k];
        return radius < WalkSteps ? 1 : 0;
    }

    /// <summary>Advances the patrol route state machine (BATTLE.PRG 0x800db5fc / 0x800e23ac); returns true if facing in place.</summary>
    public bool StepPatrol(int[] route, Func<int, int> roll)
    {
        static (int X, int Z) Point(int word) => (word & 31, word >> 5 & 31);
        if (Mode != 5)
        {
            int least = int.MaxValue;
            for (int i = 0; i < route.Length; i++)
            {
                if ((route[i] & 0x8000) == 0) continue;
                var p = Point(route[i]);
                int d = Math.Abs(p.X - Tile.X) + Math.Abs(p.Z - Tile.Z);
                if (d < least) { least = d; PatrolPoint = i; }
            }
            PatrolTimer = 0;
        }
        SetMode(5);
        if (!Array.Exists(route, word => (word & 0x8000) != 0) || PatrolPoint >= route.Length) return true;
        bool advance = Point(route[PatrolPoint]) == Tile;
        if (!advance)
        {
            if (PatrolTimer != 0) PatrolTimer--;
            if (roll(1 << PatrolTurns) == 0 && PatrolTimer == 0) { PatrolStep = -PatrolStep; advance = true; }
        }
        if (advance)
        {
            do PatrolPoint = (PatrolPoint + PatrolStep + 8) & 7;
            while ((route[PatrolPoint] & 0x8000) == 0);
            PatrolTimer = 10;
        }
        Goal = Point(route[PatrolPoint]);
        if (Goal == Tile) return true;
        Order = EnemyOrder.Path;
        return false;
    }

    /// <summary>Steps off a remembered failure/stuck tile (BATTLE.PRG 0x800db0bc); returns true if handling unstick.</summary>
    public bool StepUnstick(
        bool blockedByFinalForm,
        float currentFacing,
        Func<(int X, int Z), float> facingTowardTile,
        Func<(int X, int Z), bool> walkable,
        Func<int, int> roll)
    {
        if (blockedByFinalForm) return false;
        if (Memory != Tile) { Unstick = 0; return false; }
        CrossesZones = true;
        if (Unstick == 0)
        {
            int o = ((int)facingTowardTile(Goal) >> 9) & 7, o2 = (o + 2) & 7;
            int facing = (int)currentFacing & 0xFFF;
            int q = 2 * (((facing >> 10) + ((facing & 0x3FF) > 512 ? 1 : 0)) & 3);
            (UnstickDirections[0], UnstickDirections[1]) = q == o ? (o, o2) : (o2, o);
            (UnstickDirections[2], UnstickDirections[3]) = roll(2) != 0 ? ((o + 4) & 7, (o2 + 4) & 7) : ((o2 + 4) & 7, (o + 4) & 7);
            for (int i = 0; i < 4; i++)
                if (walkable(BattleNavGrid.Step(Tile, UnstickDirections[i]))) { Unstick = i; break; }
            Unstick++;
        }
        if (Unstick >= 5)
        {
            Memory = null;
            Stuck = false;
            Unstick = 0;
            return false;
        }
        Goal = BattleNavGrid.Step(Tile, UnstickDirections[Unstick - 1]);
        FaceTarget = UnstickFace;
        if (walkable(Goal)) Order = EnemyOrder.Path;
        else Unstick++;
        return true;
    }

    /// <summary>Whether tile <paramref name="t"/> lies behind this actor (BATTLE.PRG 0x800e47e4).</summary>
    public bool IsBehind((int X, int Z) t, int faceAngle, IBattlePlannerRules rules)
    {
        if (Closing) return false;
        int turn = (3072 - faceAngle) & 0xFFF;
        return (long)rules.Cos(turn) * (t.X - Tile.X) + (long)rules.Sin(turn) * (t.Z - Tile.Z) < 0;
    }

    /// <summary>Starts a detour via <paramref name="starter"/>, applying the modes 1/3 away-within-448 gate (0x800e3bc8).</summary>
    public bool StartDetour(int mode, Func<bool> starter)
    {
        if (mode is 0 or 2) return starter();
        long dx = Goal.X * 128 - Tile.X * 128, dz = Goal.Z * 128 - Tile.Z * 128;
        if (dx * dx + dz * dz >= 0x31000 || !Away) return false;
        bool begun = starter();
        int x = Tile.X != Goal.X ? Goal.X + (Tile.X < Goal.X ? 1 : 0) : 0;
        int z = Tile.Z != Goal.Z ? Goal.Z + (Tile.Z < Goal.Z ? 1 : 0) : 0;
        Detour = Detour & 0x3FFFFF | (uint)x << 22 | (uint)z << 27;
        return begun;
    }

    /// <summary>
    /// Full BATTLE.PRG steering coordinator (0x800e3600): returns command code to issue (5, 7, 14),
    /// -1 to Face, or -2 when waiting on a back-glance look.
    /// </summary>
    public int Steer(
        int h,
        int mode,
        int posX,
        int posZ,
        int faceAngle,
        BattleNavGrid nav,
        IBattlePlannerRules rules,
        Func<int, bool> isFree,
        Func<int, EnemyMind?> aheadMind,
        Func<(int X, int Z), (int X, int Z), int, int> legal,
        Func<(int X, int Z), int> tileFree,
        Func<int, int> roll,
        Func<int, int, bool> look)
    {
        bool flyer = mode >= 2;
        if ((Detour & 1) != 0)
        {
            int follow = FollowDetour(flyer ? 12 : 11, posX, posZ, nav, isFree, aheadMind, legal, tileFree, roll);
            if (follow < 0) { EndDetour(); return -1; }
            Direction = (int)(Detour >> 1 & 7);
            return follow;
        }

        int q = (h & 0xFFF) >> 10;
        if ((h & 0x3FF) > 512) q = (q + 1) & 3;
        int nearest = 2 * q;
        int span = Math.Abs((nearest & 2) != 0 ? Goal.X - Tile.X : Goal.Z - Tile.Z);
        if (LeapAcross(BattleNavGrid.Step(Tile, nearest), nearest, Math.Min(StepReach, span), nav, legal, tileFree) is { } across)
        {
            LeapTile = across;
            return 14;
        }

        int Probe(int a, int b, int heading)
        {
            var (tile, kind) = StepClimb(a, b, heading, nav, legal, tileFree);
            if (kind == 2)
            {
                if (LeapHold == 0) LeapHold = 254;
                return -1;
            }
            if (kind != 1) return 0;
            if (IsBehind(tile, faceAngle, rules) && look(128, 2)) return -2;
            LeapTile = tile;
            return 14;
        }

        int Detoured()
        {
            Direction = (int)(Detour >> 1 & 7);
            return 5;
        }

        bool held = LeapHold is >= 1 and <= 126;
        if ((h & 0x3FF) == 0)
        {
            int cardinal = (h >> 9) & 6;
            if (isFree(cardinal)) { Direction = (short)h; return 7; }
            if (!held && Probe(0, 0, cardinal) is var pr && pr != 0) return pr;
            if (mode == 1 && !Away) return -1;
            return StartDetour(mode, () => DetourExact(cardinal, isFree, roll, () => look(8, 1))) ? Detoured() : -1;
        }

        int q0 = h >> 10, c1 = (2 * q0 + 2) & 7, c0 = (2 * q0) & 7, diagonal = (2 * q0 + 1) & 7;
        bool f1 = isFree(c1), f0 = isFree(c0);
        if (f1 && f0)
        {
            if (isFree(diagonal)) { Direction = (short)h; return 7; }
            Direction = nearest == c1 ? c1 : c0;
            return 5;
        }
        if (!f1 && !f0)
        {
            if (!held && Probe(c1, c0, h) is var pr && pr != 0) return pr;
            return StartDetour(mode, () => DetourBoth(c1, c0, isFree, roll, () => look(8, 1))) ? Detoured() : -1;
        }

        Direction = f1 ? c1 : c0;
        int blocked = f1 ? c0 : c1;
        if (!held && Probe(0, 0, blocked) is var p1 && p1 != 0) return p1;
        bool need = mode is 0 or 2
            ? (Direction & 2) != 0 ? Tile.X == Goal.X : Tile.Z == Goal.Z
            : Away && rules.Cos((blocked * 512 - h) & 0xFFF) >= 3959;
        if (!need) return 5;
        int free = Direction, side = f1 ? 1 : -1;
        return StartDetour(mode, () => DetourOne(free, side, isFree, roll, () => look(8, 1))) ? Detoured() : -1;
    }

    private static readonly int[] JumpHoldFrames = { 5, 5, 5, 10, 12, 12 }, JumpLifts = { 63, 63, 63, 30, 42, 42 };
    private static readonly int[] JumpCrouchEnds = { 44, 48, 53, 0, 35, 32, 92 }, JumpTops = { 49, 49, 54, 0, 36, 33, 92 };
    private static readonly int[] JumpFalls = { 45, 50, 55, 0, 38, 34, 92 }, JumpLandings = { 46, 51, 56, 0, 31, 36, 93 };

    /// <summary>
    /// Computes the fixed-point jump arc to <see cref="LeapTile"/> (BATTLE.PRG 0x800a208c).
    /// Returns (Launched, CryOut, NewFacing).
    /// </summary>
    public (bool Launched, bool CryOut, float Facing) LaunchJump(
        int speed,
        int facing,
        int actorIndex,
        Vector3 position,
        float currentFacing,
        int targetFloorY)
    {
        if (Jump != 0) return (false, false, currentFacing);
        int quick = SpeedB > SpeedA ? SpeedB : 255;
        JumpWait = speed >= quick ? 2 : 6;
        if (speed < 18) speed = 18;
        int x = (short)(int)MathF.Round(position.X), y = (short)(int)MathF.Round(position.Y), z = (short)(int)MathF.Round(position.Z);
        int tx = LeapTile.X * 128 + 64, tz = LeapTile.Z * 128 + 64, ty = targetFloorY;
        (JumpX, JumpZ) = (tx, tz);
        int dx = tx - x, dz = tz - z, dy = ty - y, t0 = Math.Max(Math.Abs(dx), Math.Abs(dz)) / speed;
        const int g = 6;
        int frames, vx, vy, vz;
        bool cry = false;
        if (dy > 0)
        {
            int hold = JumpHoldFrames[2];
            dy += JumpLifts[2];
            int vel = 0, fall = 0;
            frames = 0;
            if (dy > 0) do { vel += g; fall += vel >> 1; frames++; } while (fall < dy);
            frames += hold;
            if (frames < t0) { hold = hold + 1 + ((t0 - frames) >> 1); frames = t0; }
            (vx, vz, vy) = (dx / frames, dz / frames, -(hold + 1) * g / 2);
        }
        else
        {
            cry = actorIndex != 0 && position.Y < 3000;
            int k = dy >= -64 ? 1 : 0, hold = JumpHoldFrames[k], h = dy - JumpLifts[k];
            while (true)
            {
                int vel = 0, rise = 0;
                frames = 0;
                if (h < 0) do { vel += g; rise -= vel >> 1; frames++; } while (h < rise);
                frames += hold;
                (vx, vz, vy) = (dx / frames, dz / frames, -vel / 2);
                if (Math.Abs(vx) <= speed && Math.Abs(vz) <= speed) break;
                hold++;
                h -= (hold + 1) * g / 2;
            }
        }
        JumpStep = (vx, vy, vz);
        JumpFrames = frames;
        JumpMode = 2;
        Jump = 2;
        float nextFacing = AimTurn(currentFacing, WrapAngle((facing & 0xFFF) - ((int)MathF.Round(currentFacing) & 0xFFF)), -1, 8);
        return (true, cry, nextFacing);
    }

    /// <summary>Advances an active jump by one frame (BATTLE.PRG 0x800ac690).</summary>
    public Vector3 StepJump(
        int actorIndex,
        int girth,
        Vector3 position,
        Func<int, int, float> ceilingAt,
        Func<int, int, int, int?> platformLandingAt,
        Func<int, int, int, int> airFloor,
        Action<int, int> setPose,
        Action<(int X, int Z), bool> reserve,
        (int X, int Z) currentTile)
    {
        int set = Airborne ? 5 : JumpSet;
        switch (Jump)
        {
            case 2:
                if (JumpWait > 0)
                {
                    JumpWait--;
                    if (JumpWait < 2) { setPose(JumpCrouchEnds[set], 8); JumpWait = 0; }
                    return position;
                }
                Jump = 3;
                return position;
            case 3:
            {
                int x = (short)(int)MathF.Round(position.X), y = (short)(int)MathF.Round(position.Y), z = (short)(int)MathF.Round(position.Z);
                var (vx, vy, vz) = JumpStep;
                vy += 3;
                if (vy < 0 && y + vy - 192 < ceilingAt(x, z))
                {
                    vy = -vy;
                    if (actorIndex != 0) { vx = vz = 0; JumpMode = 0; reserve(LeapTile, false); }
                }
                if (vy > 9) setPose(JumpFalls[set], 8);
                else if (vy >= -9) setPose(JumpTops[set], 16);
                JumpStep = (vx, vy, vz);
                int? onto = null;
                if (JumpMode == 2)
                {
                    --JumpFrames;
                    if (vy >= 0) onto = platformLandingAt(x + vx, y + vy, z + vz);
                    if (onto != null) { Raised = true; reserve(LeapTile, false); }
                }
                bool look = onto != null || (JumpMode == 2 ? JumpFrames <= 0 && vy >= 0 : vy >= 0);
                if (!look) return new Vector3((short)(x + vx), (short)(y + vy), (short)(z + vz));
                if (JumpMode == 2)
                {
                    if (vx > 0 && JumpX < x + vx || vx < 0 && x + vx < JumpX) vx = 0;
                    if (vz > 0 && JumpZ < z + vz || vz < 0 && z + vz < JumpZ) vz = 0;
                    JumpStep = (vx, vy, vz);
                }
                int floor = onto ?? airFloor(x + vx, y, z + vz);
                if (y + vy < floor) return new Vector3((short)(x + vx), (short)(y + vy), (short)(z + vz));
                JumpMode = 0;
                setPose(JumpLandings[set], 8);
                Airborne = false;
                JumpWait = (girth >= 128 ? 16 : 8) - 1;
                Jump = 4;
                return new Vector3((short)(x + vx), floor, (short)(z + vz));
            }
            case 4:
                if (--JumpWait > 0) return position;
                setPose(1, 8);
                reserve(currentTile, false);
                Jump = 0;
                Settled = true;
                return position;
        }
        return position;
    }

    /// <summary>Sets <see cref="Goal"/> a distance along <paramref name="heading"/> from <paramref name="from"/> (BATTLE.PRG 0x800e1388).</summary>
    public void PointAt(
        (int X, int Z) from,
        int heading,
        int reach,
        BattleNavGrid nav,
        IBattlePlannerRules rules,
        Func<(int X, int Z), int> tileFree)
    {
        int a = (3072 - heading) & 0xFFF, step = (int)((uint)reach >> 3);
        (int X, int Z) tile = from;
        for (int i = 0; i < 8; i++, reach -= step)
        {
            tile = (((from.X * 128 + 64 + (reach * rules.Cos(a) >> 12)) >> 7) & 0xFF,
                    ((from.Z * 128 + 64 + (reach * rules.Sin(a) >> 12)) >> 7) & 0xFF);
            if (tileFree(tile) > 0) break;
        }
        Goal = nav.ClampToBounds(tile);
    }

    /// <summary>Picks the farther of forward/backward hop goals along <paramref name="h"/> relative to <see cref="GoalPoint"/> (BATTLE.PRG 0x800e153c).</summary>
    public void AimHopAlong(int h, BattleNavGrid nav, IBattlePlannerRules rules, Func<(int X, int Z), int> tileFree)
    {
        PointAt(Tile, h, HopReach, nav, rules, tileFree);
        var ahead = Goal;
        PointAt(Tile, (h + 2048) & 0xFFF, HopReach, nav, rules, tileFree);
        var (px, pz) = GoalPoint;
        static uint Apart2(int dx, int dz) { long a = (short)dx, b = (short)dz; return (uint)(a * a + b * b); }
        if (Apart2(Goal.X * 128 + 64 - px, Goal.Z * 128 + 64 - pz) < Apart2(ahead.X * 128 + 64 - px, ahead.Z * 128 + 64 - pz))
            Goal = ahead;
    }

    /// <summary>
    /// Evaluates a hopper's move toward <see cref="Goal"/> (BATTLE.PRG 0x800e153c):
    /// returns 0 to Face, 1 to WalkTo, or 13 to issue Warp.
    /// </summary>
    public int StepHop(
        BattleFighter fighter,
        int posX,
        int posZ,
        BattleNavGrid nav,
        IBattlePlannerRules rules,
        Func<(int X, int Z), int> tileFree)
    {
        if (Goal == Tile) return 0;
        int a = rules.Angle(posX - Goal.X * 128 - 64, posZ - Goal.Z * 128 - 64);
        long dx = (short)(Goal.X * 128 + 64 - posX), dz = (short)(Goal.Z * 128 + 64 - posZ);
        if ((uint)(HopReach * HopReach) < (uint)(dx * dx + dz * dz))
            PointAt(Tile, a, HopReach, nav, rules, tileFree);
        if ((Moves & 6) != 0 && (Beside || (uint)Apart(Goal, Tile) < 16))
        {
            if (Aimed is { } aimed) Goal = aimed;
            return 1;
        }
        fighter.HopCount = (ushort)(fighter.HopCount + 1);
        if (fighter.HopCount < 6) return 0;
        var goal = Goal;
        if (tileFree(goal) <= 0)
        {
            (int X, int Z)? free = null;
            for (int d = 0; d < 8 && free == null; d += 2)
            {
                var n = ((goal.X + BattleNavGrid.Directions[d].X) & 0xFF, (goal.Z + BattleNavGrid.Directions[d].Z) & 0xFF);
                if (tileFree(n) > 0) free = n;
            }
            if (free is not { } beside) return 0;
            Goal = beside;
        }
        LeapTile = Goal;
        fighter.HopCount = 0;
        return 13;
    }

    public const int FlyClearance = -256;

    /// <summary>
    /// Computes the flyer parabolic arc course over the highest floor along a straight route (BATTLE.PRG 0x800e0a68).
    /// Returns the command code to issue (8 glide, paceCode fly, or -1 to fall back to FlyAlong).
    /// </summary>
    public int ComputeFlyArc(
        int x, int y, int z,
        int gx, int gz,
        int toward,
        int spd,
        int paceCode,
        int stepFloor,
        BattleNavGrid nav,
        IBattlePlannerRules rules)
    {
        int end = nav.FloorOf(Goal) + BattleNavGrid.Cruise;
        int top = nav.RouteFloor(x, z, gx, gz) + FlyClearance;
        if (nav.Ceiling != 0) top = Math.Max(top, nav.Ceiling);
        int step = stepFloor + BattleNavGrid.Cruise;
        top = Math.Min(top, step);
        int dist = rules.Root((long)(gx - x) * (gx - x) + (long)(gz - z) * (gz - z));
        if (y + spd < top)
        {
            Course = new Vector3(gx - x, spd < end - y ? end - y : 0, gz - z);
            Aground = 0;
            return paceCode;
        }
        if (spd >= dist) return -1;
        long k = end + top == 0 ? 0 : rules.Root(((long)end << 12) / (end + top) << 12);
        if (k + 4096 == 0) return -1;
        long reach = ((long)dist << 12) / (k + 4096);
        if (reach <= 0) return -1;
        long ahead = spd - reach;
        int arc = (int)(Math.Abs(y - top) * ahead * ahead / (reach * reach)) + top;
        int bearing = (3072 - toward) & 0xFFF;
        int ax = (x << 12) + spd * rules.Cos(bearing), az = (z << 12) + spd * rules.Sin(bearing);
        if (arc < top) arc = top;
        else if (step < arc)
        {
            if (top < y) { Course = new Vector3(0, -4096, 0); return paceCode; }
            arc = step;
        }
        Aground = 0;
        int dy = arc - y;
        if (spd < Math.Abs(dy)) { Course = new Vector3((ax >> 12) - x, dy, (az >> 12) - z); return paceCode; }
        Course = new Vector3(ax / 4096, arc, az / 4096);
        return 8;
    }

    /// <summary>
    /// Starts a flyer landing (landing=true) or rising (landing=false) sequence (BATTLE.PRG 0x800aa290, 0x800aa698).
    /// Returns the immediate position if frames==0 (Immediate=true), and the initial pose/queued pose to play.
    /// </summary>
    public (Vector3 NewPos, bool Immediate, int Pose, int? QueuedPose, bool Landed) StartSettling(
        Vector3 position,
        float facing,
        bool landing,
        int targetY,
        Vector3? faceTargetPos,
        IBattlePlannerRules rules)
    {
        int x = (short)(int)MathF.Round(position.X), y = (short)(int)MathF.Round(position.Y), z = (short)(int)MathF.Round(position.Z);
        int cx = LeapTile.X * 128 + 64, cz = LeapTile.Z * 128 + 64;
        SettleTo = new Vector3(cx, targetY, cz);
        SettleFacing = faceTargetPos is { } t ? rules.Angle((int)t.X - x, (int)t.Z - z) + 2048
            : landing ? rules.Angle(-LeapTile.X, -LeapTile.Z) + 2048 : rules.Angle(-x, -z) + 2048;
        int dx = (short)(cx - x), dy = (short)(targetY - y), dz = (short)(cz - z);
        long p = (long)rules.Root((long)Math.Abs((long)dx * dx) + Math.Abs((long)dz * dz) + Math.Abs((long)dy * dy)) * 8;
        int frames = (int)(p >> 7) + ((p & 0x7F) != 0 ? 1 : 0);
        AimTurn(facing, WrapAngle((SettleFacing & 0xFFF) - ((int)MathF.Round(facing) & 0xFFF)), -1, 8);
        SettleLeft = (dx, dy, dz);
        SettleFrames = frames;
        if (!landing) Airborne = true;
        if (frames == 0)
        {
            var nextPos = new Vector3((short)(x + dx), (short)(y + dy), (short)(z + dz));
            if (landing) { Airborne = false; Settling = 0; }
            Settled = true;
            return (nextPos, true, 1, null, landing);
        }
        Settling = landing ? 2 : 5;
        return (position, false, landing ? 9 : 7, landing ? null : 37, false);
    }

    /// <summary>
    /// Steps an active flyer landing or rising sequence (BATTLE.PRG 0x800a2cd4 states 2, 3, 5).
    /// </summary>
    public (bool Active, Vector3 NewPos, int? Pose, bool Landed) StepSettle(
        Vector3 position,
        IEnumerable<Vector3> activePlatforms,
        bool anim10Ended)
    {
        switch (Settling)
        {
            case 2 or 5:
            {
                int f = SettleFrames;
                var (lx, ly, lz) = SettleLeft;
                int sx = (short)lx / f, sy = (short)ly / f, sz = (short)lz / f;
                SettleFrames = f - 1;
                SettleLeft = ((short)(lx - sx), (short)(ly - sy), (short)(lz - sz));
                var nextPos = new Vector3(
                    (short)((int)MathF.Round(position.X) + sx),
                    (short)((int)MathF.Round(position.Y) + sy),
                    (short)((int)MathF.Round(position.Z) + sz));
                if (Settling == 2)
                {
                    int x = (int)MathF.Round(nextPos.X), y = (int)MathF.Round(nextPos.Y), z = (int)MathF.Round(nextPos.Z);
                    foreach (var platform in activePlatforms)
                    {
                        int ex = (int)platform.X, ez = (int)platform.Z, top = (int)platform.Y;
                        if (ex - 64 <= x && x < ex + 64 && ez - 64 <= z && z < ez + 64 && y - 128 <= top && top < y)
                        {
                            Airborne = true;
                            Settling = 0;
                            Settled = true;
                            return (true, nextPos, 8, false);
                        }
                    }
                    if (SettleFrames == 0) { Airborne = false; Settling = 3; return (true, nextPos, 10, false); }
                }
                else if (SettleFrames == 0)
                {
                    Settling = 0;
                    Settled = true;
                    return (true, nextPos, 1, false);
                }
                return (true, nextPos, null, false);
            }
            case 3:
                if (!anim10Ended) return (true, position, null, false);
                Airborne = false;
                Settling = 0;
                Settled = true;
                return (true, position, 1, true);
        }
        return (false, position, null, false);
    }

    /// <summary>
    /// Resolves the next waypoint across zone links and platform connectors (BATTLE.PRG 0x800e19fc, 0x800dfbcc).
    /// </summary>
    public (Vector3 Target, bool BoardedPlatform) ResolveWaypoint(
        Vector3 position,
        Vector3 point,
        bool claimPlatform,
        ref int claimed,
        Func<int, int, int> tileZone,
        Func<int, int, uint> zoneLink,
        Func<(int X, int Z), int> dockedAccess,
        Func<int, bool> platformWaiting,
        Func<(int X, int Z), (int X, int Z, int Platform)> partner)
    {
        int x = (int)MathF.Floor(position.X / 128), z = (int)MathF.Floor(position.Z / 128);
        int tx = (int)MathF.Floor(point.X / 128), tz = (int)MathF.Floor(point.Z / 128);
        int from = tileZone(x, z), to = tileZone(tx, tz);
        if (!Routes || from == to) return (point, false);
        uint link = zoneLink(to, from);
        if ((link & 0x1be0) == 0) return (point, false);
        Passage = to;
        int best = -1, bestDistance = int.MaxValue;
        int count = (link & 0x1be00000) != 0 ? 2 : 1;
        for (int i = 0; i < count; i++)
        {
            int half = i == 0 ? (int)(link & 0xFFFF) : (int)(link >> 16);
            if ((half & 0x8000) != 0) continue;
            int cx = half >> 5 & 31, cz = half & 31, distance = (cx - tx) * (cx - tx) + (cz - tz) * (cz - tz);
            if (distance < bestDistance) (best, bestDistance) = (half, distance);
        }
        if (best < 0) return (point, false);
        int connectorX = best >> 5 & 31, connectorZ = best & 31;
        if (x == connectorX && z == connectorZ && (best & 0x400) != 0)
        {
            int k = dockedAccess((x, z));
            if (k >= 0 && platformWaiting(k >> 1) && (claimed >> ((k >> 1) + 2) & 1) == 0)
            {
                Riding = (k >> 1) + 2;
                if (claimPlatform) claimed |= 1 << Riding;
                Dock = partner((x, z));
                return (position, true);
            }
            return (new Vector3(connectorX * 128 + 64, position.Y, connectorZ * 128 + 64), false);
        }
        if (x == connectorX && z == connectorZ)
        {
            int octant = (best >> 11 & 3) switch { 0 => 2, 1 => 6, 2 => 4, _ => 0 };
            int steps = (best >> 13 & 3) + 1;
            var (dx, dz) = BattleNavGrid.Directions[octant];
            return (new Vector3((x + dx * steps) * 128 + 64, position.Y, (z + dz * steps) * 128 + 64), false);
        }
        return (z != connectorZ ? new Vector3(position.X, position.Y, connectorZ * 128 + 64) : new Vector3(connectorX * 128 + 64, position.Y, position.Z), false);
    }

    /// <summary>
    /// Steps chase state machine (BATTLE.PRG 0x800e23a0): band hysteresis (0 close, 1 face, 2 back off),
    /// hopper aim-in, lost-target search and look-around.
    /// </summary>
    public bool StepChase(
        bool isSelf,
        int targetIndex,
        Vector3 selfPos,
        Vector3 targetPos,
        bool flag,
        bool isWalking,
        BattleNavGrid nav,
        IBattlePlannerRules rules,
        Func<(int X, int Z), int> tileFree,
        Func<int, int> roll,
        Action face,
        Action<int, int> flash)
    {
        int stop = Stop;
        if (isSelf) { Order = EnemyOrder.Stand; return true; }
        var half = ((int)targetPos.X >> 6, (int)targetPos.Z >> 6);
        if (half == TargetHalf && stop == LastStop && targetIndex == LastChaseTarget && flag == LastFlag)
        {
            if (Unchanged++ > 180) { Unchanged = 0; FaceLatch = false; }
        }
        else { Unchanged = 0; FaceLatch = false; }
        LastFlag = flag;
        LastChaseTarget = targetIndex;
        LastStop = stop;
        uint rel = Relations[targetIndex], d = Distances[targetIndex];
        bool result;
        if ((rel & 1) != 0)
        {
            Searching = false;
            static long Square(int v) => (long)v * v;
            if ((rel & 4) == 0) Band = 0;
            switch (Band)
            {
                case 0: if (d <= Square(stop - 96)) Band = 1; break;
                case 1: if (d > Square(stop)) Band = 0; else if (d <= Square(stop - 128)) Band = 2; break;
                case 2: if (d > Square(stop - 32)) Band = 1; break;
            }
            bool shouldFace = Band != 2 && FaceLatch;
            if (!flag && Band == 2) Band = 1;
            if (shouldFace || Band == 1)
            {
                FaceTarget = targetIndex;
                face();
            }
            else if (Band == 0)
            {
                long run = stop + (isWalking && Run ? 128 : 0);
                Run = run * run < d;
                FaceTarget = targetIndex;
                Closing = true;
                Descends |= flag;
                Order = EnemyOrder.Path;
                if ((Moves & 8) != 0)
                {
                    var g = Goal;
                    int x = (int)selfPos.X, z = (int)selfPos.Z, gx = g.X * 128 + 64, gz = g.Z * 128 + 64;
                    long ex = (short)(x - gx), ez = (short)(z - gz);
                    Aimed = g;
                    PointAt(Tile, rules.Angle(x - gx, z - gz) & 0xFFF, rules.Root(ex * ex + ez * ez) - Math.Abs(stop - 96), nav, rules, tileFree);
                    if (Goal == Tile) { Beside = true; Goal = g; }
                }
            }
            else
            {
                if (KeepsFacing) { Run = true; FacePoint = targetPos; }
                else FaceTarget = targetIndex;
                Heading = (rules.Angle((int)selfPos.X - (int)targetPos.X, (int)selfPos.Z - (int)targetPos.Z) & 0xFFF) + 2048;
                GoalPoint = ((int)targetPos.X, (int)targetPos.Z);
                Wary = Away = true;
                Order = EnemyOrder.Away;
                if (isWalking) FaceLatch = true;
            }
            result = true;
        }
        else
        {
            if (!Searching && (rel & 2) != 0)
            {
                if (SearchesLost)
                {
                    Searching = true;
                    SearchTimer = 255;
                    LastKnown = (TargetHalf.X >> 1, TargetHalf.Z >> 1);
                }
                else
                {
                    if ((rel & 0x20) != 0) return false;
                    flash(7, 40);
                    return LookAround(128, 1, 1, roll);
                }
            }
            if (FaceLatch)
            {
                FaceTarget = targetIndex;
                face();
                result = true;
            }
            else if (!Searching) return false;
            else
            {
                if (SearchTimer != 0) SearchTimer--;
                if (LastKnown == Tile)
                {
                    if ((rel & 0x20) != 0) return false;
                    flash(7, 40);
                    if (LookAround(128, 1, 1, roll)) return true;
                    Searching = false;
                    return false;
                }
                if (SearchTimer == 0) { Searching = false; return false; }
                Run = true;
                Closing = true;
                Goal = LastKnown;
                Order = EnemyOrder.Path;
                result = true;
            }
        }
        TargetHalf = half;
        return result;
    }

    /// <summary>Steps hold-in-range turning (BATTLE.PRG 0x800e2b2c).</summary>
    public bool StepTurnHold(bool isSelf, int targetIndex, float selfFacing, float angleToward, Func<int, int> roll)
    {
        if (isSelf) { Order = EnemyOrder.Stand; return true; }
        if (TurnSpeed == 0) return false;
        uint rel = Relations[targetIndex];
        if (Goal != TurnGoal && (rel & 0x20) != 0 && !TurnLatch) { TurnLatch = true; TurnAngle = angleToward; TurnGoal = Goal; }
        if (!TurnLatch) return false;
        TurnRate = TurnSpeed;
        if ((((int)selfFacing + Twist) & 0xFFF) != ((int)TurnAngle & 0xFFF)) { TurnTo = TurnAngle; Order = EnemyOrder.Turn; return true; }
        if ((rel & 0x20) == 0)
        {
            if (LookAround(128, 1, 6, roll)) return true;
            TurnLatch = false;
            return false;
        }
        TurnAngle = angleToward;
        TurnGoal = Goal;
        TurnTo = angleToward;
        Order = EnemyOrder.Turn;
        return true;
    }

    /// <summary>Steps fleeing from threats (BATTLE.PRG 0x800db650, mode 4).</summary>
    public bool StepFlee(bool run, Vector3 selfPos, IEnumerable<(int Index, Vector3 Pos)> fighters, Func<int, int, int> angle)
    {
        int sx = 0, sz = 0;
        bool any = false;
        foreach (var (idx, pos) in fighters)
        {
            if (idx >= 16 || (Relations[idx] >> 5 & 7) != 7) continue;
            int x = (int)pos.X & 0xFFFF, z = (int)pos.Z & 0xFFFF;
            (sx, sz) = any ? ((sx + x) >> 1, (sz + z) >> 1) : (x, z);
            any = true;
        }
        if (any) { FleeTimer = 90; Threat = (sx >> 7, sz >> 7); }
        else
        {
            if (FleeTimer != 0) FleeTimer--;
            if (FleeTimer == 0 || Mode != 4) return false;
        }
        var point = new Vector3(Threat.X * 128 + 64, selfPos.Y, Threat.Z * 128 + 64);
        Goal = Threat;
        Run = run;
        FacePoint = point;
        GoalPoint = (Threat.X * 128 + 64, Threat.Z * 128 + 64);
        Heading = (angle((int)selfPos.X - (int)point.X, (int)selfPos.Z - (int)point.Z) & 0xFFF) + 2048;
        Away = true;
        Order = EnemyOrder.Away;
        SetMode(4);
        return true;
    }

    /// <summary>Steps wandering around a home tile (BATTLE.PRG 0x800db5b8, 0x800e1eac, mode 3).</summary>
    public void StepWander(
        (int X, int Z) home,
        int radius,
        BattleNavGrid nav,
        Func<int, bool> isFree,
        Func<(int X, int Z), bool> walkable,
        Func<(int X, int Z), bool> hasFloor,
        Func<int, int> roll,
        Action face)
    {
        if (Mode != 3) { WanderState = 0; Stall = 0; }
        SetMode(3);
        WanderCount = (WanderCount + 1) & 0xFFFF;
        if (Dormant == 1)
        {
            if (WanderCount < 31) return;
            if (roll(128) < 44) Dormant = 2;
            else { WanderCount = 0; return; }
        }
        if (WanderCount == MoveFrames) { if (roll(128) < 44) WanderCount = 0; }
        else if (WanderCount >= IdleFrames + MoveFrames) WanderCount = roll(128) < 44 ? MoveFrames : 0;
        CrossesZones = true;
        nav.ResetProbe(this);
        if (WanderCount >= MoveFrames) { face(); return; }
        int odds = 1 << (Chance & 31);
        if (radius >= 63)
        {
            if (!(WanderState != 0 && roll(odds) != 0 && Stall != 0))
            {
                WanderState = 1;
                Stall = 60;
                int first = 2 * roll(4);
                WanderHeading = -1;
                for (int i = 0; i < 4; i++)
                {
                    int d = (first + 2 * i) & 7;
                    if (isFree(d)) { WanderHeading = (d * 512 - 256 + roll(512)) & 0xFFFF; break; }
                }
                if (WanderHeading < 0) WanderHeading = roll(4096);
            }
            StepStall();
            int ahead = (short)WanderHeading >> 9;
            for (int i = 0; i < 2; i++)
            {
                int d = i == 0 ? ahead : (ahead + 2) & 7;
                var next = d < 0 ? Tile : BattleNavGrid.Step(Tile, d);
                if (!hasFloor(next)) { Stall = 0; break; }
            }
            Heading = (short)WanderHeading;
            Order = EnemyOrder.Away;
            return;
        }
        Wary = true;
        if (roll(odds) == 0) WanderState = 0;
        switch (WanderState)
        {
            case 0:
                WanderHeading = -1;
                WalkSteps = 0;
                Stall = 60;
                WanderState = 1;
                face();
                return;
            case 1:
            {
                int walked = RandomWalk(home, radius, walkable, roll);
                if (walked < 0) WanderState = 0;
                else if (walked > 0) { WanderState = 2; Goal = WalkTile; }
                face();
                return;
            }
            case 2:
                Goal = WalkTile;
                Order = Goal == Tile ? EnemyOrder.Stand : EnemyOrder.Path;
                StepStall();
                if (Goal == Tile || Stall == 0) WanderState = 0;
                return;
            default:
                WanderState = 0;
                face();
                return;
        }
    }

    /// <summary>
    /// Posts the actor command code/value for the next frame's body update (BATTLE.PRG 0x800df720).
    /// </summary>
    public void PostCommand(float actorFacing, int issued)
    {
        int yaw = (int)MathF.Round(actorFacing) & 0xFFF;
        switch (Command)
        {
            case EnemyBodyCommand.Stand when Glance is { } glance:
                (Code, CodeValue) = (6, glance);
                break;
            case EnemyBodyCommand.Stand:
                Code = 2;
                break;
            case EnemyBodyCommand.Turn when BodyTurn:
                (Code, CodeValue) = (3, (int)TurnTo & 0xFFF);
                break;
            case EnemyBodyCommand.Turn:
            {
                int facing = (short)yaw + (short)Twist, goal = (int)TurnTo & 0xFFF, spd = (int)TurnRate & 0xFFFF;
                int diff = (goal - facing) & 0xFFF, dir = diff < 2048 ? 1 : -1;
                bool can = dir > 0 ? Twist < 800 : Twist > -800;
                if (diff < 1 || diff < spd || 4096 - diff < spd) (Code, CodeValue) = (4, goal);
                else if (Twists && can) (Code, CodeValue) = (7, (dir * spd + Twist) & 0xFFFF);
                else (Code, CodeValue) = (3, (dir * spd + yaw) & 0xFFFF);
                break;
            }
            case EnemyBodyCommand.Leap:
                break;
            default:
                Code = issued;
                break;
        }
        Glance = null;
        Posted = true;
    }

    /// <summary>Whether a hovering flyer that can walk has waited 120 frames and should land on its current tile.</summary>
    public bool ShouldLandHover(bool currentTileFree) =>
        Airborne && Aground++ >= 121 && (Moves & 6) != 0 && (Moves & 0x30) != 0 && currentTileFree;

    /// <summary>Result of a stride probe: either stand, nudge off a wall, or walk/run at speed with optional turn aim.</summary>
    public readonly record struct StridePlan(bool Valid, bool Nudge, int NudgeX, int NudgeZ, bool Run, int Speed, bool AimTurnNeeded, int TurnDelta, int TurnFrames);

    /// <summary>
    /// Computes the leap command code, speed and destination bound for command 14 (BATTLE.PRG 0x800df5f0).
    /// Returns true if the leap tile should be reserved.
    /// </summary>
    public bool AimLeap14(BattleNavGrid nav, bool reserveAllowed)
    {
        int code = Math.Abs(nav.FloorOf(LeapTile) - nav.FloorOf(Tile)) < StepHeight ? 11 : (Moves & 8) != 0 ? 23 : (Moves & 0x30) != 0 ? 18 : (Moves & 0xC0) != 0 ? 14 : 11;
        if (code == 23) { Command = EnemyBodyCommand.Warp; return false; }
        int speed = Run && (FlagsA & 0x84) != 0 ? SpeedA : Run && (FlagsB & 0x84) != 0 ? SpeedB
            : (FlagsA & 0x42) != 0 ? SpeedA : (FlagsB & 0x42) != 0 ? SpeedB : -1;
        if (speed < 0) { Command = EnemyBodyCommand.Stand; return false; }
        Bound = new Vector3(LeapTile.X * 128 + 64, nav.FloorOf(LeapTile), LeapTile.Z * 128 + 64);
        Code = code;
        CodeValue = speed;
        return reserveAllowed;
    }

    /// <summary>
    /// Evaluates whether a flyer that can walk should go on foot: returns 0 (keep flying), 1 (walk), or 2 (land first).
    /// </summary>
    public int CheckOnFoot(bool toGoal, BattleNavGrid nav, bool currentTileFree)
    {
        if ((Moves & 6) == 0) return 0;
        if (toGoal && Apart(Goal, Tile) < 16) return Airborne ? 0 : 1;
        if (nav.Ceiling == 0 || nav.FloorOf(Tile) + BattleNavGrid.Cruise >= nav.Ceiling) return 0;
        if (Airborne) return currentTileFree ? 2 : 0;
        return 1;
    }

    /// <summary>Computes the 3D flight course for ascending or cruising along heading <paramref name="heading"/>.</summary>
    public Vector3 ComputeAscendCourse(int heading, int stepFloor, int currentY, FieldContent rules)
    {
        int a = (3072 - heading) & 0xFFF;
        return stepFloor + BattleNavGrid.Cruise < currentY
            ? new Vector3(0, -4096, 0)
            : new Vector3(rules.Cos(a), 0, rules.Sin(a));
    }

    /// <summary>
    /// Evaluates one frame of walking/running stride (BATTLE.PRG 0x800def8c): selects run/walk profile, probes corners
    /// for wall nudges, computes speed, and aims the turn over 12 frames.
    /// </summary>
    public StridePlan ComputeStride(int heading, int x, int z, float currentFacing, int girth, int? faceTargetHeading, BattleNavGrid nav, FieldContent rules)
    {
        bool run;
        int probe;
        if (Run && (FlagsA & 0x84) != 0) (run, probe) = (true, SpeedA);
        else if (Run && (FlagsB & 0x84) != 0) (run, probe) = (true, SpeedB);
        else if ((FlagsA & 0x42) != 0) (run, probe) = (false, SpeedA);
        else if ((SpeedA & 0x42) != 0) (run, probe) = (false, SpeedB);
        else return default;

        int a = (3072 - heading) & 0xFFF;
        int px = x + (rules.Cos(a) * probe >> 12), pz = z + (rules.Sin(a) * probe >> 12), r = Radius, tx = Tile.X, tz = Tile.Z;
        int c0 = ((px - r) >> 7) - tx, c1 = ((px + r) >> 7) - tx, r0 = ((pz - r) >> 7) - tz, r1 = ((pz + r) >> 7) - tz;
        bool walled = false;
        foreach (var (row, col) in new[] { (r0, c0), (r1, c0), (r0, c1), (r1, c1) })
        {
            int d = BattleNavGrid.Toward(col, row);
            if (d < 0) continue;
            if (nav.Walls != null) walled |= ((nav.WallsOf(Tile) >> d) & 1) != 0 || nav.CrateCount((tx + col, tz + row)) > nav.CrateCount((tx, tz));
            else walled |= nav.Walled(Tile, d);
        }
        if (walled && !Plain)
        {
            int cx = tx * 128 + 64, cz = tz * 128 + 64;
            int nx = (px < cx ? cx - 64 + r : cx + 63 - r) - x, nz = (pz < cz ? cz - 64 + r : cz + 63 - r) - z;
            if ((nx | nz) != 0 && Nudged != Tile)
            {
                Nudged = Tile;
                return new StridePlan(true, true, Math.Clamp(nx, -8, 8), Math.Clamp(nz, -8, 8), run, 0, false, 0, 0);
            }
        }
        int speed = run ? (FlagsB is 4 or 128 ? SpeedB : SpeedA) : (FlagsB is 2 or 64 ? SpeedB : SpeedA);
        if (speed <= 0) return default;
        int facing = !run && faceTargetHeading is { } targetH ? targetH & 0xFFF : heading & 0xFFF;
        int yaw = (int)MathF.Round(currentFacing) & 0xFFF;
        bool aimNeeded = false;
        int turnDelta = 0, turnFrames = 12;
        if (facing != yaw)
        {
            if (TurnFrames == 0)
            {
                aimNeeded = true;
                turnDelta = WrapAngle(facing - yaw);
            }
            else
            {
                int left = (short)(facing - yaw);
                TurnLeft = left >= 2048 ? left - 4096 : left < -2048 ? left + 4096 : left;
                TurnFrames = 12;
            }
            if (girth >= 129 && Math.Abs((short)TurnLeft / 32) is var n && TurnFrames < n) TurnFrames = n;
        }
        return new StridePlan(true, false, 0, 0, run, speed, aimNeeded, turnDelta, turnFrames);
    }
}
