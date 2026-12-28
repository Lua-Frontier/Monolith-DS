using Content.Shared._SCM.Mibosi;
using Content.Shared.Clothing;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Client.GameObjects;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Mibosi;

public sealed partial class MibosiVisualsSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly HashSet<EntityUid> _pending = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MibosiItemComponent, EquipmentVisualsUpdatedEvent>(OnEquipment);
        SubscribeLocalEvent<MibosiRageComponent, ComponentStartup>(OnRage);
        SubscribeLocalEvent<MibosiRageComponent, ComponentShutdown>(OnRageEnd);
        SubscribeLocalEvent<MibosiDyingComponent, ComponentShutdown>(OnFadeEnd);
        SubscribeLocalEvent<MobStateChangedEvent>(OnState);
    }

    private void OnEquipment(Entity<MibosiItemComponent> ent, ref EquipmentVisualsUpdatedEvent args)
        => _pending.Add(args.Equipee);

    private void OnRage(Entity<MibosiRageComponent> ent, ref ComponentStartup args)
        => _pending.Add(ent.Owner);

    private void OnRageEnd(Entity<MibosiRageComponent> ent, ref ComponentShutdown args)
        => _pending.Add(ent.Owner);

    private void OnFadeEnd(Entity<MibosiDyingComponent> ent, ref ComponentShutdown args)
        => _pending.Add(ent.Owner);

    private void OnState(MobStateChangedEvent args)
    {
        if (args.OldMobState == MobState.Dead || args.NewMobState == MobState.Dead)
            _pending.Add(args.Target);
    }

    // Re-equipping and entering PVS can rebuild the sprite after component startup.
    public override void Update(float frameTime)
    {
        foreach (var uid in _pending)
        {
            if (!TryComp(uid, out SpriteComponent? sprite))
                continue;

            var alive = !_mobs.IsDead(uid);
            var active = alive && HasComp<MibosiRageComponent>(uid);
            if (_sprites.LayerMapTryGet((uid, sprite), "mibosi-mane", out var mane, false))
                _sprites.LayerSetRsiState((uid, sprite), mane, active ? "mane-rage" : "mane");

            SetLights(uid, sprite, active ? 1f : 0f, alive ? 1f : 0f);
        }
        _pending.Clear();

        var fading = EntityQueryEnumerator<MibosiDyingComponent, SpriteComponent>();
        while (fading.MoveNext(out var uid, out var dying, out var sprite))
        {
            var alpha = Math.Clamp((float)(dying.EndsAt - _timing.CurTime).TotalSeconds / 0.9f, 0f, 1f);
            SetLights(uid, sprite, alpha, alpha);
        }
    }

    private void SetLights(EntityUid uid, SpriteComponent sprite, float eyes, float trim)
    {
        SetLight("mibosi-eyes", eyes);
        SetLight("mibosi-trim", trim);

        void SetLight(string key, float alpha)
        {
            if (!_sprites.LayerMapTryGet((uid, sprite), key, out var layer, false))
                return;

            _sprites.LayerSetVisible((uid, sprite), layer, alpha > 0f);
            _sprites.LayerSetColor((uid, sprite), layer, Color.White.WithAlpha(alpha));
        }
    }
}
