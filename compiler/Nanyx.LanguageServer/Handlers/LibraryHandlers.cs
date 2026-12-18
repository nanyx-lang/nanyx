using MediatR;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LibraryCatalog = NyxCompiler.LibraryCatalog;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>The parameters of <c>nanyx/libraryModules</c>: none.</summary>
[Parallel, Method(LibraryModulesHandler.Method, Direction.ClientToServer)]
public sealed record LibraryModulesParams : IRequest<IReadOnlyList<LibraryModuleItem>>;

/// <summary>A module of the standard library: its import path (<c>nanyx/string</c>) and its doc comment, as Markdown.</summary>
public sealed record LibraryModuleItem
{
    public required string Name { get; init; }
    public string? Documentation { get; init; }
}

/// <summary>
/// The parameters of <c>nanyx/libraryModule</c>: the module's import path, as <c>nanyx/string</c> or <c>nanyx.fs/path</c>,
/// and, for a package's module, the document whose build lists the package (see <see cref="LibraryPackagesParams"/>).
/// </summary>
[Parallel, Method(LibraryModuleHandler.Method, Direction.ClientToServer)]
public sealed record LibraryModuleParams : IRequest<IReadOnlyList<LibraryExportItem>?>
{
    public required string Name { get; init; }
    public TextDocumentIdentifier? TextDocument { get; init; }
}

/// <summary>
/// The parameters of <c>nanyx/libraryPackages</c>: the document being edited, whose build's dependencies are listed;
/// none lists only the packages the compiler ships.
/// </summary>
[Parallel, Method(LibraryPackagesHandler.Method, Direction.ClientToServer)]
public sealed record LibraryPackagesParams : IRequest<IReadOnlyList<LibraryPackageItem>>
{
    public TextDocumentIdentifier? TextDocument { get; init; }
}

/// <summary>
/// A package the library browser lists: its name, its version, why it is listed, <c>dependency</c> or <c>shipped</c>
/// (see <see cref="NyxCompiler.PackageCatalog.PackageSource"/>), and its public modules, each by its import path.
/// </summary>
public sealed record LibraryPackageItem
{
    public required string Name { get; init; }
    public string? Version { get; init; }
    public required string Source { get; init; }
    public required IReadOnlyList<LibraryModuleItem> Modules { get; init; }
}

/// <summary>
/// A name a standard-library module exports. <see cref="Kind"/> is one of <c>function</c>, <c>value</c>, <c>type</c>,
/// <c>context</c> and <c>attached</c>, a def attached to the type <see cref="AttachedTo"/> (<c>string.trim</c> to
/// <c>string</c>). <see cref="Nominal"/> is <c>protected</c> or <c>private</c> for a nominal type or context, and else none.
/// <see cref="Signature"/> is its declaration as hover writes it, <see cref="Documentation"/> its doc
/// comment as Markdown, <see cref="Import"/> the import that brings it in (none for the prelude's), and
/// <see cref="Location"/> where it is declared, in the copy of the library's source <see cref="StandardLibrarySource"/>
/// writes.
/// </summary>
public sealed record LibraryExportItem
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public string? AttachedTo { get; init; }
    public string? Nominal { get; init; }
    public required string Signature { get; init; }
    public string? Documentation { get; init; }
    public string? Import { get; init; }
    public Location? Location { get; init; }
}

/// <summary>
/// <c>nanyx/libraryModules</c>: every module of the standard library, the prelude first, with its doc comment, for the
/// extension's library browser (see <see cref="LibraryCatalog"/>).
/// </summary>
public sealed class LibraryModulesHandler : IJsonRpcRequestHandler<LibraryModulesParams, IReadOnlyList<LibraryModuleItem>>
{
    public const string Method = "nanyx/libraryModules";

    private readonly StandardLibrarySource _standardLibrary;

    public LibraryModulesHandler(StandardLibrarySource standardLibrary)
    {
        _standardLibrary = standardLibrary;
    }

    public Task<IReadOnlyList<LibraryModuleItem>> Handle(LibraryModulesParams request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LibraryModuleItem>>(
            LibraryCatalog.modules(LibraryHandlers.LinkTo(_standardLibrary))
                .Select(module => new LibraryModuleItem { Name = module.Name, Documentation = module.Doc?.Value })
                .ToList());
}

/// <summary>
/// <c>nanyx/libraryPackages</c>: the packages the library browser lists beside the standard library, the document's
/// build's dependencies first, then the libraries the compiler ships, each with its public modules (see
/// <see cref="NyxCompiler.PackageCatalog"/>).
/// </summary>
public sealed class LibraryPackagesHandler : IJsonRpcRequestHandler<LibraryPackagesParams, IReadOnlyList<LibraryPackageItem>>
{
    public const string Method = "nanyx/libraryPackages";

