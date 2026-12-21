using Content.Server._LuaM.Shuttles;
using Content.Server.Administration.Managers;
using Content.Server.Popups;
using Content.Shared._LuaM.Shuttles.WallStyle;
using Content.Shared._LuaM.SprayPainter;
using Content.Shared.Administration;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Tag;
using Content.Shared.Verbs;
using Robust.Server.Audio;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Server._LuaM.SprayPainter;

public sealed partial class AdminSprayPainterSystem : EntitySystem
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private WallStyleSystem _styles = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private AudioSystem _audio = default!;

    [Dependency] private TransformSystem _transform = default!;

    private static readonly ProtoId<TagPrototype> WallTag = "Wall";
    private static readonly SoundSpecifier Spray = new SoundPathSpecifier("/Audio/Effects/spray2.ogg");

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AdminSprayPainterComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<AdminSprayPainterComponent, GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<AdminSprayPainterComponent, AfterInteractEvent>(OnPaint);
    }

    private void OnExamined(Entity<AdminSprayPainterComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(ent.Comp.Style is { } style
            ? Loc.GetString("admin-painter-examine-faction", ("faction", FactionMarkup(style.Id)))
            : ResetLabel(ent.Comp.WholeGrid));
        args.PushText(ModeLabel(ent.Comp.WholeGrid));
    }

    private string FactionMarkup(string style)
    {
        var name = FormattedMessage.EscapeText(style);
        return AdminSprayPainterComponent.FactionColor(_proto, style) is { } color
            ? $"[color={color.ToHex()}]{name}[/color]"
            : name;
    }

    private string ModeLabel(bool wholeGrid) =>
        Loc.GetString(wholeGrid ? "admin-painter-grid" : "admin-painter-single");

    private string ResetLabel(bool wholeGrid) =>
        Loc.GetString(wholeGrid ? "admin-painter-clear-grid" : "admin-painter-reset");

    private void OnVerbs(Entity<AdminSprayPainterComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !_admins.HasAdminFlag(args.User, AdminFlags.Spawn))
            return;

        var user = args.User;
        var verbs = args.Verbs;
        AddMode(false);
        AddMode(true);

        foreach (var style in _proto.EnumeratePrototypes<WallStylePrototype>())
            AddStyle(style.ID);

        AddStyle(null);

        void AddMode(bool wholeGrid)
        {
            var label = ModeLabel(wholeGrid);
            verbs.Add(new Verb
            {
                Text = label,
                Icon = ChoiceIcon(ent.Comp.WholeGrid == wholeGrid),
                Priority = 1,
                Act = () =>
                {
                    ent.Comp.WholeGrid = wholeGrid;
                    _popup.PopupEntity(label, user, user);
                },
            });
        }

        void AddStyle(ProtoId<WallStylePrototype>? style)
        {
            var label = style is { } selected
                ? Loc.GetString("admin-painter-style", ("style", FactionMarkup(selected.Id)))
                : ResetLabel(ent.Comp.WholeGrid);
            verbs.Add(new Verb
            {
                Text = label,
                Icon = ChoiceIcon(ent.Comp.Style == style),
                Act = () =>
                {
                    ent.Comp.Style = style;
                    Dirty(ent);
                    _popup.PopupEntity(FormattedMessage.RemoveMarkupPermissive(label), user, user);
                },
            });
        }
    }

    private static SpriteSpecifier ChoiceIcon(bool selected) => new SpriteSpecifier.Texture(new ResPath(selected
        ? "/Textures/_LuaM/Interface/CheckBox/checked.png"
        : "/Textures/_LuaM/Interface/CheckBox/unchecked.png"));

    private void OnPaint(Entity<AdminSprayPainterComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || (!ent.Comp.WholeGrid && args.Target == null) ||
            !_admins.HasAdminFlag(args.User, AdminFlags.Spawn))
            return;

        args.Handled = true;
        if (ent.Comp.WholeGrid)
        {
            if (!TryPaintGrid(args.Target, args.ClickLocation, ent.Comp.Style))
            {
                _popup.PopupEntity(Loc.GetString("admin-painter-no-grid"), args.User, args.User);
                return;
            }
        }
        else if (args.Target is { } target && !TryPaint(target, ent.Comp.Style))
        {
            _popup.PopupEntity(Loc.GetString("admin-painter-unsupported"), target, args.User);
            return;
        }

        _audio.PlayPvs(Spray, ent);
    }

    public bool TryPaintGrid(EntityUid? target, EntityCoordinates location, ProtoId<WallStylePrototype>? selected)
    {
        var grid = target is { } uid ? Transform(uid).GridUid : _transform.GetGrid(location);
        if (grid is not { } gridUid)
            return false;

        // Local paint takes precedence over the grid style, so clear it even when reapplying the same style.
        var children = Transform(gridUid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (HasComp<WallStyleComponent>(child))
                _styles.SetStyle(child, null);
        }

        _styles.SetStyle(gridUid, selected);
        return true;
    }

    public bool TryPaint(EntityUid target, ProtoId<WallStylePrototype>? selected)
    {
        if (Transform(target).GridUid == target || MetaData(target).EntityPrototype is not { } prototype)
            return false;

        // A painted wall can switch factions directly. Other structures can have
        // different sprite support per faction, so keep checking those on repaint.
        var painted = HasComp<WallStyleComponent>(target);
        if (selected == null && !painted)
            return false;

        if (selected is { } style && (!painted || !_tags.HasTag(target, WallTag)))
        {
            // Sprite and IconSmooth are client-only. Check their inherited prototype data.
            var data = _proto.GetPrototypeData(prototype);
            if (!data.ContainsKey("IconSmooth") ||
                !data.TryGetValue("Sprite", out var sprite) ||
                !sprite.TryGet<ValueDataNode>("sprite", out var path) ||
                !_proto.Index(style).Walls.ContainsKey(new ResPath(path.Value)))
                return false;
        }

        _styles.SetStyle(target, selected);
        return true;
    }
}
