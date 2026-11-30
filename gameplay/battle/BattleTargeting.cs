// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Portable BATTLE.PRG spatial targeting, area-of-effect selection, and 32-step projectile line-of-fire
/// raycasting (0x800708ec, 0x80071f68, 0x80072ec4, 0x800863a4, 0x800e6c34).
/// </summary>
public static class BattleTargeting
{
    /// <summary>Whether a fighter can be taken by an action whose kind names <paramref name="sides"/> (0x80071f68).</summary>
    public static bool Takes(BattleFighter c, int sides, bool visible) =>
        (c.Side & sides) != 0 && (c.Side & 0x8000) == 0 && !c.Dead && c.Hp > 0 && !c.Suspended && !c.Cube && visible;

    /// <summary>The fighter and limb an action on <paramref name="target"/> takes.</summary>
    public static List<(T Who, int Limb)> Request<T>(T target, int limb, bool takesLimbs) where T : BattleFighter =>
        new() { (target, takesLimbs && limb >= 0 ? limb : target.Struck) };

    /// <summary>Pitch in 256ths of a turn (+64 quarter-turn offset) for targeted cones/beams (kinds 11 and 12, 0x800719fc).</summary>
    public static int BeamPitch(Vector3 from, Vector3 to)
    {
        var delta = to - from;
        float horiz = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        return (int)(MathF.Atan2(delta.Y, horiz) * 4096f / (MathF.PI * 2f) / 16f) + 64;
    }

    /// <summary>Scans fighters (or their limbs) inside <paramref name="shape"/> in actor order (0x80071f68).</summary>
    public static List<(T Who, int Limb)> Scan<T>(
        T caster,
        BattleShape shape,
        (bool Area, bool Self, bool Limbs, int Sides) kind,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, Vector3> middle,
        Func<T, int, Vector3> aim) where T : BattleFighter
    {
        var found = new List<(T, int)>();
        if ((kind.Sides & 7) == 0) return found;
        foreach (var c in combatants)
        {
            if (ReferenceEquals(c, caster) && !kind.Self || !Takes(c, kind.Sides, isVisible(c))) continue;
            if (!kind.Limbs)
            {
                if (shape.Holds(middle(c))) found.Add((c, c.Struck));
                continue;
            }
            for (int limb = 0; limb < c.Limbs.Count; limb++)
                if (c.Limbs[limb].MaxHp > 0 && shape.Holds(aim(c, limb))) found.Add((c, limb));
        }
        return found;
    }

    /// <summary>Resolves area-of-effect candidates around a chosen target point (0x800708ec, 0x80070b04).</summary>
    public static List<(T Who, int Limb)> Area<T>(
        ActionRecord record,
        T caster,
        T target,
        int limb,
        List<(T Who, int Limb)> candidates,
        (bool Area, bool Self, bool Limbs, int Sides) kind,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, Vector3> middle,
        Func<T, int, Vector3> aim,
        Func<T, Vector3, float> facingToward) where T : BattleFighter
    {
        Vector3 Point(T c, int l) => kind.Limbs && l >= 0 ? aim(c, l) : middle(c);
        var point = Point(target, limb);
        switch (record.TargetKind)
        {
            case 2 or 4 or 6 or 8:
            {
                var area = BattleShape.Of(record.Area, 0, point);
                return candidates.FindAll(c => area.Holds(Point(c.Who, c.Limb)));
            }
            case 11 or 12:
            {
                var from = middle(caster);
                int pitch = BeamPitch(from, point);
                var shape = new BattleShape(record.Range[3] & 7, record.Range[0], record.Range[1], record.Range[2], pitch, facingToward(caster, point), from);
                return Scan(caster, shape, kind, combatants, isVisible, middle, aim);
            }
            default:
                return Request(target, limb, kind.Limbs);
        }
    }

    /// <summary>Full target selection for an action launched at <paramref name="target"/> (0x80072ec4 / 0x80070f28).</summary>
    public static List<(T Who, int Limb)> Targets<T>(
        ActionRecord record,
        T caster,
        T target,
        int limb,
        float casterFacing,
        (bool Area, bool Self, bool Limbs, int Sides) kind,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, Vector3> middle,
        Func<T, int, Vector3> aim,
        Func<T, Vector3, float> facingToward) where T : BattleFighter
    {
        if (record.TargetKind is not (2 or 4 or 6 or 8 or 11 or 12))
            return Request(target, limb, kind.Limbs);
        var range = BattleShape.Of(record.Range[0] == 255 ? caster.WeaponRange : record.Range, casterFacing, middle(caster));
        var candidates = Scan(caster, range, kind, combatants, isVisible, middle, aim);
        return Area(record, caster, target, limb, candidates, kind, combatants, isVisible, middle, aim, facingToward);
    }

