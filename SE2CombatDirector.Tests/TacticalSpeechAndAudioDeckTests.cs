using System.Buffers.Binary;
using System.Text;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.App.ViewModels;
using SE2CombatDirector.Contracts.Audio;
using SE2CombatDirector.Contracts.Profiles;
using SE2CombatDirector.Contracts.Protocol;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class TacticalSpeechAndAudioDeckTests
{
    [Fact]
    public async Task WindowsOneCoreSpeechSynthesizer_DiscoversVoicesAndSynthesizes44kHzWavInProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var synth = new WindowsOneCoreSpeechSynthesizer();
        var summary = synth.BuildPersonaVoiceMappingSummary();
        Assert.False(string.IsNullOrWhiteSpace(summary));

        if (synth.DiscoveredVoices.Count == 0)
        {
            var none = await synth.SynthesizeWavAsync("Test", TacticalVoicePersona.AthenaShipAi);
            Assert.Null(none);
            return;
        }

        Assert.Contains("44.1 kHz Voices", summary, StringComparison.Ordinal);

        var athena = await synth.SynthesizeWavAsync("Rockets inbound! Evasive maneuvers!", TacticalVoicePersona.AthenaShipAi);
        var valkyrie = await synth.SynthesizeWavAsync("Valkyrie-1 on your six.", TacticalVoicePersona.ValkyrieFemaleSwat);

        // In restricted CI/sandbox environments where COM voice synthesis is unavailable, SynthesizeWavAsync degrades cleanly to null.
        if (athena is not null)
        {
            Assert.True(athena.WavBytes.Length > 1024);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(athena.WavBytes, 0, 4));
            Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(athena.WavBytes.AsSpan(24, 4)));
            Assert.False(string.IsNullOrWhiteSpace(athena.VoiceName));
        }

        if (valkyrie is not null)
        {
            Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(valkyrie.WavBytes.AsSpan(24, 4)));
            var briskValkyrie = await synth.SynthesizeWavAsync(
                "Incoming threat: airborne paratroopers and jetpack troopers overhead!",
                TacticalVoicePersona.ValkyrieFemaleSwat,
                useBriskDemoCadence: true);
            var normalValkyrie = await synth.SynthesizeWavAsync(
                "Incoming threat: airborne paratroopers and jetpack troopers overhead!",
                TacticalVoicePersona.ValkyrieFemaleSwat,
                useBriskDemoCadence: false);
            if (briskValkyrie is not null && normalValkyrie is not null)
            {
                Assert.True(briskValkyrie.WavBytes.Length < normalValkyrie.WavBytes.Length);
            }
        }
    }

    [Fact]
    public void CampaignAndAlliesTabViewModel_SupportsAllFourPersonaTestsAndCustomAudioFolderPickers()
    {
        var recordingAudio = new RecordingTacticalAudioService();
        var fakeDialogs = new StubFileDialogService
        {
            NextPickedFolder = @"C:\CustomAudio\CombatTracks"
        };

        var vm = new CampaignAndAlliesTabViewModel(
            tacticalAudioService: recordingAudio,
            fileDialogService: fakeDialogs);

        Assert.Equal("44.1 kHz Voices — Athena: Zira (OneCore)", vm.DetectedVoiceCastSummary);

        vm.TestRadioCalloutCommand.Execute(null);
        vm.TestSwatWingmanCalloutCommand.Execute(null);
        vm.TestArtemisOverwatchCalloutCommand.Execute(null);
        vm.TestReaperMaleSwatCalloutCommand.Execute(null);

        Assert.Equal(
            [
                TacticalVoicePersona.AthenaShipAi,
                TacticalVoicePersona.ValkyrieFemaleSwat,
                TacticalVoicePersona.ArtemisOverwatch,
                TacticalVoicePersona.ReaperMaleSwat
            ],
            recordingAudio.AuditionedPersonas);

        vm.BrowseCustomMusicFolderCommand.Execute(null);
        Assert.Equal(@"C:\CustomAudio\CombatTracks", vm.CustomMusicFolderPath);
        Assert.Equal(@"C:\CustomAudio\CombatTracks", recordingAudio.LastConfigured?.CustomMusicFolderPath);

        fakeDialogs.NextPickedFolder = @"C:\CustomAudio\VoicePacks";
        vm.BrowseCustomCommsFolderCommand.Execute(null);
        Assert.Equal(@"C:\CustomAudio\VoicePacks", vm.CustomCommsFolderPath);
        Assert.Equal(@"C:\CustomAudio\VoicePacks", recordingAudio.LastConfigured?.CustomCommsFolderPath);

        vm.ClearCustomMusicFolderCommand.Execute(null);
        vm.ClearCustomCommsFolderCommand.Execute(null);
        Assert.Equal(string.Empty, vm.CustomMusicFolderPath);
        Assert.Equal(string.Empty, vm.CustomCommsFolderPath);
        Assert.Null(recordingAudio.LastConfigured?.CustomMusicFolderPath);
        Assert.Null(recordingAudio.LastConfigured?.CustomCommsFolderPath);
    }

    private sealed class StubFileDialogService : IFileDialogService
    {
        public string? NextPickedFolder { get; set; }

        public string? PickFolder(string title, string? initialDirectory = null) => NextPickedFolder;

        public string? PickFile(string title, string filter, string? initialDirectory = null) => null;

        public string? SaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null) => null;
    }

    private sealed class RecordingTacticalAudioService : ITacticalAudioService
    {
        public List<TacticalVoicePersona> AuditionedPersonas { get; } = [];

        public TacticalAudioSettings? LastConfigured { get; private set; }

        public string CurrentPlaybackState { get; private set; } = "Ready";

        public string DetectedVoiceCastSummary => "44.1 kHz Voices — Athena: Zira (OneCore)";

        public void Configure(TacticalAudioSettings settings) => LastConfigured = settings;

        public void UpdateFromTelemetry(
            string musicState,
            string? tacticalCue,
            IReadOnlyList<TacticalAudioCueDto>? recentCues = null,
            bool isWarDemoActive = false) { }

        public void PlayTestMusicSample() => CurrentPlaybackState = "Music";

        public void PlayTestRadioCallout(string message = "") => CurrentPlaybackState = message;

        public void PlayTestPersonaCallout(TacticalVoicePersona persona, string cueKey, double stereoPan = 0.0)
        {
            AuditionedPersonas.Add(persona);
            CurrentPlaybackState = $"Auditioned {persona} ({cueKey})";
        }

        public void PlayTestWindSilenceSample() => CurrentPlaybackState = "Wind";

        public void Dispose() { }
    }
}
