using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// The links in a document. In a source file, each import's source links to the file of the module it brings in (see
/// <see cref="DocumentLinks.importsIn"/>): a module of the package, a dependency's in the package cache, or the standard
/// library's, opened from the copy of its source on disk as go to definition opens it (see
/// <see cref="StandardLibrarySource"/>). In a <c>.nyxp</c> manifest, a dependency in a directory, <c>#path("../lib")</c>,
/// links to that package's manifest, and one from the package index, by its name, to its page there (see
/// <see cref="DocumentLinks.manifestLinks"/>). A source file links nothing while it does not type-check, nor a manifest
/// with errors.
/// </summary>
public sealed class DocumentLinkHandler : DocumentLinkHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly StandardLibrarySource _standardLibrary;

    public DocumentLinkHandler(DocumentStore documents, StandardLibrarySource standardLibrary)
    {
        _documents = documents;
        _standardLibrary = standardLibrary;
    }

    public override Task<DocumentLinkContainer?> Handle(DocumentLinkParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    /// <summary>A link has its target from the start, so there is nothing to resolve.</summary>
    public override Task<DocumentLink> Handle(DocumentLink request, CancellationToken cancellationToken) =>
        Task.FromResult(request);

    private DocumentLinkContainer? Compute(DocumentLinkParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document is null)
        {
            return null;
        }

        var text = document.Positions.NormalizedText;
        var links = document.IsManifest
            ? DocumentLinks.manifestLinks(document.FileName, text)
            : document.Compiled is { } compiled
                ? DocumentLinks.importsIn(document.FileName, text, compiled)
                : Microsoft.FSharp.Collections.FSharpList<Tuple<Parser.Program.SourceSpan, DocumentLinks.LinkTarget>>.Empty;
        return new DocumentLinkContainer(
            links
                .Select(link => Target(link.Item2) is { } target
                    ? new DocumentLink { Range = document.Positions.ToRange(link.Item1.Start, link.Item1.End), Target = target }
                    : null)
                .OfType<DocumentLink>());
    }

    /// <summary>The URI <paramref name="target"/> opens, or null for a standard-library file that is not one.</summary>
    private DocumentUri? Target(DocumentLinks.LinkTarget target) =>
        target switch
        {
            DocumentLinks.LinkTarget.ToPage page => DocumentUri.From(page.Item.AbsoluteUri),
            DocumentLinks.LinkTarget.ToFile file when Path.IsPathRooted(file.Item) => DocumentUri.FromFileSystemPath(file.Item),
            DocumentLinks.LinkTarget.ToFile file => _standardLibrary.TryGetPath(file.Item) is { } path ? DocumentUri.FromFileSystemPath(path) : null,
            _ => null
        };

    protected override DocumentLinkRegistrationOptions CreateRegistrationOptions(
        DocumentLinkCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector, ResolveProvider = false };
}
