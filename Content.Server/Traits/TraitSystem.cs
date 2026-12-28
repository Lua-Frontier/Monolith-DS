using Content.Server._EinsteinEngines.Language;
using Content.Shared.GameTicking;
using Content.Shared.Body.Systems; // SCM
using Content.Shared.Body.Organ; // SCM
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Roles;
using Content.Shared.Traits;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Server.Traits;

public sealed partial class TraitSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private SharedHandsSystem _sharedHandsSystem = default!;
    [Dependency] private EntityWhitelistSystem _whitelistSystem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawnComplete);
    }

    // When the player is spawned in, add all trait components selected during character creation
    private void OnPlayerSpawnComplete(PlayerSpawnCompleteEvent args)
    {
        // Check if player's job allows to apply traits
        if (args.JobId == null ||
            !_prototypeManager.TryIndex<JobPrototype>(args.JobId ?? string.Empty, out var protoJob) ||
            !protoJob.ApplyTraits)
        {
            return;
        }

        foreach (var traitId in args.Profile.TraitPreferences)
        {
            if (!_prototypeManager.TryIndex<TraitPrototype>(traitId, out var traitPrototype))
            {
                Log.Warning($"No trait found with ID {traitId}!");
                return;
            }

            if (_whitelistSystem.IsWhitelistFail(traitPrototype.Whitelist, args.Mob) ||
                _whitelistSystem.IsBlacklistPass(traitPrototype.Blacklist, args.Mob))
                continue;

            if (IsJobBlacklisted(traitPrototype, protoJob.ID)) // SCM
                continue; // SCM

            EntityManager.RemoveComponents(args.Mob, traitPrototype.RemoveComponents); // SCM

            // SCM-start
            // Only use the direct effects on bodies without a compatible slot.
            var useComponents = true;
            if (traitPrototype.TorsoOrgan is { } proto)
            {
                var body = EntityManager.System<SharedBodySystem>();
                if (body.GetRootPartOrNull(args.Mob) is { } root)
                {
                    var organ = Spawn(proto, Transform(args.Mob).Coordinates);
                    var slot = Comp<OrganComponent>(organ).SlotFor(root.BodyPart);
                    useComponents = !body.CanInsertOrgan(root.Entity, slot);
                    if (useComponents || !body.InsertOrgan(root.Entity, organ, slot))
                        Del(organ);
                }
            }

            if (useComponents)
            {
                MergeDamageProtection(args.Mob, traitPrototype.Components);
                EntityManager.AddComponents(args.Mob, traitPrototype.Components, false);
            }
            // SCM-end

            // Einstein Engines - Language begin (remove this if trait system refactor)
            // Remove/Add Languages required by the prototype
            var language = EntityManager.System<LanguageSystem>();

            if (traitPrototype.RemoveLanguagesSpoken is not null)
                foreach (var lang in traitPrototype.RemoveLanguagesSpoken)
                    language.RemoveLanguage(args.Mob, lang, true, false);

            if (traitPrototype.RemoveLanguagesUnderstood is not null)
                foreach (var lang in traitPrototype.RemoveLanguagesUnderstood)
                    language.RemoveLanguage(args.Mob, lang, false, true);

            if (traitPrototype.LanguagesSpoken is not null)
                foreach (var lang in traitPrototype.LanguagesSpoken)
                    language.AddLanguage(args.Mob, lang, true, false);

            if (traitPrototype.LanguagesUnderstood is not null)
                foreach (var lang in traitPrototype.LanguagesUnderstood)
                    language.AddLanguage(args.Mob, lang, false, true);
            // Einstein Engines - Language end

            // Add item required by the trait
            if (traitPrototype.TraitGear == null)
                continue;

            if (!TryComp(args.Mob, out HandsComponent? handsComponent))
                continue;

            var coords = Transform(args.Mob).Coordinates;
            var inhandEntity = Spawn(traitPrototype.TraitGear, coords);
            _sharedHandsSystem.TryPickup(args.Mob,
                inhandEntity,
                checkActionBlocker: false,
                handsComp: handsComponent);
        }
    }

    // SCM-start
    private bool IsJobBlacklisted(TraitPrototype trait, ProtoId<JobPrototype> job)
    {
        if (trait.JobBlacklist.Contains(job))
            return true;

        foreach (var departmentId in trait.DepartmentBlacklist)
        {
            if (_prototypeManager.TryIndex(departmentId, out var department) && department.Roles.Contains(job))
                return true;
        }

        return false;
    }
    // SCM-end
}
