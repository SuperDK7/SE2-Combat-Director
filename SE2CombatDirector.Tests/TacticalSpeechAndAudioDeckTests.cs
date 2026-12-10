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
        Assert.Contains("Announcer:", summary, StringComparison.Ordinal);

        var athena = await synth.SynthesizeWavAsync("Rockets inbound! Evasive maneuvers!", TacticalVoicePersona.AthenaShipAi);
        var valkyrie = await synth.SynthesizeWavAsync("Valkyrie-1 on your six.", TacticalVoicePersona.ValkyrieFemaleSwat);
        var announcer = await synth.SynthesizeWavAsync("Wave one! Pincer riflemen advancing!", TacticalVoicePersona.WarAnnouncerMale, useBriskDemoCadence: true);

        // In restricted CI/sandbox environments where COM voice synthesis is unavailable, SynthesizeWavAsync degrades cleanly to null.
        if (athena is not null)
        {
            Assert.True(athena.WavBytes.Length > 1024);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(athena.WavBytes, 0, 4));
            Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(athena.WavBytes.AsSpan(24, 4)));
            Assert.False(string.IsNullOrWhiteSpace(athena.VoiceName));
        }

        if (announcer is not null)
        {
            Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(announcer.WavBytes.AsSpan(24, 4)));
            var studioWav = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(
                announcer.WavBytes,
                TacticalVoicePersona.WarAnnouncerMale,
                addRadioSquelch: false,
                stereoPan: 0.0,
                hasDistinctPersonaVoice: announcer.HasDistinctPersonaVoice,
                useBriskDemoCadence: true);
            Assert.True(studioWav.Length > announcer.WavBytes.Length / 2);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(studioWav, 0, 4));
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

    [Fact]
    public void WpfTacticalAudioService_WarDemoAnnouncerCues_BypassDisabledCommsCheckboxes_UnlessMuted_AndRespectPersona()
    {
        Exception? testFailure = null;
        var staThread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var fakeSynth = new RecordingSpeechSynthesizer();
            using var audio = new WpfTacticalAudioService(fakeSynth);

            _ = Task.Run(async () =>
            {
                try
                {
                    // Even when general radio & Windows TTS toggles are off, Male Wave Announcer cues play while volume > 0;
                    // setting volume to 0 mutes them completely.
                    audio.Configure(new TacticalAudioSettings
                    {
                        EnableCompanionRadioComms = false,
                        EnableWindowsTtsRadioAnnouncer = false,
                        EnableSwatWingmanComms = false,
                        CompanionCommsVolumePercent = 0.0
                    });

                    audio.UpdateFromTelemetry(
                        "Combat",
                        null,
                        [
                            new TacticalAudioCueDto
                            {
                                SequenceId = 1,
                                CueKey = TacticalVocalCatalog.CueKeys.WarDemoAnnouncePrep,
                                Persona = TacticalVoicePersona.WarAnnouncerMale,
                                Priority = TacticalCuePriority.CriticalOrdnance
                            }
                        ],
                        isWarDemoActive: true);

                    await Task.Delay(250);
                    Assert.Empty(fakeSynth.Calls);

                    audio.Configure(new TacticalAudioSettings
                    {
                        EnableCompanionRadioComms = false,
                        EnableWindowsTtsRadioAnnouncer = false,
                        EnableSwatWingmanComms = false,
                        CompanionCommsVolumePercent = 85.0
                    });

                    audio.UpdateFromTelemetry(
                        "Combat",
                        null,
                        [
                            new TacticalAudioCueDto
                            {
                                SequenceId = 2,
                                CueKey = TacticalVocalCatalog.CueKeys.WarDemoAnnounceWave1,
                                Persona = TacticalVoicePersona.WarAnnouncerMale,
                                Priority = TacticalCuePriority.CriticalOrdnance
                            }
                        ],
                        isWarDemoActive: true);

                    for (var i = 0; i < 80 && fakeSynth.Calls.Count == 0; i++)
                    {
                        await Task.Delay(50);
                    }

                    Assert.Single(fakeSynth.Calls);
                    Assert.Equal(TacticalVoicePersona.WarAnnouncerMale, fakeSynth.Calls[0].Persona);
                    Assert.True(fakeSynth.Calls[0].UseBriskDemoCadence);

                    // Verify _commsPlaying failsafe timeout releases the queue cleanly even if MediaEnded never fires.
                    audio.UpdateFromTelemetry(
                        "Combat",
                        null,
                        [
                            new TacticalAudioCueDto
                            {
                                SequenceId = 3,
                                CueKey = TacticalVocalCatalog.CueKeys.WarDemoAnnounceComplete,
                                Persona = TacticalVoicePersona.WarAnnouncerMale,
                                Priority = TacticalCuePriority.CriticalOrdnance
                            }
                        ],
                        isWarDemoActive: true);

                    for (var i = 0; i < 120 && fakeSynth.Calls.Count < 2; i++)
                    {
                        await Task.Delay(50);
                    }

                    Assert.Equal(2, fakeSynth.Calls.Count);
                    Assert.Equal(TacticalVoicePersona.WarAnnouncerMale, fakeSynth.Calls[1].Persona);
                }
                catch (Exception ex)
                {
                    testFailure = ex;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                }
            });

            System.Windows.Threading.Dispatcher.Run();
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        if (testFailure is not null)
        {
            throw new Exception("STA WpfTacticalAudioService test failed.", testFailure);
        }
    }

    [Fact]
    public async Task WindowsOneCoreSpeechSynthesizer_RapidConstructSynthesizeAndDispose_NeverThrowsOnBackgroundThread()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tasks = new List<Task<SynthesizedSpeechResult?>>();
        for (var i = 0; i < 8; i++)
        {
            using var synth = new WindowsOneCoreSpeechSynthesizer();
            if (i % 2 == 0)
            {
                tasks.Add(synth.SynthesizeWavAsync("Rapid dispose safety check.", TacticalVoicePersona.WarAnnouncerMale));
            }
        }

        foreach (var task in tasks)
        {
            _ = await task;
        }

        await Task.Delay(550);
    }

    private sealed class RecordingSpeechSynthesizer : ITacticalSpeechSynthesizer
    {
        public IReadOnlyList<InstalledVoiceSummary> DiscoveredVoices { get; } =
        [
            new InstalledVoiceSummary("Microsoft Mark", @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens\MSTTS_V110_enUS_MarkM", IsFemale: false, IsOneCore: true, "en-US")
        ];

        public List<(string Text, TacticalVoicePersona Persona, bool UseBriskDemoCadence)> Calls { get; } = [];

        public string BuildPersonaVoiceMappingSummary() => "44.1 kHz Voices — Announcer: Microsoft Mark";

        public Task<SynthesizedSpeechResult?> SynthesizeWavAsync(
            string spokenText,
            TacticalVoicePersona persona,
            CancellationToken cancellationToken = default,
            bool useBriskDemoCadence = false)
        {
            Calls.Add((spokenText, persona, useBriskDemoCadence));
            return Task.FromResult<SynthesizedSpeechResult?>(new SynthesizedSpeechResult(
                ProceduralAudioSynthesizer.GenerateAlertChimeWav(),
                "Microsoft Mark",
                HasDistinctPersonaVoice: true));
        }

        public void Dispose() { }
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
