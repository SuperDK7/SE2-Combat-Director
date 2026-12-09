using System.Buffers.Binary;
using System.Text;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.Services;

/// <summary>
/// Pure .NET 10 in-memory 44.1 kHz PCM/WAVE synthesizer and tactical radio DSP processor (Phase 8 / Phase 10).
/// Uses 4-point Hermite cubic resampling, persona-specific visor/helmet-mic EQ, peak loudness normalization,
/// military PTT squelch framing, stereo buddy panning, and pure wind-only ambient beds with zero external NuGet dependencies.
/// </summary>
public static class ProceduralAudioSynthesizer
{
    public const int DefaultSampleRate = 44100;

    /// <summary>
    /// Wraps raw 16-bit signed little-endian mono PCM bytes (e.g. from <c>SAPI.SpMemoryStream</c>) into a valid RIFF/WAVE buffer.
    /// </summary>
    public static byte[] WrapMonoPcm16AsWav(ReadOnlySpan<byte> monoPcmBytes, int sampleRate = DefaultSampleRate)
    {
        var clampedRate = Math.Clamp(sampleRate, 8000, 96000);
        var alignedLength = monoPcmBytes.Length - (monoPcmBytes.Length % 2);
        var wav = new byte[44 + alignedLength];

        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + alignedLength);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), clampedRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), clampedRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), alignedLength);

        monoPcmBytes[..alignedLength].CopyTo(wav.AsSpan(44, alignedLength));
        return wav;
    }

    /// <summary>
    /// Processes a 16-bit PCM RIFF/WAVE speech buffer with 4-point Hermite cubic pitch resampling,
    /// crystal-clear visor/helmet-mic EQ, peak loudness normalization, PTT squelch or Athena visor chime framing,
    /// and constant-power stereo panning.
    /// </summary>
    public static byte[] ProcessTacticalSpeechWav(
        byte[] inputWav,
        TacticalVoicePersona persona,
        bool addRadioSquelch,
        double stereoPan = 0.0,
        bool hasDistinctPersonaVoice = false,
        bool useBriskDemoCadence = false)
    {
        ArgumentNullException.ThrowIfNull(inputWav);
        if (!TryDecodePcm16Mono(inputWav, out var samples, out var sampleRate))
        {
            return inputWav;
        }

        // Gentle timbre differentiation when distinct OneCore voice actors are present; stronger shift when sharing 1 voice.
        // During War Demo brisk cadence, avoid sub-1.0 pitch stretching so Overwatch speaks at full crisp speed.
        var pitchFactor = useBriskDemoCadence
            ? persona switch
            {
                TacticalVoicePersona.ValkyrieFemaleSwat => hasDistinctPersonaVoice ? 1.038 : 1.060,
                TacticalVoicePersona.ArtemisOverwatch => 1.008,
                TacticalVoicePersona.ReaperMaleSwat => 1.005,
                TacticalVoicePersona.WarAnnouncerMale => 0.94,
                _ => 1.015
            }
            : persona switch
            {
                TacticalVoicePersona.ValkyrieFemaleSwat => hasDistinctPersonaVoice ? 1.028 : 1.055,
                TacticalVoicePersona.ArtemisOverwatch => hasDistinctPersonaVoice ? 0.968 : 0.935,
                TacticalVoicePersona.ReaperMaleSwat => hasDistinctPersonaVoice ? 0.990 : 0.975,
                TacticalVoicePersona.WarAnnouncerMale => 0.94,
                _ => 1.00
            };

        if (Math.Abs(pitchFactor - 1.0) > 0.004)
        {
            samples = ResampleHermite(samples, pitchFactor);
        }

        var isRadioPersona = persona is not (TacticalVoicePersona.AthenaShipAi or TacticalVoicePersona.WarAnnouncerMale);
        if (addRadioSquelch && isRadioPersona)
        {
            var (lowCut, highCut) = persona == TacticalVoicePersona.ArtemisOverwatch
                ? (280.0, 4150.0) // Orbital command net: fuller contralto warmth + crisp diction
                : (330.0, 3850.0); // Tactical SWAT helmet throat-mic
            ApplyBandpassAndWarmth(samples, sampleRate, lowCutHz: lowCut, highCutHz: highCut, drive: 1.30);
        }
        else if (persona == TacticalVoicePersona.WarAnnouncerMale)
        {
            // Wide studio broadcast warmth (95 Hz - 9,600 Hz) for booming male Wave Announcer clarity
            ApplyBandpassAndWarmth(samples, sampleRate, lowCutHz: 95.0, highCutHz: 9600.0, drive: 1.18);
        }
        else if (persona == TacticalVoicePersona.AthenaShipAi)
        {
            // Wide studio visor clarity (110 Hz - 9,800 Hz) preserving crisp sibilance at 44.1 kHz
            ApplyBandpassAndWarmth(samples, sampleRate, lowCutHz: 110.0, highCutHz: 9800.0, drive: 1.06);
        }

        NormalizeSpeechPeak(samples, targetPeak: persona == TacticalVoicePersona.WarAnnouncerMale ? 0.92f : 0.84f);

        var prefix = BuildCuePrefix(sampleRate, persona, addRadioSquelch);
        var suffix = addRadioSquelch && isRadioPersona
            ? BuildPttTailSquelch(sampleRate)
            : [];

        var combined = new float[prefix.Length + samples.Length + suffix.Length];
        Array.Copy(prefix, 0, combined, 0, prefix.Length);
        Array.Copy(samples, 0, combined, prefix.Length, samples.Length);
        Array.Copy(suffix, 0, combined, prefix.Length + samples.Length, suffix.Length);

        return EncodeStereoPcm16Wav(combined, sampleRate, Math.Clamp(stereoPan, -1.0, 1.0));
    }

    /// <summary>
    /// Generates a pure, smooth stereo low-pass wind gust (zero bird/cricket transients)
    /// for the pre-ambush wind-only silence and peaceful exploration ambient bed.
    /// </summary>
    public static byte[] GenerateSoftWindGustWav(
        double durationSeconds = 6.0,
        int sampleRate = DefaultSampleRate,
        double amplitude = 0.24,
        int seed = 1337)
    {
        var clampedDuration = Math.Clamp(durationSeconds, 0.5, 30.0);
        var clampedRate = Math.Clamp(sampleRate, 8000, 48000);
        var frameCount = (int)Math.Round(clampedDuration * clampedRate);
        var left = new float[frameCount];
        var right = new float[frameCount];
        var rng = new Random(seed);

        // Two independent gentle Voss-style pink-filtered wind channels with slow LFO swells.
        double b0L = 0, b1L = 0, b2L = 0, lpL = 0;
        double b0R = 0, b1R = 0, b2R = 0, lpR = 0;
        var fadeFrames = Math.Max(1, (int)(clampedRate * Math.Min(0.6, clampedDuration * 0.2)));
        var rateScale = 22050.0 / clampedRate;

        for (var i = 0; i < frameCount; i++)
        {
            var t = (double)i / clampedRate;
            var swellL = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 0.22 * t + 0.4);
            var swellR = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 0.19 * t + 1.9);

            var whiteL = (rng.NextDouble() * 2.0) - 1.0;
            var whiteR = (rng.NextDouble() * 2.0) - 1.0;

            b0L = 0.997 * b0L + whiteL * 0.029;
            b1L = 0.985 * b1L + whiteL * 0.032;
            b2L = 0.950 * b2L + whiteL * 0.048;
            var pinkL = b0L + b1L + b2L;

            b0R = 0.997 * b0R + whiteR * 0.029;
            b1R = 0.985 * b1R + whiteR * 0.032;
            b2R = 0.950 * b2R + whiteR * 0.048;
            var pinkR = b0R + b1R + b2R;

            // Sample-rate-invariant dynamic low-pass cutoff (~140 Hz to ~380 Hz) for realistic wind without hiss.
            var alphaL = Math.Clamp((0.035 + 0.045 * swellL) * rateScale, 0.008, 0.12);
            var alphaR = Math.Clamp((0.035 + 0.045 * swellR) * rateScale, 0.008, 0.12);
            lpL += alphaL * (pinkL - lpL);
            lpR += alphaR * (pinkR - lpR);

            var env = 1.0;
            if (i < fadeFrames) env = (double)i / fadeFrames;
            else if (i > frameCount - fadeFrames) env = (double)(frameCount - i) / fadeFrames;

            left[i] = (float)Math.Clamp(lpL * swellL * env * amplitude * 2.4, -0.92, 0.92);
            right[i] = (float)Math.Clamp(lpR * swellR * env * amplitude * 2.4, -0.92, 0.92);
        }

        return EncodeStereoChannelsPcm16Wav(left, right, clampedRate);
    }

    /// <summary>
    /// Creates a short standalone RIFF/WAVE tone burst for smoke-testable preview or fallback alerts.
    /// </summary>
    public static byte[] GenerateAlertChimeWav(
        double startHz = 880.0,
        double endHz = 1320.0,
        double durationSeconds = 0.14,
        int sampleRate = DefaultSampleRate)
    {
        var samples = BuildToneChime(sampleRate, startHz, endHz, durationSeconds, amplitude: 0.25);
        return EncodeStereoPcm16Wav(samples, sampleRate, stereoPan: 0.0);
    }

    private static float[] BuildCuePrefix(int sampleRate, TacticalVoicePersona persona, bool addRadioSquelch)
    {
        if (persona == TacticalVoicePersona.AthenaShipAi)
        {
            return BuildToneChime(sampleRate, startHz: 880.0, endHz: 1320.0, durationSec: 0.075, amplitude: 0.17);
        }

        if (persona == TacticalVoicePersona.WarAnnouncerMale)
        {
            return BuildToneChime(sampleRate, startHz: 520.0, endHz: 780.0, durationSec: 0.090, amplitude: 0.20);
        }

        if (!addRadioSquelch)
        {
            return [];
        }

        // Crisp military PTT key click + short bandpass static burst (40 ms)
        var frames = (int)(sampleRate * 0.040);
        var buf = new float[frames];
        var rng = new Random(persona == TacticalVoicePersona.ValkyrieFemaleSwat ? 41 : 77);
        var clickHz = persona == TacticalVoicePersona.ArtemisOverwatch ? 1150.0 : 1480.0;

        for (var i = 0; i < frames; i++)
        {
            var t = (double)i / sampleRate;
            var env = Math.Sin(Math.PI * i / Math.Max(1, frames - 1));
            var tone = Math.Sin(2.0 * Math.PI * clickHz * t) * 0.15;
            var hiss = ((rng.NextDouble() * 2.0) - 1.0) * 0.08;
            buf[i] = (float)((tone + hiss) * env);
        }

        return buf;
    }

    private static float[] BuildPttTailSquelch(int sampleRate)
    {
        var frames = (int)(sampleRate * 0.050);
        var buf = new float[frames];
        var rng = new Random(99);

        for (var i = 0; i < frames; i++)
        {
            var env = 1.0 - ((double)i / Math.Max(1, frames));
            var hiss = ((rng.NextDouble() * 2.0) - 1.0) * 0.09;
            var blip = i < frames / 3 ? Math.Sin(2.0 * Math.PI * 960.0 * i / sampleRate) * 0.09 : 0.0;
            buf[i] = (float)((hiss + blip) * env);
        }

        return buf;
    }

    private static float[] BuildToneChime(int sampleRate, double startHz, double endHz, double durationSec, double amplitude)
    {
        var frames = Math.Max(16, (int)(sampleRate * Math.Clamp(durationSec, 0.02, 1.0)));
        var buf = new float[frames];
        var phase = 0.0;
        for (var i = 0; i < frames; i++)
        {
            var frac = (double)i / Math.Max(1, frames - 1);
            var hz = frac < 0.5 ? startHz : endHz;
            phase += 2.0 * Math.PI * hz / sampleRate;
            var env = Math.Sin(Math.PI * frac);
            buf[i] = (float)(Math.Sin(phase) * amplitude * env);
        }

        return buf;
    }

    /// <summary>
    /// 4-point Hermite cubic interpolation resampler eliminating linear-resampling metallic artifacts on 44.1 kHz vocals.
    /// </summary>
    private static float[] ResampleHermite(float[] input, double pitchFactor)
    {
        if (input.Length < 4)
        {
            return input;
        }

        var outLen = Math.Max(1, (int)Math.Round(input.Length / pitchFactor));
        var output = new float[outLen];
        var maxIndex = input.Length - 1;

        for (var i = 0; i < outLen; i++)
        {
            var srcPos = i * pitchFactor;
            var idx1 = Math.Clamp((int)srcPos, 0, maxIndex);
            var idx0 = Math.Max(0, idx1 - 1);
            var idx2 = Math.Min(maxIndex, idx1 + 1);
            var idx3 = Math.Min(maxIndex, idx1 + 2);
            var t = (float)(srcPos - idx1);

            var y0 = input[idx0];
            var y1 = input[idx1];
            var y2 = input[idx2];
            var y3 = input[idx3];

            var c0 = y1;
            var c1 = 0.5f * (y2 - y0);
            var c2 = y0 - (2.5f * y1) + (2.0f * y2) - (0.5f * y3);
            var c3 = (0.5f * (y3 - y0)) + (1.5f * (y1 - y2));

            var sample = ((c3 * t + c2) * t + c1) * t + c0;
            output[i] = Math.Clamp(sample, -0.98f, 0.98f);
        }

        return output;
    }

    private static void NormalizeSpeechPeak(float[] samples, float targetPeak)
    {
        var maxAbs = 0f;
        for (var i = 0; i < samples.Length; i++)
        {
            var abs = MathF.Abs(samples[i]);
            if (abs > maxAbs)
            {
                maxAbs = abs;
            }
        }

        if (maxAbs < 0.02f)
        {
            return;
        }

        var gain = Math.Clamp(targetPeak / maxAbs, 0.5f, 4.0f);
        if (MathF.Abs(gain - 1.0f) < 0.03f)
        {
            return;
        }

        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = Math.Clamp(samples[i] * gain, -0.95f, 0.95f);
        }
    }

    private static void ApplyBandpassAndWarmth(float[] samples, int sampleRate, double lowCutHz, double highCutHz, double drive)
    {
        var rcHigh = 1.0 / (2.0 * Math.PI * Math.Max(20.0, lowCutHz));
        var dt = 1.0 / Math.Max(8000, sampleRate);
        var hpAlpha = rcHigh / (rcHigh + dt);

        var rcLow = 1.0 / (2.0 * Math.PI * Math.Max(lowCutHz + 200.0, highCutHz));
        var lpAlpha = dt / (rcLow + dt);

        double prevIn = 0.0;
        double hpOut = 0.0;
        double lpOut = 0.0;

        for (var i = 0; i < samples.Length; i++)
        {
            var x = (double)samples[i];
            hpOut = hpAlpha * (hpOut + x - prevIn);
            prevIn = x;
            lpOut += lpAlpha * (hpOut - lpOut);

            var driven = Math.Tanh(lpOut * drive);
            samples[i] = (float)Math.Clamp(driven, -0.95, 0.95);
        }
    }

    private static bool TryDecodePcm16Mono(byte[] wav, out float[] monoSamples, out int sampleRate)
    {
        monoSamples = [];
        sampleRate = DefaultSampleRate;
        if (wav.Length < 44) return false;
        if (Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
        {
            return false;
        }

        var pos = 12;
        short channels = 1;
        short bitsPerSample = 16;
        var foundFmt = false;

        while (pos + 8 <= wav.Length)
        {
            var chunkId = Encoding.ASCII.GetString(wav, pos, 4);
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
            pos += 8;
            if (chunkSize < 0 || pos + chunkSize > wav.Length)
            {
                break;
            }

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                var formatTag = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(pos, 2));
                channels = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(pos + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(pos + 14, 2));
                if (formatTag != 1 || bitsPerSample != 16 || channels is < 1 or > 2 || sampleRate < 8000)
                {
                    return false;
                }

                foundFmt = true;
            }
            else if (chunkId == "data" && foundFmt)
            {
                var frameBytes = channels * 2;
                var frames = chunkSize / frameBytes;
                monoSamples = new float[frames];
                for (var i = 0; i < frames; i++)
                {
                    var offset = pos + (i * frameBytes);
                    var s0 = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(offset, 2)) / 32768f;
                    if (channels == 2)
                    {
                        var s1 = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(offset + 2, 2)) / 32768f;
                        monoSamples[i] = (s0 + s1) * 0.5f;
                    }
                    else
                    {
                        monoSamples[i] = s0;
                    }
                }

                return frames > 0;
            }

            pos += chunkSize + (chunkSize % 2);
        }

        return false;
    }

    private static byte[] EncodeStereoPcm16Wav(float[] monoSamples, int sampleRate, double stereoPan)
    {
        var pan = Math.Clamp(stereoPan, -1.0, 1.0);
        var gainL = pan <= 0.0 ? 1.0f : (float)Math.Cos(pan * Math.PI * 0.5);
        var gainR = pan >= 0.0 ? 1.0f : (float)Math.Cos(-pan * Math.PI * 0.5);

        var left = new float[monoSamples.Length];
        var right = new float[monoSamples.Length];
        for (var i = 0; i < monoSamples.Length; i++)
        {
            left[i] = monoSamples[i] * gainL;
            right[i] = monoSamples[i] * gainR;
        }

        return EncodeStereoChannelsPcm16Wav(left, right, sampleRate);
    }

    private static byte[] EncodeStereoChannelsPcm16Wav(float[] left, float[] right, int sampleRate)
    {
        var frames = Math.Min(left.Length, right.Length);
        var dataBytes = frames * 4;
        var wav = new byte[44 + dataBytes];

        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 2); // Stereo
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 4);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);

        var offset = 44;
        for (var i = 0; i < frames; i++)
        {
            var sL = (short)Math.Clamp((int)Math.Round(left[i] * 32767f), short.MinValue, short.MaxValue);
            var sR = (short)Math.Clamp((int)Math.Round(right[i] * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(offset, 2), sL);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(offset + 2, 2), sR);
            offset += 4;
        }

        return wav;
    }
}
