using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared.Body.Part;
using Content.Shared.Hands.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Autodoc;

[Serializable, NetSerializable, DataDefinition]
public sealed partial class AutodocProgram
{
    [DataField]
    public List<IAutodocStep> Steps = new();

    [DataField]
    public bool SkipFailed;

    [DataField]
    public string Title = string.Empty;
}

[ImplicitDataDefinitionForInheritors]
public partial interface IAutodocStep
{
    string Title(IPrototypeManager protoMan);

    bool Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc);

    bool Validate(Entity<AutodocComponent> ent, SharedAutodocSystem autodoc)
    {
        return true;
    }
}

[Serializable, NetSerializable]
public sealed partial class SurgeryAutodocStep : IAutodocStep
{
    [DataField(required: true)]
    public BodyPartType Part;

    [DataField]
    public BodyPartSymmetry? Symmetry;

    [DataField(required: true)]
    public EntProtoId<SurgeryComponent> Surgery;

    string IAutodocStep.Title(IPrototypeManager protoMan)
    {
        var name = protoMan.TryIndex(Surgery, out var proto) ? proto.Name : Surgery.Id;
        var part = Loc.GetString($"autodoc-body-part-{Part}");
        if (Symmetry is { } symmetry)
            part = Loc.GetString("autodoc-body-part-with-symmetry", ("part", part), ("symmetry", Loc.GetString($"autodoc-body-symmetry-{symmetry}")));

        return Loc.GetString("autodoc-program-step-surgery", ("part", part), ("name", name));
    }

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        var patient = autodoc.GetPatientOrThrow((ent.Owner, ent.Comp1));
        if (autodoc.FindPart(patient, Part, Symmetry) is not { } part)
            throw new AutodocError("body-part");

        if (!autodoc.StartSurgeryOrThrow((ent.Owner, ent.Comp1), patient, part, Surgery))
            throw new AutodocError("surgery-impossible");

        return false;
    }

    bool IAutodocStep.Validate(Entity<AutodocComponent> ent, SharedAutodocSystem autodoc)
    {
        return autodoc.IsSurgery(Surgery);
    }
}

[Serializable, NetSerializable]
public sealed partial class GrabItemAutodocStep : IAutodocStep
{
    [DataField(required: true)]
    public string Name = string.Empty;

    string IAutodocStep.Title(IPrototypeManager protoMan)
        => Loc.GetString("autodoc-program-step-grab-item", ("name", Name));

    bool IAutodocStep.Validate(Entity<AutodocComponent> ent, SharedAutodocSystem autodoc)
    {
        return !string.IsNullOrEmpty(Name) && Name.Length <= 100;
    }

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        if (autodoc.FindItem(ent, Name) is not { } item)
            throw new AutodocError("item-unavailable");

        autodoc.GrabItemOrThrow(ent, item);
        return true;
    }
}

[Serializable, NetSerializable]
public abstract partial class GrabAnyItemAutodocStep : IAutodocStep
{
    public abstract EntityWhitelist Whitelist { get; }

    public abstract LocId Name { get; }

    string IAutodocStep.Title(IPrototypeManager protoMan)
        => Loc.GetString("autodoc-program-step-grab-any", ("name", Loc.GetString(Name)));

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        if (autodoc.FindItem(ent, Whitelist) is not { } item)
            throw new AutodocError("item-unavailable");

        autodoc.GrabItemOrThrow(ent, item);
        return true;
    }
}

[Serializable, NetSerializable]
public sealed partial class GrabAnyOrganAutodocStep : GrabAnyItemAutodocStep
{
    private static readonly EntityWhitelist OrganWhitelist = new() { Components = ["Organ"] };

    public override EntityWhitelist Whitelist => OrganWhitelist;

    public override LocId Name => "autodoc-item-organ";
}

[Serializable, NetSerializable]
public sealed partial class GrabAnyBodyPartAutodocStep : GrabAnyItemAutodocStep
{
    private static readonly EntityWhitelist PartWhitelist = new() { Components = ["BodyPart"] };

    public override EntityWhitelist Whitelist => PartWhitelist;

    public override LocId Name => "autodoc-item-part";
}

[Serializable, NetSerializable]
public sealed partial class StoreItemAutodocStep : IAutodocStep
{
    string IAutodocStep.Title(IPrototypeManager protoMan)
        => Loc.GetString("autodoc-program-step-store-item");

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        autodoc.StoreItemOrThrow(ent);
        return true;
    }
}

[Serializable, NetSerializable]
public sealed partial class SetLabelAutodocStep : IAutodocStep
{
    [DataField(required: true)]
    public string Label = string.Empty;

    string IAutodocStep.Title(IPrototypeManager protoMan)
        => Loc.GetString("autodoc-program-step-set-label", ("label", Label));

    bool IAutodocStep.Validate(Entity<AutodocComponent> ent, SharedAutodocSystem autodoc)
    {
        return !string.IsNullOrEmpty(Label) && Label.Length <= 20;
    }

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        var item = autodoc.GetHeldOrThrow(ent);
        autodoc.LabelItem(item, Label);
        return true;
    }
}

[Serializable, NetSerializable]
public sealed partial class WaitAutodocStep : IAutodocStep
{
    [DataField(required: true)]
    public int Length;

    string IAutodocStep.Title(IPrototypeManager protoMan)
        => Loc.GetString("autodoc-program-step-wait", ("length", Length));

    bool IAutodocStep.Validate(Entity<AutodocComponent> ent, SharedAutodocSystem autodoc)
    {
        return Length > 0 && Length <= 30;
    }

    bool IAutodocStep.Run(Entity<AutodocComponent, HandsComponent> ent, SharedAutodocSystem autodoc)
    {
        autodoc.Say(ent, Loc.GetString("autodoc-waiting"));
        autodoc.DelayUpdate(ent, TimeSpan.FromSeconds(Length));
        return true;
    }
}
