using System.Buffers.Binary;
using System.Diagnostics;

namespace Ti99Cassette.Audio;

/// <summary>
/// Reads RIFF/WAVE PCM and IEEE-float audio and converts it to normalized mono samples.
/// Stereo and multichannel inputs are downmixed by averaging their channels.
/// </summary>
internal static class WavPcmReader
{
    public static async Task<WavAudio> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(file);
    }

    internal static WavAudio Parse(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 ||
            !file[..4].SequenceEqual("RIFF"u8) ||
            !file.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Die Datei ist keine gültige RIFF/WAVE-Datei.");
        }

        ushort format = 0;
        ushort channels = 0;
        ushort bitsPerSample = 0;
        ushort blockAlign = 0;
        uint sampleRate = 0;
        ReadOnlySpan<byte> data = default;

        var offset = 12;
        while (offset <= file.Length - 8)
        {
            var chunkId = file.Slice(offset, 4);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(offset + 4, 4));
            offset += 8;

            if (chunkSize > int.MaxValue || chunkSize > file.Length - offset)
                throw new InvalidDataException("Ein WAV-Chunk überschreitet das Dateiende.");

            var chunk = file.Slice(offset, (int)chunkSize);
            if (chunkId.SequenceEqual("fmt "u8))
            {
                if (chunk.Length < 16)
                    throw new InvalidDataException("Der WAV-Format-Chunk ist kürzer als 16 Bytes.");

                format = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]);
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);

                // WAVE_FORMAT_EXTENSIBLE stores the actual sub-format GUID at byte 24.
                if (format == 0xFFFE)
                {
                    if (chunk.Length < 40)
                        throw new InvalidDataException("Der WAVE_FORMAT_EXTENSIBLE-Chunk ist unvollständig.");

                    format = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
                    if (!IsPcmSubFormat(chunk[24..]) && !IsFloatSubFormat(chunk[24..]))
                        throw new NotSupportedException("Das WAVE_FORMAT_EXTENSIBLE-Subformat wird nicht unterstützt.");
                }
            }
            else if (chunkId.SequenceEqual("data"u8) && data.IsEmpty)
            {
                data = chunk;
            }

            offset = checked(offset + (int)chunkSize + ((int)chunkSize & 1));
        }

        if (channels == 0 || sampleRate == 0 || blockAlign == 0 || data.IsEmpty)
            throw new InvalidDataException("Die WAV-Datei enthält keinen vollständigen fmt- und data-Chunk.");
        if (sampleRate > int.MaxValue)
            throw new InvalidDataException("Die Abtastrate ist ungültig.");
        if (format is not (1 or 3))
            throw new NotSupportedException($"WAV-Audioformat {format} wird nicht unterstützt. Erwartet wird PCM oder IEEE Float.");
        if (format == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
            throw new NotSupportedException($"PCM mit {bitsPerSample} Bit wird nicht unterstützt.");
        if (format == 3 && bitsPerSample is not (32 or 64))
            throw new NotSupportedException($"IEEE Float mit {bitsPerSample} Bit wird nicht unterstützt.");

        var bytesPerSample = bitsPerSample / 8;
        var minimumBlockAlign = checked(channels * bytesPerSample);
        if (blockAlign < minimumBlockAlign || data.Length % blockAlign != 0)
            throw new InvalidDataException("Die WAV-Blockausrichtung oder Datenlänge ist ungültig.");

        var frameCount = data.Length / blockAlign;
        if (frameCount == 0)
            throw new InvalidDataException("Der WAV-Datenbereich ist leer.");

        var samples = new float[frameCount];
        for (var frame = 0; frame < frameCount; frame++)
        {
            var frameOffset = checked(frame * blockAlign);
            double sum = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var sampleOffset = checked(frameOffset + channel * bytesPerSample);
                sum += ReadSample(data.Slice(sampleOffset, bytesPerSample), format, bitsPerSample);
            }

            samples[frame] = (float)Math.Clamp(sum / channels, -1d, 1d);
        }

        return new WavAudio(
            samples,
            checked((int)sampleRate),
            channels,
            bitsPerSample,
            format == 1 ? WavSampleEncoding.Pcm : WavSampleEncoding.IeeeFloat);
    }

    private static bool IsPcmSubFormat(ReadOnlySpan<byte> subFormat) =>
        subFormat.Length >= 16 && subFormat[..16].SequenceEqual(
            new byte[] { 1, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71 });

    private static bool IsFloatSubFormat(ReadOnlySpan<byte> subFormat) =>
        subFormat.Length >= 16 && subFormat[..16].SequenceEqual(
            new byte[] { 3, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71 });

    private static float ReadSample(ReadOnlySpan<byte> bytes, ushort format, ushort bitsPerSample)
    {
        if (format == 3)
        {
            var value = bitsPerSample == 32
                ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes))
                : (float)BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(bytes));
            return float.IsFinite(value) ? Math.Clamp(value, -1f, 1f) : 0f;
        }

        return bitsPerSample switch
        {
            8 => (bytes[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
            24 => ReadInt24(bytes) / 8_388_608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2_147_483_648f,
            _ => throw new UnreachableException()
        };
    }

    private static int ReadInt24(ReadOnlySpan<byte> bytes)
    {
        var value = bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
        return (value & 0x0080_0000) != 0 ? value | unchecked((int)0xFF00_0000) : value;
    }
}
