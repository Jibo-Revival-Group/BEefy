using System.Numerics;
using Jibo.Cloud.Application.Abstractions;

namespace Jibo.Cloud.Infrastructure.Audio;

/// <summary>
/// Decides from the sound alone which robots heard the same speech, and which heard it most clearly. Two views must
/// agree: how ten speech bands rise and fall (the words), and the waveforms lining up at that same offset (GCC-PHAT:
/// the same sound in the same air). Constants come from simulated rooms, see docs/architecture/listen-groups.md.
/// </summary>
internal sealed class ListenGroupAudio : IListenGroupAudio
{
    /// <summary>Lowest score accepted as the same speech; raise it if unrelated rooms ever match.</summary>
    internal const double SameSpeechThreshold = 4.8;

    private const int SampleRate = 16000;
    private const int FrameSamples = SampleRate / 100;
    private const int Bands = 10;
    private const int ChangeFrames = 6;
    // Robots start up to 155 ms apart, plus how far their recordings differ around the hotword.
    private const int MaxLagFrames = 30;
    // Under a second of shared audio is too little to tell two short commands apart.
    private const int MinOverlapFrames = 100;
    private const int FftSize = 1 << 17;
    // shortcut: only the first 4 s are compared, which keeps long listens cheap; double FftSize if that is ever too little.
    private const int MaxSamples = FftSize / 2;

    public (int Source, IReadOnlyList<int> Same)? Choose(IReadOnlyList<IReadOnlyList<byte[]>> recordings, int minimum)
    {
        var heard = recordings.AsParallel().AsOrdered().Select(static frames =>
        {
            var pcm = OggOpusPcmDecoder.DecodeTo16kMono(frames, MaxSamples);
            return (Clarity: Clarity(pcm), Print: Listen(pcm));
        }).ToArray();

        foreach (var source in Enumerable.Range(0, heard.Length).OrderByDescending(index => heard[index].Clarity))
        {
            // Every robot is compared with the recording it would get text from, never through a third robot.
            var same = Enumerable.Range(0, heard.Length).AsParallel().AsOrdered()
                .Where(index => index == source ||
                                Similarity(heard[source].Print, heard[index].Print) >= SameSpeechThreshold)
                .ToArray();
            if (same.Length >= minimum) return (source, same);
        }

        return null;
    }

    /// <summary>Speech above the room's own noise in dB (loudest vs quietest tenth), so a loud TV or gain does not win.</summary>
    internal static double Clarity(float[] pcm)
    {
        var levels = pcm.Chunk(FrameSamples * 2).Where(static window => window.Length == FrameSamples * 2)
            .Select(static window => Decibels(window.Sum(static sample => (double)sample * sample) / window.Length))
            .Order().ToArray();
        return levels.Length == 0 ? double.NegativeInfinity : levels[levels.Length * 9 / 10] - levels[levels.Length / 10];
    }

    internal static Print Listen(float[] pcm)
    {
        var spectrum = new Complex[FftSize];
        for (var i = 0; i < Math.Min(pcm.Length, MaxSamples); i++) spectrum[i] = pcm[i];
        Fft(spectrum);
        return new Print(BandChanges(pcm), spectrum);
    }

    /// <summary>Unrelated speech scores about 2 to 4.6, one voice heard by two microphones mostly above 5.</summary>
    internal static double Similarity(Print a, Print b)
    {
        var (words, lagFrames) = CompareWords(a.Changes, b.Changes);
        return words <= 0 ? 0 : WaveformAgreement(a.Spectrum, b.Spectrum, lagFrames * FrameSamples) + 3 * words;
    }

    // Best correlation (-1..1) of the band changes over the possible start offsets.
    private static (double Correlation, int LagFrames) CompareWords(float[][] a, float[][] b)
    {
        var best = (Correlation: -1.0, LagFrames: 0);
        for (var lag = -MaxLagFrames; lag <= MaxLagFrames; lag++)
        {
            var (startA, startB) = (Math.Max(lag, 0), Math.Max(-lag, 0));
            var count = Math.Min(a.Length - startA, b.Length - startB);
            if (count < MinOverlapFrames) continue;
            double product = 0, energyA = 0, energyB = 0;
            for (var frame = 0; frame < count; frame++)
            {
                var (x, y) = (a[startA + frame], b[startB + frame]);
                for (var band = 0; band < Bands; band++)
                {
                    product += x[band] * y[band];
                    energyA += x[band] * x[band];
                    energyB += y[band] * y[band];
                }
            }

            var correlation = product / Math.Sqrt(energyA * energyB + 1e-9);
            if (correlation > best.Correlation) best = (correlation, lag);
        }

        return best;
    }

