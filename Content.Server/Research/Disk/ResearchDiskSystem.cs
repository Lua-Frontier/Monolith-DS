using System.Linq;
using Content.Shared.Interaction;
using Content.Server.Popups;
using Content.Shared.Research.Prototypes;
using Content.Server.Research.Systems;
using Content.Shared.Research.Components;
using Robust.Shared.Prototypes;
using Content.Shared.Stacks; // LuaM

namespace Content.Server.Research.Disk
{
    public sealed partial class ResearchDiskSystem : EntitySystem
    {
        [Dependency] private IPrototypeManager _prototype = default!;
        [Dependency] private PopupSystem _popupSystem = default!;
        [Dependency] private ResearchSystem _research = default!;
        public override void Initialize()
        {
            base.Initialize();
            SubscribeLocalEvent<ResearchDiskComponent, AfterInteractEvent>(OnAfterInteract);
            SubscribeLocalEvent<ResearchDiskComponent, MapInitEvent>(OnMapInit);
        }

        private void OnAfterInteract(EntityUid uid, ResearchDiskComponent component, AfterInteractEvent args)
        {
            if (!args.CanReach)
                return;

            if (!TryComp<ResearchServerComponent>(args.Target, out var server))
                return;

            // _research.ModifyServerPoints(args.Target.Value, component.Points, server); // LuaM
            // _popupSystem.PopupEntity(Loc.GetString("research-disk-inserted", ("points", component.Points)), args.Target.Value, args.User); // LuaM
            var points = GetTotalPoints(uid, component); // LuaM: a stack of disks gives the points of every disk
            _research.ModifyServerPoints(args.Target.Value, points, server); // LuaM
            _popupSystem.PopupEntity(Loc.GetString("research-disk-inserted", ("points", points)), args.Target.Value, args.User); // LuaM
            QueueDel(uid);
            args.Handled = true;
        }

        // LuaM-start
        /// <summary>
        /// Points of the whole stack of disks.
        /// </summary>
        public int GetTotalPoints(EntityUid uid, ResearchDiskComponent component)
        {
            var count = TryComp<StackComponent>(uid, out var stack) ? Math.Max(stack.Count, 1) : 1;
            return (int) Math.Min((long) component.Points * count, int.MaxValue);
        }
        // LuaM-end

        private void OnMapInit(EntityUid uid, ResearchDiskComponent component, MapInitEvent args)
        {
            if (!component.UnlockAllTech)
                return;

            component.Points = _prototype.EnumeratePrototypes<TechnologyPrototype>()
                .Sum(tech => tech.Cost);
        }
    }
}
