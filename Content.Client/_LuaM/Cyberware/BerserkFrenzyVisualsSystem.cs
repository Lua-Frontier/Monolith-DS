// LuaM-start
using System.Numerics;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Mobs.Systems;
using Content.Shared.Stealth.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Timing;
// LuaM-end
using Content.Client.Graphics;
using Content.Shared._LuaM.Cyberware;
using Content.Shared.Mobs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Cyberware;

/// <summary>
/// Local visuals of the player's own berserk heart: the blood screen effect while it runs,
/// and gradual loss of recognition leading to ash silhouettes. Nobody else sees any of it.
/// </summary>
public sealed partial class BerserkFrenzyVisualsSystem : EntitySystem
{
    private static readonly ProtoId<ShaderPrototype> ShadowShader = "BerserkShadow";

    [Dependency] private IOverlayManager _overlayMan = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    private BerserkBloodOverlay _overlay = default!;
    private ShaderInstance _shadow = default!;

    // LuaM-start
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MobStateSystem _mobs = default!;

    private static readonly SoundPathSpecifier Beat = new("/Audio/_LuaM/Berserk/pulse.ogg");
    private static readonly SoundPathSpecifier Hum = new("/Audio/_LuaM/Berserk/drone.ogg");
    private static readonly SoundPathSpecifier Crackle = new("/Audio/_LuaM/Berserk/crackle.ogg");
    private static readonly SoundPathSpecifier Ring = new("/Audio/_LuaM/Berserk/ring.ogg");
    private readonly HashSet<EntityUid> _pending = new();
    private readonly Dictionary<EntityUid, (Vector2 Position, TimeSpan Time)> _positions = new();
    // Separate uniforms for moving sprites because Clyde batches the draws.
    private const int MaxTrails = 32;
    private readonly List<ShaderInstance> _moving = new();
    private int _trailCount;
    private EntityUid? _viewer;
    private EntityUid? _hum;
    private bool _active;
    private bool _frenzy;
    private bool _reduced;
    private float _strength;
    private float _loss;
    private float _damage;
    private float _impact;
    private float _phase;
    private float _fault;
    private float _nextFault;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new();
        _shadow = _proto.Index(ShadowShader).InstanceUnique();
        _shadow.SetParameter("trail", Vector2.Zero);
        SubscribeLocalEvent<MobStateComponent, BeforePostShaderRenderEvent>(OnRender);
    }

    public override void Shutdown()
    {
        Reset();
        _overlay.Dispose();
        foreach (var shader in _moving)
            shader.Dispose();
        _shadow.Dispose();
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        _trailCount = 0;
        var local = _player.LocalEntity;
        if (_viewer != null && _viewer != local)
            Reset();

        if (local is not { } uid)
            return;

        var active = TryComp<BerserkHeartComponent>(uid, out var heart) && heart.Active;
        if (!active && _viewer == null)
            return;

        _reduced = _config.GetCVar(CCVars.ReducedMotion);
        _impact = Math.Max(0f, _impact - frameTime * 2.8f);
        _fault = Math.Max(0f, _fault - frameTime * 7f);
        var stun = 0f;
        if (active)
        {
            var progress = heart!.Progress(_timing.CurTime);
            var damage = TryComp<DamageableComponent>(uid, out var hp) ? (float) hp.TotalDamage : 0f;
            if (!_active)
            {
                if (_viewer == null)
                {
                    _viewer = uid;
                    _overlayMan.AddOverlay(_overlay);
                    EntityManager.ComponentAdded += OnComponentAdded;
                    EntityManager.ComponentRemoved += OnComponentRemoved;
                    SetShadows(true);
                }
                _hum = _audio.PlayGlobal(Hum, Filter.Local(), false,
                    AudioParams.Default.WithLoop(true).WithVolume(-24f))?.Entity;
                _phase = 1f;
                _nextFault = 4.5f;
                _damage = damage;
            }

            // Ignore the heart's own small periodic damage.
            if (damage - _damage > 5f)
                _impact = Math.Min(1f, (damage - _damage) / 30f);
            _damage = damage;
            _strength = 0.26f + 0.74f * progress;
            _loss = progress;
            if (heart.Frenzy)
            {
                // Short radial impulse anchored to the server transition, including late arrivals.
                var age = (float) (_timing.CurTime - heart.ActivatedAt - heart.FrenzyAfter).TotalSeconds;
                stun = Math.Clamp(1f - age / 0.55f, 0f, 1f);
                stun *= stun;
            }
            var transition = heart.Frenzy && !_frenzy;
            _frenzy = heart.Frenzy;
            var bpm = _frenzy ? 180f : progress < 0.4f
                ? 110f + progress * 100f
                : 150f + (progress - 0.4f) * 38f;
            _phase += frameTime * bpm / 60f;
            if (transition || _phase >= 1f)
            {
                _phase = transition ? 0f : _phase % 1f;
                Play(Beat, transition ? -5f : -16f + progress * 5f);
            }

            _nextFault -= frameTime;
            if (transition || _nextFault <= 0f)
            {
                _fault = transition ? 1f : progress * 0.7f;
                _nextFault = 8.3f - progress * 3.2f;
                Play(Crackle, transition ? -16f : -23f);
            }
        }
        else
        {
            if (_active)
            {
                _hum = _audio.Stop(_hum);
                Play(Ring, -21f);
                if (_mobs.IsCritical(uid))
                    _impact = 1f;
            }

            _strength = Math.Max(0f, _strength - frameTime * 0.48f);
            _loss = Math.Max(0f, _loss - frameTime * 0.85f);
            _frenzy = false;
            if (_strength <= 0f)
            {
                Reset();
                return;
            }
        }

        // ComponentAdded runs before initialization. Wait for both components and the sprite state.
        if (_pending.Count != 0)
        {
            foreach (var target in _pending)
            {
                if (HasComp<MobStateComponent>(target) && TryComp<SpriteComponent>(target, out var sprite))
                    Attach(target, sprite);
            }
            _pending.Clear();
        }

        _active = active;
        var pulse = active ? MathF.Exp(-_phase * 10f) + 0.45f * MathF.Exp(-MathF.Abs(_phase - 0.32f) * 15f) : 0f;
        _overlay.UpdateEffect(_strength, _loss, pulse + _impact, _fault, stun, _reduced);
        _shadow.SetParameter("loss", _loss);
        _shadow.SetParameter("detail", _reduced ? 0f : 1f);
    }

    private void Play(SoundSpecifier sound, float volume)
    {
        _audio.PlayGlobal(sound, Filter.Local(), false, AudioParams.Default.WithVolume(volume - (_reduced ? 5f : 0f)));
    }

    private void Reset()
    {
        if (_viewer == null)
            return;
        _hum = _audio.Stop(_hum);
        _overlayMan.RemoveOverlay(_overlay);
        EntityManager.ComponentAdded -= OnComponentAdded;
        EntityManager.ComponentRemoved -= OnComponentRemoved;
        _pending.Clear();
        SetShadows(false);
        _positions.Clear();
        _viewer = null;
        _active = _frenzy = false;
        _strength = _loss = _impact = _fault = 0f;
    }

    // Directed lifecycle events are exclusive per component. SpriteTreeSystem and water already use them.
    private void OnComponentAdded(AddedComponentEventArgs args)
    {
        if (args.BaseArgs.Component is MobStateComponent or SpriteComponent)
            _pending.Add(args.BaseArgs.Owner);
    }

    private void OnComponentRemoved(RemovedComponentEventArgs args)
    {
        if (args.BaseArgs.Component is not (MobStateComponent or SpriteComponent))
            return;

        var uid = args.BaseArgs.Owner;
        _pending.Remove(uid);
        _positions.Remove(uid);
        if (args.BaseArgs.Component is MobStateComponent && !Terminating(uid) && TryComp<SpriteComponent>(uid, out var sprite))
            _sprite.RemovePostShader((uid, sprite), ContentPostShaderIds.BerserkShadow);
    }

    private void SetShadows(bool enabled)
    {
        var query = AllEntityQuery<MobStateComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out _, out var sprite))
        {
            if (enabled)
                Attach(uid, sprite);
            else
                _sprite.RemovePostShader((uid, sprite), ContentPostShaderIds.BerserkShadow);
        }
    }

    private void Attach(EntityUid uid, SpriteComponent sprite)
    {
        if (uid == _viewer || _sprite.TryGetPostShader(sprite, ContentPostShaderIds.BerserkShadow, out _))
            return;

        _sprite.SetPostShader((uid, sprite), new SpriteComponent.PostShaderArgs(ContentPostShaderIds.BerserkShadow, _shadow)
        {
            Before = ShadowBefore,
            RaiseShaderEvent = true,
        });
    }

    // Only rendered sprites contribute. Reuse their current alpha, never draw a second world sprite.
    private void OnRender(Entity<MobStateComponent> ent, ref BeforePostShaderRenderEvent args)
    {
        if (args.Id != ContentPostShaderIds.BerserkShadow ||
            !_sprite.TryGetPostShader(args.Sprite, args.Id, out var entry))
            return;

        entry.Shader = _shadow;
        if (_trailCount >= MaxTrails)
            return;

        var trail = Vector2.Zero;
        if (!_reduced && _loss > 0.48f && args.Sprite.Color.A >= 0.99f &&
            !(TryComp<StealthComponent>(ent, out var stealth) && stealth.Enabled))
        {
            var now = _timing.RealTime;
            var pos = Transform(ent).LocalPosition;
            if (_positions.TryGetValue(ent, out var last) && (now - last.Time).TotalSeconds < 0.15)
            {
                var delta = pos - last.Position;
                if (delta.LengthSquared() < 1f)
                {
                    var viewport = args.Viewport;
                    var parent = Transform(ent).ParentUid;
                    if (parent.IsValid())
                        delta = _transform.GetWorldRotation(parent).RotateVec(delta);
                    var offset = viewport.WorldToLocal(delta) - viewport.WorldToLocal(Vector2.Zero);
                    offset.Y = -offset.Y;
                    trail = Vector2.Clamp(offset, new Vector2(-4f), new Vector2(4f));
                    pos = Vector2.Lerp(last.Position, pos, Math.Clamp((float) (now - last.Time).TotalSeconds * 14f, 0f, 1f));
                }
            }
            _positions[ent] = (pos, now);
        }

        if (trail.LengthSquared() < 0.25f)
            return;

        if (_moving.Count == _trailCount)
            _moving.Add(_proto.Index(ShadowShader).InstanceUnique());
        var shader = _moving[_trailCount++];
        shader.SetParameter("loss", _loss);
        shader.SetParameter("detail", 1f);
        shader.SetParameter("trail", trail);
        entry.Shader = shader;
    }
    // LuaM-end

    private static readonly string[] ShadowBefore =
    {
        ContentPostShaderIds.Stealth,
        ContentPostShaderIds.InteractionOutline,
        ContentPostShaderIds.TargetOutline,
        ContentPostShaderIds.DragDropOutline,
    };
}
