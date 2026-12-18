using Content.Client.IconSmoothing;
using Content.Shared._LuaM.Shuttles.WallStyle;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;

namespace Content.Client._LuaM.Shuttles;

/// <summary>
/// Swaps the sprites of walls, windows and blast doors on grids with a <see cref="WallStyleComponent"/>.
/// </summary>
public sealed partial class WallStyleSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private IconSmoothSystem _iconSmooth = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    private EntityQuery<WallStyleComponent> _styleQuery;

    /// <summary>
    /// <see cref="WallStylePrototype.Walls"/> with full paths and loaded sprites, filled when a style is first seen.
    /// </summary>
    private readonly Dictionary<ProtoId<WallStylePrototype>, Dictionary<ResPath, RSIResource>> _walls = new();

    public override void Initialize()
    {
        base.Initialize();

        _styleQuery = GetEntityQuery<WallStyleComponent>();

        SubscribeLocalEvent<WallStyleComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<WallStyleComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<WallStylePrototype>())
            _walls.Clear();
    }

    private void OnState(Entity<WallStyleComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateGrid(ent);
    }

    private void OnShutdown(Entity<WallStyleComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent))
            UpdateGrid(ent);
    }

    private void UpdateGrid(EntityUid grid)
    {
        // LuaM-start: a painted structure has its own style override.
        if (HasComp<IconSmoothComponent>(grid))
        {
            _iconSmooth.QueueUpdate(grid);
            return;
        }
        // LuaM-end

        var smoothQuery = GetEntityQuery<IconSmoothComponent>();
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (smoothQuery.TryGetComponent(child, out var smooth) && smooth.Running)
                _iconSmooth.QueueUpdate(child);
        }
    }

    /// <summary>
    /// Called whenever the sprite of a smoothed entity is recalculated, right before its states are set.
    /// </summary>
    public void UpdateWall(Entity<SpriteComponent> wall, IconSmoothComponent smooth, EntityUid? grid)
    {
        // LuaM-start
        if (!_styleQuery.TryComp(wall.Owner, out var comp))
            _styleQuery.TryComp(grid, out comp);
        // LuaM-end

        // nothing to apply and nothing to take off
        if (comp == null && smooth.UnstyledRsi == null)
            return;

        if ((smooth.UnstyledRsi ?? wall.Comp.BaseRSI?.Path) is not { } original)
            return;

        if (comp != null && GetWalls(comp.Style).TryGetValue(original, out var styled))
        {
            smooth.UnstyledRsi = original;
            _sprite.SetBaseRsi(wall.AsNullable(), styled.RSI);
            return;
        }

        if (smooth.UnstyledRsi == null)
            return;

        smooth.UnstyledRsi = null;
        if (_resourceCache.TryGetResource<RSIResource>(original, out var resource))
            _sprite.SetBaseRsi(wall.AsNullable(), resource.RSI);
    }

    private Dictionary<ResPath, RSIResource> GetWalls(ProtoId<WallStylePrototype> style)
    {
        if (_walls.TryGetValue(style, out var walls))
            return walls;

        walls = new Dictionary<ResPath, RSIResource>();
        _walls[style] = walls;

        if (!_proto.TryIndex(style, out var proto))
            return walls;

        foreach (var (original, styled) in proto.Walls)
        {
            var path = SpriteSpecifierSerializer.TextureRoot / styled;
            if (_resourceCache.TryGetResource<RSIResource>(path, out var resource))
                walls[SpriteSpecifierSerializer.TextureRoot / original] = resource;
            else
                Log.Error($"Unable to load RSI {path} of the wall style {style}");
        }

        return walls;
    }
}
