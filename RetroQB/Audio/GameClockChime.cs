using Raylib_cs;

namespace RetroQB.Audio;

internal static class GameClockChime
{
    private static Sound _sound;

    public static unsafe void Open()
    {
        Raylib.InitAudioDevice();
        if (!Raylib.IsAudioDeviceReady()) return;

        const int sampleRate = 48000;
        const int noteSamples = sampleRate * 145 / 1000;
        const int noteSpacing = sampleRate * 55 / 1000;
        const int attackSamples = sampleRate * 6 / 1000;
        double[] frequencies = [392.00, 523.25, 659.25]; // G4, C5, E5
        var samples = new short[noteSamples + (frequencies.Length - 1) * noteSpacing];
        for (int note = 0; note < frequencies.Length; note++)
        {
            int offset = note * noteSpacing;
            double phaseStep = Math.Tau * frequencies[note] / sampleRate;
            for (int i = 0; i < noteSamples; i++)
            {
                double attack = Math.Min((double)i / attackSamples, 1);
                double decay = 1 - (double)i / noteSamples;
                double phase = i * phaseStep;
                // The modulation fades with the note for a plucked FM keyboard sound.
                double tone = Math.Sin(phase + 0.9 * decay * Math.Sin(2 * phase));
                samples[offset + i] += (short)(short.MaxValue * 0.16 * attack * decay * decay * tone);
            }
        }

        fixed (short* data = samples)
        {
            // Raylib copies the PCM data into the sound buffer during this call.
            _sound = Raylib.LoadSoundFromWave(new Wave
            {
                FrameCount = (uint)samples.Length,
                SampleRate = sampleRate,
                SampleSize = 16,
                Channels = 1,
                Data = data,
            });
        }
    }

    public static void Play()
    {
        if (Raylib.IsSoundValid(_sound)) Raylib.PlaySound(_sound);
    }

    public static void Close()
    {
        if (Raylib.IsSoundValid(_sound)) Raylib.UnloadSound(_sound);
        _sound = default;
        if (Raylib.IsAudioDeviceReady()) Raylib.CloseAudioDevice();
    }
}
