using System.IO;
using System.Media;

namespace MonitorDock.Helpers;

/// <summary>
/// Synthesizes lightweight in-memory jet-turbine spool-up and spool-down audio clips.
/// Allocates only while playing and disposes buffers immediately afterwards (0 KB idle RAM).
/// </summary>
public static class JetSoundPlayer
{
    private const int SampleRate = 22050;
    private static readonly object Sync = new();
    private static SoundPlayer? _activePlayer;
    private static MemoryStream? _activeStream;
    private static int _playId;

    public static void PlaySpoolUp() => PlayWave(BuildSpoolUpSamples(), 3200);

    public static void PlaySpoolDown() => PlayWave(BuildSpoolDownSamples(), 1400);

    public static void Stop()
    {
        lock (Sync)
        {
            unchecked { _playId++; }
            DisposeActiveLocked();
        }
    }

    private static void PlayWave(byte[] wavBytes, int durationMs)
    {
        int myId;
        lock (Sync)
        {
            DisposeActiveLocked();
            myId = unchecked(++_playId);

            try
            {
                var ms = new MemoryStream(wavBytes, writable: false);
                var player = new SoundPlayer(ms);
                _activeStream = ms;
                _activePlayer = player;
                player.Play();
            }
            catch
            {
                DisposeActiveLocked();
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(durationMs + 300).ConfigureAwait(false);
            lock (Sync)
            {
                if (_playId == myId)
                {
                    DisposeActiveLocked();
                }
            }
        });
    }

    private static void DisposeActiveLocked()
    {
        try { _activePlayer?.Stop(); } catch { }
        try { _activePlayer?.Dispose(); } catch { }
        try { _activeStream?.Dispose(); } catch { }
        _activePlayer = null;
        _activeStream = null;
    }

    private static byte[] BuildSpoolUpSamples()
    {
        const double durationSec = 3.2;
        int totalSamples = (int)(SampleRate * durationSec);
        short[] pcm = new short[totalSamples];

        double p1 = 0, p2 = 0, p3 = 0, pLow = 0;
        double lp = 0, hpPrevX = 0, hpPrevY = 0;
        uint rng = 0x9E3779B9u;

        for (int i = 0; i < totalSamples; i++)
        {
            double t = i / (double)SampleRate;
            double spoolU = Math.Clamp(t / 1.8, 0.0, 1.0);
            double freq = 240.0 + 1320.0 * Math.Pow(spoolU, 1.6);
            double lowFreq = 85.0 + 65.0 * spoolU;

            p1 += 2.0 * Math.PI * freq / SampleRate;
            p2 += 2.0 * Math.PI * (freq * 1.98) / SampleRate;
            p3 += 2.0 * Math.PI * (freq * 3.01) / SampleRate;
            pLow += 2.0 * Math.PI * lowFreq / SampleRate;

            double whineMix = t < 1.8
                ? (0.42 * Math.Sin(p1) + 0.18 * Math.Sin(p2) + 0.07 * Math.Sin(p3))
                : (0.26 * Math.Sin(p1) + 0.11 * Math.Sin(p2) + 0.04 * Math.Sin(p3));
            double rumble = 0.12 * Math.Sin(pLow);

            double white = NextWhiteNoise(ref rng);
            double cutoff = 400.0 + 3000.0 * spoolU;
            double rcLp = 1.0 / (2.0 * Math.PI * cutoff);
            double dt = 1.0 / SampleRate;
            double alphaLp = dt / (rcLp + dt);
            lp += alphaLp * (white - lp);

            // Simple 1-pole highpass (~180 Hz) on lowpassed noise
            const double rcHp = 1.0 / (2.0 * Math.PI * 180.0);
            double alphaHp = rcHp / (rcHp + dt);
            double hp = alphaHp * (hpPrevY + lp - hpPrevX);
            hpPrevX = lp;
            hpPrevY = hp;

            double noiseEnv = t < 1.8 ? (0.30 + 0.65 * spoolU) : 0.95;
            double raw = whineMix + rumble + (hp * 0.72 * noiseEnv);

            double env = 1.0;
            if (t < 0.14)
            {
                env = t / 0.14;
            }
            else if (t > 1.8)
            {
                double fadeU = Math.Clamp((t - 1.8) / (durationSec - 1.8), 0.0, 1.0);
                env = 0.5 * (1.0 + Math.Cos(Math.PI * fadeU));
            }

            double sample = Math.Clamp(raw * env * 0.28, -0.92, 0.92);
            pcm[i] = (short)(sample * 32767.0);
        }

        return EncodeWav16BitMono(pcm);
    }

    private static byte[] BuildSpoolDownSamples()
    {
        const double durationSec = 1.4;
        int totalSamples = (int)(SampleRate * durationSec);
        short[] pcm = new short[totalSamples];

        double p1 = 0, p2 = 0, lp = 0, hpPrevX = 0, hpPrevY = 0;
        uint rng = 0x517CC1B7u;

        for (int i = 0; i < totalSamples; i++)
        {
            double t = i / (double)SampleRate;
            double u = Math.Clamp(t / durationSec, 0.0, 1.0);
            double freq = 1450.0 - 1230.0 * Math.Pow(u, 0.85);

            p1 += 2.0 * Math.PI * freq / SampleRate;
            p2 += 2.0 * Math.PI * (freq * 1.98) / SampleRate;
            double whine = 0.34 * Math.Sin(p1) + 0.12 * Math.Sin(p2);

            double white = NextWhiteNoise(ref rng);
            double cutoff = 2800.0 - 2300.0 * u;
            double dt = 1.0 / SampleRate;
            double rcLp = 1.0 / (2.0 * Math.PI * cutoff);
            lp += (dt / (rcLp + dt)) * (white - lp);

            const double rcHp = 1.0 / (2.0 * Math.PI * 160.0);
            double alphaHp = rcHp / (rcHp + dt);
            double hp = alphaHp * (hpPrevY + lp - hpPrevX);
            hpPrevX = lp;
            hpPrevY = hp;

            double env = (t < 0.06 ? (t / 0.06) : 1.0) * (0.5 * (1.0 + Math.Cos(Math.PI * u)));
            double raw = whine + hp * 0.55;
            double sample = Math.Clamp(raw * env * 0.26, -0.92, 0.92);
            pcm[i] = (short)(sample * 32767.0);
        }

        return EncodeWav16BitMono(pcm);
    }

    private static double NextWhiteNoise(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state / (double)uint.MaxValue) * 2.0 - 1.0;
    }

    private static byte[] EncodeWav16BitMono(short[] pcm)
    {
        int dataBytes = pcm.Length * 2;
        byte[] wav = new byte[44 + dataBytes];
        using var ms = new MemoryStream(wav, writable: true);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (short s in pcm)
        {
            bw.Write(s);
        }
        return wav;
    }
}
