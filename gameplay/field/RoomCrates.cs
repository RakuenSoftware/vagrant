// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

/// <summary>A crate or block standing in the room: its kind, tile, base height (y down) and motion state.</summary>
public sealed class RoomCrate
{
    public string Id = "";
    public int Kind, X, Z, Moves, Orientation = -1;
    public float Bottom;
    public bool Carried, Broken, Gone;
    /// <summary>A broken crate's collapse step (BATTLE.PRG motion 247), -1 when not collapsing.</summary>
    public int Collapse = -1;
    /// <summary>A matching magnetic block repels over native motion 253's fourteen steps.</summary>
    public int Repel = -1;
    public Vector3 Twist;
    /// <summary>A crate falling after the one under it broke (motion 252).</summary>
    public float FallSpeed, FallTo = float.NaN;
    public bool Leads;

    public Vector3 Centre => new(X * 128 + 64, Bottom - 64, Z * 128 + 64);
}

public enum CrateAction { None, Blocked, Lifted, Placed, Pushed }

public readonly record struct CrateInteraction(CrateAction Action, RoomCrate? Crate = null, int SoundEffect = 0, bool Broke = false);

/// <summary>
/// Authoritative 30 Hz room crates and blocks (BATTLE.PRG 0x800f45e0): lifting, placing, magnetic repulsion,
/// pushing/rolling/sliding, breaking, collapsing and stacked-crate falling.
/// </summary>
public sealed class RoomCrates
{
    private readonly List<RoomCrate> _crates = new();
    private RoomCrate? _carried;

    public RoomCrate? Carried => _carried;
    public bool Carrying => _carried != null;
    public IReadOnlyList<RoomCrate> All => _crates;

    public void Clear()
    {
        _crates.Clear();
        _carried = null;
    }

    public void LoadFromJson(
        JsonArray? crates,
        Func<string, bool> hasActor,
        Func<int, int> flagValue,
        Action<string, bool> setVisible,
        Func<int, int, float> tileGround,
        Action<RoomCrate> onPlaced)
    {
        Clear();
        if (crates == null) return;
        foreach (var node in crates)
        {
            if (node is not JsonObject record) continue;
            string id = (record["id"]?.GetValue<int>() ?? 0).ToString();
            if (!hasActor(id)) continue;
            int flag = flagValue(record["flag"]?.GetValue<int>() ?? 0);
            bool present = flag >= (record["flag_min"]?.GetValue<int>() ?? 0) && flag <= (record["flag_max"]?.GetValue<int>() ?? 0);
            setVisible(id, present);
            if (!present) continue;
            var tile = record["tile"] as JsonArray;
            int x = tile?[0]?.GetValue<int>() ?? 0, z = tile?[1]?.GetValue<int>() ?? 0;
            var crate = Add(id, record["kind"]?.GetValue<int>() ?? 0, x, z, record["moves"]?.GetValue<int>() ?? 0,
                record["orientation"]?.GetValue<int>() ?? -1, record["stack"]?.GetValue<int>() ?? 0, tileGround(x, z));
            onPlaced(crate);
        }
    }

    public RoomCrate Add(string id, int kind, int x, int z, int moves, int orientation, int stack, float ground)
    {
        var crate = new RoomCrate
        {
            Id = id, Kind = kind, X = x, Z = z, Moves = moves, Orientation = orientation,
            Bottom = ground - stack * 128,
        };
        // 0x80099c78: an initial matching magnetic support raises this block by another cube.
        if (crate.Kind >= 5 && _crates.Exists(lower => lower.Kind == crate.Kind && lower.X == x && lower.Z == z && lower.Bottom == crate.Bottom + 128))
            crate.Bottom -= 128;
        _crates.Add(crate);
        return crate;
    }

