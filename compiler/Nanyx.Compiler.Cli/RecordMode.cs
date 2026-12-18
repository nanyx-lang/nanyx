/// <summary>
/// How <c>nanyx run</c> records its run, to the file <paramref name="Record"/>, or replays the recording
/// <paramref name="Replay"/> (see <c>RecordedImports</c>), going on live where the program diverges from it when
/// <paramref name="Live"/> is set.
/// </summary>
internal sealed record RecordMode(string? Record, string? Replay, bool Live = false);
