using System.Buffers.Binary;

namespace Ti99Cassette.Audio;

/// <summary>
/// Generates the TI-99/4A cassette waveform used by the public-domain-compatible
/// tape encoder algorithm documented in dimhoff/ti99_4a_tape_decode.
/// Input is the raw tokenized PROGRAM file, not a TIFILES header.
/// </summary>
internal static class TiCassetteWavEncoder
{
    private const int SampleRate = 44_100;
    private const int SamplesPerSymbol = 32;
    private const int InitialSyncBytes = 768;
    private const int RecordSize = 64;

    public static async Task WriteAsync(
        byte[] program, string outputPath, int sampleRate, double amplitude)
    {
        if (sampleRate != SampleRate)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        var paddedLength = checked((program.Length + RecordSize - 1) / RecordSize * RecordSize);
        var recordCount = paddedLength / RecordSize;

        if (recordCount is < 1 or > 255)
            throw new InvalidDataException(
                $"Das Kassettenformat dieses Encoders erlaubt höchstens 255 Datenblöcke; gefunden: {recordCount}.");

        var padded = new byte[paddedLength];
        program.CopyTo(padded, 0);
        Array.Fill(padded, (byte)0x80, program.Length, paddedLength - program.Length);

        // Each byte uses 8 symbols. Each symbol has 32 samples.
        // Each record is sent twice; per copy: 8 zero bytes + FF + 64 data + checksum.
        // One trailing zero byte supplies the final bit-cell boundary edge for decoders.
        var encodedBytes = InitialSyncBytes + 3L + (long)recordCount * 2 * (8 + 1 + 64 + 1) + 1;
        var sampleCount = checked(encodedBytes * 8 * SamplesPerSymbol);
        var dataBytes = checked(sampleCount * 2);

        if (dataBytes > uint.MaxValue - 36)
            throw new InvalidDataException("Die erzeugte WAV-Datei wäre größer als das klassische RIFF/WAV-Format erlaubt.");

        await using var stream = new FileStream(
            outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);

        await WriteHeaderAsync(stream, (uint)dataBytes);

        var writer = new PcmWriter(stream, amplitude);

        for (var i = 0; i < InitialSyncBytes; i++)
            writer.WriteByte(0x00);

        writer.WriteByte(0xFF);
        writer.WriteByte((byte)recordCount);
        writer.WriteByte((byte)recordCount);

        for (var record = 0; record < recordCount; record++)
        {
            var offset = record * RecordSize;
            for (var copy = 0; copy < 2; copy++)
            {
                var checksum = 0;

                for (var i = 0; i < 8; i++)
                    writer.WriteByte(0x00);

                writer.WriteByte(0xFF);

                for (var i = 0; i < RecordSize; i++)
                {
                    var value = padded[offset + i];
                    checksum += value;
                    writer.WriteByte(value);
                }

                writer.WriteByte((byte)(checksum & 0xFF));
            }
        }

        // The last encoded data bit needs a following transition to be measurable.
        // The decoder ignores this extra zero byte after it has read all declared records.
        writer.WriteByte(0x00);
        await writer.FlushAsync();
    }

    private static async Task WriteHeaderAsync(Stream stream, uint dataLength)
    {
        var header = new byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 36 + dataLength);
        "WAVE"u8.CopyTo(header.AsSpan(8));
        "fmt "u8.CopyTo(header.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22), 1); // mono
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), SampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), dataLength);
        await stream.WriteAsync(header);
    }

    private sealed class PcmWriter(Stream stream, double amplitude)
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _position;
        private int _level = 1;

        public void WriteByte(byte value)
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                _level = -_level;
                WriteConstantLevel(SamplesPerSymbol / 2);

                if ((value & (1 << bit)) != 0)
                {
                    _level = -_level;
                    WriteConstantLevel(SamplesPerSymbol / 2);
                }
                else
                {
                    // A zero has no mid-bit transition, but still occupies a full bit cell.
                    WriteConstantLevel(SamplesPerSymbol / 2);
                }
            }
        }

        private void WriteConstantLevel(int samples)
        {
            var pcm = (short)Math.Round(short.MaxValue * amplitude * _level);
            for (var i = 0; i < samples; i++)
            {
                if (_position + 2 > _buffer.Length)
                    Flush();

                BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_position, 2), pcm);
                _position += 2;
            }
        }

        private void Flush()
        {
            stream.Write(_buffer, 0, _position);
            _position = 0;
        }

        public async Task FlushAsync()
        {
            if (_position > 0)
                await stream.WriteAsync(_buffer.AsMemory(0, _position));
        }
    }
}
