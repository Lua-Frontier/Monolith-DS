using Content.Shared.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.Explosion.EntitySystems;
using Content.Shared.Mobs;
using Content.Server.Administration.Logs;
using Content.Server.Chat.Managers;
using Content.Server.Popups;
using Content.Server.Salvage.Expeditions; // SCM
using Content.Shared.Database;
using Content.Shared.Popups;
using Robust.Shared.Player;

namespace Content.Server._NF.Salvage;

public sealed partial class SalvageMobRestrictionsSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private ExplosionSystem _explosion = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private PopupSystem _popupSystem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<NFSalvageMobRestrictionsComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<NFSalvageMobRestrictionsComponent, ComponentRemove>(OnRemove);
        SubscribeLocalEvent<SalvageMobRestrictionsGridComponent, ComponentRemove>(OnRemoveGrid);
        SubscribeLocalEvent<NFSalvageMobRestrictionsComponent, MobStateChangedEvent>(OnMobState);
        SubscribeLocalEvent<NFSalvageMobRestrictionsComponent, EntParentChangedMessage>(OnParentChanged);
    }

    private void OnInit(EntityUid uid, NFSalvageMobRestrictionsComponent component, ComponentInit args)
    {
        // SCM-start
        if (Transform(uid).GridUid is not { } gridUid || !Exists(gridUid))
        {
            // Give up, we were spawned improperly
            return;
        }
        // SCM-end
        // When this code runs, the system hasn't actually gotten ahold of the grid entity yet.
        // So it therefore isn't in a position to do this.
        if (!TryComp(gridUid, out SalvageMobRestrictionsGridComponent? rg))
        {
            rg = AddComp<SalvageMobRestrictionsGridComponent>(gridUid);
        }
        rg!.MobsToKill.Add(uid);
        component.LinkedGridEntity = gridUid;
    }

    private void OnRemove(EntityUid uid, NFSalvageMobRestrictionsComponent component, ComponentRemove args)
    {
        if (TryComp(component.LinkedGridEntity, out SalvageMobRestrictionsGridComponent? rg))
        {
            rg.MobsToKill.Remove(uid);
        }
    }

    private void OnRemoveGrid(EntityUid uid, SalvageMobRestrictionsGridComponent component, ComponentRemove args)
    {
        foreach (EntityUid target in component.MobsToKill)
        {
            // Don't destroy yourself, don't destroy things being destroyed.
            if (uid == target || Terminating(target)) // SCM
                continue;

            // Mono - fix
            if (TryComp<NFSalvageMobRestrictionsComponent>(target, out var mobRestrictions) && !mobRestrictions.DespawnIfOffLinkedGrid)
                continue;

            if (TryComp(target, out BodyComponent? body))
            {
                // Creates a pool of blood on death, but remove the organs.
                var gibs = _body.GibBody(target, body: body, gibOrgans: true);
                foreach (var gib in gibs)
                    Del(gib);
            }
            else
            {
                // No body, probably a robot - explode it and delete the body
                _explosion.QueueExplosion(target, ExplosionSystem.DefaultExplosionPrototypeId, 5, 10, 5);
                Del(target);
            }
        }
    }

    private void OnMobState(EntityUid uid, NFSalvageMobRestrictionsComponent component, MobStateChangedEvent args)
    {
        // If this entity is being destroyed, no need to fiddle with components
        if (Terminating(uid))
            return;

        if (args.NewMobState == MobState.Dead)
        {
            EntityManager.AddComponents(uid, component.AddComponentsOnDeath);
            EntityManager.RemoveComponents(uid, component.RemoveComponentsOnDeath);
        }
        else if (args.OldMobState == MobState.Dead)
        {
            EntityManager.AddComponents(uid, component.AddComponentsOnRevival);
            EntityManager.RemoveComponents(uid, component.RemoveComponentsOnRevival);
        }
    }

    // SCM-start
    private bool IsExpeditionPair(EntityUid surface, EntityUid basement)
    {
        return TryComp<SalvageExpeditionComponent>(surface, out var expedition) && expedition.Basement == basement &&
               TryComp<SalvageExpeditionBasementComponent>(basement, out var lower) && lower.Surface == surface;
    }
    // SCM-end

    private void OnParentChanged(EntityUid uid, NFSalvageMobRestrictionsComponent component, ref EntParentChangedMessage args)
    {
        // If this entity is being destroyed, no need to fiddle with components
        if (Terminating(uid))
            return;

        var gridUid = Transform(uid).GridUid;
        // SCM-start: transfer cleanup ownership with the mob, only within its own two map-grids.
        var linked = component.LinkedGridEntity;
        if (gridUid is { } next && next != linked &&
            (IsExpeditionPair(linked, next) || IsExpeditionPair(next, linked)) &&
            TryComp<SalvageMobRestrictionsGridComponent>(linked, out var previous) && !Terminating(next))
        {
            previous.MobsToKill.Remove(uid);
            EnsureComp<SalvageMobRestrictionsGridComponent>(next).MobsToKill.Add(uid);
            component.LinkedGridEntity = next;
        }
        // SCM-end

        if (component.LinkedGridEntity == gridUid && HasComp<SalvageMobRestrictionsGridComponent>(gridUid))
        {
            EntityManager.AddComponents(uid, component.AddComponentsReturnGrid);
            EntityManager.RemoveComponents(uid, component.RemoveComponentsReturnGrid);

            if (!TryComp(uid, out ActorComponent? actor))
                return;

            if (actor.PlayerSession.AttachedEntity == null)
                return;

            if (component.DespawnIfOffLinkedGrid)
                _adminLogger.Add(LogType.AdminMessage, LogImpact.Low, $"{ToPrettyString(actor.PlayerSession.AttachedEntity.Value):player} returned to dungeon grid");
        }
        else
        {
            EntityManager.AddComponents(uid, component.AddComponentsLeaveGrid);
            EntityManager.RemoveComponents(uid, component.RemoveComponentsLeaveGrid);

            if (!TryComp(uid, out ActorComponent? actor))
                return;

            if (actor.PlayerSession.AttachedEntity == null)
                return;

            if (component.DespawnIfOffLinkedGrid)
            {
                _adminLogger.Add(LogType.AdminMessage, LogImpact.Low, $"{ToPrettyString(actor.PlayerSession.AttachedEntity.Value):player} left the dungeon grid");
                _popupSystem.PopupEntity(Loc.GetString(component.LeaveGridPopup), actor.PlayerSession.AttachedEntity.Value, actor.PlayerSession, PopupType.MediumCaution); // SCM
            }
        }
    }

    // Returns true if the given entity is invalid or terminating
    private bool Terminating(EntityUid uid)
    {
        return !TryComp(uid, out MetaDataComponent? meta) || meta.EntityLifeStage >= EntityLifeStage.Terminating;
    }
}

