using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Ti99Cassette.Audio;
using Ti99Cassette.Basic;

namespace Ti99Cassette;

internal static class Cli
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            PrintHelp();
            Console.ReadKey();
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            if (args[0].Trim().Equals("bas2wav", StringComparison.OrdinalIgnoreCase))
            {
                return await EncodeBasicAsync(args[1..]);
            }

            if (args[0].Trim().Equals("wav2bas", StringComparison.OrdinalIgnoreCase))
            {
                return await DecodeBasicAsync(args);
            }

            if (args[0].Trim().Equals("checkwav", StringComparison.OrdinalIgnoreCase))
            {
                return await CheckWavAsync(args);
            }

            if (args[0].Equals("decode", StringComparison.OrdinalIgnoreCase))
            {
                return await DecodeAsync(args);
            }

            if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                return await ListAsync(args);
            }

            if (args[0].Equals("tokenize", StringComparison.OrdinalIgnoreCase))
            {
                return await TokenizeAsync(args);
            }

            var options = Options.Parse(args);
            var input = Path.GetFullPath(options.Input);
            var output = Path.GetFullPath(options.Output);

            if (!File.Exists(input))
                throw new FileNotFoundException("Eingabedatei nicht gefunden.", input);

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);

            var workDir = Path.Combine(Path.GetTempPath(), "ti99cassette-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);

            try
            {
                var programBytes = await InputLoader.LoadProgramAsync(input, workDir, options.Python, options.Xdm99, options.Dialect == "extended" ? TiBasicDialect.ExtendedBasic : TiBasicDialect.Basic);

                if (programBytes.Length == 0)
                {
                    throw new InvalidDataException("Das Programm ist leer.");
                }

                await TiCassetteWavEncoder.WriteAsync(programBytes, output, options.SampleRate, options.Amplitude);

                Console.WriteLine($"Eingabe:       {input}");
                Console.WriteLine($"Ausgabe:       {output}");
                Console.WriteLine($"Programm:      {programBytes.Length:N0} Bytes");
                Console.WriteLine($"Abtastrate:    {options.SampleRate:N0} Hz");
                Console.WriteLine($"Dialekt:       {options.Dialect}");
                Console.WriteLine("Tokenizer:     native C#-Implementierung.");
                Console.ReadKey();
                return 0;
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); }
                catch (IOException) { /* Temp cleanup is best effort. */ }
                catch (UnauthorizedAccessException) { /* Temp cleanup is best effort. */ }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Fehler: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> DecodeAsync(string[] args)
    {
        if (args.Length != 3)
        {
            throw new ArgumentException("Verwendung: ti99cassette decode <input.wav> <output.prg>");
        }

        var input = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("WAV-Eingabedatei nicht gefunden.", input);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var result = await Audio.TiCassetteWavDecoder.DecodeFileAsync(input);
        await File.WriteAllBytesAsync(output, result.Data);

        Console.WriteLine($"WAV:                 {input}");
        Console.WriteLine($"Programmdatei:       {output}");
        Console.WriteLine($"Datensätze:          {result.RecordCount}");
        Console.WriteLine($"Dekodierte Bytes:    {result.Data.Length:N0}");
        Console.WriteLine($"Abtastrate:          {result.SampleRate:N0} Hz ({result.Channels} Kanal/Kanäle)");
        Console.WriteLine($"Ermittelte Bitzelle: {result.EstimatedBitCellSamples:F2} Samples");
        Console.WriteLine($"Prüfsummen OK:       {result.ValidPrimaryCopies + result.ValidSecondaryCopies}");
        Console.WriteLine($"Unvollständige Kopien: {result.IncompleteCopies}");
        if (result.MismatchedCopies > 0)
        {
            Console.WriteLine($"Warnung:             {result.MismatchedCopies} doppelte Datensatzkopie(n) unterscheiden sich.");
        }

        Console.ReadKey();

        return 0;
    }



    private static async Task<int> CheckWavAsync(string[] args)
    {
        if (args.Length != 2)
        {
            throw new ArgumentException("Verwendung: ti99cassette checkwav <input.wav>");
        }

        var input = Path.GetFullPath(args[1]);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("WAV-Eingabedatei nicht gefunden.", input);
        }

        if (!Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("checkwav erwartet eine WAV-Datei mit der Endung .wav.");
        }

        var fileInfo = await InspectWavContainerAsync(input);
        var wav = await WavPcmReader.ReadAsync(input);
        var peak = 0f;
        var minimum = 1f;
        var maximum = -1f;
        double sumSquares = 0;
        double sum = 0;
        var clippedSamples = 0;

        foreach (var sample in wav.Samples)
        {
            var absolute = Math.Abs(sample);
            peak = Math.Max(peak, absolute);
            minimum = Math.Min(minimum, sample);
            maximum = Math.Max(maximum, sample);
            sumSquares += (double)sample * sample;
            sum += sample;
            if (absolute >= 0.999f)
            {
                clippedSamples++;
            }
        }

        var rms = Math.Sqrt(sumSquares / wav.Samples.Length);
        var dcOffset = sum / wav.Samples.Length;
        var duration = wav.Samples.Length / (double)wav.SampleRate;
        var encoding = wav.Encoding == WavSampleEncoding.Pcm ? "PCM" : "IEEE Float";
        var clippedPercent = clippedSamples * 100d / wav.Samples.Length;

        Console.WriteLine("1. Analyse des WAV-Containers");
        Console.WriteLine($"   Datei:              {input}");
        Console.WriteLine($"   Dateigröße:         {fileInfo.FileLength:N0} Bytes");
        Console.WriteLine($"   RIFF-Größenfeld:    {fileInfo.DeclaredRiffSize:N0} Bytes");
        Console.WriteLine($"   Erwartete RIFF-Gr.: {fileInfo.ExpectedRiffSize:N0} Bytes");
        Console.WriteLine($"   Datenblock:         {fileInfo.DataSize:N0} Bytes");
        Console.WriteLine($"   Audioformat:        {encoding}");
        Console.WriteLine($"   Abtastrate:         {wav.SampleRate:N0} Hz");
        Console.WriteLine($"   Kanäle:             {wav.SourceChannels}");
        Console.WriteLine($"   Bit-Tiefe:          {wav.SourceBitsPerSample} Bit");
        Console.WriteLine($"   Dauer:              {TimeSpan.FromSeconds(duration):hh\\:mm\\:ss\\.fff}");
        Console.WriteLine($"   Sample-Anzahl:      {wav.Samples.Length:N0}");
        Console.WriteLine(fileInfo.RiffSizeMatches
            ? "   RIFF-Längenfeld:    OK"
            : "   RIFF-Längenfeld:    FEHLER – Dateigröße und RIFF-Angabe stimmen nicht überein.");

        Console.WriteLine();
        Console.WriteLine("2. Analyse des digitalen Signalpegels");
        Console.WriteLine($"   Minimum:            {minimum:P1}");
        Console.WriteLine($"   Maximum:            {maximum:P1}");
        Console.WriteLine($"   Spitzenpegel:       {peak:P1}");
        Console.WriteLine($"   RMS-Pegel:          {rms:P1}");
        Console.WriteLine($"   DC-Offset:          {dcOffset:P2}");
        Console.WriteLine($"   Clipping:           {clippedSamples:N0} Samples ({clippedPercent:F4} %)");

        if (peak < 0.05f || rms < 0.02)
        {
            Console.WriteLine("   Pegelhinweis:       Sehr niedriger digitaler Signalpegel. Wiedergabepegel vorsichtig prüfen.");
        }
        else if (clippedSamples > 0 || peak >= 0.999f)
        {
            Console.WriteLine("   Pegelhinweis:       Signal erreicht den digitalen Vollpegel. Mögliche Übersteuerung prüfen.");
        }
        else
        {
            Console.WriteLine("   Pegelhinweis:       Kein auffälliger digitaler Pegel anhand der WAV-Samples erkannt.");
        }

        Console.WriteLine("   Hinweis:            Der tatsächliche analoge Ausgangspegel hängt zusätzlich vom Abspielgerät ab.");

        Console.WriteLine();
        Console.WriteLine("3. Analyse des TI-Kassettensignals");
        var cassette = await TiCassetteWavDecoder.DecodeFileAsync(input);
        var expectedCopies = cassette.RecordCount * 2;
        var validCopies = cassette.ValidPrimaryCopies + cassette.ValidSecondaryCopies;
        var damagedCopies = expectedCopies - validCopies;

        Console.WriteLine("   TI-Kassettenformat: erkannt");
        Console.WriteLine($"   Datensätze:         {cassette.RecordCount:N0}");
        Console.WriteLine($"   Dekodierte Daten:   {cassette.Data.Length:N0} Bytes ({cassette.RecordCount:N0} × 64 Bytes)");
        Console.WriteLine($"   Bitzellenlänge:     {cassette.EstimatedBitCellSamples:F2} Samples");
        Console.WriteLine($"   Gültige Kopien:     {validCopies:N0} von {expectedCopies:N0}");
        Console.WriteLine($"   Unvollständige:     {cassette.IncompleteCopies:N0}");
        Console.WriteLine($"   Abweichende Paare:  {cassette.MismatchedCopies:N0}");

        if (damagedCopies == 0 && cassette.IncompleteCopies == 0 && cassette.MismatchedCopies == 0 && fileInfo.RiffSizeMatches)
        {
            Console.WriteLine();
            Console.WriteLine("Ergebnis: OK – WAV-Container und TI-Kassettendaten sind vollständig lesbar.");
            Console.ReadKey();
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine("Ergebnis: WARNUNG – mindestens eine Container- oder Datenprüfung ist auffällig.");
            if (damagedCopies > 0 || cassette.IncompleteCopies > 0 || cassette.MismatchedCopies > 0)
            {
                Console.WriteLine("           Die TI-Datenkopien sind teilweise beschädigt oder unvollständig.");
            }

            if (!fileInfo.RiffSizeMatches)
            {
                Console.WriteLine("           Einige WAV-Player können die Wiedergabe wegen des falschen RIFF-Längenfelds vorzeitig beenden.");
            }

            Console.ReadKey();
        }

        return 0;
    }

    private static async Task<WavContainerInfo> InspectWavContainerAsync(string path)
    {
        var file = await File.ReadAllBytesAsync(path);
        if (file.Length < 12 || !file.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !file.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Die Datei besitzt keinen gültigen RIFF/WAVE-Header.");
        }

        var declaredRiffSize = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4, 4));
        ulong dataSize = 0;
        var offset = 12;
        while (offset <= file.Length - 8)
        {
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset + 4, 4));
            var chunkDataOffset = offset + 8;
            if (chunkSize > int.MaxValue || chunkSize > file.Length - chunkDataOffset)
                throw new InvalidDataException($"WAV-Chunk bei Dateiposition {offset} überschreitet das Dateiende.");

            if (file.AsSpan(offset, 4).SequenceEqual("data"u8))
            {
                dataSize = chunkSize;
                break;
            }

            offset = checked(chunkDataOffset + (int)chunkSize + ((int)chunkSize & 1));
        }

        if (dataSize == 0)
            throw new InvalidDataException("Kein nichtleerer data-Chunk in der WAV-Datei gefunden.");

        var expectedRiffSize = (ulong)file.Length - 8;
        return new WavContainerInfo(
            file.Length, declaredRiffSize, expectedRiffSize, dataSize,
            declaredRiffSize == expectedRiffSize);
    }

    private sealed record WavContainerInfo(long FileLength, uint DeclaredRiffSize, ulong ExpectedRiffSize, ulong DataSize, bool RiffSizeMatches);

    private static async Task<int> TokenizeAsync(string[] args)
    {
        if (args.Length != 3)
        {
            throw new ArgumentException("Verwendung: ti99cassette tokenize <input.bas> <output.prg>");
        }

        var input = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        if (!File.Exists(input)) throw new FileNotFoundException("Listing-Datei nicht gefunden.", input);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var source = await File.ReadAllTextAsync(input, Encoding.UTF8);
        var program = new TiBasicProgramCodec().Encode(source, TiBasicDialect.ExtendedBasic);
        await File.WriteAllBytesAsync(output, program);
        Console.WriteLine($"Listing:         {input}");
        Console.WriteLine($"Programmdatei:   {output}");
        Console.WriteLine($"Programmgröße:   {program.Length:N0} Bytes");
        return 0;
    }

    private static async Task<int> ListAsync(string[] args)
    {
        if (args.Length != 3)
            throw new ArgumentException("Verwendung: ti99cassette list <input.prg> <output.bas>");
        var input = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        if (!File.Exists(input)) throw new FileNotFoundException("PRG-Eingabedatei nicht gefunden.", input);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var decoded = new TiBasicProgramCodec().DecodeWithDialect(await File.ReadAllBytesAsync(input));
        var source = decoded.Source;
        await File.WriteAllTextAsync(output, source, new System.Text.UTF8Encoding(false));
        Console.WriteLine($"Programmdatei: {input}");
        Console.WriteLine($"Listing:       {output}");
        Console.WriteLine($"Dialekt:       {FormatDialect(decoded.Dialect)}");
        Console.WriteLine($"Zeilen:        {source.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length}");
        return 0;
    }

    private static async Task<int> EncodeBasicAsync(string[] args)
    {
        var options = Options.Parse(args);
        var input = Path.GetFullPath(options.Input);
        var output = Path.GetFullPath(options.Output);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("BASIC-Eingabedatei nicht gefunden.", input);
        }

        var extension = Path.GetExtension(input).ToLowerInvariant();
        if (extension is not (".bas" or ".txt" or ".xbas"))
        {
            throw new NotSupportedException("bas2wav akzeptiert .bas, .txt oder .xbas.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var source = await File.ReadAllTextAsync(input, Encoding.UTF8);
        var dialect = options.Dialect == "extended" ? TiBasicDialect.ExtendedBasic : TiBasicDialect.Basic;
        var program = new TiBasicProgramCodec().Encode(source, dialect);
        await TiCassetteWavEncoder.WriteAsync(program, output, options.SampleRate, options.Amplitude);

        Console.WriteLine($"Listing:       {input}");
        Console.WriteLine($"WAV:           {output}");
        Console.WriteLine($"Dialekt:       {options.Dialect}");
        Console.WriteLine($"Programm:      {program.Length:N0} Bytes");
        Console.WriteLine($"Abtastrate:    {options.SampleRate:N0} Hz");

        Console.ReadKey();

        return 0;
    }

    private static async Task<int> DecodeBasicAsync(string[] args)
    {
        if (args.Length != 3)
        {
            throw new ArgumentException("Verwendung: ti99cassette wav2bas <input.wav> <output.bas>");
        }

        var input = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("WAV-Eingabedatei nicht gefunden.", input);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var cassette = await TiCassetteWavDecoder.DecodeFileAsync(input);
        var decoded = new TiBasicProgramCodec().DecodeWithDialect(cassette.Data);
        await File.WriteAllTextAsync(output, decoded.Source, new UTF8Encoding(false));

        Console.WriteLine($"WAV:                 {input}");
        Console.WriteLine($"Listing:             {output}");
        Console.WriteLine($"Erkannter Dialekt:   {FormatDialect(decoded.Dialect)}");
        Console.WriteLine($"Datensätze:          {cassette.RecordCount}");
        Console.WriteLine($"Dekodierte Bytes:    {cassette.Data.Length:N0}");
        Console.WriteLine($"Prüfsummen OK:       {cassette.ValidPrimaryCopies + cassette.ValidSecondaryCopies}");

        Console.ReadKey();

        return 0;
    }

    private static string FormatDialect(TiBasicDialect dialect) => dialect switch
    {
        TiBasicDialect.ExtendedBasic => "TI Extended BASIC (eindeutige Extended-Token gefunden)",
        _ => "TI BASIC-kompatibel (keine eindeutigen Extended-Token gefunden)"
    };

    private static void PrintHelp()
    {
        Console.WriteLine("""
        TI-99/4A BASIC <-> WAV

        Verwendung:
          ti99cassette <input> <output.wav> [Optionen]
          ti99cassette decode <input.wav> <output.prg>
          ti99cassette list <input.prg> <output.bas>
          ti99cassette tokenize <input.bas> <output.prg>
          ti99cassette bas2wav <input.bas> <output.wav> [--dialect basic|extended]
          ti99cassette wav2bas <input.wav> <output.bas>
          ti99cassette checkwav <input.wav>

        Eingabe:
          .bas/.txt   ASCII-Listing; native C#-Tokenisierung
          .prg        bereits tokenisiertes BASIC-Programm
          .tfi        TIFILES-Datei; wird mit xdm99 extrahiert

        Optionen:
          --dialect basic|extended   Zieldialekt (Standard: basic; Extended-Tokens werden geprüft)
          --sample-rate 44100        WAV-Abtastrate (unterstützt: 44100)
          --amplitude 0.85           Pegel 0.05 bis 1.0
          --python python            Python-Interpreter (nur für TIFILES-Import)
          --xdm99 /path/xdm99.py     Pfad zum xdm99-Skript (nur für TIFILES-Import)
          --help

        Beispiel:
          ti99cassette HELLO.bas HELLO.wav --dialect extended
          ti99cassette GAME.prg GAME.wav
          ti99cassette GAME.tfi GAME.wav
          ti99cassette decode HELLO.wav HELLO.prg
          ti99cassette list HELLO.prg HELLO.bas
          ti99cassette bas2wav GAME.bas GAME.wav --dialect extended
          ti99cassette wav2bas GAME.wav GAME.bas
          ti99cassette checkwav GAME.wav
        """);
    }
}

