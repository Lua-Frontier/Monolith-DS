/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Linq;
using Content.Client.Lobby;
using Content.Shared._LuaM.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Preferences;
using Content.Shared.Traits;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Lobby.Traits;

public sealed partial class TraitWarningSystem : EntitySystem
{
    [Dependency] private IClientPreferencesManager _preferences = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private static readonly ProtoId<TraitPrototype>[] WarnedTraits = { "FederationWanted", "Heretic", "Ironman" };
    private readonly HashSet<ProtoId<TraitPrototype>> _confirmed = new();
    private TraitWarningWindow? _window;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ =>
        {
            Close();
            _confirmed.Clear();
        });
    }

    public override void Shutdown()
    {
        Close();
        base.Shutdown();
    }

    public void Close() => _window?.Close();

    public void RequestJoin(Action join)
    {
        if (_window != null)
        {
            _window.MoveToFront();
            return;
        }

        if (_preferences.Preferences?.SelectedCharacter is not HumanoidCharacterProfile profile ||
            _players.LocalSession is not { } player)
            return;

        var selected = WarnedTraits.Where(profile.TraitPreferences.Contains).ToArray();
        var account = player.UserId.ToString();
        var ignored = _config.GetCVar(LuaMCVars.TraitWarningOptOut);
        if (selected.All(_confirmed.Contains) || ignored.Split(',').Contains(account))
        {
            join();
            return;
        }

        var window = new TraitWarningWindow();
        _window = window;
        foreach (var id in selected)
        {
            var name = Loc.GetString(_prototypes.Index(id).Name);
            var description = id.Id == "Ironman" ? "luam-trait-warning-ironman" : "luam-trait-warning-capture";
            window.AddTrait(name, Loc.GetString(description));
        }

        window.OnClose += () => _window = null;
        window.Confirmed += remember =>
        {
            if (!ReferenceEquals(_preferences.Preferences?.SelectedCharacter, profile))
                return;

            _confirmed.UnionWith(selected);
            if (remember)
            {
                _config.SetCVar(LuaMCVars.TraitWarningOptOut, ignored.Length == 0 ? account : $"{ignored},{account}");
                _config.SaveToFile();
            }

            join();
        };
        window.OpenCentered();
    }
}
