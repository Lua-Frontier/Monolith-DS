#nullable enable
using Content.Shared.CCVar;

namespace Content.IntegrationTests;

// Partial class containing test cvars
// This could probably be merged into the main file, but I'm keeping it separate to reduce
// conflicts for forks.
public static partial class PoolManager
{
    public static readonly (string cvar, string value)[] TestCvars =
    {
        // @formatter:off
        (CCVars.DatabaseSynchronous.Name,     "true"),
        (CCVars.DatabaseSqliteDelay.Name,     "0"),
        (CCVars.HolidaysEnabled.Name,         "false"),
        (CCVars.GameMap.Name,                 TestMap),
        (CCVars.AdminLogsQueueSendDelay.Name, "0"),
        (CCVars.NPCMaxUpdates.Name,           "999999"),
        (CCVars.GameRoleTimers.Name,          "false"),
        (CCVars.GameRoleWhitelist.Name,       "false"),
        (CCVars.GridFill.Name,                "false"),
        (CCVars.PreloadGrids.Name,            "false"),
        (CCVars.ArrivalsShuttles.Name,        "false"),
        (CCVars.EmergencyShuttleEnabled.Name, "false"),
        (CCVars.ProcgenPreload.Name,          "false"),
        (CCVars.WorldgenEnabled.Name,         "false"),
        (CCVars.GatewayGeneratorEnabled.Name, "false"),
        (CCVars.GameDummyTicker.Name, "true"),
        (CCVars.GameLobbyEnabled.Name, "false"),
        (CCVars.ConfigPresetDevelopment.Name, "false"),
        (CCVars.AdminLogsEnabled.Name, "false"),
        (CCVars.AutosaveEnabled.Name, "false"),
        (CCVars.InteractionRateLimitCount.Name, "9999999"),
        (CCVars.InteractionRateLimitPeriod.Name, "0.1"),
        (CCVars.MovementMobPushing.Name, "false"),
        (CCVars.GameLobbyDefaultPreset.Name, "secret"), // Frontier: Adventure takes ages, default to secret
        (CCVars.StaticStorageUI.Name, "true"),// Frontier: causes storage test failures
        // -- Иначе первый же рестарт сыгранного раунда выключает тестовый сервер и ломает пул пар
        (CCVars.ServerRestartOnRoundEnd.Name, "false"), // SCM
        (Content.Shared._SCM.Performance.PerformanceCVars.SlowTickThresholdMs.Name, "0"), // SCM
        ("wg.planet_site_stash", "false"), // WOLFGATE(Dormancy): tests look at a formed world's sites with nobody near
        ("wg.caverns", "false"), // WOLFGATE(Caverns): tests that want a cavern turn caverns on themselves
        (Content.Shared._SCM.CCVar.SCMCVars.PlanetVerda.Name, "false"), // SCM: on by default for live servers; tests that want Verda turn it on
        (Content.Shared._SCM.CCVar.SCMCVars.PlanetNeris.Name, "false"), // SCM
        (Content.Shared._SCM.CCVar.SCMCVars.ZLevelsGridNetworks.Name, "false"), // SCM: the same, planet tests turn it on with Verda
        (CCVars.StorageLimit.Name, "1")// Frontier: test failures with multiple storage
    };
}
