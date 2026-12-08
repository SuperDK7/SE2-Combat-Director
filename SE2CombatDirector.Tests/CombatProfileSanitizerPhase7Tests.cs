using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Serialization;
using SE2CombatDirector.Contracts.Threat;
using SE2CombatDirector.Contracts.Validation;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class CombatProfileSanitizerPhase7Tests
{
    [Fact]
    public void LegacyV1ProfileJsonMissingPhase7Sections_DeserializesCleanlyWithSafeDefaults()
    {
        const string legacyJson = """
            {
              "schemaVersion": 1,
              "presetId": "legacy-custom",
              "profileName": "Legacy V1"
            }
            """;

        var deserialized = CombatJsonOptions.DeserializeProfile(legacyJson);
        Assert.NotNull(deserialized);

        var report = CombatProfileSanitizer.SanitizeWithReport(deserialized);
        Assert.Empty(report.Warnings);
        Assert.NotNull(report.Profile.Operations);
        Assert.NotNull(report.Profile.Campaign);
        Assert.NotNull(report.Profile.Audio);
        Assert.False(report.Profile.Operations.Convoys.Enabled);
        Assert.False(report.Profile.Campaign.Wingman.Enabled);
        Assert.Equal(CombatMusicMode.VanillaDefault, report.Profile.Audio.MusicMode);
    }

    [Fact]
    public void Sanitizer_ClampsOutOfRangePhase7ValuesAndRecordsWarnings()
    {
        var dirty = new CombatDirectorProfile
        {
            Operations = new WorldOperationsSettings
            {
                EnemyBunkers = new EnemyBunkerSettings { MaxActiveBunkers = 99 },
                GridCapture = new GridCaptureSettings { CaptureRadiusMeters = 0.2 },
                NightStealth = new NightStealthSettings
                {
                    NightStalkSpeedMultiplier = StatSetting.Fixed(10.0),
                    GuardFlashlightConeDegrees = StatSetting.Fixed(2.0)
                }
            },
            Campaign = new AlliesAndCampaignSettings
            {
                Wingman = new WingmanSettings { Callsign = "   " },
                Nemesis = new NemesisSystemSettings { RetreatHealthThresholdPercent = 95.0 }
            },
            Audio = new TacticalAudioSettings { CompanionMusicVolumePercent = 250.0 }
        };

        var result = CombatProfileSanitizer.SanitizeWithReport(dirty);
        Assert.Equal(5, result.Profile.Operations.EnemyBunkers.MaxActiveBunkers);
        Assert.Equal(2.0, result.Profile.Operations.GridCapture.CaptureRadiusMeters);
        Assert.Equal(1.5, result.Profile.Operations.NightStealth.NightStalkSpeedMultiplier.Value);
        Assert.Equal(10.0, result.Profile.Operations.NightStealth.GuardFlashlightConeDegrees.Value);
        Assert.Equal("Valkyrie-1", result.Profile.Campaign.Wingman.Callsign);
        Assert.Equal(50.0, result.Profile.Campaign.Nemesis.RetreatHealthThresholdPercent);
        Assert.Equal(100.0, result.Profile.Audio.CompanionMusicVolumePercent);
        Assert.True(result.Warnings.Count >= 5);
    }

    [Fact]
    public void ThreatRatingCalculator_PreservesVanillaAndProtocolRamboAnchorScores()
    {
        var vanilla = ThreatRatingCalculator.Evaluate(SE2CombatDirector.Contracts.Presets.BuiltInCombatPresets.VanillaStandard);
        var rambo = ThreatRatingCalculator.Evaluate(SE2CombatDirector.Contracts.Presets.BuiltInCombatPresets.ProtocolRambo);

        Assert.Equal(8, vanilla.Score);
        Assert.Equal(100, rambo.Score);
    }
}
