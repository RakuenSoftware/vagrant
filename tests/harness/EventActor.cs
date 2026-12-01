// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Engine.PS1;
using Wol.Engine.World;
using Wol.Games.Vagrant.Field;

namespace Wol.Games.Vagrant.Scenes.Field;

/// <summary>
/// Thin Godot <see cref="Node3D"/>/<see cref="Skeleton3D"/>/<see cref="AnimationPlayer"/> bridge over the portable
/// <see cref="FieldActor"/>, translating Godot <see cref="Vector3"/>/<see cref="Transform3D"/>/<see cref="Basis"/>
/// for <see cref="FieldView"/> and Godot-hosted contract tests.
/// </summary>
public sealed class EventActor : FieldActor
{
    public static readonly Transform3D RetailSpace = new(new Basis(Vector3.Right, Mathf.Pi).Scaled(Vector3.One / Installation.MapConversion.UnitsPerMetre), Vector3.Zero);
    public static readonly Transform3D ModelSpace = new(new Basis(Vector3.Right, Mathf.Pi).Scaled(Vector3.One * Installation.CharacterConversion.ModelScale / Installation.MapConversion.UnitsPerMetre), Vector3.Zero);

    public readonly Node3D Node;
    public readonly Skeleton3D? Skeleton;
    public readonly AnimationPlayer? Player;
    private readonly Transform3D _skeletonSpace;
    private bool _standaloneAttached;
    private readonly Wol.Engine.Models.RigNearProjector _standaloneNearProjector = new();

    private FieldScene? _scene;
    public FieldScene? Scene
    {
        get => _scene;
        init
        {
            _scene = value;
            if (value != null && Presentation == null)
                Presentation = new GodotPortableFieldPresentation(value);
        }
    }

    public EventActor? Parent { get => ParentActor as EventActor; set => ParentActor = value; }
    public new Vector3 Light { get => ToGodot(base.Light); set => base.Light = ToNumeric(value); }
    public new Vector3 GlowTint { get => ToGodot(base.GlowTint); set => base.GlowTint = ToNumeric(value); }
    public Vector3? LookPoint { get => LookPointValue is { } p ? ToGodot(p) : null; set => LookPointValue = value is { } v ? ToNumeric(v) : null; }
    public EventActor? LookTarget { get => LookTargetActor as EventActor; set => LookTargetActor = value; }
    public Wol.Engine.Models.BoneYawModifier? Head;

    public Action<EventActor, string>? LoadSet
    {
        set => LoadAnimationSet = value == null ? null : (actor, set) => value((EventActor)actor, set);
    }

    public Vector3 Position { get => ToGodot(MapPosition); set => MapPosition = ToNumeric(value); }
    public Vector3 Angles { get => ToGodot(MapAngles); set => MapAngles = ToNumeric(value); }
    public Vector3 Scale => ToGodot(MapScale);

    public EventActor(string id, int character, Node3D node) : base(id, character)
    {
        Node = node;
        Skeleton = node.FindChildren("*", "Skeleton3D", true, false) is { Count: > 0 } skeletons ? (Skeleton3D)skeletons[0] : null;
        _skeletonSpace = Skeleton?.Transform ?? Transform3D.Identity;
        Player = node.FindChildren("*", "AnimationPlayer", true, false) is { Count: > 0 } players ? (AnimationPlayer)players[0] : null;
    }

    public static (Vector2 Screen, Vector3 Drawn) GteProjection(Vector3 local, float projection, float least, float nearest)
    {
        var (screen, drawn) = Ps1GteProjection.Project(new(local.X, local.Y, local.Z), projection, least, nearest);
        return (new Vector2(screen.X, screen.Y), new Vector3(drawn.X, drawn.Y, drawn.Z));
    }

