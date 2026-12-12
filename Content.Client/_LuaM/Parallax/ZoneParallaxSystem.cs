using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Client._Crescent.SpaceBiomes;
using Content.Client.Parallax.Managers;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared._LuaM.Nebula;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Parallax;

public sealed partial class ZoneParallaxSystem : EntitySystem
{
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IParallaxManager _parallax = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const float BiomeFadeTime = 6f;
    private const float NebulaFadeSpeed = 0.3f;
    private const float NebulaApproach = 300f;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(0.25);

    private readonly List<Entry> _biomes = new();
    private readonly List<Entry> _nebulae = new();
    private readonly List<(string Id, float Alpha)> _blend = new();

    private string? _biomeTarget;
    private string? _nebulaTarget;
    private float _nebulaGoal;
    private EntityUid? _map;
    private TimeSpan _nextCheck;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SpaceBiomeSwapMessage>(OnBiomeSwap);
    }

    private void OnBiomeSwap(ref SpaceBiomeSwapMessage ev)
    {
        _map = _player.LocalEntity is { } local ? Transform(local).MapUid : null;
        _biomeTarget = _proto.TryIndex(ev.Id, out var biome) && !string.IsNullOrEmpty(biome.Parallax) ? biome.Parallax : null;

        if (_biomeTarget == null)
        {
            _biomes.Clear();
            _nebulae.Clear();
            _nebulaTarget = null;
            return;
        }

        Track(_biomes, _biomeTarget);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        if (_biomeTarget == null)
            return;

        var now = _timing.RealTime;
        if (now >= _nextCheck)
        {
            _nextCheck = now + CheckInterval;
            FindNebula();
            if (_nebulaTarget != null)
                Track(_nebulae, _nebulaTarget);
        }

        Step(_biomes, _biomeTarget, 1f, frameTime / BiomeFadeTime);
        Step(_nebulae, _nebulaTarget, _nebulaGoal, frameTime * NebulaFadeSpeed);
    }

    public bool TryGetBlend(EntityUid mapUid, out List<(string Id, float Alpha)> blend, out bool underlay)
    {
        blend = _blend;
        underlay = false;
        _blend.Clear();

        if (_biomeTarget == null || mapUid != _map || _biomes.Count == 0)
            return false;

        underlay = _biomes.Count == 1 && _biomes[0].Weight < 0.999f;
        for (var i = 0; i < _biomes.Count; i++)
        {
            var alpha = i == 0 && _biomes.Count > 1 ? 1f : _biomes[i].Weight;
            if (alpha > 0.001f)
                _blend.Add((_biomes[i].Id, alpha));
        }

        foreach (var entry in _nebulae)
        {
            if (entry.Weight > 0.001f)
                _blend.Add((entry.Id, entry.Weight));
        }

        // The bottom layer of every zone is opaque: whatever lies under a fully visible zone is never seen.
        var top = _blend.FindLastIndex(e => e.Alpha >= 0.999f);
        if (top > 0)
            _blend.RemoveRange(0, top);

        underlay &= top < 0;

        return true;
    }

    private void Track(List<Entry> list, string id)
    {
        var index = list.FindIndex(e => e.Id == id);
        if (index == list.Count - 1 && index >= 0)
            return;

        var entry = index >= 0 ? list[index] : new Entry(id);
        if (index >= 0)
            list.RemoveAt(index);

        list.Add(entry);
        if (!_parallax.IsLoaded(id))
            _ = _parallax.LoadParallaxByName(id);
    }

    private void Step(List<Entry> list, string? target, float goal, float rate)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var entry = list[i];
            if (entry.Id == target)
            {
                if (_parallax.IsLoaded(entry.Id))
                {
                    entry.Weight = entry.Weight < goal
                        ? MathF.Min(goal, entry.Weight + rate)
                        : MathF.Max(goal, entry.Weight - rate);
                }

                continue;
            }

            entry.Weight -= rate;
            if (entry.Weight <= 0f)
                list.RemoveAt(i);
        }
    }

    private void FindNebula()
    {
        _nebulaTarget = null;
        _nebulaGoal = 0f;

        var eye = _eye.CurrentEye.Position;
        if (eye.MapId == MapId.Nullspace)
            return;

        var query = EntityQueryEnumerator<AmbientSpaceFieldComponent, TransformComponent>();
        while (query.MoveNext(out _, out var field, out var xform))
        {
            if (xform.MapID != eye.MapId || field.Seed == 0)
                continue;

            var radius = MathF.Max(field.Radius, 1f);
            var delta = eye.Position - _transform.GetWorldPosition(xform);
            var reach = radius + NebulaApproach;
            if (delta.LengthSquared() > reach * reach)
                continue;

            var weight = Presence(field, radius, delta);
            if (weight <= _nebulaGoal || !TryGetNebulaParallax(field, out var id))
                continue;

            _nebulaTarget = id;
            _nebulaGoal = weight;
        }
    }

    private static float Presence(AmbientSpaceFieldComponent field, float radius, Vector2 delta)
    {
        if (field.Form > 0)
        {
            var form = NebulaForm.Get(field.Seed, radius, field.Shape);
            var approach = Math.Clamp(1f - form.BodyDistance(delta) / NebulaApproach, 0f, 1f);
            return MathF.Max(form.Presence(delta), approach * approach * 0.5f);
        }

        var t = Math.Clamp((radius + NebulaApproach * 0.5f - delta.Length()) / (radius * 0.6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private bool TryGetNebulaParallax(AmbientSpaceFieldComponent field, [NotNullWhen(true)] out string? id)
    {
        id = null;
        if (!_proto.TryIndex(field.Effect, out var effect) || effect.Parallaxes.Count == 0)
            return false;

        id = effect.Parallaxes[AmbientSpacePalette.ColorIndexFromSeed(field.Seed) % effect.Parallaxes.Count];
        return true;
    }

    private sealed class Entry(string id)
    {
        public readonly string Id = id;
        public float Weight;
    }
}
