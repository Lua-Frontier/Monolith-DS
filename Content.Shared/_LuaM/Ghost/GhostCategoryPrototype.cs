using Content.Shared._NF.Shipyard;
using Content.Shared.NPC.Prototypes;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Ghost;

// -- Секция в окнах телепорта призрака и гостролей
[Prototype("luamGhostCategory")]
public sealed partial class GhostCategoryPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public Color Color;

    // -- Порядок секций. Если роль подходит под несколько категорий одного вида, её забирает категория с меньшим order
    [DataField]
    public int Order;

    [DataField]
    public List<ProtoId<DepartmentPrototype>> Departments = new();

    // -- Явное указание должности важнее отделов
    [DataField]
    public List<ProtoId<JobPrototype>> Jobs = new();

    // -- Только для гостролей: NPC-фракция сущности роли
    [DataField]
    public List<ProtoId<NpcFactionPrototype>> Factions = new();

    // -- Только для гостролей: компонент на сущности роли (имя как в YAML)
    [DataField]
    public List<string> Components = new();

    // -- Только для гостролей: mind-роль, которую выдаёт гостроль
    [DataField]
    public List<EntProtoId> MindRoles = new();

    // -- Только для телепорта: группа верфи купленного корабля
    [DataField]
    public List<ShipyardConsoleUiKey> ShipyardGroups = new();
}