    public static bool GpuDrops(Vector2 a, Vector2 b, Vector2 c) =>
        Ps1GteProjection.GpuDrops(new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y));

    public void ProjectAsRetail(Camera3D camera, float projection, float far)
    {
        if (Presentation != null && Presentation.HasActor(Id)) { ProjectAsRetail(projection, far); return; }
        if (Skeleton == null) return;
        _standaloneNearProjector.Update(Node, camera, projection, far, Installation.MapConversion.UnitsPerMetre, Ps1GteProjection.Project, Ps1GteProjection.GpuDrops);
    }

    public float FacingToward(Vector3 point) => base.FacingToward(ToNumeric(point));
    public void Walk(Vector3 target, float heading, int speed, int turnSpeed) => base.Walk(ToNumeric(target), heading, speed, turnSpeed);
    public void Glide(Vector3 target, int speed) => base.Glide(ToNumeric(target), speed);
    public void Rotate(Vector3 angles, bool relative, int speed) => base.Rotate(ToNumeric(angles), relative, speed);
    public void ScaleTo(Vector3 scale, int frames) => base.ScaleTo(ToNumeric(scale), frames);

    public void StepLook()
    {
        if (Head == null) return;
        var point = LookTarget?.Position ?? LookPoint;
        Head.Yaw = ActorHeadLook.StepYaw(
            Head.Yaw, HeldYaw, Player?.CurrentAnimation ?? "",
            ToNumeric(Position), Facing,
            point is { } p ? ToNumeric(p) : null, LookSpeed);
    }

    public override void Apply()
    {
        if (Presentation != null && Presentation.HasActor(Id)) { base.Apply(); return; }
        Node.Visible = Visible;
        float unit = Mathf.Tau / 4096f;
        var localBasis = new Basis(Vector3.Up, (Facing + SwayCount / 2) * unit) * new Basis(Vector3.Back, Angles.Z * unit) * new Basis(Vector3.Up, Angles.Y * unit) * new Basis(Vector3.Right, Angles.X * unit);
        var local = new Transform3D(localBasis * Basis.FromScale(Scale), Position);
        if (Parent?.Skeleton is { } skeleton && Parent.SkeletonBone(ParentBone) is >= 0 and var held)
        {
            if (Player?.AssignedAnimation == "rest" && Skeleton is { } own)
            {
                Player.Stop(true);
                own.ResetBonePose(0);
                if (own.GetBoneCount() > 1) own.ResetBonePose(1);
            }
            var bone = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(held);
            if (Skeleton is { } drawing) drawing.GlobalTransform = bone * local;
            _standaloneAttached = true;
            return;
        }
        if (_standaloneAttached && Skeleton is { } detached)
        {
            detached.Transform = _skeletonSpace;
            if (Player?.AssignedAnimation == "rest") { Player.Play("rest"); Player.Advance(0); }
            _standaloneAttached = false;
        }
        Node.Transform = RetailSpace * local * RetailSpace.AffineInverse();
    }

    public int SkeletonBone(int bone) => Skeleton == null || bone < 0 ? -1 : Skeleton.FindBone($"b{bone}");

    public new Vector3 BonePosition(int bone) => ToGodot(base.BonePosition(bone));
    public Vector3 BonePoint(int bone, Vector3 local) => ToGodot(base.BonePoint(bone, ToNumeric(local)));
    public new Basis BoneBasis(int bone)
    {
        var m = base.BoneBasis(bone);
        return new Basis(new Vector3(m.M11, m.M12, m.M13), new Vector3(m.M21, m.M22, m.M23), new Vector3(m.M31, m.M32, m.M33));
    }

    public Node3D BoneAnchor(int bone)
    {
        if ((bone & 0xF0) == 0x40 && Skeleton?.GetNodeOrNull<Node3D>("Weapon") is { } mount && mount.GetChildCount() > 0 && mount.GetChild(0) is Node3D weapon) return weapon;
        int index = SkeletonBone(bone);
        if (index < 0 || Skeleton == null) return Node;
        string name = $"Anchor_b{bone}";
        if (Skeleton.GetNodeOrNull<BoneAttachment3D>(name) is { } kept) return kept;
        var attachment = new BoneAttachment3D { Name = name, BoneName = Skeleton.GetBoneName(index) };
        Skeleton.AddChild(attachment);
        return attachment;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static System.Numerics.Vector3 ToNumeric(Vector3 v) => new(v.X, v.Y, v.Z);
}
