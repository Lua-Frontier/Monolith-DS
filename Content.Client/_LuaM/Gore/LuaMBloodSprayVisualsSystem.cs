using Content.Shared._LuaM.CCVar;
using Content.Shared._LuaM.Gore;
using Robust.Client.GameObjects;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Gore;

// -- Брызги и пятна серые, красятся в цвет крови жертвы; брызги ведутся вдоль угла удара в мировых координатах
public sealed partial class LuaMBloodSprayVisualsSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private bool _enabled = true;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<LuaMBloodSprayComponent, ComponentStartup>(OnSprayStartup);
        SubscribeLocalEvent<LuaMBloodSprayComponent, AfterAutoHandleStateEvent>(OnSprayState);
        SubscribeLocalEvent<LuaMBloodSplatComponent, ComponentStartup>(OnSplatStartup);
        SubscribeLocalEvent<LuaMBloodSplatComponent, AfterAutoHandleStateEvent>(OnSplatState);
        Subs.CVar(_cfg, LuaMCVars.BloodEffects, OnEnabledChanged, true);
    }

    private void OnEnabledChanged(bool enabled)
    {
        _enabled = enabled;
        var sprays = EntityQueryEnumerator<LuaMBloodSprayComponent, SpriteComponent>();
        while (sprays.MoveNext(out var uid, out _, out var sprite))
            _sprite.SetVisible((uid, sprite), enabled);

        var splats = EntityQueryEnumerator<LuaMBloodSplatComponent, SpriteComponent>();
        while (splats.MoveNext(out var uid, out _, out var sprite))
            _sprite.SetVisible((uid, sprite), enabled);
    }

    private void OnSprayStartup(Entity<LuaMBloodSprayComponent> spray, ref ComponentStartup args)
    {
        // -- Отсчёт полёта от прихода брызг на клиент по реальному времени: CurTime клиента убегает вперёд сервера на пинг,
        // -- и брызги появлялись уже на середине пути, вдали от тела
        spray.Comp.StartedAt = _timing.RealTime;
        Apply(spray);
    }

    private void OnSprayState(Entity<LuaMBloodSprayComponent> spray, ref AfterAutoHandleStateEvent args)
    {
        Apply(spray);
    }

    private void OnSplatStartup(Entity<LuaMBloodSplatComponent> splat, ref ComponentStartup args)
    {
        Apply(splat);
    }

    private void OnSplatState(Entity<LuaMBloodSplatComponent> splat, ref AfterAutoHandleStateEvent args)
    {
        Apply(splat);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (!_enabled)
            return;

        var now = _timing.RealTime;
        var query = EntityQueryEnumerator<LuaMBloodSprayComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out var spray, out var sprite))
        {
            if (spray.Travel <= 0f)
                continue;

            var progress = (float) (now - spray.StartedAt).TotalSeconds / spray.Travel;
            Aim((uid, sprite), spray, progress);
        }
    }

    private void Apply(Entity<LuaMBloodSprayComponent> spray)
    {
        if (!TryComp(spray, out SpriteComponent? sprite))
            return;

        _sprite.SetColor((spray.Owner, sprite), spray.Comp.Color);
        _sprite.LayerSetRsiState((spray.Owner, sprite), 0, spray.Comp.State);
        _sprite.SetVisible((spray.Owner, sprite), _enabled);
        Aim((spray.Owner, sprite), spray.Comp, 0f);
    }

    private void Apply(Entity<LuaMBloodSplatComponent> splat)
    {
        if (!TryComp(splat, out SpriteComponent? sprite))
            return;

        _sprite.SetColor((splat.Owner, sprite), splat.Comp.Color);
        _sprite.LayerSetRsiState((splat.Owner, sprite), 0, splat.Comp.State);
        _sprite.SetVisible((splat.Owner, sprite), _enabled);
    }

    // -- Поворот и смещение спрайта локальны для сущности, а грид может вращаться: мировой угол пересчитывается каждый кадр.
    // -- Брызги вылетают резко и тормозят, а долетев, тают, пока на полу проявляется пятно
    private void Aim(Entity<SpriteComponent> sprite, LuaMBloodSprayComponent spray, float progress)
    {
        var travel = Math.Clamp(progress, 0f, 1f);
        travel = 1f - (1f - travel) * (1f - travel);
        var local = new Angle(spray.Angle) - _transform.GetWorldRotation(sprite.Owner);
        _sprite.SetRotation(sprite.AsNullable(), local);
        _sprite.SetOffset(sprite.AsNullable(), local.ToVec() * spray.Distance * travel);
        var alpha = Math.Clamp(1f - (progress - 0.9f) / 0.45f, 0f, 1f);
        _sprite.SetColor(sprite.AsNullable(), spray.Color.WithAlpha(spray.Color.A * alpha));
    }
}
