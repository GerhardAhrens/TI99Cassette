namespace Ti99Cassette.Audio;

/// <summary>Finds robust polarity transitions in normalized cassette audio.</summary>
internal static class SignalEdgeDetector
{
    public static IReadOnlyList<int> Detect(WavAudio audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return Detect(audio.Samples);
    }

    internal static IReadOnlyList<int> Detect(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
            throw new InvalidDataException("Die WAV-Datei enthält keine Audiosamples.");

        var peak = 0f;
        double sum = 0;
        foreach (var sample in samples)
        {
            if (!float.IsFinite(sample))
                continue;

            peak = Math.Max(peak, Math.Abs(sample));
            sum += sample;
        }

        if (peak < 0.0005f)
            throw new InvalidDataException("Die WAV-Datei enthält kein ausreichend starkes Audiosignal.");

        var centre = (float)(sum / samples.Length);
        var hysteresis = Math.Max(peak * 0.12f, 0.0001f);
        var activeThreshold = Math.Max(peak * 0.08f, 0.0002f);

        var firstActive = -1;
        for (var i = 0; i < samples.Length; i++)
        {
            if (Math.Abs(samples[i] - centre) >= activeThreshold)
            {
                firstActive = i;
                break;
            }
        }

        if (firstActive < 0)
            throw new InvalidDataException("Kein aktiver Signalbereich gefunden.");

        var edges = new List<int>(Math.Max(128, samples.Length / 24));
        var level = samples[firstActive] >= centre;
        edges.Add(firstActive);

        for (var i = firstActive + 1; i < samples.Length; i++)
        {
            var sample = samples[i];
            if (!float.IsFinite(sample))
                continue;

            if (!level && sample > centre + hysteresis)
            {
                level = true;
                edges.Add(i);
            }
            else if (level && sample < centre - hysteresis)
            {
                level = false;
                edges.Add(i);
            }
        }

        if (edges.Count < 1_000)
            throw new InvalidDataException("Zu wenige Signalflanken gefunden. Ist dies eine TI-Kassettenaufnahme?");

        return edges;
    }
}
