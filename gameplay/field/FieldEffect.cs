// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Wol.Games.Vagrant.Runtime;

namespace Wol.Games.Vagrant.Field;

/// <summary>
/// 100% Godot-free visual effect runner driving <see cref="EffectController"/> over
/// <see cref="IPortableFieldPresentation"/> and <see cref="IEffectActor"/>.
/// </summary>
public sealed class FieldEffect : IDisposable
{
    public const float VisibleLines = 224f;
    public const uint DefaultEffectLayer = 1u << 19;

    private static int _effectCount;

    private readonly Random _random = new();
    private readonly RasterImage? _atlas;
    private readonly List<RasterImage?> _pageImages = new();
    private readonly List<string?> _pageTextureIds = new();
    private readonly List<EffectTriangle> _triangles = new();
    private readonly string _key = "effect" + System.Threading.Interlocked.Increment(ref _effectCount);

    private EffectController? _controller;
    private readonly EffectDefinition _definition;
    private readonly EffectEntity _source;
    private readonly List<EffectEntity> _targets;
    private readonly int _entry;
    private string? _atlasId;
    private bool _texturesRegistered;

    public IPortableFieldPresentation? Presentation;
    public required FieldContent Content { get; init; }
    public Func<int, IEffectActor?>? Slot { get; init; }
    public Func<IEnumerable<IEffectActor>>? Bystanders { get; init; }
    public Func<(Vector3 Eye, Vector3 Target, float Projection)>? Camera { get; init; }

    public bool Armed { get; }
    public bool Disposed { get; private set; }
    public bool Finished => _controller?.Finished ?? false;
    public bool Idle => _controller?.Idle ?? Armed;
    public int Ticks => _controller?.Ticks ?? 0;
    public int MostQuads { get; private set; }
    public float MostShake => _controller?.MostShake ?? 0f;
    public bool SequenceStarted => _controller?.SequenceStarted ?? false;
    public bool Struck => _controller?.Struck ?? false;

    public int Mode { get => _controller?.Mode ?? _mode; set { _mode = value; if (_controller != null) _controller.Mode = value; } }
    private int _mode;
    public float NearLimit { get => _controller?.NearLimit ?? _nearLimit; set { _nearLimit = value; if (_controller != null) _controller.NearLimit = value; } }
    private float _nearLimit;
    public float Projection { get => _controller?.Projection ?? _projection; set { _projection = value; if (_controller != null) _controller.Projection = value; } }
    private float _projection;

    public (Vector3 Eye, Vector3 Target, float Projection)? View => _controller?.View;
    public Vector4 Shake => _controller?.Shake ?? Vector4.Zero;

    public Action? Released;
    public Action<IEffectActor?, int, Vector3, int>? ColourShift;
    public Action<byte[]>? Rumble;
    public Action<string, Vector3?>? Sound;
    public Action<int>? Sequence;
    public Action? SequenceEnded;
    public Action<int, Vector3, int>? SkyShift;
    public Action<IEffectActor?, int, int, bool>? Trail;
    public Action<Vector3>? RevealTrap;
    public Action<IEffectActor?, int>? WeaponGlow;
    public Action<int>? HoldPlatforms;
    public Action<IEffectActor?, int>? ActorSound;

    public FieldEffect(
        JsonObject data,
        RasterImage? atlas,
        EffectEntity source,
        List<EffectEntity> targets,
        int entry = 0,
        Func<string, RasterImage?>? texture = null,
        bool armed = false)
    {
        Armed = armed;
        _entry = entry;
        _atlas = atlas;
        _source = source;
        _targets = targets;
        _definition = EffectDefinition.FromJson(data, texture == null ? null : (_, asset) => _pageImages.Add(texture(asset)));
    }

    private float NextGaussian()
    {
        double u1 = Math.Max(1e-7, 1.0 - _random.NextDouble());
        double u2 = 1.0 - _random.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2));
    }

    private EffectController EnsureController()
    {
        if (_controller != null) return _controller;
        _controller = new EffectController(
            _definition, _source, _targets, _entry, Armed,
            tex =>
            {
                var img = tex > 0 && tex - 1 < _pageImages.Count ? _pageImages[tex - 1] : null;
                return img != null ? new Vector2(img.Width, img.Height) : Vector2.One;
            },
            (min, max) => min >= max ? min : _random.Next(min, max + 1),
            () => _random.NextSingle(),
            NextGaussian)
        {
            Content = Content,
            Mode = _mode,
            NearLimit = _nearLimit,
            Projection = _projection,
            Slot = Slot,
            Bystanders = Bystanders,
            Camera = Camera,
            Released = () => Released?.Invoke(),
            ColourShift = (a, op, ch, fade) => ColourShift?.Invoke(a, op, ch, fade),
            Rumble = env => Rumble?.Invoke(env),
            Sound = (name, pos) => Sound?.Invoke(name, pos),
            Sequence = id => Sequence?.Invoke(id),
            SkyShift = (op, ch, fade) => SkyShift?.Invoke(op, ch, fade),
            Trail = (a, bone, style, on) => Trail?.Invoke(a, bone, style, on),
            RevealTrap = pos => RevealTrap?.Invoke(pos),
            WeaponGlow = (a, grey) => WeaponGlow?.Invoke(a, grey),
            HoldPlatforms = frames => HoldPlatforms?.Invoke(frames),
            ActorSound = (a, id) => ActorSound?.Invoke(a, id),
        };
        return _controller;
    }

    public void StartPart(int part) => EnsureController().StartPart(part);

    public void Clear()
    {
        EnsureController().Clear();
        Presentation?.DrawTriangles(_key, ReadOnlySpan<PortableTriangle>.Empty, DefaultEffectLayer);
    }

    public void Tick()
    {
        if (Disposed) return;
        var ctrl = EnsureController();
        if (!_texturesRegistered && Presentation != null)
        {
            _texturesRegistered = true;
            if (_atlas != null) { _atlasId = $"{_key}_atlas"; Presentation.RegisterTexture(_atlasId, _atlas); }
            for (int i = 0; i < _pageImages.Count; i++)
            {
                if (_pageImages[i] is { } img) { string id = $"{_key}_p{i}"; Presentation.RegisterTexture(id, img); _pageTextureIds.Add(id); }
                else _pageTextureIds.Add(null);
            }
        }
        int most = MostQuads;
        ctrl.PresentTo(
            Presentation, _key, _atlasId, _pageTextureIds,
            _atlas is { } atlas ? (u, v) =>
            {
                int px = Math.Clamp((int)(u * atlas.Width), 0, atlas.Width - 1);
                int py = Math.Clamp((int)(v * atlas.Height), 0, atlas.Height - 1);
                int offset = (py * atlas.Width + px) * 4;
                return offset + 2 < atlas.Pixels.Length
                    ? new Vector3(atlas.Pixels[offset] / 255f, atlas.Pixels[offset + 1] / 255f, atlas.Pixels[offset + 2] / 255f)
                    : Vector3.One;
            } : null,
            VisibleLines, DefaultEffectLayer, _triangles, ref most);
        MostQuads = most;
    }

    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        Presentation?.RemoveTriangles(_key);
        if (SequenceStarted) SequenceEnded?.Invoke();
    }
}
