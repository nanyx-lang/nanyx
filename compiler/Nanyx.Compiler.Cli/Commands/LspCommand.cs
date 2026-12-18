using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Run the Nanyx language server over standard input and output (for editors; see docs/src/content/standard-tools/vs-code-extension.md).
    /// </summary>
    /// <param name="stdio">Accepted and ignored: stdio is the only transport, but LSP clients conventionally pass it.</param>
    /// <param name="ascii">Write the types it shows in ASCII only: type variables a, b, ... rather than α, β, …, and a record's rest as ... rather than ….</param>
    /// <param name="topLevelTypeHints">Where to show top-level defs' inferred types: lens (above them, the default), inlay (after their names) or off.</param>
    /// <param name="noLocalTypeHints">Show no inlay hints for local defs' inferred types.</param>
    /// <param name="noParameterTypeHints">Show no inlay hints for lambda parameters' inferred types.</param>
    /// <param name="noPatternVariableTypeHints">Show no inlay hints for pattern variables' inferred types.</param>
    /// <param name="timings">Log how long each module took to check with each compile, as a tree of the modules each one imported, not only how long the compile took.</param>
    /// <param name="noFormatHints">Don't show where a document differs from what nanyx format would make of it.</param>
    /// <param name="defaultHints">Show an inlay hint after each record literal and call that leaves out fields or parameters with defaults, with what fills them in.</param>
    /// <param name="parameterNameHints">Show an inlay hint naming the parameter before each argument of a call that is a literal, a tag or ().</param>
    [Consolo("lsp")]
    public static int Lsp(
        [Consolo("stdio")] bool stdio = false,
        [Consolo("ascii")] bool ascii = false,
        [Consolo("top-level-type-hints")] string topLevelTypeHints = "lens",
        [Consolo("no-local-type-hints")] bool noLocalTypeHints = false,
        [Consolo("no-parameter-type-hints")] bool noParameterTypeHints = false,
        [Consolo("no-pattern-variable-type-hints")] bool noPatternVariableTypeHints = false,
        [Consolo("timings")] bool timings = false,
        [Consolo("no-format-hints")] bool noFormatHints = false,
        [Consolo("default-hints")] bool defaultHints = false,
        [Consolo("parameter-name-hints")] bool parameterNameHints = false)
    {
        if (LongLived.RunAgain() is { } served)
        {
            return served;
        }

        Nanyx.LanguageServer.TopLevelTypeHints? topLevel = topLevelTypeHints switch
        {
            "lens" => Nanyx.LanguageServer.TopLevelTypeHints.Lens,
            "inlay" => Nanyx.LanguageServer.TopLevelTypeHints.Inlay,
            "off" => Nanyx.LanguageServer.TopLevelTypeHints.Off,
            _ => null
        };
        if (topLevel is null)
        {
            Console.Error.WriteLine($"`--top-level-type-hints` must be 'lens', 'inlay' or 'off', not '{topLevelTypeHints}'");
            return UsageError;
        }

        var settings = new Nanyx.LanguageServer.ServerSettings(
            ascii ? TypeNotation.Ascii : TypeNotation.Unicode,
            topLevel.Value,
            LocalTypeHints: !noLocalTypeHints,
            ParameterTypeHints: !noParameterTypeHints,
            PatternVariableTypeHints: !noPatternVariableTypeHints,
            Timings: timings,
            FormattingHints: !noFormatHints,
            DefaultHints: defaultHints,
            ParameterNameHints: parameterNameHints,
            LintRunner: LintRunners.Wasm);
        Nanyx.LanguageServer.NanyxLanguageServer.RunStdioAsync(settings).GetAwaiter().GetResult();
        return 0;
    }
}
