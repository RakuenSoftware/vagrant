// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.World;
using Wol.Games.Vagrant.Field;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Battle;

/// <summary>
/// Godot-free actor contract required by <see cref="FieldBattleController{TActor}"/>.
/// Implemented by both the transitional Godot <c>EventActor</c> and portable field actors.
/// </summary>
public interface IBattleActor : IEnemyActorBody
{
    string Id { get; }
    bool Visible { get; }
    int Flags { get; }
    bool? WeaponOut { get; set; }
    int Waiting { get; }
    double CurrentAnimationLength { get; }
    Vector3 BonePosition(int bone);
}

/// <summary>
/// Godot-free host boundary for <see cref="FieldBattleController{TActor}"/>.
/// </summary>
public interface IFieldBattleHost<TActor> where TActor : class, IBattleActor
{
    FieldContent Content { get; }
    JsonObject? RoomDocument { get; }
    IPortableFieldPresentation? Presentation { get; }
    int[] Flags { get; }
    HashSet<int> Mastered { get; }
    uint Options { get; }
    bool Controlled { get; }
    bool Carrying { get; }
    int FrameStep { get; set; }
    int ActClock { get; set; }
    int BattleClock { get; set; }
    int Mending { get; set; }
    int MaxChain { get; set; }
    (int Width, int Depth) Tiles { get; }
    bool TrapsCleared { get; }
    float ViewportHeight { get; }
    float VisibleLines { get; }
    int AnnounceFrames { get; }
    Matrix4x4 RetailSpaceMatrix { get; }
    GameplayCamera Gameplay { get; }
    SystemBoxPresenter SystemBox { get; }
    int[] SwingSounds { get; }
    IEnumerable<(string Id, int Kind, int X, int Z, float Bottom, bool Resting)> CrateObjects { get; }
    IEnumerable<(string Id, int X, int Z, float Bottom)> Crates { get; }
    IEnumerable<Vector3> PlatformPoints { get; }
    int PlatformCount { get; }
    (Vector3 Now, Vector3 Bound, int Waited, bool Off)? PlatformState(int index);
    int PlatformUnder(Vector3 pos);
    float? FloorAt(Vector3 pos);
    bool Stairs(Vector3 pos);
    bool Solid(Vector3 pos);
    short Sample(int x, int z);
    long TileAttributes(int x, int z);
    short TileFloor(int x, int z);
    int CeilingAt(int x, int z);
    int TileZone(int x, int z);
    uint ZoneLink(int fromZone, int toZone);
    bool Perceived(int x, int z);
    bool HasAsset(string name);

    void SetWeaponVisible(string actorId, bool weaponVisible, bool shieldVisible);
    void ClearArmedModels(string actorId);
    void SetStatusText(string text, bool visible);
    void SetHudOverlayVisible(bool visible);
    void SetActorsFrozen(bool frozen);
    void DimRoom(bool dim);
    void LightCrate(string? id, float pulse);
    void GlowAshley(float amount);
    void Attacked();
    void CountKill();
    void CountAbilityPoint(bool chain);
    void Acted(int action);
    void Grow(int stat, int by, bool fill);
    void Message(string text, int header = 3, int lines = 3, int frames = 60, bool centred = true);
    void Announce(int kind, string name);
    string RetailMessage(int index);
    void PlayActorSound(TActor actor, string sound);
    FieldEffect? PlayEffect(int id, TActor caster, TActor? target);
    FieldEffect? PlayResident(int id, TActor caster, TActor? target, int bone = -1, int mode = 0);
    void BreakCrate(string id);
    void Materialise(TActor actor, bool appear);
    bool Materialising(TActor actor);
    TActor? CreateCrateActor(string id);
    void OnBattleClear();
}
