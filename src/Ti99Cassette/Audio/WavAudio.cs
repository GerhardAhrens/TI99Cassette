namespace Ti99Cassette.Audio;

/// <summary>Normalized mono audio samples and the source WAV format metadata.</summary>
internal sealed record WavAudio(
    float[] Samples,
    int SampleRate,
    int SourceChannels,
    int SourceBitsPerSample,
    WavSampleEncoding Encoding);

internal enum WavSampleEncoding
{
    Pcm,
    IeeeFloat
}
