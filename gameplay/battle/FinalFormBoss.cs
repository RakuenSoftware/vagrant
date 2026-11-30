// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Portable BATTLE.PRG boss AI state machine for Guildenstern's final form (0x800e7660..0x800e80d0):
/// circular room orbit with fixed-point angular acceleration and altitude drift, HP-stage and random swoop requests,
/// swoop path following, dive execution, and plan hiding/restoration.
/// </summary>
public sealed class FinalFormBoss
{
    public const int SwoopVariable = 166;
    public const int RoomCentre = 1984;

    public BattleFighter Owner { get; }
    public (int Ahead, int Down)[] Path { get; }

    public int Angle, RadiusSquared;
    public bool Orbiting, Measured;
    public int Cruise;
    public bool Swooping, Unhurt;
    public int StepIndex, Heading;
    public int Cooldown = 900, Stage;
    public bool Requested;
    public List<EnemyPlanEntry>? Hidden;
    public bool Dived;
    public int OrbitSpeed, AltitudeOffset;

    public FinalFormBoss(BattleFighter owner, (int Ahead, int Down)[] path)
    {
        Owner = owner;
        Path = path;
    }

    public static bool DiveReady(BattleFighter c) => c.Limbs.Count > 4 && c.Limbs[4].Hp >= 2;

    public void Reveal()
    {
        if (Hidden == null) return;
        Owner.Plans.Clear();
        Owner.Plans.AddRange(Hidden);
        Hidden = null;
    }

    public void FlyFor(int x, int y, int z)
    {
        var m = Owner.Mind!;
        m.Order = EnemyOrder.Fly;
        m.FlyTo = (x / 4096, y / 4096, z / 4096);
        Dived = false;
    }

    /// <summary>
    /// Updates the final form's state for one battle AI frame (BATTLE.PRG 0x800e7f8c).
    /// Returns the updated swoop scenario variable value (byte).
    /// </summary>
    public int Step(
        int swoopVar,
        bool isActing,
        bool due,
        bool swoopEndBlocked,
        (int X, int Y, int Z) selfPos,
        (int X, int Z) playerPos,
        IBattlePlannerRules rules,
        Func<uint> nextRandom,
        Action acquireToken,
        Action releaseToken,
        Action facePlayer,
        Action<int> executeDive)
    {
        if (isActing) return swoopVar;
        if (due) acquireToken();
        if (Cooldown > 0) Cooldown--;
        int v = swoopVar;
        switch (v)
        {
            case 0:
                Reveal();
                Unhurt = false;
                Orbit(due, selfPos, playerPos, rules, nextRandom);
                if (Requested && Cooldown == 0 && DiveReady(Owner))
                {
                    Cooldown = 900;
                    Requested = false;
                    Hidden = new List<EnemyPlanEntry>(Owner.Plans);
                    Owner.Plans.Clear();
                    v = 1;
                }
                break;
            case 4:
                Orbiting = false;
                releaseToken();
                if (!Swoop(swoopEndBlocked, selfPos, rules, facePlayer)) break;
                if (Unhurt)
                {
                    if (DiveReady(Owner))
                    {
                        Dived = true;
                        int action = Owner.Limbs[4].Actions[0];
                        if (action != 0) executeDive(action);
                    }
                    Cruise = selfPos.Y;
                    Reveal();
                }
                else v = 6;
                AltitudeOffset = 0;
                Requested = false;
                OrbitSpeed = 0;
                break;
        }
        return v & 0xFF;
    }

