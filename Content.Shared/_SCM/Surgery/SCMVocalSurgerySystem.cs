using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared._Shitmed.Medical.Surgery.Tools;
using Content.Shared.Body.Components; // SCM
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Corvax.TTS;
using Content.Shared.Speech; // SCM
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Surgery;

[RegisterComponent, NetworkedComponent]
public sealed partial class SCMTongueComponent : Component, ISurgeryToolComponent
{
    public string ToolName => "Tongue";
    public bool? Used { get; set; }
    public float Speed { get; set; } = 1f;
}

[Serializable, NetSerializable]
public enum SCMVocalOperation : byte
{
    None, RemoveTongue, OpenThroat, DamageCords, RepairCords, TuneCords, CloseThroat, AttachTongue,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class SCMVocalCordsComponent : Component
{
    [AutoNetworkedField] public bool Damaged;
    [AutoNetworkedField] public bool Open;
    [AutoNetworkedField] public SCMVocalOperation Operation;
    [AutoNetworkedField] public int Step;
    [AutoNetworkedField] public string? Voice;
}

[RegisterComponent]
public sealed partial class SCMVocalSurgeryComponent : Component
{
    [DataField(required: true)] public SCMVocalOperation Operation;
}

[RegisterComponent]
public sealed partial class SCMVocalStepComponent : Component
{
    [DataField(required: true)] public int Index;
    [DataField] public bool Final;
}

[Serializable, NetSerializable]
public sealed class SCMChooseVoiceMessage(NetEntity head, string voice) : BoundUserInterfaceMessage
{
    public readonly NetEntity Head = head;
    public readonly string Voice = voice;
}

public sealed class SCMVocalSurgerySystem : EntitySystem
{
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<BodyComponent, SpeakAttemptEvent>(OnSpeakAttempt); // SCM
        SubscribeLocalEvent<SCMVocalSurgeryComponent, SurgeryValidEvent>(OnValid);
        SubscribeLocalEvent<SCMVocalStepComponent, SurgeryStepCompleteCheckEvent>(OnCheck);
        SubscribeLocalEvent<SCMVocalStepComponent, SurgeryStepEvent>(OnStep);
    }

    // SCM-start
    private void OnSpeakAttempt(Entity<BodyComponent> ent, ref SpeakAttemptEvent args)
    {
        foreach (var (uid, head) in _body.GetBodyChildrenOfType(ent.Owner, BodyPartType.Head, ent.Comp))
        {
            if (head.Organs.ContainsKey("tongue") && !HasTongue(uid, head))
            {
                args.Cancel();
                return;
            }
        }
    }

    private bool HasTongue(EntityUid uid, BodyPartComponent head)
        => _body.TryGetBodyPartOrgans(uid, typeof(SCMTongueComponent), out var organs, head) && organs.Count > 0;
    // SCM-end

    private void OnValid(Entity<SCMVocalSurgeryComponent> ent, ref SurgeryValidEvent args)
    {
        if (!TryComp<BodyPartComponent>(args.Part, out var head) || head.Body != args.Body ||
            head.PartType != BodyPartType.Head || !head.Organs.ContainsKey("tongue"))
        {
            args.Cancelled = true;
            return;
        }

        TryComp<SCMVocalCordsComponent>(args.Part, out var cords);
        var op = ent.Comp.Operation;
        var open = cords?.Open == true;
        var busy = cords != null && cords.Operation != SCMVocalOperation.None && cords.Operation != op;
        var tongue = HasTongue(args.Part, head); // SCM
        args.Cancelled |= op switch
        {
            SCMVocalOperation.RemoveTongue => busy || open || !tongue,
            SCMVocalOperation.AttachTongue => busy || open,
            SCMVocalOperation.OpenThroat => busy || open || tongue,
            SCMVocalOperation.CloseThroat => !open,
            SCMVocalOperation.DamageCords => busy || !open || cords?.Damaged == true,
            SCMVocalOperation.RepairCords => busy || !open || cords?.Damaged != true,
            SCMVocalOperation.TuneCords => busy || !open || !HasComp<TTSComponent>(args.Body),
            _ => true,
        };
    }

    private void OnCheck(Entity<SCMVocalStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        args.Cancelled |= !TryComp<SCMVocalCordsComponent>(args.Part, out var cords)
            || cords.Operation != Comp<SCMVocalSurgeryComponent>(args.Surgery).Operation
            || cords.Step <= ent.Comp.Index;
    }

    private void OnStep(Entity<SCMVocalStepComponent> ent, ref SurgeryStepEvent args)
    {
        var op = Comp<SCMVocalSurgeryComponent>(args.Surgery).Operation;
        var cords = EnsureComp<SCMVocalCordsComponent>(args.Part);
        if ((cords.Operation == op ? cords.Step : 0) != ent.Comp.Index)
            return;

        if (ent.Comp.Final)
        {
            switch (op)
            {
                case SCMVocalOperation.OpenThroat:
                case SCMVocalOperation.CloseThroat:
                    cords.Open = op == SCMVocalOperation.OpenThroat;
                    break;
                case SCMVocalOperation.DamageCords:
                case SCMVocalOperation.RepairCords:
                    cords.Damaged = op == SCMVocalOperation.DamageCords;
                    break;
                case SCMVocalOperation.TuneCords:
                    if (cords.Voice is not { } id || !_prototypes.TryIndex<TTSVoicePrototype>(id, out var voice)
                        || !voice.RoundStart || !TryComp<TTSComponent>(args.Body, out var tts))
                        return;
                    tts.VoicePrototypeId = id;
                    break;
            }
        }

        cords.Operation = ent.Comp.Final ? SCMVocalOperation.None : op;
        cords.Step = ent.Comp.Final ? 0 : ent.Comp.Index + 1;
        cords.Voice = null;
        Dirty(args.Part, cords);
    }
}
