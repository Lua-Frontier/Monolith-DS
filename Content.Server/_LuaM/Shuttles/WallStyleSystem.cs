using Content.Shared._LuaM.Shuttles.WallStyle;
using Content.Shared._Mono.Company;
using Robust.Server.Physics;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Shuttles;

/// <summary>
/// Gives shuttles the wall style of the company that owns them.
/// </summary>
public sealed partial class WallStyleSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WallStyleComponent, GridSplitEvent>(OnGridSplit);
    }

    private void OnGridSplit(Entity<WallStyleComponent> ent, ref GridSplitEvent args)
    {
        foreach (var grid in args.NewGrids)
        {
            SetStyle(grid, ent.Comp.Style);
        }
    }

    /// <summary>
    /// Applies <see cref="CompanyPrototype.WallStyle"/> of the company to the grid, or removes the style if the company has none.
    /// </summary>
    public void SetCompanyStyle(EntityUid grid, ProtoId<CompanyPrototype> company)
    {
        SetStyle(grid, _proto.TryIndex(company, out var proto) ? proto.WallStyle : null);
    }

    public void SetStyle(EntityUid grid, ProtoId<WallStylePrototype>? style)
    {
        if (style == null)
        {
            RemComp<WallStyleComponent>(grid);
            return;
        }

        var comp = EnsureComp<WallStyleComponent>(grid);
        comp.Style = style.Value;
        Dirty(grid, comp);
    }
}