    private readonly StandardLibrarySource _standardLibrary;
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public LibraryPackagesHandler(StandardLibrarySource standardLibrary, DocumentStore documents, ServerSettings settings)
    {
        _standardLibrary = standardLibrary;
        _documents = documents;
        _settings = settings;
    }

    public Task<IReadOnlyList<LibraryPackageItem>> Handle(LibraryPackagesParams request, CancellationToken cancellationToken)
    {
        var linkTo = LibraryHandlers.LinkTo(_standardLibrary);
        return Task.FromResult<IReadOnlyList<LibraryPackageItem>>(
            LibraryHandlers.PackagesFor(_documents, _settings, request.TextDocument)
                .Select(package => new LibraryPackageItem
                {
                    Name = package.Name,
                    Version = package.Version?.Value,
                    Source = package.Source.IsDependency ? "dependency" : "shipped",
                    Modules = NyxCompiler.PackageCatalog.modules(linkTo, package)
                        .Select(module => new LibraryModuleItem { Name = module.Name, Documentation = module.Doc?.Value })
                        .ToList()
                })
                .ToList());
    }
}

/// <summary>
/// <c>nanyx/libraryModule</c>: what one module of the standard library, or of a package the browser lists for the
/// document (see <see cref="LibraryPackagesHandler"/>), exports, without the names it reserves (see
/// <see cref="LibraryExportItem"/>); <c>null</c> when no module has the name.
/// </summary>
public sealed class LibraryModuleHandler : IJsonRpcRequestHandler<LibraryModuleParams, IReadOnlyList<LibraryExportItem>?>
{
    public const string Method = "nanyx/libraryModule";

    private readonly StandardLibrarySource _standardLibrary;
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public LibraryModuleHandler(StandardLibrarySource standardLibrary, DocumentStore documents, ServerSettings settings)
    {
        _standardLibrary = standardLibrary;
        _documents = documents;
        _settings = settings;
    }

    public Task<IReadOnlyList<LibraryExportItem>?> Handle(LibraryModuleParams request, CancellationToken cancellationToken)
    {
        var linkTo = LibraryHandlers.LinkTo(_standardLibrary);
        var exports = LibraryCatalog.exports(linkTo, request.Name)
            ?? NyxCompiler.PackageCatalog.exports(linkTo, LibraryHandlers.PackagesFor(_documents, _settings, request.TextDocument), request.Name);
        return Task.FromResult<IReadOnlyList<LibraryExportItem>?>(
            exports?.Value
                .Select(export => new LibraryExportItem
                {
                    Name = export.Name,
                    Kind = KindOf(export.Kind),
                    AttachedTo = export.Kind is LibraryCatalog.ExportKind.Attached attached ? attached.attachedTo : null,
                    Nominal = export.Nominal?.Value is { } nominal ? NyxCompiler.Definition.NominalKindModule.keyword(nominal) : null,
                    Signature = export.Signature,
                    Documentation = export.Doc?.Value,
                    Import = export.Import?.Value,
                    Location = SourceLocations.InFile(export.Declaration, _standardLibrary)
                })
                .ToList());
    }

