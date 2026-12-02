using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Highlights every occurrence in the document of what the name under the cursor declares or refers to, as Find
/// References finds it (see <see cref="Highlights.at"/>): its declaration and each assignment to a cell as a write, each
/// other use as a read. A record's field, a tag and a context's member highlight their own uses, not other names that are
/// spelt the same. It reads the document's last compile that was typed, as hover does, and highlights nothing in a
/// top-level item edited since (see <see cref="OpenDocument.LastGood"/>).
/// </summary>
public sealed class DocumentHighlightHandler : DocumentHighlightHandlerBase
{
    private readonly DocumentStore _documents;

    public DocumentHighlightHandler(DocumentStore documents)
    {
        _documents = documents;
    }

    public override Task<DocumentHighlightContainer?> Handle(DocumentHighlightParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private DocumentHighlightContainer? Compute(DocumentHighlightParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document?.LastGood is not { Compiled: { } compiled } lastGood
            || document.ToLastGood(document.Positions.ToOffset(request.Position)) is not { } offset)
        {
            return null;
        }

        var highlights = Highlights.at(lastGood.FileName, compiled, offset)
            .Select(highlight => (Span: document.FromLastGood(highlight.Span.Start, highlight.Span.End), highlight.Access))
            .Where(highlight => highlight.Span is not null)
            .Select(highlight => new DocumentHighlight
            {
                Range = document.Positions.ToRange(highlight.Span!.Value.Start, highlight.Span.Value.End),
                Kind = highlight.Access.IsWrite ? DocumentHighlightKind.Write : DocumentHighlightKind.Read
            })
            .ToList();
        return highlights.Count == 0 ? null : new DocumentHighlightContainer(highlights);
    }

    protected override DocumentHighlightRegistrationOptions CreateRegistrationOptions(
        DocumentHighlightCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
