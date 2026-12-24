using System.Globalization;
using System.Text;

namespace Ti99Cassette.Basic;

/// <summary>TI-99/4A BASIC language dialect.</summary>
public enum TiBasicDialect
{
    Basic,
    ExtendedBasic
}

/// <summary>Decoded BASIC source together with its detected dialect.</summary>
public sealed record TiBasicDecodedProgram(string Source, TiBasicDialect Dialect);

/// <summary>Native encoder/decoder for conventional TI-99/4A BASIC program images.</summary>
public sealed class TiBasicProgramCodec
{
    private const byte QuotedStringToken = 0xC7;
    private const byte UnquotedStringToken = 0xC8;
    private const byte LineNumberToken = 0xC9;
    private const int LastAddress = 0x37D8;
    private const int MaximumLineTokenBytes = 254;

    private enum Follow { Statement, QuotedString, UnquotedString, LineNumber, LineOrStatement, Run, Comment, Image, Data, Keep, GoPrefix }
    private sealed record Keyword(string Text, Follow Next);

    // Token values are 0x81 + index. Empty entries are reserved token slots.
    private static readonly string?[] TokenNames =
    [
        "ELSE", "::", "!", "IF", "GO", "GOTO", "GOSUB", "RETURN", "DEF", "DIM", "END", "FOR", "LET", "BREAK", "UNBREAK", "TRACE", "UNTRACE", "INPUT", "DATA", "RESTORE", "RANDOMIZE", "NEXT", "READ", "STOP", "DELETE", "REM", "ON", "PRINT", "CALL", "OPTION", "OPEN", "CLOSE", "SUB", "DISPLAY", "IMAGE", "ACCEPT", "ERROR", "WARNING", "SUBEXIT", "SUBEND", "RUN", "LINPUT",
        null, null, null, null, null, "THEN", "TO", "STEP", ",", ";", ":", ")", "(", "&", null, "OR", "AND", "XOR", "NOT", "=", "<", ">", "+", "-", "*", "/", "^", null, "qs", "us", "ln", "EOF",
        "ABS", "ATN", "COS", "EXP", "INT", "LOG", "SGN", "SIN", "SQR", "TAN", "LEN", "CHR$", "RND", "SEG$", "POS", "VAL", "STR$", "ASC", "PI", "REC", "MAX", "MIN", "RPT$", null, null, null, null, null, null,
        "NUMERIC", "DIGIT", "UALPHA", "SIZE", "ALL", "USING", "BEEP", "ERASE", "AT", "BASE", null, "VARIABLE", "RELATIVE", "INTERNAL", "SEQUENTIAL", "OUTPUT", "UPDATE", "APPEND", "FIXED", "PERMANENT", "TAB", "#", "VALIDATE", null
    ];

    // Program tokens which are documented as Extended BASIC-only. DISPLAY, BASE,
    // VARIABLE, file-mode keywords and the ordinary language tokens are shared.
    private static readonly HashSet<byte> ExtendedOnlyTokens =
    [
        0x82, 0x83, // ::, !
        0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, // IMAGE .. SUBEND
        0xAA, // LINPUT
        0xBA, 0xBB, 0xBC, 0xBD, // OR, AND, XOR, NOT
        0xDD, 0xDF, 0xE0, 0xE1, // PI, MAX, MIN, RPT$
        0xE8, 0xE9, 0xEA, 0xEB, 0xEC, 0xED, 0xEE, 0xEF, 0xF0, // ACCEPT validation / screen
        0xFE // VALIDATE
    ];