    /// <summary>The crates standing in the room: their id, kind, tile, base height (y down) and orientation (-1 none).</summary>
    public IEnumerable<(string Id, int Kind, int X, int Z, float Bottom, int Orientation)> Standing
    {
        get { foreach (var crate in _crates) if (!crate.Carried && !crate.Broken && !crate.Gone) yield return (crate.Id, crate.Kind, crate.X, crate.Z, crate.Bottom, crate.Orientation); }
    }

    /// <summary>Every crate the room still holds, with whether it is resting (not carried, breaking, repelling or falling).</summary>
    public IEnumerable<(string Id, int Kind, int X, int Z, float Bottom, bool Resting)> Objects
    {
        get { foreach (var crate in _crates) if (!crate.Gone) yield return (crate.Id, crate.Kind, crate.X, crate.Z, crate.Bottom, !crate.Carried && !crate.Broken && crate.Repel < 0 && float.IsNaN(crate.FallTo)); }
    }

    /// <summary>The top of the highest crate on a position's tile, which is floor there; null without one.</summary>
    public float? CrateTop(Vector3 position)
    {
        int x = (int)MathF.Floor(position.X / 128), z = (int)MathF.Floor(position.Z / 128);
        float? top = null;
        foreach (var crate in _crates)
            if (!crate.Carried && !crate.Gone && crate.X == x && crate.Z == z && (top == null || crate.Bottom - 128 < top)) top = crate.Bottom - 128;
        return top;
    }

    public RoomCrate? Break(string id)
    {
        if (_crates.Find(crate => crate.Id == id) is not { Broken: false } crate) return null;
        crate.Broken = true;
        crate.Collapse = 0;
        return crate;
    }

    public void Step(
        (int Down, int X, int Y, int Z)[] repulsionSteps,
        (int Down, int X, int Y, int Z)[] collapseSteps,
        Action<RoomCrate, bool> onRepel,
        Action<RoomCrate, int, Vector3> onCollapse,
        Action<RoomCrate> onHide,
        Action<RoomCrate> onFallMove,
        Action<RoomCrate, int> onLandSound)
    {
        foreach (var crate in _crates)
        {
            if (crate.Repel < 0) continue;
            var (down, x, y, z) = repulsionSteps[crate.Repel];
            crate.Bottom += down;
            crate.Twist += new Vector3(x, y, z) * (MathF.Tau / 4096f);
            bool finished = ++crate.Repel == repulsionSteps.Length;
            if (finished) { crate.Repel = -1; crate.Twist = Vector3.Zero; }
            onRepel(crate, finished);
        }
        foreach (var crate in _crates)
        {
            if (crate.Collapse < 0) continue;
            int down = 0;
            for (int i = 0; i <= crate.Collapse; i++) down += collapseSteps[i].Down;
            var (_, x, y, z) = collapseSteps[crate.Collapse];
            onCollapse(crate, down, new Vector3(Math.Max(0.1f, x), Math.Max(0.1f, y), Math.Max(0.1f, z)) / 64f);
            if (++crate.Collapse < collapseSteps.Length) continue;
            crate.Collapse = -1;
            crate.Gone = true;
            onHide(crate);
            RoomCrate? lowest = null;
            foreach (var above in _crates)
            {
                if (above.Gone || above.Carried || above.X != crate.X || above.Z != crate.Z || above.Bottom >= crate.Bottom) continue;
                above.FallTo = above.Bottom + 128;
                above.FallSpeed = 0;
                if (lowest == null || above.Bottom > lowest.Bottom) lowest = above;
            }
            if (lowest != null) lowest.Leads = true;
        }
        foreach (var crate in _crates)
        {
            if (float.IsNaN(crate.FallTo)) continue;
            crate.FallSpeed += 3;
            crate.Bottom = Math.Min(crate.Bottom + crate.FallSpeed, crate.FallTo);
            onFallMove(crate);
            if (crate.Bottom < crate.FallTo) continue;
            crate.FallTo = float.NaN;
            crate.FallSpeed = 0;
            if (!crate.Leads) continue;
            crate.Leads = false;
            bool onCrate = _crates.Exists(under => under != crate && !under.Gone && !under.Carried && under.X == crate.X && under.Z == crate.Z && under.Bottom > crate.Bottom);
            onLandSound(crate, onCrate ? 48 : 49);
        }
    }