    // How far the phase correlation within 15 ms of the offset stands above its typical level (3 ms average, so
    // echoes and small clock drift still count).
    private static double WaveformAgreement(Complex[] a, Complex[] b, int offset)
    {
        const int reach = SampleRate * 35 / 100, near = SampleRate * 15 / 1000, average = 48;
        var correlation = new Complex[FftSize];
        for (var bin = 200L * FftSize / SampleRate + 1; bin < 4000L * FftSize / SampleRate; bin++)
        {
            var cross = a[bin] * Complex.Conjugate(b[bin]);
            // Conjugated, because a second forward transform then acts as the inverse one.
            correlation[bin] = Complex.Conjugate(cross / (cross.Magnitude + 1e-9));
        }

        Fft(correlation);
        var energy = new double[2 * reach];
        for (var i = 0; i < energy.Length; i++)
        for (var lag = i - reach - average / 2; lag < i - reach + average / 2; lag++)
        {
            var value = correlation[(lag + FftSize) % FftSize].Real;
            energy[i] += value * value;
        }

        var peak = energy.AsSpan(offset + reach - near, 2 * near + 1).ToArray().Max();
        Array.Sort(energy);
        return Math.Sqrt(peak / (energy[reach] + 1e-30));
    }

    /// <summary>Per 10 ms: the change of each band's smoothed level (dB) over the last 60 ms, whatever the gain.</summary>
    private static float[][] BandChanges(float[] pcm)
    {
        var levels = Enumerable.Range(0, Bands)
            .Select(band => BandLevels(pcm, 250 * Math.Pow(18, band / (Bands - 1.0)))) // 250 Hz to 4.5 kHz
            .ToArray();
        return [.. Enumerable.Range(0, Math.Max(0, pcm.Length / FrameSamples - 2 - ChangeFrames)).Select(frame =>
            levels.Select(level => (float)((level[frame + ChangeFrames] + level[frame + ChangeFrames + 1] +
                level[frame + ChangeFrames + 2] - level[frame] - level[frame + 1] - level[frame + 2]) / 3)).ToArray())];
    }

    // Band-pass biquad (Q 3), then the level of each 10 ms.
    private static double[] BandLevels(float[] pcm, double frequency)
    {
        var omega = 2 * Math.PI * frequency / SampleRate;
        var alpha = Math.Sin(omega) / 6;
        var (gain, a1, a2) = (alpha / (1 + alpha), -2 * Math.Cos(omega) / (1 + alpha), (1 - alpha) / (1 + alpha));
        var levels = new double[pcm.Length / FrameSamples];
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (var frame = 0; frame < levels.Length; frame++)
        {
            var energy = 0.0;
            foreach (var x in pcm.AsSpan(frame * FrameSamples, FrameSamples))
            {
                var y = gain * (x - x2) - a1 * y1 - a2 * y2;
                (x2, x1, y2, y1) = (x1, x, y1, y);
                energy += y * y;
            }

            levels[frame] = Decibels(energy / FrameSamples);
        }

        return levels;
    }

    private static double Decibels(double power) => 10 * Math.Log10(power + 1e-9);

    private static readonly Complex[] Twiddles =
        [.. Enumerable.Range(0, FftSize / 2).Select(static i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / FftSize))];

    // In-place radix-2 FFT of FftSize values.
    private static void Fft(Complex[] values)
    {
        for (int i = 1, j = 0; i < FftSize; i++)
        {
            var bit = FftSize >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (values[i], values[j]) = (values[j], values[i]);
        }

        for (var half = 1; half < FftSize; half <<= 1)
        {
            var step = FftSize / 2 / half;
            for (var start = 0; start < FftSize; start += 2 * half)
            for (var k = 0; k < half; k++)
            {
                var odd = values[start + k + half] * Twiddles[k * step];
                values[start + k + half] = values[start + k] - odd;
                values[start + k] += odd;
            }
        }
    }

    internal sealed record Print(float[][] Changes, Complex[] Spectrum);
}
