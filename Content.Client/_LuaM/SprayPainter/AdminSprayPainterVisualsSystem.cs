using Content.Client.Items.Systems;
using Content.Shared._LuaM.SprayPainter;
using Content.Shared.Hands;
using Robust.Client.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.SprayPainter;

public sealed partial class AdminSprayPainterVisualsSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private ItemSystem _items = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AdminSprayPainterComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<AdminSprayPainterComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<AdminSprayPainterComponent, GetInhandVisualsEvent>(OnInhand, after: new[] { typeof(ItemSystem) });
    }

    private void OnStartup(Entity<AdminSprayPainterComponent> ent, ref ComponentStartup args)
    {
        UpdateColor(ent);
    }

    private void OnState(Entity<AdminSprayPainterComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateColor(ent);
    }

    private void UpdateColor(Entity<AdminSprayPainterComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        var color = ent.Comp.Style is { } style ? AdminSprayPainterComponent.FactionColor(_proto, style.Id) : null;
        _sprites.SetColor((ent.Owner, sprite), color ?? Color.FromHex("#CE98FF"));
        _items.VisualsChanged(ent);
    }

    private void OnInhand(EntityUid ent, AdminSprayPainterComponent component, GetInhandVisualsEvent args)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        foreach (var (_, layer) in args.Layers)
            layer.Color = sprite.Color;
    }
}