internal sealed record Options(
    string Input,
    string Output,
    string Dialect,
    int SampleRate,
    double Amplitude,
    string Python,
    string Xdm99)
{
    public static Options Parse(string[] args)
    {
        if (args.Length < 2)
            throw new ArgumentException("Eingabedatei und Ausgabedatei sind erforderlich. --help zeigt die Hilfe.");

        var input = args[0];
        var output = args[1];
        var dialect = "basic";
        var sampleRate = 44_100;
        var amplitude = 0.85;
        var python = "python";
        var xdm99 = "xdm99.py";

        for (var i = 2; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
                throw new ArgumentException($"Wert für Option {args[i]} fehlt.");

            var value = args[++i];
            switch (args[i - 1])
            {
                case "--dialect":
                    dialect = value.ToLowerInvariant();
                    if (dialect is not ("basic" or "extended"))
                        throw new ArgumentException("--dialect muss basic oder extended sein.");
                    break;
                case "--sample-rate":
                    sampleRate = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                    if (sampleRate != 44_100)
                        throw new ArgumentException("Der Encoder verwendet derzeit die originale 44.100-Hz-Symbolzeitbasis.");
                    break;
                case "--amplitude":
                    amplitude = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                    if (amplitude is < 0.05 or > 1.0)
                        throw new ArgumentException("--amplitude muss zwischen 0.05 und 1.0 liegen.");
                    break;
                case "--python": python = value; break;
                case "--xdm99": xdm99 = value; break;
                default: throw new ArgumentException($"Unbekannte Option: {args[i - 1]}");
            }
        }

        return new Options(input, output, dialect, sampleRate, amplitude, python, xdm99);
    }
}

