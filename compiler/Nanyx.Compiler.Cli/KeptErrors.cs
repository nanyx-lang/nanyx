/// <summary>
/// Standard error, as a command writes it, kept as well, so that the first error it wrote can be told to an editor that
/// waits for a debugger that never started (see <c>CliCommands.TellingWhyNot</c>).
/// </summary>
internal sealed class KeptErrors(TextWriter inner) : TextWriter
{
    private readonly System.Text.StringBuilder _kept = new();

    public override System.Text.Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        inner.Write(value);
        _kept.Append(value);
    }

    public override void Write(string? value)
    {
        inner.Write(value);
        _kept.Append(value);
    }

    public override void Flush() => inner.Flush();

    /// <summary>
    /// What the first line written that says it is an error says, after <c>error</c>, as a diagnostic's headline does,
    /// <c>NYX0045: ...</c>, without its place.
    /// </summary>
    public string? FirstError =>
        _kept.ToString().ReplaceLineEndings("\n").Split('\n')
            .Select(line => FirstErrorPattern.Match(line))
            .FirstOrDefault(match => match.Success)?.Groups["error"].Value;

    private static readonly System.Text.RegularExpressions.Regex FirstErrorPattern = new(@"(^|: )error:? (?<error>.+)$");
}