    /// <summary>What the AI planner reckons an area action hits on one target (0x800863a4).</summary>
    public static List<(T Who, int Limb)> Reckoned<T>(
        ActionRecord record,
        T caster,
        T target,
        int limb,
        Func<T, Vector3> middle,
        Func<T, int, Vector3> aim,
        Func<T, Vector3, float> facingToward) where T : BattleFighter
    {
        var point = middle(target);
        BattleShape shape;
        if (record.TargetKind is 11 or 12)
        {
            var from = middle(caster);
            int pitch = BeamPitch(from, point);
            shape = new BattleShape(record.Range[3] & 7, record.Range[0], record.Range[1], record.Range[2], pitch, facingToward(caster, point), from);
        }
        else shape = BattleShape.Of(record.Area, 0, point);

        var taken = new List<(T, int)>();
        switch (record.TargetKind)
        {
            case <= 4: taken.Add((target, target.Struck)); break;
            case 5 or 7: taken.Add((target, limb)); break;
            case 6 or 8 or 11 or 12:
                for (int l = 0; l < target.Limbs.Count; l++)
                    if (target.Limbs[l].MaxHp > 0 && shape.Holds(aim(target, l))) taken.Add((target, l));
                break;
        }
        return taken;
    }

    /// <summary>
    /// 32-step missile line-of-fire raycast (BATTLE.PRG 0x800e6c34): tests fighters, crates, moving platforms,
    /// and room floor along the flight path, redirecting or voiding <paramref name="entry"/> on impact.
    /// </summary>
    public static void LineOfFire<T>(
        BattleResolution r,
        BattleOutcome entry,
        IEnumerable<T> combatants,
        Func<T, bool> isVisible,
        Func<T, Vector3> position,
        Func<T, Vector3> middle,
        Func<T, int, Vector3> aim,
        IEnumerable<(string Id, int X, int Z, float Bottom)> crates,
        Func<string, BattleFighter?> findCrateFighter,
        IEnumerable<Vector3> platformPoints,
        Func<Vector3, float?> floorAt) where T : BattleFighter
    {
        if (entry.Void || r.Caster is not T caster || entry.Who is not T target) return;
        var from = middle(caster);
        var to = entry.Limb >= 0 ? aim(target, entry.Limb) : middle(target);
        var step = new Vector3(MathF.Floor((to.X - from.X) / 32f), MathF.Floor((to.Y - from.Y) / 32f), MathF.Floor((to.Z - from.Z) / 32f));
        var point = from;
        for (int i = 0; i < 32; i++)
        {
            point += step;
            foreach (var c in combatants)
            {
                if (ReferenceEquals(c, caster) || c.Dead || c.Cube || !isVisible(c) || (c.Side & 0xFFEA) != 0) continue;
                var at = position(c);
                int half = c.Height / 2;
                if (MathF.Abs(at.X - point.X) >= c.Girth || MathF.Abs(at.Y - half - point.Y) >= half || MathF.Abs(at.Z - point.Z) >= c.Girth) continue;
                if ((at.X - from.X) * step.X + (at.Z - from.Z) * step.Z < 0) continue;
                if (!ReferenceEquals(c, entry.Who)) { entry.Who = c; entry.Limb = c.Struck; }
                return;
            }
            foreach (var crate in crates)
            {
                var at = new Vector3(crate.X * 128 + 64, crate.Bottom, crate.Z * 128 + 64);
                if (MathF.Abs(at.X - point.X) >= 63 || MathF.Abs(at.Y - 64 - point.Y) >= 64 || MathF.Abs(at.Z - point.Z) >= 63) continue;
                if ((at.X - from.X) * step.X + (at.Z - from.Z) * step.Z < 0) continue;
                if (findCrateFighter(crate.Id) is { } cube) { entry.Who = cube; entry.Limb = -1; }
                else entry.Void = true;
                return;
            }
            foreach (var at in platformPoints)
                if (MathF.Abs(at.X - point.X) < 64 && MathF.Abs(at.Y + 32 - point.Y) < 32 && MathF.Abs(at.Z - point.Z) < 64) { entry.Void = true; return; }
            if (floorAt(point) is { } floor && point.Y >= floor) { entry.Void = true; return; }
        }
    }
}