    public CrateInteraction Interact(
        IFieldActorBody ashley, int frontX, int frontZ,
        Func<Vector3, float?> floorAt, Func<Vector3, float> floorHeight,
        Func<int, int, int>? nextRoll = null)
    {
        var pos = ashley.Position;
        int dx = frontX - (int)MathF.Floor(pos.X / 128), dz = frontZ - (int)MathF.Floor(pos.Z / 128);
        if (_carried is { } held)
        {
            var place = new Vector3(frontX * 128 + 64, 0, frontZ * 128 + 64);
            float floor = floorAt(place) ?? float.MaxValue;
            if (floor == float.MaxValue || pos.Y - floor > 128) return new(CrateAction.Blocked);
            held.Carried = false;
            held.X = frontX;
            held.Z = frontZ;
            held.Bottom = floor;
            int sound = 0;
            // 0x800b0cbc..0x800b0d78: matching polarities repel; opposite magnetic colours touch.
            var support = _crates.Find(c => c != held && !c.Carried && !c.Gone && c.X == frontX && c.Z == frontZ && c.Bottom - 128 == floor);
            if (held.Kind >= 5 && support is { Kind: >= 5 })
            {
                if (held.Kind == support.Kind) { held.Repel = 0; held.Twist = Vector3.Zero; sound = 48; }
                else sound = 49;
            }
            _carried = null;
            ashley.Animate("base_76", 4, once: true);
            return new(CrateAction.Placed, held, sound);
        }

        RoomCrate? target = null;
        foreach (var crate in _crates)
            if (!crate.Carried && !crate.Broken && !crate.Gone && crate.Repel < 0 && float.IsNaN(crate.FallTo)
                && crate.X == frontX && crate.Z == frontZ && (target == null || crate.Bottom < target.Bottom)) target = crate;
        if (target == null || target.Bottom < pos.Y - 128 || target.Bottom > pos.Y + 64) return new(CrateAction.None);
        int lift = (int)((pos.Y - target.Bottom) / 64) + 1;
        if (target.Kind >= 4)
        {
            target.Carried = true;
            _carried = target;
            ashley.Animate($"base_{71 + Math.Clamp(lift, 0, 3)}", 4, once: true);
            return new(CrateAction.Lifted, target);
        }
        var beyond = new Vector3((frontX + dx) * 128 + 64, 0, (frontZ + dz) * 128 + 64);
        if (floorAt(beyond) is not { } next || next < target.Bottom) return new(CrateAction.Blocked);
        target.X += dx;
        target.Z += dz;
        target.Bottom = next;
        if (target.Orientation >= 0 && nextRoll != null)
            target.Orientation = nextRoll(target.Orientation, dz < 0 ? 0 : dx < 0 ? 1 : dz > 0 ? 2 : 3);
        while (target.Kind == 3 && floorAt(new Vector3((target.X + dx) * 128 + 64, 0, (target.Z + dz) * 128 + 64)) is { } level && level == target.Bottom)
        {
            target.X += dx;
            target.Z += dz;
        }
        ashley.Animate($"base_{79 + Math.Clamp(lift, 0, 3)}", 4, once: true);
        var ashleyAt = new Vector3(frontX * 128 + 64, 0, frontZ * 128 + 64);
        ashley.Position = ashleyAt with { Y = floorHeight(ashleyAt) };
        bool broke = target.Kind == 1 && target.Moves > 0 && --target.Moves == 0;
        if (broke) _crates.Remove(target);
        return new(CrateAction.Pushed, target, Broke: broke);
    }
}
