/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using Content.Shared.Tag;
using Content.Shared.Whitelist;
using Robust.Shared.Audio;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class VehicleSmashRuleSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private static readonly string[] NeverParents = { "BaseWall", "BaseWallIndestructible", "BaseStructureIndestructible" };
    private static readonly ProtoId<TagPrototype> WallTag = "Wall";

    // На клиенте Destructible отсутствует в реестре компонентов, но доступен в исходных данных прототипа.
    private const string ServerOnlyComponent = "Destructible";

    // SCM-start
    [Dependency] private ISerializationManager _serialization = default!;
    private readonly record struct BreakThreshold(int Damage, SoundSpecifier? Sound);
    private readonly Dictionary<string, List<BreakThreshold>?> _breakThresholds = new();
    private readonly Dictionary<string, bool> _plowable = new();
    // SCM-end

    private List<VehicleSmashRulePrototype>? _rules;
    private readonly Dictionary<string, VehicleSmashRulePrototype?> _resolved = new();
    private readonly HashSet<string> _parents = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<VehicleSmashRulePrototype>() && !args.WasModified<EntityPrototype>())
            return;

        _rules = null;
        _resolved.Clear();
        _breakThresholds.Clear(); // SCM
        _plowable.Clear(); // SCM
    }

    // SCM-start
    public bool IsPlowable(EntityUid uid)
    {
        if (MetaData(uid).EntityPrototype is not { } proto)
            return false;

        if (_plowable.TryGetValue(proto.ID, out var allowed))
            return allowed;

        var structure = GetTags(proto)?.Contains(WallTag) == true;
        foreach (var (id, _) in _proto.EnumerateAllParents<EntityPrototype>(proto.ID, includeSelf: true))
        {
            if (id is "BaseWallIndestructible" or "BaseStructureIndestructible" or "WallPlastitaniumIndestructible" or "BaseWallOutpost")
                return _plowable[proto.ID] = false;

            structure |= id is "BaseWall" or "Girder";
        }

        return _plowable[proto.ID] = (structure || TryGetRule(uid, out _)) &&
            (_net.IsClient ? FindDestructibleMapping(proto.ID) != null : proto.Components.ContainsKey(ServerOnlyComponent));
    }
    // SCM-end

    public bool TryGetRule(EntityUid uid, [NotNullWhen(true)] out VehicleSmashRulePrototype? rule)
    {
        rule = null;
        if (MetaData(uid).EntityPrototype is not { } proto)
            return false;

        if (!_resolved.TryGetValue(proto.ID, out rule))
        {
            rule = Resolve(proto);
            _resolved[proto.ID] = rule;
        }

        return rule != null;
    }

    private VehicleSmashRulePrototype? Resolve(EntityPrototype proto)
    {
        if (!proto.Components.ContainsKey("Damageable") ||
            !_net.IsClient && !proto.Components.ContainsKey(ServerOnlyComponent))
        {
            return null;
        }

        var tags = GetTags(proto);
        if (tags != null && tags.Contains(WallTag))
            return null;

        _parents.Clear();
        foreach (var (id, _) in _proto.EnumerateAllParents<EntityPrototype>(proto.ID, includeSelf: true))
        {
            _parents.Add(id);
        }

        foreach (var never in NeverParents)
        {
            if (_parents.Contains(never))
                return null;
        }

        foreach (var rule in GetRules())
        {
            // SCM-start
            if (!Matches(rule, proto, tags))
                continue;

            return !_net.IsClient || FindDestructibleMapping(proto.ID) != null ? rule : null;
            // SCM-end
        }

        return null;
    }

    // Игнорируемые клиентом компоненты не наследуются при слиянии YAML. Проверяем также
    // абстрактных родителей. Результат Resolve кэшируется до перезагрузки прототипов.
    private MappingDataNode? FindDestructibleMapping(string prototype)
    {
        foreach (var (id, _) in _proto.EnumerateAllParents<EntityPrototype>(prototype, includeSelf: true))
        {
            if (!_proto.TryGetMapping<EntityPrototype>(id, out var mapping) ||
                !mapping.TryGet<SequenceDataNode>("components", out var components))
                continue;

            foreach (var entry in components)
            {
                if (entry is MappingDataNode component &&
                    component.TryGet<ValueDataNode>("type", out var type) && type.Value == ServerOnlyComponent)
                    return component;
            }
        }

        return null;
    }

    // SCM-start
    // Destructible выполняется на сервере. Порядок важен: первый сработавший
    // порог с Destruction прекращает обработку, в том числе при избыточном уроне.
    private List<BreakThreshold>? GetThresholds(EntityUid target)
    {
        if (MetaData(target).EntityPrototype is not { } proto)
            return null;

        if (!_breakThresholds.TryGetValue(proto.ID, out var thresholds))
        {
            thresholds = ResolveDestruction(proto.ID);
            _breakThresholds.Add(proto.ID, thresholds);
        }

        return thresholds;
    }

    public bool CanPredictDestruction(EntityUid target) => GetThresholds(target) is { Count: > 0 };

    public bool TryGetDestruction(EntityUid target, float before, float after, out SoundSpecifier? sound)
    {
        sound = null;
        if (after <= before || GetThresholds(target) is not { } thresholds)
            return false;

        foreach (var threshold in thresholds)
        {
            if (before >= threshold.Damage || after < threshold.Damage)
                continue;

            sound = threshold.Sound;
            return true;
        }

        return false;
    }

    private List<BreakThreshold>? ResolveDestruction(string prototype)
    {
        if (FindDestructibleMapping(prototype) is not { } component ||
            !component.TryGet<SequenceDataNode>("thresholds", out var thresholds))
            return null;

        var result = new List<BreakThreshold>(thresholds.Count);
        foreach (var node in thresholds)
        {
            // Отмена, сложные триггеры и Breakage без удаления остаются серверными.
            if (node is not MappingDataNode threshold ||
                !threshold.TryGet<MappingDataNode>("trigger", out var trigger) || trigger.Tag != "!type:DamageTrigger" ||
                !trigger.TryGet<ValueDataNode>("damage", out var damage) || !int.TryParse(damage.Value, out var amount) ||
                !threshold.TryGet<SequenceDataNode>("behaviors", out var behaviors))
                return null;

            SoundSpecifier? sound = null;
            var destroys = false;
            foreach (var behavior in behaviors)
            {
                if (behavior is MappingDataNode { Tag: "!type:DoActsBehavior" } act &&
                    act.TryGet<SequenceDataNode>("acts", out var acts))
                {
                    foreach (var entry in acts)
                        destroys |= entry is ValueDataNode { Value: "Destruction" };
                }

                if (behavior is not MappingDataNode { Tag: "!type:PlaySoundBehavior" } play)
                    continue;

                if (sound != null || !play.TryGet("sound", out var spec))
                    return null;

                sound = _serialization.Read<SoundSpecifier>(spec, notNullableOverride: true);
            }

            if (!destroys)
                return null;

            result.Add(new BreakThreshold(amount, sound));
        }

        return result;
    }
    // SCM-end

    private List<VehicleSmashRulePrototype> GetRules()
    {
        if (_rules != null)
            return _rules;

        _rules = new List<VehicleSmashRulePrototype>(_proto.EnumeratePrototypes<VehicleSmashRulePrototype>());
        _rules.Sort(static (a, b) =>
        {
            var byPriority = b.Priority.CompareTo(a.Priority);
            return byPriority != 0 ? byPriority : string.CompareOrdinal(a.ID, b.ID);
        });

        return _rules;
    }

    private bool Matches(VehicleSmashRulePrototype rule, EntityPrototype proto, HashSet<ProtoId<TagPrototype>>? tags)
    {
        if (rule.Parents.Count == 0 && rule.Whitelist == null)
            return false;

        if (rule.Parents.Count > 0 && !HasAnyParent(rule.Parents))
            return false;

        if (rule.Whitelist != null && !Passes(rule.Whitelist, proto, tags))
            return false;

        if (HasAnyParent(rule.ExcludeParents))
            return false;

        return rule.Blacklist == null || !Passes(rule.Blacklist, proto, tags);
    }

    private bool HasAnyParent(List<EntProtoId> parents)
    {
        foreach (var parent in parents)
        {
            if (_parents.Contains(parent.Id))
                return true;
        }

        return false;
    }

    private static bool Passes(EntityWhitelist list, EntityPrototype proto, HashSet<ProtoId<TagPrototype>>? tags)
    {
        if (list.Components != null)
        {
            foreach (var name in list.Components)
            {
                var has = proto.Components.ContainsKey(name);
                if (has && !list.RequireAll)
                    return true;

                if (!has && list.RequireAll)
                    return false;
            }
        }

        if (list.Tags != null)
        {
            foreach (var tag in list.Tags)
            {
                var has = tags != null && tags.Contains(tag);
                if (has && !list.RequireAll)
                    return true;

                if (!has && list.RequireAll)
                    return false;
            }
        }

        return list.RequireAll;
    }

    private static HashSet<ProtoId<TagPrototype>>? GetTags(EntityPrototype proto)
    {
        return proto.Components.TryGetValue("Tag", out var entry) && entry.Component is TagComponent tag ? tag.Tags : null;
    }
}
