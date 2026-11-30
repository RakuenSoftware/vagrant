// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json.Nodes;

namespace Wol.Games.Vagrant.Field;

/// <summary>MENUF.PRG scoring, rank thresholds and bonus reel tables.</summary>
public sealed record ResultsTables(
    int[] KillPoints,
    int[] AttackPoints,
    int[] TitleThresholds,
    long[] ScoreThresholds,
    (int Stat, int Amount)[][] Reels)
{
    public static readonly ResultsTables Empty = new([], [], [], [], []);

    public static ResultsTables Load(JsonObject? tables)
    {
        if (tables == null) return Empty;
        int[] Ints(string key)
        {
            if (tables[key] is not JsonArray array) return [];
            var result = new int[array.Count];
            for (int i = 0; i < array.Count; i++) result[i] = (int)array[i]!;
            return result;
        }
        long[] Longs(string key)
        {
            if (tables[key] is not JsonArray array) return [];
            var result = new long[array.Count];
            for (int i = 0; i < array.Count; i++) result[i] = (long)array[i]!;
            return result;
        }
        (int, int)[][] reels = [];
        if (tables["reels"] is JsonArray rawReels)
        {
            reels = new (int, int)[rawReels.Count][];
            for (int r = 0; r < rawReels.Count; r++)
            {
                var reel = rawReels[r]!.AsArray();
                reels[r] = new (int, int)[reel.Count];
                for (int i = 0; i < reel.Count; i++)
                {
                    var stop = reel[i]!.AsArray();
                    reels[r][i] = ((int)stop[0]!, (int)stop[1]!);
                }
            }
        }
        return new ResultsTables(Ints("kill_points"), Ints("attack_points"), Ints("title_thresholds"), Longs("score_thresholds"), reels);
    }
}

/// <summary>
/// Authoritative MENUF.PRG / ENDING.PRG CONGRATULATIONS screen state: score reckoning, rank lookup, bonus reel
/// selection, 30 Hz count-up and spin/stop timing, and resident sound triggers.
/// </summary>
public sealed class ResultsState
{
    private readonly Func<int> _random;
    private ResultsTables _tables = ResultsTables.Empty;

    public ResultsState(Func<int>? random = null) => _random = random ?? (() => Random.Shared.Next());

    /// <summary>Plays one of the screen's resident sounds (MENUF.PRG's ids).</summary>
    public Action<int>? Sound;
    /// <summary>Stops one of them that is still playing.</summary>
    public Action<int>? StopSound;

    public bool Showing { get; private set; }
    public bool Ending { get; private set; }
    public int Score { get; private set; }
    public int Percent { get; private set; }
    public int ShownScore { get; private set; }
    public int ShownPercent { get; private set; }
    public int RankIndex { get; private set; }
    public int ReelIndex { get; private set; }
    public int Timer { get; private set; }
    public int Phase { get; private set; }
    public int PhaseTimer { get; private set; }
    public int Speed { get; private set; }
    public int Slide { get; private set; }
    public int Selection { get; private set; }

    /// <summary>The bonus the reel stopped on, once the screen has ended: its stat sprite (13 STR, 14 AGL, 15 INT, 16 HP, 17 MP) and amount.</summary>
    public (int Stat, int Amount) Result { get; private set; }

    public void Configure(ResultsTables tables) => _tables = tables ?? ResultsTables.Empty;

    /// <summary>
    /// The score MENUF reckons, capped at 999,999,999: <paramref name="kills"/> by enemy class and
    /// <paramref name="attacks"/> by weapon kind times their points, <paramref name="maxChain"/> by its band,
    /// <paramref name="clears"/> times a hundred thousand, and the streak and other scores.
    /// </summary>
    public long Reckon(int[] kills, int[] attacks, int maxChain, int clears, int timeTrials, long playMinutes, long streak, long other)
    {
        long score = 0;
        for (int i = 0; i < kills.Length && i < _tables.KillPoints.Length; i++) score += (long)kills[i] * _tables.KillPoints[i];
        for (int i = 0; i < attacks.Length && i < _tables.AttackPoints.Length; i++) score += (long)attacks[i] * _tables.AttackPoints[i];
        score += maxChain * maxChain switch { <= 5 => 10, <= 10 => 20, <= 15 => 40, <= 20 => 80, <= 25 => 160, <= 30 => 320, <= 50 => 640, _ => 1280 };
        score += timeTrials * 20000L + clears * 100000L;
        if (clears > 0 && playMinutes < 600) score = playMinutes >= 540 ? score + score / 4 : playMinutes >= 300 ? score + score / 2 : score * 2;
        score += streak + other;
        return Math.Min(999999999L, score);
    }

