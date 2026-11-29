/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
namespace Content.Server._LuaM.Planets;

public sealed class LuaMSpawnTraceSystem : EntitySystem
{
    private string? _prototype;

    public override void Shutdown()
    {
        TraceNext(null);
        base.Shutdown();
    }

    internal void TraceNext(string? prototype)
    {
        if (_prototype != null)
            EntityManager.EntityInitialized -= OnEntityInitialized;

        _prototype = prototype;
        if (prototype != null)
            EntityManager.EntityInitialized += OnEntityInitialized;
    }

    private void OnEntityInitialized(Entity<MetaDataComponent> entity)
    {
        if (entity.Comp.EntityPrototype?.ID != _prototype)
            return;

        TraceNext(null);
        var transform = Transform(entity);
        Log.Info($"Spawn trace {ToPrettyString(entity.Owner)} at {transform.Coordinates}, map {transform.MapID}, grid {transform.GridUid}\n{Environment.StackTrace}");
    }
}
