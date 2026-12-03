using Content.Shared.Ghost; // LuaM
using Content.Shared.Item.ItemToggle.Components; // LuaM
using Content.Shared.Popups;
using Content.Shared.UserInterface;

namespace Content.Shared._Mono.Company;

/// <summary>
/// This system handles checking if a user belongs to the required company
/// before granting access to an entity.
/// </summary>
public sealed partial class CompanyAccessReaderSystem : EntitySystem
{
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CompanyAccessReaderComponent, ActivatableUIOpenAttemptEvent>(OnUIOpenAttempt);
        SubscribeLocalEvent<CompanyAccessReaderComponent, ItemToggleActivateAttemptEvent>(OnToggleAttempt); // LuaM: company biocode also gates weapon activation
    }

    private void OnUIOpenAttempt(Entity<CompanyAccessReaderComponent> entity, ref ActivatableUIOpenAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        // LuaM-start: the admin ghost ignores every company biocode, like the ship access readers
        if (TryComp<GhostComponent>(args.User, out var ghost) && ghost.CanGhostInteract)
            return;
        // LuaM-end

        if (!HasCompanyAccess(args.User, entity.Comp))
        {
            args.Cancel();
            if (entity.Comp.PopupMessage != null)
                _popup.PopupClient(Loc.GetString(entity.Comp.PopupMessage), entity, args.User);
        }
    }

    // LuaM-start: apply TSF biocode to toggleable equipment, including energy swords
    private void OnToggleAttempt(Entity<CompanyAccessReaderComponent> entity, ref ItemToggleActivateAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (entity.Comp.RequiredCompanies.Count == 0)
            return;

        if (args.User is not { } user)
        {
            args.Cancelled = true;
            args.Popup = entity.Comp.PopupMessage is { } popupWhenNoUser ? Loc.GetString(popupWhenNoUser) : null;
            return;
        }

        if (HasCompanyAccess(user, entity.Comp))
            return;

        args.Cancelled = true;
        args.Popup = entity.Comp.PopupMessage is { } popupWhenDenied ? Loc.GetString(popupWhenDenied) : null;
    }
    // LuaM-end

    // LuaM-start: share the existing company-access rules with blink abilities
    public bool HasCompanyAccess(EntityUid user, CompanyAccessReaderComponent reader)
    {
        if (TryComp<GhostComponent>(user, out var ghost) && ghost.CanGhostInteract)
            return true;

        if (!TryComp<CompanyComponent>(user, out var company))
            return reader.Inverted;

        return reader.RequiredCompanies.Contains(company.CompanyName) != reader.Inverted;
    }
    // LuaM-end
}