internal static class InputLoader
{
    public static async Task<byte[]> LoadProgramAsync(
        string input, string workDir, string python, string xdm99, TiBasicDialect dialect)
    {
        var extension = Path.GetExtension(input).ToLowerInvariant();

        if (extension is ".bas" or ".txt" or ".xb")
        {
            var source = await File.ReadAllTextAsync(input, Encoding.UTF8);
            return new TiBasicProgramCodec().Encode(source, dialect);
        }

        if (extension == ".prg")
            return await File.ReadAllBytesAsync(input);

        if (extension is ".tfi" or ".tifiles")
        {
            var extracted = Path.Combine(workDir, "program.prg");
            await RunPythonToolAsync(python, xdm99,
                ["-F", input, "-o", extracted], workDir);

            if (!File.Exists(extracted))
                throw new FileNotFoundException("xdm99 hat keine extrahierte Programmdatei erzeugt.");

            return await File.ReadAllBytesAsync(extracted);
        }

        throw new NotSupportedException(
            $"Dateiendung '{extension}' wird nicht unterstützt. Erlaubt: .bas, .txt, .xb, .prg, .tfi.");
    }

    private static async Task RunPythonToolAsync(
        string python, string script, IEnumerable<string> arguments, string workingDirectory)
    {
        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        start.ArgumentList.Add(script);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Python konnte nicht gestartet werden ('{python}'). Installiere Python 3 und prüfe den PATH.", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"Tool '{script}' ist mit Exitcode {process.ExitCode} fehlgeschlagen.\n{stdout}\n{stderr}".Trim());

        if (!string.IsNullOrWhiteSpace(stdout))
            Console.WriteLine(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr))
            Console.Error.WriteLine(stderr.Trim());
    }
}
