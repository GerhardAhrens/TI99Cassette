using Ti99Cassette;

return await Cli.RunAsync(new string[] { "wav2bas", @"d:\TI99 Entwicklung\WAV-Dateien\alien buster.wav", @"d:\TI99 Entwicklung\WAV-Dateien\alien buster.xbas"});
//return await Cli.RunAsync(new string[] { "bas2wav", @"c:\_Downloads\TI99Cassette\VorwiderstandsRechner.bas", "c:\\_Downloads\\TI99Cassette\\VorwiderstandsRechnerOut.wav", "dialect extended" });
//return await Cli.RunAsync(new string[] { "checkwav", @"d:\TI99 Entwicklung\WAV-Dateien\alien buster.wav" });
