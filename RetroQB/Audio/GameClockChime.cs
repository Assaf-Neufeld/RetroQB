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
        const double duration = 0.14;
        const double attackTime = 0.01;
        const double frequency = 523.25;
        var samples = new short[(int)(sampleRate * duration)];
        for (int i = 0; i < samples.Length; i++)
        {
            double time = (double)i / sampleRate;
            double attack = Math.Min(time / attackTime, 1);
            double decay = 1 - time / duration;
            double phase = Math.Tau * frequency * time;
            double tone = Math.Sin(phase) + 0.15 * Math.Sin(2 * phase);
            samples[i] = (short)(short.MaxValue * 0.24 * attack * decay * decay * tone);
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
