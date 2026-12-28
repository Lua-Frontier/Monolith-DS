namespace Content.Server._SCM.CrewManifest;

internal enum ManifestFaction
{
    MMC,
    TSF,
    USSP,
    ViperGroup,
    Nordfall,
    ColossCentral,
    MedicalCenter,
}

internal static class ManifestJobs
{
    private static readonly Dictionary<string, ManifestFaction> Jobs = new()
    {
        ["MMCLiason"] = ManifestFaction.MMC,
        ["MMCSecurity"] = ManifestFaction.MMC,
        ["MMCEmployee"] = ManifestFaction.MMC,

        ["Sheriff"] = ManifestFaction.TSF,
        ["Bailiff"] = ManifestFaction.TSF,
        ["SeniorOfficer"] = ManifestFaction.TSF,
        ["Brigmedic"] = ManifestFaction.TSF,
        ["Deputy"] = ManifestFaction.TSF,
        ["TsfEngineer"] = ManifestFaction.TSF,
        ["TsfBorg"] = ManifestFaction.TSF,

        ["USSPCommissar"] = ManifestFaction.USSP,
        ["USSPSergeant"] = ManifestFaction.USSP,
        ["USSPRifleman"] = ManifestFaction.USSP,

        ["VGCommander"] = ManifestFaction.ViperGroup,
        ["VGLieutenant"] = ManifestFaction.ViperGroup,
        ["VGInfanteer"] = ManifestFaction.ViperGroup,

        ["PirateCaptain"] = ManifestFaction.Nordfall,
        ["PirateFirstMate"] = ManifestFaction.Nordfall,
        ["PDVDenasvar"] = ManifestFaction.Nordfall,
        ["PDVInfiltrator"] = ManifestFaction.Nordfall,
        ["Pirate"] = ManifestFaction.Nordfall,
        ["PdvBorg"] = ManifestFaction.Nordfall,

        ["StationRepresentative"] = ManifestFaction.ColossCentral,
        ["SCMMarshal"] = ManifestFaction.ColossCentral,
        ["SecurityGuard"] = ManifestFaction.ColossCentral,
        ["CCServiceWorker"] = ManifestFaction.ColossCentral,
        ["DeliveryCourier"] = ManifestFaction.ColossCentral,

        ["DirectorOfCare"] = ManifestFaction.MedicalCenter,
        ["SCMLeadParamedic"] = ManifestFaction.MedicalCenter,
        ["MdMedic"] = ManifestFaction.MedicalCenter,
    };

    public static bool TryGetFaction(string job, out ManifestFaction faction)
        => Jobs.TryGetValue(job, out faction);
}
