using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using TextEdit = OmniSharp.Extensions.LanguageServer.Protocol.Models.TextEdit;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Shows the inferred type after the name of each local def, lambda parameter and pattern variable that does not
/// write its own, read from the document's last compile that was typed, as <c>: int</c>; with
/// <see cref="TopLevelTypeHints.Inlay"/>, after each such top-level def too. Each kind of declaration can be turned off
/// (<see cref="ServerSettings.ShowsInlayHintFor"/>). With <see cref="ServerSettings.ParameterNameHints"/>, the name of the
/// parameter before each argument of a direct call that is a literal, <c>width:</c> (see <see cref="ParameterHints"/>).
/// Nothing is shown in a top-level item edited since that compile.
/// A hint whose type source can write as an annotation carries the edit that writes it, which VS Code applies when the
/// hint is double-clicked.
/// </summary>
public sealed class InlayHintHandler : InlayHintsHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public InlayHintHandler(DocumentStore documents, ServerSettings settings)
    {
        _documents = documents;
        _settings = settings;
    }

    public override Task<InlayHintContainer?> Handle(InlayHintParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    // Every hint is sent complete, so there is nothing left to resolve.
    public override Task<InlayHint> Handle(InlayHint request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private InlayHintContainer? Compute(InlayHintParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document?.LastGood?.Compiled is not { } compiled)
        {
            return null;
        }

        var typeHints = TypeHints.inlayHintsWithTopLevel(_settings.TypeNotation, document.FileName, compiled)
            .Where(hint => _settings.ShowsInlayHintFor(hint.Kind))
            .Select(hint => ToInlayHint(document, hint));
        var defaultHints = _settings.DefaultHints ? DefaultHints(document, compiled) : [];
        var parameterHints = _settings.ParameterNameHints ? ParameterNameHints(document, compiled) : [];
        return new InlayHintContainer(
            typeHints.Concat(defaultHints).Concat(parameterHints)
                .OfType<InlayHint>()
                .Where(hint => Contains(request.Range, hint.Position)));
    }

    /// <summary>
    /// A hint after each record literal and direct call in the document that leaves out fields or parameters with
    /// defaults, with what fills them in: <c>connect(url) timeout = 30</c>. None after one edited since the last good
    /// compile.
    /// </summary>
    private static IEnumerable<InlayHint?> DefaultHints(OpenDocument document, CompileResult compiled) =>
        compiled.Typed?.Value is not { } typed
            ? []
            : typed.DefaultHints
                .Where(entry => entry.Key.File == document.FileName || string.IsNullOrEmpty(entry.Key.File))
                .Select(entry => document.FromLastGood(entry.Key.Start, entry.Key.End) is { } span
                    ? new InlayHint
                    {
                        Position = document.Positions.ToPosition(span.End),
                        Label = new StringOrInlayHintLabelParts(string.Join(", ", entry.Value)),
                        PaddingLeft = true,
                        Kind = InlayHintKind.Parameter
                    }
                    : null);

    /// <summary>
    /// A hint before each argument of a direct call that is a literal, naming its parameter: <c>width:</c> (see
    /// <see cref="ParameterHints.at"/>). None before one edited since the last good compile.
    /// </summary>
    private static IEnumerable<InlayHint?> ParameterNameHints(OpenDocument document, CompileResult compiled) =>
        ParameterHints.at(compiled)
            .Where(hint => hint.Argument.File == document.FileName || string.IsNullOrEmpty(hint.Argument.File))
            .Select(hint => document.FromLastGood(hint.Argument.Start, hint.Argument.End) is { } span
                ? new InlayHint
                {
                    Position = document.Positions.ToPosition(span.Start),
                    Label = new StringOrInlayHintLabelParts($"{hint.Name}:"),
                    PaddingRight = true,
                    Kind = InlayHintKind.Parameter
                }
                : null);

    /// <summary>
    /// The inlay hint for <paramref name="hint"/>: <c>: type</c> after the name, or, where the declaration writes only
    /// its contexts (<c>def f: [Console] = ...</c>), the type after those, as the rest of the annotation.
    /// <c>null</c> if what it is shown after has been edited since the last good compile.
    /// </summary>
    private static InlayHint? ToInlayHint(OpenDocument document, TypeHints.TypeHint hint)
    {
        var context = hint.Context?.Value;
        var after = context ?? hint.Span;
        if (document.FromLastGood(after.Start, after.End) is not { } span)
        {
            return null;
        }

        var position = document.Positions.ToPosition(span.End);
        return new InlayHint
        {
            Position = position,
            Label = new StringOrInlayHintLabelParts(context is null ? $": {hint.Type}" : hint.Type),
            PaddingLeft = context is not null,
            Kind = InlayHintKind.Type,
            TextEdits = hint.Annotation?.Value is { } annotation
                ? new Container<TextEdit>(new TextEdit
                {
                    Range = new Range(position, position),
                    NewText = context is null ? $": {annotation}" : $" {annotation}"
                })
                : null,
            Tooltip = hint.Annotation is null ? null : new StringOrMarkupContent("Double-click to insert this type")
        };
    }

    private static bool Contains(Range range, Position position) =>
        range.Start <= position && position <= range.End;

    protected override InlayHintRegistrationOptions CreateRegistrationOptions(
        InlayHintClientCapabilities capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector, ResolveProvider = false };
}
