using Content.Server.Engineering.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Verbs;
using JetBrains.Annotations;

namespace Content.Server.Engineering.EntitySystems
{
    [UsedImplicitly]
    public sealed partial class DisassembleOnAltVerbSystem : EntitySystem
    {
        [Dependency] private SharedHandsSystem _handsSystem = default!;
        [Dependency] private SharedDoAfterSystem _doAfter = default!; // LuaM

        public override void Initialize()
        {
            base.Initialize();

            SubscribeLocalEvent<DisassembleOnAltVerbComponent, GetVerbsEvent<AlternativeVerb>>(AddDisassembleVerb);
        }
        private void AddDisassembleVerb(EntityUid uid, DisassembleOnAltVerbComponent component, GetVerbsEvent<AlternativeVerb> args)
        {
            if (!args.CanInteract || !args.CanAccess || args.Hands == null)
                return;

            AlternativeVerb verb = new()
            {
                Act = () =>
                {
                    AttemptDisassemble(uid, args.User, args.Target, component);
                },
                Text = Loc.GetString("disassemble-system-verb-disassemble"),
                Priority = 2
            };
            args.Verbs.Add(verb);
        }

        public async void AttemptDisassemble(EntityUid uid, EntityUid user, EntityUid target, DisassembleOnAltVerbComponent? component = null)
        {
            if (!Resolve(uid, ref component))
                return;
            if (string.IsNullOrEmpty(component.Prototype))
                return;

            if (component.DoAfterTime > 0) // LuaM
            {
                #pragma warning disable CS0618 // LuaM
                var doAfterArgs = new DoAfterArgs(EntityManager, user, component.DoAfterTime, new AwaitedDoAfterEvent(), null)
                #pragma warning restore CS0618 // LuaM
                {
                    BreakOnMove = true,
                };
                #pragma warning disable CS0618 // LuaM
                var result = await _doAfter.WaitDoAfter(doAfterArgs); // LuaM
                #pragma warning restore CS0618 // LuaM

                if (result != DoAfterStatus.Finished)
                    return;
            }

            if (component.Deleted || Deleted(uid))
                return;

            if (!TryComp(uid, out TransformComponent? transformComp))
                return;

            var entity = Spawn(component.Prototype, transformComp.Coordinates);

            _handsSystem.TryPickup(user, entity);

            Del(uid);
        }
    }
}
