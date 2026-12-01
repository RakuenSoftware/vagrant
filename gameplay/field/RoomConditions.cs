// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

public readonly record struct RoomConditionTest(int Op, int[] Bytes, bool Negate);
public readonly record struct RoomCondition(int Types, int EventId, bool Local, RoomConditionTest[] Tests);

/// <summary>Live room queries needed to evaluate retail room event conditions.</summary>
public interface IRoomConditionContext
{
    int[] Flags { get; }
    (int X, int Z) AshleyTile { get; }
    bool StandingStill { get; }
    int HostileCount { get; }
    string ResolveActor(int value);
    bool IsActorVisible(string id);
    int? HitPointPercent(string id);
    bool IsActorMarked(string id);
}

/// <summary>
/// Evaluates a room's retail event trigger conditions (types 0x02 tile/trap, 0x04 interact, 0x08 enemy defeat,
/// 0x10 timer zero, 0x20 every frame of play) and returns the first triggered event name.
/// </summary>
public sealed class RoomConditions
{
    private readonly List<RoomCondition> _conditions = new();

    public void Load(IEnumerable<RoomCondition> conditions)
    {
        _conditions.Clear();
        _conditions.AddRange(conditions);
    }

    public void LoadFromJson(JsonArray? conditions)
    {
        _conditions.Clear();
        if (conditions == null) return;
        foreach (var node in conditions)
        {
            if (node is not JsonObject record) continue;
            var rawTests = record["tests"] as JsonArray;
            var tests = new RoomConditionTest[rawTests?.Count ?? 0];
            for (int i = 0; i < tests.Length; i++)
            {
                if (rawTests![i] is not JsonObject entry) continue;
                var rawBytes = entry["bytes"] as JsonArray;
                var bytes = new int[rawBytes?.Count ?? 0];
                for (int j = 0; j < bytes.Length; j++) bytes[j] = rawBytes![j]?.GetValue<int>() ?? 0;
                tests[i] = new RoomConditionTest(entry["op"]?.GetValue<int>() ?? 0, bytes, entry["negate"]?.GetValue<bool>() ?? false);
            }
            _conditions.Add(new RoomCondition(
                record["types"]?.GetValue<int>() ?? 0,
                record["event"]?.GetValue<int>() ?? 0,
                record["local"]?.GetValue<bool>() ?? false,
                tests));
        }
    }

    public string? Evaluate(
        int zone, int map, int type, IRoomConditionContext context,
        (int X, int Z)? interaction = null, (string Source, string Target)? participants = null)
    {
        foreach (var condition in _conditions)
        {
            if ((condition.Types & type) == 0) continue;
            bool holds = true;
            foreach (var test in condition.Tests)
            {
                if (EvaluateTest(test.Op, test.Bytes, context, interaction, participants) == test.Negate)
                {
                    holds = false;
                    break;
                }
            }
            if (!holds) continue;
            return condition.Local ? $"event_z{zone:d3}_m{map:d2}_l{condition.EventId}" : $"event_evt{condition.EventId:d4}";
        }
        return null;
    }

    private static bool EvaluateTest(
        int op, int[] bytes, IRoomConditionContext context,
        (int X, int Z)? interaction, (string Source, string Target)? participants)
    {
        int B(int i) => bytes[i];
        int U16(int i) => B(i) | B(i + 1) << 8;
        int FlagAt(int index) => context.Flags[index];
        static bool Compare(int left, int right, int how) => (how & 0xF0) switch
        {
            0x00 => left <= right,
            0x10 => left >= right,
            0x20 => left == right,
            0x30 => left != right,
            0x40 => left < right,
            0x50 => left > right,
            _ => false,
        };
        void Store(int flag, int value) => context.Flags[flag] = value & 0xFF;

        switch (op)
        {
            case 1: return context.AshleyTile == (B(0), B(1));
            case 2:
                return context.AshleyTile.X >= B(0) && context.AshleyTile.X < B(0) + B(2)
                    && context.AshleyTile.Z >= B(1) && context.AshleyTile.Z < B(1) + B(3);
            case 3: return Compare(FlagAt(((B(0) & 0xF) << 6) | (B(1) >> 2)), B(2), B(0));
            case 15: return Compare(FlagAt(((B(0) & 0xF) << 6) | (B(1) >> 2)), FlagAt(((B(1) & 3) << 8) | B(2)), B(0));
            case 4: return context.IsActorVisible(context.ResolveActor(U16(0)));
            case 5:
            {
                int count = B(0) == 4 ? context.HostileCount : 0, flag = U16(1);
                if (flag != 0) { Store(flag, count); return true; }
                return count != 0;
            }
            case 6: return interaction == null && participants == (context.ResolveActor(U16(0)), context.ResolveActor(U16(2)));
            case 7:
            {
                string actor = context.ResolveActor(U16(0));
                if (context.HitPointPercent(actor) is not int percent) return false;
                int flag = U16(2);
                if (flag != 0) { Store(flag, percent); return true; }
                return percent != 0;
            }
            // 0x800bf258 requires the interaction-position argument, then compares its x/z bytes.
            case 8: return interaction == (B(0), B(1));
            case 9: return context.StandingStill;
            case 16: return context.IsActorMarked(context.ResolveActor(U16(0)));
            default: return false;
        }
    }
}
