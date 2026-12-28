using Robust.Shared.Audio;

namespace Content.Server._NF.Construction.Components;

[RegisterComponent]
public sealed partial class PartExchangerComponent : Component
{
    /// <summary>
    /// How long it takes to exchange the parts
    /// </summary>
    [DataField("exchangeDuration")]
    public float ExchangeDuration = 3;

    // SCM-start
    [DataField]
    public float? RemoteRange;

    [DataField]
    public bool BypassPanel;

    public ThrusterExchange? Exchange;
    // SCM-end

    [DataField("exchangeSound")]
    public SoundSpecifier ExchangeSound = new SoundPathSpecifier("/Audio/Items/rped.ogg");

    public EntityUid? AudioStream;
}

// SCM-start
public sealed class ThrusterExchange(EntityUid grid, Queue<EntityUid> engines)
{
    public readonly EntityUid Grid = grid;
    public readonly Queue<EntityUid> Engines = engines;
    public readonly int Total = engines.Count;
    public int Completed;
    public Content.Shared.DoAfter.DoAfterId? Id;
}
// SCM-end