    private static string KindOf(LibraryCatalog.ExportKind kind) =>
        kind.Tag switch
        {
            LibraryCatalog.ExportKind.Tags.Function => "function",
            LibraryCatalog.ExportKind.Tags.Value => "value",
            LibraryCatalog.ExportKind.Tags.Type => "type",
            LibraryCatalog.ExportKind.Tags.Context => "context",
            _ => "attached"
        };
}

/// <summary>
/// The parameters of <c>nanyx/librarySearch</c>: a name, a type written as a def's annotation is, or a name and a type
/// with a colon between them (see <see cref="NyxCompiler.LibrarySearch.parse"/>), and the document whose build's
/// dependencies are searched too; none searches only the standard library.
/// </summary>
[Parallel, Method(LibrarySearchHandler.Method, Direction.ClientToServer)]
public sealed record LibrarySearchParams : IRequest<LibrarySearchResult>
{
    public required string Query { get; init; }
    public TextDocumentIdentifier? TextDocument { get; init; }
}

/// <summary>What matches a search, best first, or why the query could not be read.</summary>
public sealed record LibrarySearchResult
{
    public required IReadOnlyList<LibrarySearchItem> Matches { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// A match: an export as <see cref="LibraryExportItem"/> has it, or a member of a context it exports
/// (<c>ToString(a).toString</c>). <see cref="Needs"/> are the contexts it requires at the types of the match that no
/// instance satisfies there.
/// </summary>
public sealed record LibrarySearchItem
{
    public required string Name { get; init; }
    public required string Signature { get; init; }
    public string? Documentation { get; init; }
    public string? Import { get; init; }
    public Location? Location { get; init; }
    public required IReadOnlyList<string> Needs { get; init; }
}

/// <summary>
/// <c>nanyx/librarySearch</c>: the exports of the standard library and of the packages the document's build depends on
/// directly (see <see cref="LibraryPackagesHandler"/>) that match a query by name, by type or both, for the extension's
/// <em>Search library by type</em> (see <see cref="NyxCompiler.LibrarySearch"/>).
/// </summary>
public sealed class LibrarySearchHandler : IJsonRpcRequestHandler<LibrarySearchParams, LibrarySearchResult>
{
    public const string Method = "nanyx/librarySearch";

    private readonly StandardLibrarySource _standardLibrary;
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public LibrarySearchHandler(StandardLibrarySource standardLibrary, DocumentStore documents, ServerSettings settings)
    {
        _standardLibrary = standardLibrary;
        _documents = documents;
        _settings = settings;
    }

    public Task<LibrarySearchResult> Handle(LibrarySearchParams request, CancellationToken cancellationToken)
    {
        var query = NyxCompiler.LibrarySearch.parse(request.Query);
        if (query.IsError)
        {
            return Task.FromResult(new LibrarySearchResult { Matches = [], Error = query.ErrorValue });
        }

        var matches = NyxCompiler.LibrarySearch.search(
                LibraryHandlers.LinkTo(_standardLibrary),
                Microsoft.FSharp.Collections.ListModule.OfSeq(LibraryHandlers.PackagesFor(_documents, _settings, request.TextDocument)
                    .Where(package => package.Source.IsDependency)),
                query.ResultValue)
            .Select(found => new LibrarySearchItem
            {
                Name = found.Name,
                Signature = found.Signature,
                Documentation = found.Doc?.Value,
                Import = found.Import?.Value,
                Location = SourceLocations.InFile(found.Declaration, _standardLibrary),
                Needs = found.Needs.ToList()
            })
            .ToList();
        return Task.FromResult(new LibrarySearchResult { Matches = matches });
    }
}

/// <summary>The parameters of <c>nanyx/addImport</c>: the document, and the import path of the module to import.</summary>
[Parallel, Method(AddImportHandler.Method, Direction.ClientToServer)]
public sealed record AddImportParams : IRequest<IReadOnlyList<TextEdit>?>
{
    public required TextDocumentIdentifier TextDocument { get; init; }
    public required string Module { get; init; }
}

/// <summary>
/// <c>nanyx/addImport</c>: the edits that import a standard-library module into an open document, placed as the
/// missing-import quick fix places them (see <see cref="NyxCompiler.ImportFixes.insertion"/>), for the library browser's
/// button. None when the document imports it already; <c>null</c> when the document is not open or does not parse.
/// </summary>
public sealed class AddImportHandler : IJsonRpcRequestHandler<AddImportParams, IReadOnlyList<TextEdit>?>
{
    public const string Method = "nanyx/addImport";

    private readonly DocumentStore _documents;

    public AddImportHandler(DocumentStore documents)
    {
        _documents = documents;
    }

    public Task<IReadOnlyList<TextEdit>?> Handle(AddImportParams request, CancellationToken cancellationToken)
    {
        if (_documents.TryGet(request.TextDocument.Uri) is not { } document)
        {
            return Task.FromResult<IReadOnlyList<TextEdit>?>(null);
        }

        IReadOnlyList<TextEdit>? edits = NyxCompiler.ImportFixes.insertion(document.Positions.NormalizedText, request.Module) switch
        {
            NyxCompiler.ImportFixes.ImportInsertion.Insert insert =>
                [new TextEdit { Range = document.Positions.ToRange(insert.offset, insert.offset), NewText = insert.text }],
            { IsAlreadyImported: true } => [],
            _ => null
        };
        return Task.FromResult(edits);
    }
}

internal static class LibraryHandlers
{
    /// <summary>The target of a link in a doc comment of the library: its place in the copy of the library's source.</summary>
    public static Func<Parser.Program.SourceSpan, string> LinkTo(StandardLibrarySource standardLibrary) =>
        span => SourceLocations.LinkTo(span, standardLibrary)!;

    /// <summary>
    /// The packages the library browser lists for <paramref name="document"/>: its build's dependencies, as its text in
    /// the editor makes the build, then the libraries the compiler ships. Only those for a document that is not open.
    /// </summary>
    public static Microsoft.FSharp.Collections.FSharpList<NyxCompiler.PackageCatalog.LibraryPackage> PackagesFor(
        DocumentStore documents,
        ServerSettings settings,
        TextDocumentIdentifier? document)
    {
        var open = document is null ? null : documents.TryGet(document.Uri);
        var build = open is null || string.IsNullOrEmpty(open.FileName)
            ? null
            : NyxCompiler.PackageCatalog.buildOf(settings.PackageStore(), open.FileName, open.Text);
        return NyxCompiler.PackageCatalog.packages(build);
    }
}
