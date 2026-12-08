using System.Buffers.Binary;
using System.Text;
using SE2CombatDirector.App.Services;
using SE2CombatDirector.Contracts.Profiles;
using Xunit;

namespace SE2CombatDirector.Tests;

public sealed class ProceduralAudioSynthesizerTests
{
    [Fact]
    public void DefaultSampleRate_Is44100HzStudioRate()
    {
        Assert.Equal(44100, ProceduralAudioSynthesizer.DefaultSampleRate);
    }

    [Fact]
    public void WrapMonoPcm16AsWav_ProducesValidMono44kHzRiffWave()
    {
        var rawPcm = new byte[4410 * 2]; // 0.1 s mono
        for (var i = 0; i < 4410; i++)
        {
            var sample = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / 44100.0) * 6000.0);
            BinaryPrimitives.WriteInt16LittleEndian(rawPcm.AsSpan(i * 2, 2), sample);
        }

        var wav = ProceduralAudioSynthesizer.WrapMonoPcm16AsWav(rawPcm, 44100);
        Assert.Equal(44 + rawPcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2))); // Mono
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));

        // Quiet ~0.18 peak input should be normalized up cleanly by ProcessTacticalSpeechWav.
        var processed = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(
            wav,
            TacticalVoicePersona.AthenaShipAi,
            addRadioSquelch: false,
            stereoPan: 0.0,
            hasDistinctPersonaVoice: true);
        AssertValidStereoPcm16Wav(processed, expectedSampleRate: 44100);
        Assert.True(MeasurePeakNormalizedAmplitude(processed) >= 0.50f);
    }

    [Fact]
    public void GenerateSoftWindGustWav_ProducesValid44kHzStereoRiffWave()
    {
        var wav = ProceduralAudioSynthesizer.GenerateSoftWindGustWav(durationSeconds: 1.2);

        AssertValidStereoPcm16Wav(wav, expectedSampleRate: 44100);
        Assert.True(wav.Length > 44 + 44100 * 4);
    }

    [Fact]
    public void ProcessTacticalSpeechWav_ProducesDistinctHermiteResampledOutputAcrossAllPersonas()
    {
        var sourceWav = ProceduralAudioSynthesizer.GenerateAlertChimeWav(
            startHz: 440.0,
            endHz: 660.0,
            durationSeconds: 0.35,
            sampleRate: 44100);

        var athena = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(sourceWav, TacticalVoicePersona.AthenaShipAi, addRadioSquelch: true, stereoPan: 0.0);
        var valkyrie = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(sourceWav, TacticalVoicePersona.ValkyrieFemaleSwat, addRadioSquelch: true, stereoPan: -0.45);
        var artemis = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(sourceWav, TacticalVoicePersona.ArtemisOverwatch, addRadioSquelch: true, stereoPan: 0.0);
        var reaper = ProceduralAudioSynthesizer.ProcessTacticalSpeechWav(sourceWav, TacticalVoicePersona.ReaperMaleSwat, addRadioSquelch: true, stereoPan: 0.45);

        AssertValidStereoPcm16Wav(athena, 44100);
        AssertValidStereoPcm16Wav(valkyrie, 44100);
        AssertValidStereoPcm16Wav(artemis, 44100);
        AssertValidStereoPcm16Wav(reaper, 44100);

        // Valkyrie (faster pitch) produces shorter speech payload than Artemis (deeper contralto pitch).
        Assert.True(valkyrie.Length < artemis.Length);
    }

    private static float MeasurePeakNormalizedAmplitude(byte[] wav)
    {
        var max = 0f;
        for (var offset = 44; offset + 2 <= wav.Length; offset += 2)
        {
            var s = MathF.Abs(BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(offset, 2)) / 32768f);
            if (s > max) max = s;
        }

        return max;
    }

    private static void AssertValidStereoPcm16Wav(byte[] wav, int expectedSampleRate)
    {
        Assert.True(wav.Length > 44);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(expectedSampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4));
        Assert.Equal(wav.Length - 44, dataSize);
    }
}