    /// <summary>Circular orbit step around RoomCentre (BATTLE.PRG 0x800e7960).</summary>
    public void Orbit(
        bool due,
        (int X, int Y, int Z) selfPos,
        (int X, int Z) playerPos,
        IBattlePlannerRules rules,
        Func<uint> nextRandom)
    {
        Owner.Pitched = false;
        var m = Owner.Mind!;
        var (x, y, z) = selfPos;
        if (!Orbiting)
        {
            Angle = (3072 - (rules.Angle(RoomCentre - x, RoomCentre - z) & 0xFFF)) & 0xFFF;
            Orbiting = true;
            Cruise = (short)y;
        }
        if (!Measured)
        {
            RadiusSquared = (RoomCentre - x) * (RoomCentre - x) + (RoomCentre - z) * (RoomCentre - z);
            Measured = true;
        }
        int radius = rules.Root(RadiusSquared);
        if (radius < 1024) radius += 32;
        if (radius > 1024) radius -= 32;
        if (Math.Abs(radius - 1024) < 32) radius = 1024;
        RadiusSquared = radius * radius;
        Cruise = (short)(Math.Abs(Cruise - 160) < 16 ? 160 : Cruise < 160 ? Cruise + 12 : Cruise - 12);

        int pa = rules.Angle(RoomCentre - playerPos.X, RoomCentre - playerPos.Z);
        int ma = rules.Angle(RoomCentre - x, RoomCentre - z);
        bool attack = due && m.Token >= 32;
        int mark = attack ? pa : pa + 2048;
        int sign = OrbitSpeed < 0 ? -1 : 1;
        bool ahead = sign * (rules.Cos(3072 - ma) * rules.Sin(3072 - mark) - rules.Sin(3072 - ma) * rules.Cos(3072 - mark)) >= 0;
        int gain = ahead
            ? (Math.Abs(OrbitSpeed) > 0x280000 ? OrbitSpeed / 8 + sign * 0x10000 : sign * 0x10000)
            : OrbitSpeed / 4 + sign * 0x10000;
        if (!ahead && (attack || rules.Cos(ma - mark) < rules.Cos(222))) gain = -gain;
        OrbitSpeed += gain;
        if (Math.Abs(OrbitSpeed) > 0x820000) OrbitSpeed = Math.Sign(OrbitSpeed) * 0x820000;

        if (Cooldown == 0)
        {
            int share = Owner.MaxHp == 0 ? 0 : (Owner.Hp << 16) / Owner.MaxHp;
            if (Stage == 0 && share <= 0xBFFF || Stage == 1 && share < 0x4000)
            {
                Stage++;
                Requested = true;
            }
            else if (Math.Abs(OrbitSpeed) <= 0x3FFFF && attack && AltitudeOffset < 30 && (nextRandom() & 0x1FF) == 0)
                Requested = true;
        }

        Angle = (Angle + (OrbitSpeed >> 16)) & 0xFFFF;
        m.FaceTarget = 0;
        int goalX = (RoomCentre << 12) + radius * rules.Cos(Angle);
        int goalZ = (RoomCentre << 12) + radius * rules.Sin(Angle);
        int left, toward;
        if (attack && ahead) (left, toward) = (ma - pa, -80 - AltitudeOffset);
        else if (attack || ahead) (left, toward) = (pa - (ma - 2048), 300 - AltitudeOffset);
        else (left, toward) = (Math.Abs(OrbitSpeed) >> 16, 10);
        left &= 0xFFF;
        if (left > 2048) left = 4096 - left;
        if (left == 0) (left, toward) = (1, 0);
        int speed = Math.Abs(OrbitSpeed);
        int drift = unchecked((int)((long)speed * toward)) / left;
        if (Math.Abs(drift) > 4 * speed) drift = drift < 0 ? -4 * speed : 0;
        AltitudeOffset = Math.Clamp(AltitudeOffset + (drift >> 16), -100, 500);
        int height = (Cruise << 12) - (AltitudeOffset << 12);
        FlyFor(goalX, Math.Min(height, 0xFF000), goalZ);
    }

    /// <summary>Swoop path traversal step (BATTLE.PRG 0x800e7698); returns true when the swoop completes.</summary>
    public bool Swoop(
        bool swoopEndBlocked,
        (int X, int Y, int Z) selfPos,
        IBattlePlannerRules rules,
        Action facePlayer)
    {
        Owner.Pitched = StepIndex < 14;
        Owner.Plans.Clear();
        var (x, y, z) = selfPos;
        if (!Swooping)
        {
            Unhurt = true;
            Heading = (3072 - (rules.Angle(x - RoomCentre, z - RoomCentre) & 0xFFF)) & 0xFFF;
            StepIndex = 0;
            Swooping = true;
        }
        else if (StepIndex >= Path.Length)
        {
            if (swoopEndBlocked) { facePlayer(); return false; }
            Swooping = false;
            Owner.Pitched = false;
            Angle = (3072 - (rules.Angle(RoomCentre - x, RoomCentre - z) & 0xFFF)) & 0xFFF;
            return true;
        }
        var (ahead, down) = Path[StepIndex];
        FlyFor((x << 12) + rules.Cos(Heading) * ahead, (y + down) << 12, (z << 12) + rules.Sin(Heading) * ahead);
        Measured = false;
        StepIndex++;
        return false;
    }

    /// <summary>Planner-end hook (BATTLE.PRG 0x800dea40): marks dive complete (4->5) and keeps plans hidden.</summary>
    public int OnPlanned(BattleFighter enemy, int swoopVar)
    {
        if (swoopVar == 4 && Dived && Owner == enemy) swoopVar = 5;
        if (Hidden != null && Owner == enemy)
        {
            Hidden = new List<EnemyPlanEntry>(enemy.Plans);
            enemy.Plans.Clear();
        }
        return swoopVar;
    }
}