    /// <summary>The rank a score and a count of titles earn: the first whose title and score thresholds are met (MENUF; ENDING 0x8006DFD0).</summary>
    public int Rank(long score, int titles)
    {
        for (int i = 0; i < 16 && i < _tables.TitleThresholds.Length && i < _tables.ScoreThresholds.Length; i++)
            if (titles >= _tables.TitleThresholds[i] && score >= _tables.ScoreThresholds[i]) return i;
        return 15;
    }

    public (int Stat, int Amount) Stop(int index) =>
        _tables.Reels.Length > ReelIndex && _tables.Reels[ReelIndex].Length > 0
            ? _tables.Reels[ReelIndex][index & 15]
            : (13, 0);

    public void Open(int score, int percent, int titles, int strength, int intelligence, int agility, bool ending = false)
    {
        Ending = ending;
        Score = score;
        Percent = percent;
        RankIndex = Rank(score, titles);
        ReelIndex = intelligence >= strength && agility >= strength ? 0 : strength >= intelligence && agility >= intelligence ? 1 : 2;
        Selection = (_random() & 0xF0) | 8;
        Timer = Phase = PhaseTimer = Speed = Slide = 0;
        ShownScore = ShownPercent = 0;
        Result = (0, 0);
        Showing = true;
    }

    /// <summary>A frame of the screen; Circle is <paramref name="circle"/> (any button for the ending's). False once it has ended.</summary>
    public bool Step(bool circle)
    {
        if (!Showing) return false;
        switch (Phase)
        {
            case 0 when Ending:
                Timer = Math.Min(4096, Timer + 1);
                Count();
                if (circle) { Phase = 3; PhaseTimer = 0; }
                return true;
            case 0:
                if (circle && Timer < 273) { Timer = 272; ShownScore = Score; ShownPercent = Percent; circle = false; }
                Timer++;
                Count();
                if (Timer >= 273) Selection = (Selection + Speed / 8) & 0xFF;
                if (Timer > 288 && Speed < 48)
                {
                    Slide = ++Speed;
                    if (Speed == 8) { Sound?.Invoke(0x74); Sound?.Invoke(0x75); }
                }
                if (Speed == 48 && (circle || Timer > 2072))
                {
                    if (circle) Sound?.Invoke(0x76);
                    Phase = 1;
                }
                break;
            case 1:
                Timer++;
                Selection = (Selection + Speed / 8) & 0xFF;
                if (Slide > 0) Slide--;
                if (Speed > 8) Speed--;
                else if ((Selection & 15) == 8)
                {
                    Phase = 2;
                    PhaseTimer = 0;
                    StopSound?.Invoke(0x74);
                    StopSound?.Invoke(0x75);
                    Sound?.Invoke(0x77);
                    Sound?.Invoke(0x78);
                }
                break;
            case 2:
                Timer++;
                if (circle || ++PhaseTimer > 450) { Phase = 3; PhaseTimer = 0; }
                break;
            case 3:
                if (++PhaseTimer >= 8)
                {
                    Result = Stop(Selection >> 4);
                    Showing = false;
                    return false;
                }
                break;
        }
        return true;
    }

    private void Count()
    {
        int scoreTime = Timer - 32, mapTime = Timer - 112;
        ShownScore = scoreTime < 32 ? 0 : scoreTime < 64 ? Math.Min(Score, (Score >> 5) * (scoreTime - 32)) : Score;
        if (scoreTime == 32 || mapTime == 32) Sound?.Invoke(0x72);
        if (scoreTime == 64 || mapTime == 64) Sound?.Invoke(0x73);
        if (Timer == 208) { Sound?.Invoke(0x77); Sound?.Invoke(0x78); }
        if (mapTime >= 64) ShownPercent = Percent;
        else if (mapTime >= 32) ShownPercent = Percent >= 32 ? Percent * (mapTime - 32) / 32 : Math.Min(Percent, ShownPercent + 1);
    }
}
