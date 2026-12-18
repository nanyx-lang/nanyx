using Microsoft.FSharp.Collections;
using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Finds the names that refer to what the name under the cursor declares or refers to, as go-to-definition finds
/// it: a value, parameter, pattern variable, import, type or context member. In a source file of a package, every file
/// of the package is searched, and every file of each package under the workspace folders that depends on it, directly
/// or through others, each compiled as <c>nanyx build</c> checks them (see <see cref="DocumentStore.CompileWithDependents"/>);
/// elsewhere, only the document's own compile. With <c>includeDeclaration</c>, the declaration comes first, wherever
/// it is (see <see cref="SourceLocations"/>). Nothing is found in a document that does not parse.
/// </summary>
public sealed class ReferencesHandler : ReferencesHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly StandardLibrarySource _standardLibrary;
    private readonly WorkspaceIndex _index;
    private readonly ILanguageServerFacade _server;

    public ReferencesHandler(DocumentStore documents, StandardLibrarySource standardLibrary, WorkspaceIndex index, ILanguageServerFacade server)
    {
        _documents = documents;
        _standardLibrary = standardLibrary;
        _index = index;
        _server = server;
    }

    public override Task<LocationContainer?> Handle(ReferenceParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private LocationContainer? Compute(ReferenceParams request)
    {
        var uri = request.TextDocument.Uri;
        var document = _documents.TryGet(uri);
        if (document?.Compiled is not { } compiled)
        {
            return null;
        }

        var symbol = Definition.symbolAt(document.FileName, compiled, document.Positions.ToOffset(request.Position));
        if (symbol is null)
        {
            return null;
        }

        var locations = new List<Location>();
        if (request.Context.IncludeDeclaration
            && SourceLocations.Of(uri, document, symbol.Value.Declaration, _standardLibrary) is { } declaration)
        {
            locations.Add(declaration);
        }

        // In a package, the uses are searched for in all its files and its dependents'; elsewhere, in the document alone.
        if (_documents.CompileWithDependents(document.FileName, _index.Paths(() => WorkspaceIndex.FoldersOf(_server))) is { } package)
        {
            locations.AddRange(
                Definition.referencesAcross(ListModule.OfSeq(package.Select(file => file.Result)), symbol.Value)
                    .Select(span => SourceLocations.Of(span, _documents, _standardLibrary))
                    .OfType<Location>());
        }
        else
        {
            locations.AddRange(
                Definition.referencesTo(compiled, symbol.Value)
                    .Select(span => new Location { Uri = uri, Range = document.Positions.ToRange(span.Start, span.End) }));
        }

        return new LocationContainer(locations);
    }

    protected override ReferenceRegistrationOptions CreateRegistrationOptions(
        ReferenceCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
