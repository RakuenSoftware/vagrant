// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine;
using Wol.Games.Vagrant.Ending;
using Wol.Games.Vagrant.Runtime;
using Wol.Games.Vagrant.Scenes.Field;

namespace Wol.Games.Vagrant.Scenes.Ending;

/// <summary>
/// Godot presenter for ENDING/ENDING.PRG: drives <see cref="EndingPlayer"/> at 60 Hz onto <see cref="RetailScreen"/>,
/// plays ENDING/ENDING.XA music, then shows CONGRATULATIONS (<see cref="ResultsScreen"/>) and returns to the title.
/// </summary>
public partial class Ending : RetailScreen
{
    public const string Scene = "res://scenes/ending/ending.tscn";

    private EndingPlayer _player = null!;
    private double _time;
    private bool _start;
    private AudioStreamPlayer _music = null!;
    public bool MusicPlaying => IsInstanceValid(_music) && _music.Playing;

    /// <summary>Whether the ending is over: the credits and the closing screen (the title follows).</summary>
    public bool Finished { get; private set; }

    /// <summary>Frames the ending has run.</summary>
    public int Frames => _player?.Frames ?? 0;

    /// <summary>Keeps the ending in place when it finishes (a test that holds the scene sets it).</summary>
    public bool KeepScene;

    /// <summary>The game's score by the closing screen's tables (the field's record; none when the ending runs alone), and the map's percentage.</summary>
    public Func<ResultsScreen, long>? Score;
    public int MapPercent, Titles;
    /// <summary>The field's earned clear record, prepared for the title's save screens.</summary>
    public Func<Godot.Collections.Dictionary?>? ClearSave;
    /// <summary>Plays one of the closing screen's resident sounds.</summary>
    public Action<int>? Sound;

    /// <summary>The closing CONGRATULATIONS screen, once the credits are over.</summary>
    public ResultsScreen? Results { get; private set; }
    private double _resultsTime;
    private bool _pressed;

    public override void _Ready()
    {
        var content = GetNode<RetailContent>("/root/RetailContent");
        SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, ShowBehindParent = true });
        _player = new EndingPlayer(Canvas, GD.PushWarning);
        _player.Load(content.Disc("ENDING/ENDING.PRG"), content.Disc("SLUS_010.40"), n => content.Disc($"ENDING/ILLUST{n:d2}.BIN"));
        _music = new AudioStreamPlayer { Stream = content.EndingMusic() };
        AddChild(_music);
        _music.Play();
    }

    public override void _Process(double delta)
    {
        if (Finished) return;
        if (Results != null) { Close(delta); return; }
        _start |= Input.IsActionJustPressed("ps_start");
        _time += delta;
        while (_time >= EndingPlayer.FrameTime && !Finished)
        {
            _time -= EndingPlayer.FrameTime;
            bool done = _player.Step(_start);
            EndFrame();
            _start = false;
            if (done) Conclude();
        }
    }

    public override void _ExitTree()
    {
        if (_music != null) { _music.Stop(); _music.Stream = null; }
    }

    private void Conclude()
    {
        _music.Stop();
        var content = GetNode<RetailContent>("/root/RetailContent");
        Results = new ResultsScreen { Name = "Results", Sound = Sound };
        AddChild(Results);
        Results.Configure(content.Disc("SMALL/END.DIS"), content.Data("ending")["results"].AsGodotDictionary(), null, null);
        long score = Score?.Invoke(Results) ?? 0;
        int rank = Results.Rank(score, Titles);
        Results.OpenEnding(content.Disc($"SMALL/ENDSCR{rank:d2}.DIS"), (int)score, MapPercent, Titles);
        _resultsTime = 0;
    }

    private void Close(double delta)
    {
        foreach (var action in InputMap.GetActions())
            if (action.ToString().StartsWith("ps_", StringComparison.Ordinal) && Input.IsActionJustPressed(action)) _pressed = true;
        _resultsTime += delta;
        while (_resultsTime >= EndingPlayer.FrameTime * 2 && !Finished)
        {
            _resultsTime -= EndingPlayer.FrameTime * 2;
            bool pressed = _pressed;
            _pressed = false;
            if (Results!.Step(pressed)) continue;
            FieldView.PendingClearSave = ClearSave?.Invoke();
            Finished = true;
            if (!KeepScene) _ = GetNode<SceneManager>("/root/SceneManager").ChangeScene(Wol.Games.Vagrant.Scenes.Startup.Startup.TitleScene);
        }
    }
}
