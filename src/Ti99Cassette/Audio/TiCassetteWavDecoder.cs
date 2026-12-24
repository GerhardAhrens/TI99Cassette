using System.Diagnostics;

namespace Ti99Cassette.Audio;

internal sealed record TiCassetteDecodeResult(
    byte[] Data,
    int RecordCount,
    int ValidPrimaryCopies,
    int ValidSecondaryCopies,
    int MismatchedCopies,
    int IncompleteCopies,
    double EstimatedBitCellSamples,
    int SampleRate,
    int Channels);

/// <summary>
/// Decodes TI-99/4A cassette WAV data. Supports uncompressed PCM and IEEE-float WAV.
/// A zero has no mid-bit edge; a one has an additional edge halfway through the bit period.
/// </summary>
internal static class TiCassetteWavDecoder
{
    private const int RecordLength = 64;
    private const int CopyLength = 8 + 1 + RecordLength + 1;

    public static async Task<TiCassetteDecodeResult> DecodeFileAsync(
        string inputPath, CancellationToken cancellationToken = default)
    {
        var wav = await WavPcmReader.ReadAsync(inputPath, cancellationToken);
        var edges = SignalEdgeDetector.Detect(wav);
        var bitCellSamples = EstimateBitCellLength(edges);
        var bits = DecodeBits(edges, bitCellSamples);
        var bytes = PackBits(bits);
        var headerOffset = FindHeader(bytes);
        var recordCount = bytes[headerOffset + 1];

        if (recordCount == 0)
            throw new InvalidDataException("Der Kassetten-Header enthält eine ungültige Datensatzanzahl von 0.");

        var cursor = headerOffset + 3;
        var output = new byte[recordCount * RecordLength];
        var validPrimary = 0;
        var validSecondary = 0;
        var mismatched = 0;
        var incomplete = 0;

        for (var recordIndex = 0; recordIndex < recordCount; recordIndex++)
        {
            var primary = ReadRecordCopy(bytes, ref cursor);
            var secondary = ReadRecordCopy(bytes, ref cursor);

            if (!primary.IsComplete)
            {
                incomplete++;
                throw new InvalidDataException(
                    $"Die erste Kopie von Datensatz {recordIndex + 1} ist unvollständig. " +
                    $"Es fehlen mindestens {CopyLength - primary.BytesAvailable} dekodierte Bytes.");
            }

            if (primary.IsValid)
                validPrimary++;

            if (!secondary.IsComplete)
                incomplete++;
            else if (secondary.IsValid)
                validSecondary++;

            byte[] selected;
            if (primary.IsValid && secondary.IsValid)
            {
                if (!primary.Data.AsSpan().SequenceEqual(secondary.Data))
                    mismatched++;

                // Both copies passed their checksum. Prefer the first copy consistently.
                selected = primary.Data;
            }
            else if (primary.IsValid)
            {
                // A valid first copy is sufficient. The second copy may be damaged
                // or the WAV may end during the redundant final copy.
                selected = primary.Data;
            }
            else if (secondary.IsValid)
            {
                selected = secondary.Data;
            }
            else
            {
                var detail = !secondary.IsComplete
                    ? "Die zweite Kopie ist unvollständig."
                    : "Beide Kopien haben eine ungültige Prüfsumme oder Synchronisation.";
                throw new InvalidDataException(
                    $"Datensatz {recordIndex + 1} kann nicht wiederhergestellt werden. {detail}");
            }

            selected.CopyTo(output, recordIndex * RecordLength);
        }

        return new TiCassetteDecodeResult(
            output, recordCount, validPrimary, validSecondary, mismatched, incomplete,
            bitCellSamples, wav.SampleRate, wav.SourceChannels);
    }

