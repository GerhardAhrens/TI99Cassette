# TI99Cassette (.NET 10)

Konvertiert Listings oder tokenisierte TI-99/4A-BASIC-Programme in WAV-Kassettenaudio.

## Anforderungen

- .NET 10 SDK
- Python 3.8+
- xdt99 (`xbas99.py` und `xdm99.py`) im PATH oder als Pfad übergeben

xdt99: https://github.com/endlos99/xdt99  
Dokumentation: https://endlos99.github.io/xdt99/

## Build

```bash
dotnet build
```

## Beispiele

Listing tokenisieren und als WAV ausgeben:

```bash
dotnet run --project src/Ti99Cassette -- HELLO.bas HELLO.wav --dialect basic
```

Extended-BASIC-Listing:

```bash
dotnet run --project src/Ti99Cassette -- GAME.xb GAME.wav --dialect extended
```

Bereits tokenisierte Programmdatei:

```bash
dotnet run --project src/Ti99Cassette -- GAME.prg GAME.wav
```

TIFILES-Datei:

```bash
dotnet run --project src/Ti99Cassette -- GAME.tfi GAME.wav
```

WAV-Datei zurück in eine tokenisierte Programmdatei dekodieren:

```bash
dotnet run --project src/Ti99Cassette -- decode GAME.wav GAME.prg
```

Wenn die Tools nicht im PATH liegen:

```bash
dotnet run --project src/Ti99Cassette -- HELLO.bas HELLO.wav \
  --python python3 \
  --xbas99 /opt/xdt99/xbas99.py \
  --xdm99 /opt/xdt99/xdm99.py
```

## Technischer Ablauf

- `.bas`, `.txt`, `.xb`: `xbas99 -c` erzeugt das tokenisierte `.prg`.
- `.prg`: wird als tokenisiertes Programm direkt verarbeitet.
- `.tfi`: `xdm99 -F` entfernt den TIFILES-Container und extrahiert die Programmdatei.
- Anschließend werden 64-Byte-Datenblöcke mit Synchronisationsbytes, doppelter Übertragung und 8-Bit-Prüfsumme codiert.
- Die biphasische Modulation wird als 44,1-kHz-, 16-Bit-, Mono-PCM-WAV geschrieben.
- `decode` liest WAV-Dateien (PCM 8/16/24/32 Bit oder IEEE Float 32/64 Bit), wertet den ersten Kanal aus, erkennt die Bitzellzeit, prüft die doppelt gespeicherten 64-Byte-Datensätze und schreibt die dekodierten Daten als `.prg`.

## Hinweise / Grenzen

1. `xbas99` ist ein externer Compiler. Laut dessen Dokumentation unterscheidet er syntaktisch nicht streng zwischen TI BASIC und Extended BASIC. `--dialect` ist daher derzeit eine Kennzeichnung und keine Dialektvalidierung.
2. Die Audio-Codierung folgt dem dokumentierten TI-99/4A-Tape-Encoder-Verfahren. Ein Test mit echter Hardware ist vor einer Archiv-/Massenproduktion erforderlich.
3. Der Encoder erzeugt klassische RIFF/WAV-Dateien. Die aktuelle Implementierung begrenzt die Datenmenge auf 255 Kassetten-Datensätze.
4. Der Decoder ist die erste Implementierungsstufe und ist zunächst auf das vom Encoder erzeugte, kontinuierliche TI-Signal ausgelegt. Stark verrauschte, übersteuerte oder in der Geschwindigkeit stark schwankende Kassettenaufnahmen benötigen weitere Resynchronisations- und Fehlerkorrekturverbesserungen.
5. Der Decoder gibt vollständige 64-Byte-Datensätze aus. Wenn die ursprüngliche Programmdatei nicht durch 64 teilbar war, enthält die Ausgabe deshalb die vom Kassettenformat benötigten `0x80`-Füllbytes.
6. Die BASIC-Tokenisierung und die WAV-Erzeugung sind getrennt. Damit kann später ein nativer C#-Tokenizer ergänzt werden, ohne den Audio-Encoder zu verändern.

## Lizenzhinweis

Die WAV-Modulationsroutine wurde eigenständig in C# anhand des beschriebenen Protokolls implementiert. Die Referenzimplementierung `dimhoff/ti99_4a_tape_decode` steht unter MIT-Lizenz. `xdt99` steht unter GPL-3.0 und wird hier als externes Tool aufgerufen, nicht in diesen Quellcode eingebettet.


## WAV-Decoder

Eine erste native Decoder-Stufe ist enthalten:

```bash
dotnet run --project src/Ti99Cassette -- decode HELLO.wav HELLO.prg
```

Der Decoder liest PCM- und IEEE-Float-WAV-Dateien, mischt Mehrkanal-Audio auf Mono, erkennt Signalflanken, rekonstruiert Bits und prüft die doppelten 64-Byte-Datensätze samt Prüfsumme. Die WAV-Datei muss eine Aufnahme des hier implementierten TI-Kassettenformats sein.

Die Decoderklassen sind getrennt: `WavPcmReader`, `SignalEdgeDetector` und `TiCassetteWavDecoder`. Ein echter Hardwaretest und Tests mit unabhängigen Kassettenaufnahmen stehen noch aus.
