using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Presets;
using SE2CombatDirector.Contracts.Profiles;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class TacticalVocalCatalogTests
{
    [Fact]
    public void Catalog_ProvidesOver110UniqueLines_WithFemaleForwardDefaultPersonas()
    {
        Assert.True(
            TacticalVocalCatalog.TotalUniqueLineCount >= 110,
            $"Expected >= 110 tactical vocal lines, got {TacticalVocalCatalog.TotalUniqueLineCount}.");

        var rng = new Random(42);
        foreach (var cueKey in TacticalVocalCatalog.AllCueKeys)
        {
            var resolved = TacticalVocalCatalog.Resolve(cueKey, TacticalRadioVoiceStyle.MixedFemaleForwardCrew, rng: rng);
            Assert.False(string.IsNullOrWhiteSpace(resolved.SpokenText));
            Assert.NotEqual(cueKey, resolved.SpokenText);
            Assert.NotEqual(TacticalVoicePersona.ReaperMaleSwat, resolved.Persona);
        }
    }

    [Theory]
    [InlineData(TacticalVocalCatalog.CueKeys.VipBoarded, TacticalVoicePersona.ValkyrieFemaleSwat)]
    [InlineData(TacticalVocalCatalog.CueKeys.VipRescued, TacticalVoicePersona.ArtemisOverwatch)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationFailed, TacticalVoicePersona.AthenaShipAi)]
    [InlineData(TacticalVocalCatalog.CueKeys.RequisitionOrbitalSmoke, TacticalVoicePersona.ArtemisOverwatch)]
    [InlineData(TacticalVocalCatalog.CueKeys.RequisitionSupplyDrop, TacticalVoicePersona.ArtemisOverwatch)]
    [InlineData(TacticalVocalCatalog.CueKeys.RequisitionWingman, TacticalVoicePersona.ArtemisOverwatch)]
    public void Phase10OperationsAndRequisitionCues_ResolveToAuthoredLinesAndExpectedPersonas(
        string cueKey,
        TacticalVoicePersona expectedPersona)
    {
        var resolved = TacticalVocalCatalog.Resolve(cueKey, TacticalRadioVoiceStyle.MixedFemaleForwardCrew, rng: new Random(11));

        Assert.Equal(cueKey, resolved.CueKey);
        Assert.Equal(expectedPersona, resolved.Persona);
        Assert.NotEqual(cueKey, resolved.SpokenText);
        Assert.Contains(" ", resolved.SpokenText, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultTacticalAudioSettings_AreVanillaInert_MatchingVanillaStandardPreset()
    {
        var defaults = new TacticalAudioSettings();
        var vanilla = BuiltInCombatPresets.VanillaStandard.Audio;

        Assert.Equal(CombatMusicMode.VanillaDefault, defaults.MusicMode);
        Assert.False(defaults.EnableEnhancedNpcVoiceBarks);
        Assert.False(defaults.EnableCompanionRadioComms);
        Assert.False(defaults.EnableWindowsTtsRadioAnnouncer);
        Assert.False(defaults.EnableInGameComputerSuitVocals);
        Assert.False(defaults.EnableOrdnanceInboundWarnings);
        Assert.False(defaults.EnableSwatWingmanComms);
        Assert.False(defaults.EnablePreAmbushEerieSilence);
        Assert.False(defaults.EnableNightStalkerSpatialAudio);
        Assert.False(defaults.EnablePeacefulAmbientSoundscape);
        Assert.Equal(vanilla, defaults);
    }

    [Fact]
    public void Resolve_SwitchesRocketsInboundToShipCombatEvasive_WhenPilotingGrid()
    {
        var rng = new Random(7);
        var onFoot = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.RocketsInbound, isPilotingGrid: false, rng: rng);
        var inShip = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.RocketsInbound, isPilotingGrid: true, rng: rng);

        Assert.Equal(TacticalVocalCatalog.CueKeys.RocketsInbound, onFoot.CueKey);
        Assert.Equal(TacticalVocalCatalog.CueKeys.ShipCombatEvasive, inShip.CueKey);
        Assert.Equal(TacticalCuePriority.CriticalOrdnance, inShip.Priority);
        Assert.Equal(TacticalVoicePersona.AthenaShipAi, inShip.Persona);
    }

    [Fact]
    public void SwatBuddyCues_RouteToValkyrieFemaleSwat_AndRespectOrdnanceAndStyleClassification()
    {
        var rng = new Random(99);
        var incoming = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.WingmanContactIncoming, rng: rng);
        var tangoDown = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.WingmanTangoDown, rng: rng);
        var sixCheck = TacticalVocalCatalog.Resolve(TacticalVocalCatalog.CueKeys.WingmanSixCheck, rng: rng);

        Assert.True(TacticalVocalCatalog.IsSwatBuddyCue(incoming.CueKey));
        Assert.Equal(TacticalVoicePersona.ValkyrieFemaleSwat, incoming.Persona);
        Assert.Equal(TacticalVoicePersona.ValkyrieFemaleSwat, tangoDown.Persona);
        Assert.Equal(TacticalVoicePersona.ValkyrieFemaleSwat, sixCheck.Persona);
        Assert.True(incoming.UseRadioSquelch);

        Assert.True(TacticalVocalCatalog.IsOrdnanceCue(TacticalVocalCatalog.CueKeys.ArtilleryInbound));
        Assert.True(TacticalVocalCatalog.IsOrdnanceCue(TacticalVocalCatalog.CueKeys.RocketsInbound));
        Assert.False(TacticalVocalCatalog.IsOrdnanceCue(TacticalVocalCatalog.CueKeys.WingmanTangoDown));

        var athenaOnly = TacticalVocalCatalog.Resolve(
            TacticalVocalCatalog.CueKeys.BogiesApproaching,
            TacticalRadioVoiceStyle.ShipAiAthenaOnly,
            rng: rng);
        Assert.Equal(TacticalVoicePersona.AthenaShipAi, athenaOnly.Persona);
    }

    [Theory]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnouncePrep)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave1)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave2)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave3)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave4)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave5)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceCooldown)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceComplete)]
    [InlineData(TacticalVocalCatalog.CueKeys.WarDemoAnnounceSurroundExplosions)]
    public void WarDemoAnnouncerCues_RouteToWarAnnouncerMaleWithoutForcedRadioSquelch(string cueKey)
    {
        Assert.True(TacticalVocalCatalog.IsWarDemoAnnouncerCue(cueKey));
        Assert.False(TacticalVocalCatalog.IsWarDemoAnnouncerCue(TacticalVocalCatalog.CueKeys.WingmanSniperCallout));

        foreach (var style in Enum.GetValues<TacticalRadioVoiceStyle>())
        {
            var resolved = TacticalVocalCatalog.Resolve(cueKey, style, rng: new Random(5));
            Assert.Equal(TacticalVoicePersona.WarAnnouncerMale, resolved.Persona);
            Assert.False(resolved.UseRadioSquelch);
            Assert.False(string.IsNullOrWhiteSpace(resolved.SpokenText));
        }

        const string customCooldownLine = "Wave 2 clear! Thirty-second cooldown. Next up: wave 3.";
        var customResolved = TacticalVocalCatalog.Resolve(
            cueKey,
            TacticalRadioVoiceStyle.ShipAiAthenaOnly,
            preferredPersona: TacticalVoicePersona.WarAnnouncerMale,
            explicitSpokenText: customCooldownLine);
        Assert.Equal(TacticalVoicePersona.WarAnnouncerMale, customResolved.Persona);
        Assert.Equal(customCooldownLine, customResolved.SpokenText);
        Assert.False(customResolved.UseRadioSquelch);
    }

    [Theory]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationStarted)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationCountdown120)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationCountdown60)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationCountdown30)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationCountdown10)]
    [InlineData(TacticalVocalCatalog.CueKeys.EvacuationFailed)]
    public void EvacuationCountdownAndDetonationCues_ResolveToAthenaCriticalOrdnanceWithoutSquelch(string cueKey)
    {
        var resolved = TacticalVocalCatalog.Resolve(
            cueKey,
            TacticalRadioVoiceStyle.MixedFemaleForwardCrew,
            rng: new Random(23));

        Assert.Equal(cueKey, resolved.CueKey);
        Assert.Equal(TacticalVoicePersona.AthenaShipAi, resolved.Persona);
        Assert.Equal(TacticalCuePriority.CriticalOrdnance, resolved.Priority);
        Assert.False(resolved.UseRadioSquelch);
        Assert.False(string.IsNullOrWhiteSpace(resolved.SpokenText));
    }
}
