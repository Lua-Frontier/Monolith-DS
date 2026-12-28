using System.Numerics;
using Content.Client._SCM.Decals; // SCM
using Content.Client.Actions;
using Content.Client.Decals.Overlays;
using Content.Shared.Actions;
using Content.Shared.Decals;
using Content.Shared.Input; // SCM
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Placement; // SCM
using Robust.Client.Player; // SCM
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map; // SCM
using Robust.Shared.Prototypes;

namespace Content.Client.Decals;

// This is shit and basically a half-rewrite of PlacementManager
// TODO refactor placementmanager so this isnt shit anymore
public sealed partial class DecalPlacementSystem : EntitySystem
{
    [Dependency] private IInputManager _inputManager = default!;
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private InputSystem _inputSystem = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    // SCM-start
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private IPlayerManager _players = default!;
    private DecalPicker _picker = default!;
    private Action<Decal?>? _finishPicking;
    internal bool Picking => _finishPicking != null;
    // SCM-end

    private string? _decalId;
    // SCM-start
    private Color? _tint;
    private Color DecalColor => _tint ?? Color.White;
    // SCM-end
    private Angle _decalAngle = Angle.Zero;
    private bool _snap;
    private int _zIndex;
    private bool _cleanable;

    private bool _active;
    private bool _placing;
    private bool _erasing;

    public (DecalPrototype? Decal, bool Snap, Angle Angle, Color Color) GetActiveDecal()
    {
        // SCM-start
        return _active && !Picking && _decalId != null && _protoMan.TryIndex<DecalPrototype>(_decalId, out var prototype) ?
            (prototype, _snap, _decalAngle, DecalColor) :
            (null, false, Angle.Zero, Color.Wheat);
        // SCM-end
    }

    public override void Initialize()
    {
        base.Initialize();
        _overlay.AddOverlay(new DecalPlacementOverlay(this, _transform, _sprite));

        // SCM-start
        _picker = new DecalPicker(id => _protoMan.HasIndex<DecalPrototype>(id));
        CommandBinds.Builder
            .Bind(ContentKeyFunctions.EditorNextObject, LayerCommand(1))
            .Bind(ContentKeyFunctions.EditorPreviousObject, LayerCommand(-1))
            .BindBefore(EngineKeyFunctions.EditorPlaceObject, new PointerStateInputCmdHandler(
            (session, coords, uid) =>
            {
                if (!_active)
                    return false;

                if (Picking)
                {
                    if (Sample(coords) is { } sample)
                        EndPicking(sample);

                    return true;
                }

                if (_placing || _decalId == null)
                    return false;
                // SCM-end

                _placing = true;

                if (_snap)
                {
                    var newPos = new Vector2(
                        (float) (MathF.Round(coords.X - 0.5f, MidpointRounding.AwayFromZero) + 0.5),
                        (float) (MathF.Round(coords.Y - 0.5f, MidpointRounding.AwayFromZero) + 0.5)
                    );
                    coords = coords.WithPosition(newPos);
                }

                coords = coords.Offset(new Vector2(-0.5f, -0.5f));

                if (!coords.IsValid(EntityManager))
                    return false;

                var decal = new Decal(coords.Position, _decalId, _tint, _decalAngle, _zIndex, _cleanable); // SCM
                RaiseNetworkEvent(new RequestDecalPlacementEvent(decal, GetNetCoordinates(coords)));

                return true;
            },
            (session, coords, uid) =>
            {
                if (!_active)
                    return false;

                _placing = false;
                return true;
            // SCM-start
            }, true), typeof(PlacementManager))
            .BindBefore(EngineKeyFunctions.EditorCancelPlace, new PointerStateInputCmdHandler(
            (session, coords, uid) =>
            {
                if (Picking)
                {
                    EndPicking();
                    return true;
                }
                // SCM-end

                if (!_active || _erasing)
                    return false;

                _erasing = true;

                RaiseNetworkEvent(new RequestDecalRemovalEvent(GetNetCoordinates(coords)));

                return true;
            }, (session, coords, uid) =>
            {
                if (!_active)
                    return false;
                _erasing = false;

                return true;
            }, true), typeof(PlacementManager)).Register<DecalPlacementSystem>(); // SCM

        SubscribeLocalEvent<FillActionSlotEvent>(OnFillSlot);
        SubscribeLocalEvent<PlaceDecalActionEvent>(OnPlaceDecalAction);
    }

