/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Robust.Shared.Containers;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Cleanup;

// -- Обломки, которые никто не подобрал (брёвна от сбитых деревьев), исчезают через время; поднятое остаётся навсегда
public sealed partial class SCMLitterSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private TimeSpan _nextCheck;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SCMLitterComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<SCMLitterComponent, EntGotInsertedIntoContainerMessage>(OnInserted);
    }

    private void OnMapInit(Entity<SCMLitterComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.DespawnAt = _timing.CurTime + ent.Comp.Lifetime;
    }

    private void OnInserted(Entity<SCMLitterComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        RemCompDeferred<SCMLitterComponent>(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        if (now < _nextCheck)
            return;

        _nextCheck = now + CheckInterval;
        var query = EntityQueryEnumerator<SCMLitterComponent>();
        while (query.MoveNext(out var uid, out var litter))
        {
            if (now >= litter.DespawnAt)
                QueueDel(uid);
        }
    }
}

// -- Сущность, которая пропадёт, если пролежит нетронутой Lifetime
[RegisterComponent]
public sealed partial class SCMLitterComponent : Component
{
    [DataField]
    public TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public TimeSpan DespawnAt;
}