    private static double EstimateBitCellLength(IReadOnlyList<int> edges)
    {
        // The long initial leader consists of zero bits. Its edge spacing is
        // one complete bit period. The median rejects occasional noisy edges.
        var intervals = new List<int>(Math.Min(edges.Count - 1, 4_000));
        var limit = Math.Min(edges.Count - 1, 4_000);
        for (var i = 0; i < limit; i++)
        {
            var delta = edges[i + 1] - edges[i];
            if (delta > 2 && delta < 10_000)
                intervals.Add(delta);
        }

        if (intervals.Count < 100)
            throw new InvalidDataException("Die Bitzellzeit konnte nicht zuverlässig bestimmt werden.");

        intervals.Sort();
        var median = intervals[intervals.Count / 2];
        if (median < 4)
            throw new InvalidDataException("Die erkannte Bitzellzeit ist unplausibel kurz.");

        return median;
    }

    private static List<byte> DecodeBits(IReadOnlyList<int> edges, double bitCellSamples)
    {
        var bits = new List<byte>(edges.Count);
        var i = 0;
        var shortEdgeLimit = bitCellSamples * 0.75;
        var longEdgeLimit = bitCellSamples * 1.55;

        while (i + 1 < edges.Count)
        {
            var delta = edges[i + 1] - edges[i];
            if (delta < shortEdgeLimit)
            {
                // The short interval is the middle edge of a one-bit cell.
                if (i + 2 >= edges.Count)
                    break;

                bits.Add(1);
                i += 2;
            }
            else if (delta <= longEdgeLimit)
            {
                bits.Add(0);
                i++;
            }
            else
            {
                // Preserve clock alignment across a longer-than-normal gap.
                var missing = Math.Clamp((int)Math.Round(delta / bitCellSamples), 1, 32);
                for (var n = 0; n < missing; n++)
                    bits.Add(0);
                i++;
            }
        }

        return bits;
    }

    private static byte[] PackBits(IReadOnlyList<byte> bits)
    {
        var bytes = new byte[bits.Count / 8];
        for (var i = 0; i < bytes.Length; i++)
        {
            byte value = 0;
            for (var bit = 0; bit < 8; bit++)
                value = (byte)((value << 1) | bits[i * 8 + bit]);

            bytes[i] = value;
        }

        return bytes;
    }

    private static int FindHeader(byte[] bytes)
    {
        for (var i = 32; i + 2 < bytes.Length; i++)
        {
            if (bytes[i] != 0xFF || bytes[i + 1] == 0 || bytes[i + 1] != bytes[i + 2])
                continue;

            var zeroRun = 0;
            for (var j = i - 1; j >= 0 && bytes[j] == 0; j--)
                zeroRun++;

            if (zeroRun >= 16)
                return i;
        }

        throw new InvalidDataException("Kein gültiger TI-Kassetten-Header (FF, Anzahl, Anzahl) gefunden.");
    }

    private static RecordCopy ReadRecordCopy(byte[] bytes, ref int cursor)
    {
        var available = bytes.Length - cursor;
        if (available < CopyLength)
        {
            // Do not discard the whole record: the preceding duplicate may already
            // have passed its checksum and can safely recover these 64 data bytes.
            cursor = bytes.Length;
            return new RecordCopy([], IsComplete: false, IsValid: false, available, "Unvollständige Kopie.");
        }

        var start = cursor;
        cursor += CopyLength;

        var hasSync = true;
        for (var i = 0; i < 8; i++)
            hasSync &= bytes[start + i] == 0x00;

        hasSync &= bytes[start + 8] == 0xFF;

        var data = bytes.AsSpan(start + 9, RecordLength).ToArray();
        var checksum = bytes[start + 9 + RecordLength];
        var calculated = 0;
        foreach (var value in data)
            calculated = (calculated + value) & 0xFF;

        return new RecordCopy(
            data,
            IsComplete: true,
            IsValid: hasSync && checksum == calculated,
            CopyLength,
            hasSync ? "Prüfsumme oder Synchronisation ungültig." : "Synchronisationsfolge ungültig.");
    }

    private sealed record RecordCopy(
        byte[] Data,
        bool IsComplete,
        bool IsValid,
        int BytesAvailable,
        string Error);
}
