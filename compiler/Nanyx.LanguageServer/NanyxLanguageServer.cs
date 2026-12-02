using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nanyx.LanguageServer.Handlers;
using OmniSharp.Extensions.LanguageServer.Server;

namespace Nanyx.LanguageServer;

/// <summary>
/// The Nanyx language server: a Language Server Protocol endpoint that calls the compiler as a library.
/// The <c>nanyx lsp</c> command runs it over stdio; tests run it over in-memory streams.
/// </summary>
/// <remarks>
/// The server publishes diagnostics, shows inferred types on hover, in lenses above unannotated top-level defs and
/// in inlay hints after other unannotated names, goes to definitions, implementations and type definitions, finds
/// references, highlights the occurrences of the name under the cursor, shows the calls into and out of a def, links
/// imports and a manifest's dependencies, outlines and folds documents, finds the
/// symbols of every file in the workspace,
/// completes the names in scope, offers diagnostics' fixes as quick fixes, formats documents and selections, expands and
/// shrinks selections along the syntax tree, renames names across a package's files, and says what each name is as
/// semantic tokens. It also answers
/// <c>nanyx/infoView</c>, a request of its own for the extension's info view (see <see cref="InfoViewHandler"/>), and
/// <c>nanyx/libraryModules</c>, <c>nanyx/libraryPackages</c> and <c>nanyx/libraryModule</c>, which list the standard
/// library's modules, the packages a document can use, and what each module exports (see <see cref="LibraryModulesHandler"/>), <c>nanyx/librarySearch</c>, which searches it by name and type,
/// <c>nanyx/addImport</c>, which imports one, and <c>nanyx/dbgSites</c>, which says where the <c>dbg</c>s a run reached are
/// now (see <see cref="DbgSitesHandler"/>), and <c>nanyx/liveMode</c>, which says what live mode needs to know of a file
/// (see <see cref="LiveModeHandler"/>), and <c>nanyx/tests</c>, which lists a package's or a script's tests for the Testing view (see <see cref="TestsHandler"/>). Each editor
/// feature is one handler class in <c>Handlers/</c>, registered in <see cref="Configure"/>, reading the document's
/// last compile from <see cref="DocumentStore"/>. To add a feature, add a handler that derives from the matching
/// OmniSharp base class and register it, as <see cref="RenameHandler"/> derives from <c>RenameHandlerBase</c>.
/// </remarks>
public static class NanyxLanguageServer
{
    /// <summary>Runs the server over the process's standard input and output until the client asks it to exit.</summary>
    public static async Task RunStdioAsync(ServerSettings? settings = null, CancellationToken cancellationToken = default)
    {
        // The protocol owns stdout: nothing else in the process may write to it while the server runs.
        await RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), settings, cancellationToken);
    }

    /// <summary>Runs the server over the given streams until the client asks it to exit.</summary>
    public static async Task RunAsync(
        Stream input,
        Stream output,
        ServerSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        var server = await OmniSharp.Extensions.LanguageServer.Server.LanguageServer.From(
            options => Configure(options, settings ?? ServerSettings.Default).WithInput(input).WithOutput(output),
            cancellationToken);

        await server.WaitForExit;
    }

    /// <summary>Registers the services and handlers that make up the server.</summary>
    public static LanguageServerOptions Configure(LanguageServerOptions options, ServerSettings settings) =>
        options
            .WithServices(services =>
            {
                services.AddSingleton(settings);
                services.AddSingleton<DocumentStore>();
                services.AddSingleton<DiagnosticsPublisher>();
                services.AddSingleton<CompileScheduler>();
                services.AddSingleton<WorkspaceIndex>();
                services.AddSingleton(settings.StandardLibrarySource ?? new StandardLibrarySource());
            })
            .ConfigureLogging(logging =>
            {
                // Logs go to the client as window/logMessage (VS Code shows them in the Output panel), never to stdout.
                // The server's own information, such as how long each compile took, is shown; the protocol library's
                // is not.
                logging.AddLanguageProtocolLogging();
                logging.SetMinimumLevel(LogLevel.Warning);
                logging.AddFilter("Nanyx.LanguageServer", LogLevel.Information);
            })
            .WithHandler<TextDocumentSyncHandler>()
            .WithHandler<WatchedFilesHandler>()
            .WithHandler<HoverHandler>()
            .WithHandler<SignatureHelpHandler>()
            .WithHandler<DefinitionHandler>()
            .WithHandler<ImplementationHandler>()
            .WithHandler<TypeDefinitionHandler>()
            .WithHandler<DocumentLinkHandler>()
            .WithHandler<FoldingRangeHandler>()
            .WithHandler<ReferencesHandler>()
            .WithHandler<DocumentHighlightHandler>()
            .WithHandler<CallHierarchyHandler>()
            .WithHandler<DocumentSymbolHandler>()
            .WithHandler<WorkspaceSymbolsHandler>()
            .WithHandler<CodeActionHandler>()
            .WithHandler<CodeLensHandler>()
            .WithHandler<InlayHintHandler>()
            .WithHandler<CompletionHandler>()
            .WithHandler<FormattingHandler>()
            .WithHandler<RangeFormattingHandler>()
            .WithHandler<SelectionRangeHandler>()
            .WithHandler<RenameHandler>()
            .WithHandler<WillRenameFilesHandler>()
            .WithHandler<PrepareRenameHandler>()
            .WithHandler<SemanticTokensHandler>()
            .WithHandler<InfoViewHandler>()
            .WithHandler<LibraryModulesHandler>()
            .WithHandler<LibraryModuleHandler>()
            .WithHandler<LibraryPackagesHandler>()
            .WithHandler<LibrarySearchHandler>()
            .WithHandler<AddImportHandler>()
            .WithHandler<DbgSitesHandler>()
            .WithHandler<LiveModeHandler>()
            .WithHandler<TestsHandler>();
}