    private void OnPlaceDecalAction(PlaceDecalActionEvent args)
    {
        if (args.Handled)
            return;

        if (_transform.GetGrid(args.Target) == null)
            return;

        args.Handled = true;

        if (args.Snap)
        {
            var newPos = new Vector2(
                (float) (MathF.Round(args.Target.X - 0.5f, MidpointRounding.AwayFromZero) + 0.5),
                (float) (MathF.Round(args.Target.Y - 0.5f, MidpointRounding.AwayFromZero) + 0.5)
            );
            args.Target = args.Target.WithPosition(newPos);
        }

        args.Target = args.Target.Offset(new Vector2(-0.5f, -0.5f));

        var decal = new Decal(args.Target.Position, args.DecalId, args.Color, Angle.FromDegrees(args.Rotation), args.ZIndex, args.Cleanable);
        RaiseNetworkEvent(new RequestDecalPlacementEvent(decal, GetNetCoordinates(args.Target)));
    }

    private void OnFillSlot(FillActionSlotEvent ev)
    {
        if (!_active || _placing || Picking) // SCM
            return;

        if (ev.Action != null)
            return;

        if (_decalId == null || !_protoMan.TryIndex<DecalPrototype>(_decalId, out var decalProto))
            return;

        var actionEvent = new PlaceDecalActionEvent()
        {
            DecalId = _decalId,
            Color = DecalColor, // SCM
            Rotation = _decalAngle.Degrees,
            Snap = _snap,
            ZIndex = _zIndex,
            Cleanable = _cleanable,
        };

        var actionId = Spawn(null);
        AddComp(actionId, new WorldTargetActionComponent
        {
            // non-unique actions may be considered duplicates when saving/loading.
            Icon = decalProto.Sprite,
            Repeat = true,
            ClientExclusive = true,
            CheckCanAccess = false,
            CheckCanInteract = false,
            Range = -1,
            Event = actionEvent,
            IconColor = DecalColor, // SCM
        });

        _metaData.SetEntityName(actionId, $"{_decalId} ({DecalColor.ToHex()}, {(int) _decalAngle.Degrees})"); // SCM

        ev.Action = actionId;
    }

    public override void Shutdown()
    {
        SetActive(false); // SCM
        base.Shutdown();

        _overlay.RemoveOverlay<DecalPlacementOverlay>();
        CommandBinds.Unregister<DecalPlacementSystem>();
    }

    // SCM-start
    public void UpdateDecalInfo(string id, Color color, float rotation, bool snap, int zIndex, bool cleanable)
        => SetBrush(id, color, Angle.FromDegrees(rotation), snap, zIndex, cleanable);

    internal void SetBrush(string id, Color? color, Angle angle, bool snap, int zIndex, bool cleanable)
    {
        _decalId = id;
        _tint = color;
        _decalAngle = angle;
        _snap = snap;
        _zIndex = zIndex;
        _cleanable = cleanable;
    }

    public void SetActive(bool active)
    {
        EndPicking();
        _placing = _erasing = false;
        if (!_active && !active)
            return;

        _active = active;
        if (_active)
            _inputManager.Contexts.SetActiveContext("editor");
        else if (_players.LocalEntity is { } player && Exists(player))
            _inputSystem.SetEntityContextActive();
        else if (_inputManager.Contexts.ActiveContext.Name == "editor")
            _inputManager.Contexts.SetActiveContext("common");
    }

    internal void BeginPicking(Action<Decal?> finish)
    {
        EndPicking();
        _finishPicking = finish;
    }

    internal void EndPicking(Decal? sample = null)
    {
        if (_finishPicking is not { } finish)
            return;

        _finishPicking = null;
        _picker.Reset();
        finish(sample);
    }

    private PointerStateInputCmdHandler LayerCommand(int step)
        => new((_, coords, _) =>
        {
            if (Picking)
                Sample(coords, step);

            return true;
        }, (_, _, _) => true, outsidePrediction: true);

    // Resolve the command itself, even when no frame was drawn since the last pointer move.
    private Decal? Sample(EntityCoordinates coords, int step = 0)
    {
        if (_transform.IsValid(coords) &&
            _maps.TryFindGridAt(_transform.ToMapCoordinates(coords), out var grid, out _))
            return Sample(grid, _transform.WithEntityId(coords, grid).Position, step);

        _picker.Reset();
        return null;
    }

    internal Decal? Sample(EntityUid grid, Vector2 position, int step = 0)
    {
        if (TryComp<DecalGridComponent>(grid, out var component))
            return _picker.Pick(grid, component.ChunkCollection.ChunkCollection, position, step);

        _picker.Reset();
        return null;
    }
    // SCM-end
}
