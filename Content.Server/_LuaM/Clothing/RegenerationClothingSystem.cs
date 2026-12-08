using Content.Shared._LuaM.Clothing;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory.Events;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Clothing;

public sealed partial class RegenerationClothingSystem : EntitySystem
{
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RegenerationClothingComponent, ActivateClothingRegenerationEvent>(OnActivate);
        SubscribeLocalEvent<RegenerationClothingComponent, GotUnequippedEvent>(OnUnequipped);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<RegenerationClothingComponent>();
        while (query.MoveNext(out var comp))
        {
            if (comp.Wearer is not { } wearer || _timing.CurTime < comp.NextTick)
                continue;

            if (TerminatingOrDeleted(wearer) || _mobState.IsDead(wearer))
            {
                comp.Wearer = null;
                continue;
            }

            Heal(wearer, comp);
            comp.NextTick += comp.Interval;

            if (--comp.TicksLeft <= 0)
                comp.Wearer = null;
        }
    }

    private void OnActivate(Entity<RegenerationClothingComponent> ent, ref ActivateClothingRegenerationEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;

        ent.Comp.Wearer = args.Performer;
        ent.Comp.TicksLeft = GetTicks(ent.Comp);
        ent.Comp.NextTick = _timing.CurTime + ent.Comp.Interval;

        _audio.PlayPvs(ent.Comp.ActivateSound, args.Performer);
        _popup.PopupEntity(Loc.GetString(ent.Comp.StartPopup), args.Performer, args.Performer);
    }

    private void OnUnequipped(Entity<RegenerationClothingComponent> ent, ref GotUnequippedEvent args)
    {
        ent.Comp.Wearer = null;
    }

    private static int GetTicks(RegenerationClothingComponent comp)
    {
        return Math.Max(1, (int) Math.Round(comp.Duration / comp.Interval));
    }

    // Every type is healed in proportion to its damage, so nothing is wasted on types the wearer has no damage in.
    private void Heal(EntityUid wearer, RegenerationClothingComponent comp)
    {
        if (!TryComp<DamageableComponent>(wearer, out var damageable))
            return;

        var wounds = new Dictionary<string, FixedPoint2>();
        var total = FixedPoint2.Zero;
        foreach (var groupId in comp.Groups)
        {
            foreach (var type in _proto.Index(groupId).DamageTypes)
            {
                if (!damageable.Damage.DamageDict.TryGetValue(type, out var value) || value <= 0)
                    continue;

                wounds[type] = value;
                total += value;
            }
        }

        if (total <= 0)
            return;

        var share = FixedPoint2.Min(comp.TotalHealing / GetTicks(comp), total).Float() / total.Float();
        var healing = new DamageSpecifier();
        foreach (var (type, value) in wounds)
        {
            healing.DamageDict[type] = -FixedPoint2.New(value.Float() * share);
        }

        _damageable.TryChangeDamage(wearer, healing, ignoreResistances: true, interruptsDoAfters: false, canSever: false, targetPart: TargetBodyPart.All);
    }
}
