# TI99Cassette (.NET 11)

![NET](https://img.shields.io/badge/NET-11-green.svg)
![License](https://img.shields.io/badge/License-MIT-blue.svg)
![VS2026](https://img.shields.io/badge/Visual%20Studio-2026-white.svg)
![Version](https://img.shields.io/badge/Version-1.0.2026.0-yellow.svg)


# Projekt
Konvertiert Listings und/oder tokenisierte TI-99/4A-BASIC-Programme in WAV-Kassettenaudio.

## Anforderungen

- .NET 11, C#

## TI 99/4A Setting

<img src="TI99_screen.png" style="width:650px;"/>

Heute ist es möglich, an einem TI-99/4A auch ein moderenen TFT-Bildschirm zu betreiben. Die Bildschirmauflösung beträgt 256x192 Pixel, die Farbtiefe 16 Farben. Hierzu wird eine RCA-HDMI Adapter verwendet.

<img src="TI99-4a-Setting.png" style="width:650px;"/>

## Beispielsource TI-Basic

```basic
100 REM ==============================
110 REM LED RECHNER V2.0
120 REM TI-99/4A EXTENDED BASIC
130 REM ==============================

140 CALL CLEAR
150 PRINT "=============================="
160 PRINT "       LED RECHNER V2.0"
170 PRINT "=============================="
180 PRINT
190 PRINT "1 - EINZELNE LED"
200 PRINT "2 - LED REIHENSCHALTUNG"
210 PRINT "3 - LED PARALLELSCHALTUNG"
220 PRINT "4 - WIDERSTAND FARBCODE"
230 PRINT "5 - PROGRAMM BEENDEN"
240 PRINT
250 INPUT "IHRE AUSWAHL: ":M
...
```


## Grundlegende Funktionsweise
Diese Tool wurde erstellt um die Grundlagen zu schaffen, alte TI-99/4A-BASIC-Listings in WAV-Dateien zu konvertieren. Es tokenisiert BASIC-Listings und erzeugt daraus ein Kassetten-Audiosignal, das auf einem echten TI-99/4A abgespielt werden kann.
Über die Anweisungen `OLD CS1` kann das Listing wieder in den Speicher geladen werden. Die erzeugten WAV-Dateien können auch mit einem Emulator abgespielt werden.
Umgekehrt können WAV-Dateien, die das TI-Kassettenformat enthalten, wieder in BASIC-Listings oder tokenisierte Programme zurückkonvertiert werden.

## Beispiele

Listing tokenisieren und als WAV ausgeben:

```bash
Cli.RunAsync(new string[] { "bas2wav", @"c:\_Downloads\TI99Cassette\VorwiderstandsRechner.bas", "c:\\_Downloads\\TI99Cassette\\VorwiderstandsRechnerOut.wav", "dialect extended" });
```

BASIC-Listing:

```bash
Cli.RunAsync(new string[] { "wav2bas", @"d:\TI99 Entwicklung\WAV-Dateien\Source.wav", @"d:\TI99 Entwicklung\WAV-Dateien\SourceOut.xbas"});
```

WAV-Datei prüfen, ohne eine Ausgabedatei zu erzeugen:

```bash
Cli.RunAsync(new string[] { "checkwav", @"d:\TI99 Entwicklung\WAV-Dateien\Source.wav" });
```

`checkwav` analysiert zuerst den WAV-Container und die Audioeigenschaften (Format,
Abtastrate, Kanäle, Bit-Tiefe, Dauer, Signalpegel und Clipping). Anschließend
versucht es, das TI-Kassettensignal vollständig zu dekodieren und die Prüfsummen
der doppelten 64-Byte-Datensätze zu kontrollieren. Bei beschädigten, aber noch
rekonstruierbaren redundanten Kopien wird eine Warnung ausgegeben.


## Technischer Ablauf

- `.bas`, `.txt`, `.xb`: `TiBasicProgramCodec` erzeugt das tokenisierte `.prg` direkt in C#.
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

Der Decoder liest PCM- und IEEE-Float-WAV-Dateien, mischt Mehrkanal-Audio auf Mono, erkennt Signalflanken, rekonstruiert Bits und prüft die doppelten 64-Byte-Datensätze samt Prüfsumme. Die WAV-Datei muss eine Aufnahme des hier implementierten TI-Kassettenformats sein.

Die Decoderklassen sind getrennt: `WavPcmReader`, `SignalEdgeDetector` und `TiCassetteWavDecoder`. Ein echter Hardwaretest und Tests mit unabhängigen Kassettenaufnahmen stehen noch aus.
