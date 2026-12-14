/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Client.Shuttles.UI;
using Content.Client.UserInterface.Controls;
using Content.Shared._LuaM.CCVar;
using Content.Shared._LuaM.Shuttles;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Shuttles.UI;

[UsedImplicitly]
public sealed class NoFlyConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    protected override void Open()
    {
        base.Open();
        var window = this.CreateWindow<NoFlyConsoleWindow>();
        window.Setup(Owner, message => SendMessage(message));
    }
}

public sealed partial class NoFlyConsoleWindow : FancyWindow
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly MapScreen _map = new();
    private readonly Label _position = new();
    private readonly Label _status = new();
    private readonly Button _declare = new();
    private readonly Label _duration = new();
    private NoFlyFaction _faction;
    private int _minutes = NoFlyZoneComponent.MinMinutes;

    public NoFlyConsoleWindow()
    {
        IoCManager.InjectDependencies(this);
        MinSize = new Vector2(640, 540);
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 6 };
        ContentsContainer.AddChild(body);
        body.AddChild(new Label { Text = Loc.GetString("no-fly-help") });
        body.AddChild(_map);
        body.AddChild(_position);
        body.AddChild(_status);
        var row = new BoxContainer { SeparationOverride = 8 };
        body.AddChild(row);
        var decrease = new Button { Text = "РІв‚¬вЂ™" };
        var increase = new Button { Text = "+" };
        row.AddChild(decrease);
        row.AddChild(_duration);
        row.AddChild(increase);
        row.AddChild(_declare);
        _declare.HorizontalExpand = true;
        _declare.Text = Loc.GetString("no-fly-declare");
        decrease.OnPressed += _ => SetDuration(_minutes - 1);
        increase.OnPressed += _ => SetDuration(_minutes + 1);
        SetDuration(_minutes);
    }

    private void SetDuration(int value)
    {
        _minutes = Math.Clamp(value, NoFlyZoneComponent.MinMinutes, NoFlyZoneComponent.MaxMinutes);
        _duration.Text = Loc.GetString("no-fly-duration", ("minutes", _minutes));
    }

    public void Setup(EntityUid console, Action<DeclareNoFlyZoneMessage> send)
    {
        _faction = _entities.GetComponent<NoFlyConsoleComponent>(console).Faction;
        Title = Loc.GetString(_faction == NoFlyFaction.Tsf ? "ent-LuaMNoFlyConsoleTsf" : "ent-LuaMNoFlyConsoleNordfall");
        var coords = _entities.System<SharedTransformSystem>().GetMapCoordinates(console);
        _map.SetupZoneMap(console, _entities.GetComponent<TransformComponent>(console).GridUid, coords);
        _declare.OnPressed += _ => send(new DeclareNoFlyZoneMessage(_map.ZoneCenter, _minutes));
    }

    private static string FormatRemaining(TimeSpan time)
    {
        var seconds = (int) Math.Ceiling(time.TotalSeconds);
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        var center = _map.ZoneCenter.Position;
        _position.Text = Loc.GetString("no-fly-center", ("x", (int) center.X), ("y", (int) center.Y));
        var cooldown = _config.GetCVar(LuaMCVars.NoFlyCooldown);
        var remaining = NoFlyZoneComponent.Cooldown - _entities.System<SharedGameTicker>().RoundDuration();
        if (cooldown && remaining > TimeSpan.Zero)
        {
            _map.SetZonePreview(null);
            _declare.Disabled = true;
            _status.Text = Loc.GetString("no-fly-initial", ("ready", FormatRemaining(remaining)));
            return;
        }

        var now = _timing.CurTime;
        var query = _entities.EntityQueryEnumerator<NoFlyZoneComponent>();
        while (cooldown && query.MoveNext(out _, out var zone))
        {
            if (zone.Faction != _faction || zone.ReadyAt <= now)
                continue;

            _map.SetZonePreview(null);
            _declare.Disabled = true;
            _status.Text = Loc.GetString("no-fly-cooldown",
                ("active", (zone.EndsAt > now ? zone.EndsAt - now : TimeSpan.Zero).ToString(@"mm\:ss")),
                ("ready", FormatRemaining(zone.ReadyAt - now)));
            return;
        }

        _map.SetZonePreview(_faction);
        _declare.Disabled = false;
        _status.Text = Loc.GetString(cooldown ? "no-fly-ready" : "no-fly-no-cooldown");
    }
}
