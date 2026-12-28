using Content.Shared._SCM.Mibosi;
using Content.Shared.Actions;
using Content.Shared.Clothing.Components;
using Content.Shared.Corvax.TTS;
using Content.Shared.Damage;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Mibosi;

[RegisterComponent]
public sealed partial class MibosiSuitComponent : Component
{
    [DataField]
    public EntityUid? ActionUid;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class MibosiWearerComponent : Component
{
    public EntityUid Suit;
}

public sealed partial class MibosiRageSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const SlotFlags SetSlots = SlotFlags.OUTERCLOTHING | SlotFlags.HEAD | SlotFlags.MASK | SlotFlags.FEET;
    private static readonly EntProtoId RageAction = "ActionMibosiRage";
    private static readonly EntProtoId Sparks = "EffectMibosiSparks";
    private static readonly ProtoId<TTSVoicePrototype> MaskVoice = "Demon";
    private static readonly SoundPathSpecifier Shout = new("/Audio/_SCM/Mibosi/kiai-mask.ogg");
    private static readonly SoundPathSpecifier Breath = new("/Audio/_SCM/Mibosi/breath.ogg");
    private static readonly SoundPathSpecifier LastBreath = new("/Audio/_SCM/Mibosi/last-breath.ogg");
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan HealInterval = TimeSpan.FromSeconds(1);
    private static readonly DamageSpecifier Healing = new()
    {
        DamageDict =
        {
            ["Blunt"] = -5,
            ["Slash"] = -5,
            ["Piercing"] = -5,
            ["Heat"] = -3,
            ["Shock"] = -3,
            ["Cold"] = -3,
            ["Caustic"] = -3,
        },
    };

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MibosiItemComponent, GotEquippedEvent>(OnEquipped);
        SubscribeLocalEvent<MibosiItemComponent, GotUnequippedEvent>(OnUnequipped);
        SubscribeLocalEvent<MibosiItemComponent, InventoryRelayedEvent<TransformSpeakerVoiceEvent>>(OnVoice);
        SubscribeLocalEvent<MibosiSuitComponent, MibosiRageEvent>(OnActivate);
        SubscribeLocalEvent<MibosiWearerComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<MibosiRageComponent, MindRemovedMessage>(OnMindRemoved);
        SubscribeLocalEvent<MibosiRageComponent, ComponentShutdown>(OnRageEnded);
    }

    private bool Worn(EntityUid wearer, string slot, SlotFlags flag)
    {
        return _inventory.TryGetSlotEntity(wearer, slot, out var item)
            && HasComp<MibosiItemComponent>(item)
            && TryComp<ClothingComponent>(item, out var clothing)
            && (clothing.Slots & flag) != 0;
    }

    private bool Complete(EntityUid wearer, EntityUid suit)
    {
        return MibosiSystem.IsOni(EntityManager, wearer)
            && _inventory.TryGetSlotEntity(wearer, "outerClothing", out var chest) && chest == suit
            && Worn(wearer, "head", SlotFlags.HEAD)
            && Worn(wearer, "mask", SlotFlags.MASK)
            && Worn(wearer, "shoes", SlotFlags.FEET);
    }

    private void OnEquipped(Entity<MibosiItemComponent> ent, ref GotEquippedEvent args)
    {
        var user = args.Equipee;
        if ((args.SlotFlags & SetSlots) == 0 || !MibosiSystem.IsOni(EntityManager, user))
            return;

        if (args.Slot == "outerClothing" && HasComp<MibosiSuitComponent>(ent))
            _toggle.TryActivate(ent.Owner, user, predicted: false);

        if (!_inventory.TryGetSlotEntity(user, "outerClothing", out var chest)
            || !TryComp<MibosiSuitComponent>(chest, out var suit)
            || !Complete(user, chest.Value))
            return;

        // The action belongs to the chest, so changing a piece retains its cooldown.
        EnsureComp<MibosiWearerComponent>(user).Suit = chest.Value;
        _actions.AddAction(user, ref suit.ActionUid, RageAction, chest.Value);
    }

    private void OnUnequipped(Entity<MibosiItemComponent> ent, ref GotUnequippedEvent args)
    {
        var user = args.Equipee;
        if ((args.SlotFlags & SetSlots) == 0 || TerminatingOrDeleted(user) ||
            !TryComp<MibosiWearerComponent>(user, out var wearer))
            return;

        if (TryComp<MibosiSuitComponent>(wearer.Suit, out var suit))
            _actions.RemoveAction(suit.ActionUid);

        RemComp<MibosiRageComponent>(user);
        RemComp<MibosiDyingComponent>(user);
        RemComp<MibosiWearerComponent>(user);
    }

    private void OnVoice(Entity<MibosiItemComponent> ent, ref InventoryRelayedEvent<TransformSpeakerVoiceEvent> args)
    {
        var speaker = args.Args.Sender;
        if (_inventory.TryGetSlotEntity(speaker, "mask", out var mask) && mask == ent.Owner &&
            MibosiSystem.IsOni(EntityManager, speaker))
            args.Args.VoiceId = MaskVoice;
    }

    private void OnActivate(Entity<MibosiSuitComponent> ent, ref MibosiRageEvent args)
    {
        var user = args.Performer;
        if (args.Handled || !_mobs.IsAlive(user) || HasComp<MibosiRageComponent>(user)
            || !TryComp<MibosiWearerComponent>(user, out var wearer) || wearer.Suit != ent.Owner
            || !Complete(user, ent.Owner))
            return;

        args.Handled = true;
        var rage = AddComp<MibosiRageComponent>(user);
        rage.EndsAt = _timing.CurTime + Duration;
        rage.NextHeal = _timing.CurTime + HealInterval;
        Dirty(user, rage);
        _movement.RefreshMovementSpeedModifiers(user);
        _audio.PlayPvs(Shout, user);
    }

    private void OnMindRemoved(Entity<MibosiRageComponent> ent, ref MindRemovedMessage args)
    {
        RemComp<MibosiRageComponent>(ent.Owner);
    }

    private void OnRageEnded(Entity<MibosiRageComponent> ent, ref ComponentShutdown args)
    {
        ent.Comp.Breathing = _audio.Stop(ent.Comp.Breathing);
        if (!TerminatingOrDeleted(ent))
            _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnMobStateChanged(Entity<MibosiWearerComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Dead)
        {
            RemComp<MibosiDyingComponent>(ent.Owner);
            return;
        }

        RemComp<MibosiRageComponent>(ent.Owner);
        var dying = EnsureComp<MibosiDyingComponent>(ent.Owner);
        dying.EndsAt = _timing.CurTime + TimeSpan.FromSeconds(0.9);
        Dirty(ent.Owner, dying);
        _audio.PlayPvs(LastBreath, ent.Owner);
        SpawnAtPosition(Sparks, Transform(ent.Owner).Coordinates);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<MibosiRageComponent>();
        while (query.MoveNext(out var user, out var rage))
        {
            if (now >= rage.EndsAt || !MibosiSystem.IsOni(EntityManager, user))
            {
                RemComp<MibosiRageComponent>(user);
                continue;
            }

            if (now < rage.NextHeal)
                continue;

            rage.NextHeal += HealInterval;
            // Start the loop after the opening cry.
            rage.Breathing ??= _audio.PlayPvs(Breath, user, AudioParams.Default.WithLoop(true))?.Entity;
            _damageable.TryChangeDamage(user, new DamageSpecifier(Healing),
                ignoreResistances: true, interruptsDoAfters: false, canSever: false);
        }

        var deaths = EntityQueryEnumerator<MibosiDyingComponent>();
        while (deaths.MoveNext(out var uid, out var dying))
        {
            if (now >= dying.EndsAt)
                RemComp<MibosiDyingComponent>(uid);
        }
    }
}
