using Content.Shared.Explosion;
using Content.Shared.Explosion.Components;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.GameStates;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility; // LuaM

namespace Content.Client.Explosion;

/// <summary>
///     This system is responsible for showing the client-side explosion effects (light source & fire-overlay). The
///     fire overlay code is just a bastardized version of the atmos plasma fire overlay and uses the same texture.
/// </summary>
public sealed partial class ExplosionOverlaySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private IResourceCache _resCache = default!;
    [Dependency] private IOverlayManager _overlayMan = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedMapSystem _mapMan = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;

    // LuaM-start
    private const float LightFadeDuration = 0.16f;
    private const int MaxFadingLights = 32;
    private readonly List<(EntityUid Light, float Energy, float Elapsed)> _fadingLights = new();

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        for (var i = _fadingLights.Count - 1; i >= 0; i--)
        {
            var (uid, energy, elapsed) = _fadingLights[i];
            elapsed += frameTime;
            if (elapsed >= LightFadeDuration || !_lights.TryGetLight(uid, out var light))
            {
                if (!TerminatingOrDeleted(uid))
                    QueueDel(uid);
                _fadingLights.RemoveSwap(i);
                continue;
            }

            var remaining = 1f - elapsed / LightFadeDuration;
            _lights.SetEnergy(uid, energy * remaining * remaining, light);
            _fadingLights[i] = (uid, energy, elapsed);
        }
    }
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ExplosionVisualsComponent, ComponentInit>(OnExplosionInit);
        SubscribeLocalEvent<ExplosionVisualsComponent, ComponentRemove>(OnCompRemove);
        SubscribeLocalEvent<ExplosionVisualsComponent, ComponentHandleState>(OnExplosionHandleState);
        _overlayMan.AddOverlay(new ExplosionOverlay(_appearance));
    }

    private void OnExplosionHandleState(EntityUid uid, ExplosionVisualsComponent component, ref ComponentHandleState args)
    {
        if (args.Current is not ExplosionVisualsState state)
            return;

        component.Epicenter = state.Epicenter;
        component.SpaceTiles = state.SpaceTiles;
        component.Tiles.Clear();

        foreach (var (nent, data) in state.Tiles)
        {
            component.Tiles[GetEntity(nent)] = data;
        }

        component.Intensity = state.Intensity;
        component.ExplosionType = state.ExplosionType;
        component.SpaceMatrix = state.SpaceMatrix;
        component.SpaceTileSize = state.SpaceTileSize;
    }

    private void OnCompRemove(EntityUid uid, ExplosionVisualsComponent component, ComponentRemove args)
    {
        // LuaM-start
        if (!TryComp(uid, out ExplosionVisualsTexturesComponent? textures)
            || TerminatingOrDeleted(textures.LightEntity))
            return;

        if (_fadingLights.Count < MaxFadingLights && _lights.TryGetLight(textures.LightEntity, out var light))
            _fadingLights.Add((textures.LightEntity, light.Energy, 0f));
        else
            QueueDel(textures.LightEntity);
        // LuaM-end
    }

    private void OnExplosionInit(EntityUid uid, ExplosionVisualsComponent component, ComponentInit args)
    {
        EnsureComp<ExplosionVisualsTexturesComponent>(uid);

        if (!_protoMan.TryIndex(component.ExplosionType, out ExplosionPrototype? type) ||
            !TryComp(uid, out ExplosionVisualsTexturesComponent? textures))
        {
            return;
        }

        // Map may have been deleted.
        if (_mapMan.MapExists(component.Epicenter.MapId))
        {
            // spawn in a client-side light source at the epicenter
            var lightEntity = Spawn("ExplosionLight", component.Epicenter);
            var light = _lights.EnsureLight(lightEntity);

            _lights.SetRadius(lightEntity, component.Intensity.Count, light);
            _lights.SetEnergy(lightEntity, component.Intensity.Count, light);
            _lights.SetColor(lightEntity, type.LightColor, light);
            textures.LightEntity = lightEntity;
        }


        textures.FireColor = type.FireColor;
        textures.IntensityPerState = type.IntensityPerState;

        var fireRsi = _resCache.GetResource<RSIResource>(type.TexturePath).RSI;
        foreach (var state in fireRsi)
        {
            textures.FireFrames.Add(state.GetFrames(RsiDirection.South));
            if (textures.FireFrames.Count == type.FireStates)
                break;
        }
    }

    public override void Shutdown()
    {
        base.Shutdown();
        // LuaM-start
        foreach (var (light, _, _) in _fadingLights)
        {
            if (!TerminatingOrDeleted(light))
                QueueDel(light);
        }
        _fadingLights.Clear();
        // LuaM-end
        _overlayMan.RemoveOverlay<ExplosionOverlay>();
    }
}