    private static readonly IReadOnlyDictionary<string, (byte Token, Follow Follow)> Keywords = BuildKeywords();
    private static IReadOnlyDictionary<string, (byte, Follow)> BuildKeywords()
    {
        var result = new Dictionary<string, (byte, Follow)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < TokenNames.Length; i++)
        {
            var name = TokenNames[i];
            if (string.IsNullOrEmpty(name) || name is "qs" or "us" or "ln" or "EOF") continue;
            var follow = name switch
            {
                "ELSE" or "THEN" => Follow.LineOrStatement,
                "GO" => Follow.GoPrefix,
                "RUN" => Follow.Run,
                "GOTO" or "GOSUB" or "RETURN" or "BREAK" or "UNBREAK" or "RESTORE" or "ERROR" or "USING" => Follow.LineNumber,
                "REM" or "!" => Follow.Comment,
                "DATA" => Follow.Data,
                "IMAGE" => Follow.Image,
                "CALL" or "SUB" => Follow.UnquotedString,
                "," => Follow.Keep,
                _ => Follow.Statement
            };
            result[name] = ((byte)(0x81 + i), follow);
        }
        return result;
    }

    /// <summary>Encodes source using the requested dialect. The parameterless overload remains permissive for compatibility.</summary>
    public byte[] Encode(string source) => EncodeCore(source, null);

    public byte[] Encode(string source, TiBasicDialect dialect)
    {
        if (dialect is not (TiBasicDialect.Basic or TiBasicDialect.ExtendedBasic))
            throw new ArgumentOutOfRangeException(nameof(dialect));
        return EncodeCore(source, dialect);
    }

    private byte[] EncodeCore(string source, TiBasicDialect? dialect)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = new SortedDictionary<int, byte[]>();
        using var reader = new StringReader(source);
        string? raw;
        var lineIndex = 0;
        while ((raw = reader.ReadLine()) is not null)
        {
            lineIndex++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var first = 0;
            while (first < raw.Length && char.IsWhiteSpace(raw[first])) first++;
            var numberStart = first;
            while (first < raw.Length && char.IsAsciiDigit(raw[first])) first++;
            if (first == numberStart || first == raw.Length || !char.IsWhiteSpace(raw[first]))
                throw new FormatException($"Zeile {lineIndex}: Zeilennummer und Anweisung erwartet.");
            if (!int.TryParse(raw.AsSpan(numberStart, first - numberStart), NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber) || lineNumber is < 1 or > 32767)
                throw new FormatException($"Zeile {lineIndex}: ungültige Zeilennummer.");
            var statementText = raw[first..].TrimStart();
            if (statementText.Length == 0) throw new FormatException($"Zeile {lineIndex}: leere BASIC-Zeile.");
            if (lines.ContainsKey(lineNumber)) throw new FormatException($"Zeile {lineIndex}: Zeilennummer {lineNumber} ist doppelt vorhanden.");
            var encoded = EncodeStatements(statementText, lineIndex);
            if (dialect == TiBasicDialect.Basic && ContainsExtendedOnlyToken(encoded))
                throw new FormatException($"Zeile {lineIndex}: die Anweisung enthält ein nur in TI Extended BASIC verfügbares Token.");
            if (encoded.Length > MaximumLineTokenBytes) throw new FormatException($"Zeile {lineIndex}: tokenisierte Zeile ist länger als 254 Bytes.");
            lines.Add(lineNumber, encoded);
        }
        if (lines.Count == 0) throw new FormatException("Das BASIC-Listing enthält keine Programmzeilen.");
        return BuildProgramImage(lines);
    }

    public string Decode(ReadOnlySpan<byte> image) => DecodeWithDialect(image).Source;

    public TiBasicDialect DetectDialect(ReadOnlySpan<byte> image) => DecodeWithDialect(image).Dialect;

    public TiBasicDecodedProgram DecodeWithDialect(ReadOnlySpan<byte> image)
    {
        if (image.Length < 8) throw new InvalidDataException("Die PRG-Datei ist zu kurz.");
        var tokenPointer = ReadWord(image, 2) + 1;
        var linePointer = ReadWord(image, 4);
        if (tokenPointer < linePointer || (tokenPointer - linePointer) % 4 != 0)
            throw new InvalidDataException("Ungültige BASIC-Programmstruktur (Zeilentabelle).");
        var count = (tokenPointer - linePointer) / 4;
        var tableStart = 8;
        var tokenStart = checked(tableStart + count * 4);
        if (tokenStart > image.Length) throw new InvalidDataException("Die Zeilentabelle ist abgeschnitten.");
        var output = new StringBuilder();
        var decoded = new List<(int Number, byte[] Tokens)>();
        var hasExtendedTokens = false;
        for (var i = 0; i < count; i++)
        {
            var number = ReadWord(image, tableStart + i * 4);
            var pointer = ReadWord(image, tableStart + i * 4 + 2);
            var offset = pointer - 1 - tokenPointer + tokenStart;
            if (offset < tokenStart || offset >= image.Length) throw new InvalidDataException($"Ungültiger Tokenzeiger in BASIC-Zeile {number}.");
            var length = image[offset];
            if (length == 0) throw new InvalidDataException($"Ungültige Zeilenlänge in BASIC-Zeile {number}.");
            if (offset + length >= image.Length || image[offset + length] != 0) throw new InvalidDataException($"Fehlendes Zeilenende in BASIC-Zeile {number}.");
            var lineTokens = image.Slice(offset + 1, length - 1).ToArray();
            hasExtendedTokens |= ContainsExtendedOnlyToken(lineTokens);
            decoded.Add((number, lineTokens));
        }
        foreach (var (number, tokens) in decoded.OrderBy(x => x.Number))
        {
            output.Append(number.ToString(CultureInfo.InvariantCulture)).Append(' ');
            output.Append(DecodeTokens(tokens));
            output.AppendLine();
        }
        return new TiBasicDecodedProgram(
            output.ToString(),
            hasExtendedTokens ? TiBasicDialect.ExtendedBasic : TiBasicDialect.Basic);
    }

    private static bool ContainsExtendedOnlyToken(ReadOnlySpan<byte> tokens)
    {
        var index = 0;
        byte? previousToken = null;
        while (index < tokens.Length)
        {
            var token = tokens[index++];
            if (token is QuotedStringToken or UnquotedStringToken)
            {
                if (index >= tokens.Length)
                    throw new InvalidDataException("Abgeschnittener String-Token beim Erkennen des BASIC-Dialekts.");
                var length = tokens[index++];
                if (index + length > tokens.Length)
                    throw new InvalidDataException("Abgeschnittener Stringinhalt beim Erkennen des BASIC-Dialekts.");
                index += length;
                continue;
            }

            if (token == LineNumberToken)
            {
                if (index + 2 > tokens.Length)
                    throw new InvalidDataException("Abgeschnittener Zeilennummern-Token beim Erkennen des BASIC-Dialekts.");
                index += 2;
                continue;
            }

            if (ExtendedOnlyTokens.Contains(token) || (token == 0xA1 && previousToken != 0x85))
                return true;

            // REM consumes the remainder as plain text. Bytes that happen to
            // equal token values inside the comment are not actual tokens.
            if (token == 0x9A)
                break;

            previousToken = token;
        }
        return false;
    }

    private static byte[] EncodeStatements(string text, int sourceLine)
    {
        var output = new List<byte>();
        var position = 0;
        var follow = Follow.Statement;
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position])) { position++; continue; }
            var c = text[position];
            if (follow == Follow.Comment)
            {
                AppendAscii(output, text[position..], sourceLine); break;
            }
            if (follow == Follow.Image)
            {
                var rest = text[position..].Trim();
                AppendString(output, Unquote(rest), rest.StartsWith('"'), sourceLine); break;
            }
            if (follow == Follow.Data)
            {
                var pieces = SplitOutsideQuotes(text[position..], ',');
                for (var p = 0; p < pieces.Count; p++)
                {
                    var part = pieces[p].Trim();
                    if (part.Length > 0) AppendString(output, Unquote(part), part.StartsWith('"'), sourceLine);
                    if (p < pieces.Count - 1) output.Add(Keywords[","].Token);
                }
                break;
            }
            if (c == '"')
            {
                var literal = ReadQuoted(text, ref position, sourceLine);
                AppendString(output, literal, true, sourceLine);
                follow = Follow.Statement;
                continue;
            }
            if (follow is not (Follow.LineNumber or Follow.Run or Follow.LineOrStatement) && (char.IsAsciiDigit(c) || c == '.') && TryReadNumber(text, position, out var number, out var numberLength))
            {
                AppendString(output, number.ToUpperInvariant(), false, sourceLine);
                position += numberLength;
                continue;
            }
            if (IsPunctuation(c))
            {
                var op = c.ToString();
                if (c == ':' && position + 1 < text.Length && text[position + 1] == ':') { op = "::"; position++; }
                if (Keywords.TryGetValue(op, out var punctuation))
                {
                    output.Add(punctuation.Token);
                    if (punctuation.Follow != Follow.Keep) follow = punctuation.Follow;
                }
                else AppendAscii(output, op, sourceLine);
                position++;
                continue;
            }
            var start = position;
            while (position < text.Length && !char.IsWhiteSpace(text[position]) && !IsPunctuation(text[position]) && text[position] != '"') position++;
            if (start == position) { AppendAscii(output, text[position++].ToString(), sourceLine); continue; }
            var word = text[start..position];
            var upper = word.ToUpperInvariant();
            if (follow == Follow.LineOrStatement) follow = char.IsAsciiDigit(word[0]) ? Follow.LineNumber : Follow.Statement;
            if (follow == Follow.GoPrefix)
            {
                if (upper is not ("TO" or "SUB")) throw new FormatException($"Zeile {sourceLine}: nach GO wird TO oder SUB erwartet.");
                var go = Keywords[upper]; output.Add(go.Token); follow = Follow.LineNumber; continue;
            }
            if (follow == Follow.QuotedString) { AppendString(output, word, false, sourceLine); follow = Follow.Statement; continue; }
            if (follow == Follow.UnquotedString) { AppendString(output, word, false, sourceLine); follow = Follow.Statement; continue; }
            if (follow is Follow.LineNumber or Follow.Run)
            {
                if (Keywords.TryGetValue(upper, out var keyword)) { output.Add(keyword.Token); follow = keyword.Follow; continue; }
                if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var target) && target is >= 1 and <= 32767)
                {
                    output.Add(LineNumberToken); WriteWord(output, target); follow = Follow.Statement; continue;
                }
                if (follow == Follow.Run) { AppendAscii(output, upper, sourceLine); follow = Follow.Statement; continue; }
                throw new FormatException($"Zeile {sourceLine}: Zeilennummer nach {word} erwartet.");
            }
            if (Keywords.TryGetValue(upper, out var found))
            {
                output.Add(found.Token);
                if (found.Follow != Follow.Keep) follow = found.Follow;
            }
            else if (IsNumber(word)) AppendString(output, upper, false, sourceLine);
            else AppendAscii(output, upper, sourceLine);
        }
        return output.ToArray();
    }

    private static byte[] BuildProgramImage(SortedDictionary<int, byte[]> lines)
    {
        var records = new List<byte[]>();
        var offset = 0;
        foreach (var (number, tokens) in lines.Reverse())
        {
            var record = new byte[tokens.Length + 2];
            record[0] = checked((byte)(tokens.Length + 1));
            tokens.CopyTo(record, 1);
            records.Add(record);
            offset += record.Length;
        }
        var tokenAddress = LastAddress - offset;
        var lineAddress = tokenAddress - lines.Count * 4;
        if (lineAddress < 8) throw new InvalidDataException("Das BASIC-Programm ist zu groß für das normale Programmformat.");
        var result = new byte[8 + lines.Count * 4 + offset];
        WriteWord(result, 0, (tokenAddress - 1) ^ lineAddress);
        WriteWord(result, 2, tokenAddress - 1);
        WriteWord(result, 4, lineAddress);
        WriteWord(result, 6, LastAddress - 1);
        var tableOffset = 8;
        var dataOffset = 8 + lines.Count * 4;
        var cursor = 0;
        foreach (var (number, _) in lines.Reverse())
        {
            WriteWord(result, tableOffset, number);
            WriteWord(result, tableOffset + 2, tokenAddress + cursor + 1);
            tableOffset += 4;
            cursor += records[(tableOffset - 12) / 4].Length;
        }
        cursor = 0;
        foreach (var record in records)
        {
            record.CopyTo(result, dataOffset + cursor);
            cursor += record.Length;
        }
        return result;
    }

    private static string DecodeTokens(ReadOnlySpan<byte> tokens)
    {
        var output = new StringBuilder();
        var softSpace = false;
        var i = 0;
        while (i < tokens.Length)
        {
            if (tokens[i] <= 0x80)
            {
                var start = i;
                while (i < tokens.Length && tokens[i] <= 0x80) i++;
                var variable = Encoding.ASCII.GetString(tokens[start..i]);
                if (softSpace) output.Append(' ');
                output.Append(variable); softSpace = true; continue;
            }
            var token = tokens[i++];
            string literal;
            string? type = null;
            if (token == QuotedStringToken || token == UnquotedStringToken)
            {
                if (i >= tokens.Length) throw new InvalidDataException("Abgeschnittener String-Token.");
                var length = tokens[i++];
                if (i + length > tokens.Length) throw new InvalidDataException("Abgeschnittener Stringinhalt.");
                var value = DecodeBytes(tokens.Slice(i, length)); i += length;
                type = token == QuotedStringToken ? "quoted" : "unquoted";
                literal = type == "quoted" ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
            }
            else if (token == LineNumberToken)
            {
                if (i + 2 > tokens.Length) throw new InvalidDataException("Abgeschnittener Zeilennummern-Token.");
                literal = ReadWord(tokens, i).ToString(CultureInfo.InvariantCulture); i += 2; type = "line";
            }
            else
            {
                var index = token - 0x81;
                if (index >= TokenNames.Length || TokenNames[index] is null) throw new InvalidDataException($"Unbekanntes BASIC-Token >{token:X2}.");
                literal = TokenNames[index]!;
            }
            var isWord = literal.Length > 0 && (char.IsAsciiLetter(literal[0]) || literal == "::");
            if (((isWord || literal == "#" || type is "unquoted" or "line") && softSpace) || (literal == ":" && output.Length > 0 && output[^1] == ':') || (literal == "!" && output.Length > 0 && output[^1] != ' ')) output.Append(' ');
            output.Append(literal);
            softSpace = (isWord && literal is not "REM" && literal[^1] != ' ') || type is "unquoted" or "quoted" or "line";
        }
        return output.ToString().Replace(":::", ": ::", StringComparison.Ordinal).Replace("::", "::", StringComparison.Ordinal);
    }

    private static void AppendString(List<byte> output, string value, bool quoted, int line)
    {
        var bytes = EncodeStringBytes(value, line);
        if (bytes.Length > 255) throw new FormatException($"Zeile {line}: Stringliteral ist länger als 255 Bytes.");
        output.Add(quoted ? QuotedStringToken : UnquotedStringToken);
        output.Add((byte)bytes.Length);
        output.AddRange(bytes);
    }

    private static byte[] EncodeStringBytes(string value, int line)
    {
        var bytes = new List<byte>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var current = value[i];
            if (current == '\\' && i + 1 < value.Length)
            {
                var kind = value[i + 1];
                if (kind == '\\' && i + 2 < value.Length && value[i + 2] is 'x' or 'd')
                {
                    bytes.Add((byte)'\\'); i++; continue;
                }
                if (kind == 'x' && i + 3 < value.Length && byte.TryParse(value.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                {
                    bytes.Add(hex); i += 3; continue;
                }
                if (kind == 'd' && i + 4 < value.Length && int.TryParse(value.AsSpan(i + 2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var dec) && dec <= 255)
                {
                    bytes.Add((byte)dec); i += 4; continue;
                }
            }
            if (current > 0x7f) throw new FormatException($"Zeile {line}: Nicht-ASCII-Zeichen in Strings bitte als \\xNN oder \\dNNN angeben.");
            bytes.Add((byte)current);
        }
        return bytes.ToArray();
    }

    private static void AppendAscii(List<byte> output, string value, int line)
    {
        if (value.Any(c => c > 0x7f)) throw new FormatException($"Zeile {line}: Nicht-ASCII-Zeichen außerhalb von Strings sind nicht zulässig.");
        output.AddRange(Encoding.ASCII.GetBytes(value));
    }

    private static string ReadQuoted(string text, ref int position, int line)
    {
        position++;
        var value = new StringBuilder();
        while (position < text.Length)
        {
            if (text[position] == '"')
            {
                if (position + 1 < text.Length && text[position + 1] == '"') { value.Append('"'); position += 2; continue; }
                position++; return value.ToString();
            }
            value.Append(text[position++]);
        }
        throw new FormatException($"Zeile {line}: Zeichenkette wurde nicht geschlossen.");
    }

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : value;
    private static bool IsNumber(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    private static bool TryReadNumber(string text, int start, out string value, out int length)
    {
        var i = start;
        var digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i])) { i++; digits++; }
        if (i < text.Length && text[i] == '.')
        {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i])) { i++; digits++; }
        }
        if (digits == 0) { value = string.Empty; length = 0; return false; }
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            var exponentStart = i++;
            if (i < text.Length && text[i] is '+' or '-') i++;
            var exponentDigits = i;
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
            if (i == exponentDigits) i = exponentStart;
        }
        value = text[start..i]; length = i - start; return true;
    }
    private static bool IsPunctuation(char c) => ",;:()&=<>+-*/^#!".IndexOf(c) >= 0;
    private static List<string> SplitOutsideQuotes(string text, char separator)
    {
        var result = new List<string>(); var start = 0; var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') { if (quoted && i + 1 < text.Length && text[i + 1] == '"') { i++; continue; } quoted = !quoted; }
            else if (text[i] == separator && !quoted) { result.Add(text[start..i]); start = i + 1; }
        }
        result.Add(text[start..]); return result;
    }
    private static string DecodeBytes(ReadOnlySpan<byte> bytes) => string.Concat(bytes.ToArray().Select(b => b is >= 32 and < 127 ? ((char)b).ToString() : $"\\x{b:x2}"));
    private static int ReadWord(ReadOnlySpan<byte> data, int offset) => (data[offset] << 8) | data[offset + 1];
    private static void WriteWord(Span<byte> data, int offset, int value) { data[offset] = (byte)(value >> 8); data[offset + 1] = (byte)value; }
    private static void WriteWord(List<byte> data, int value) { data.Add((byte)(value >> 8)); data.Add((byte)value); }
}
