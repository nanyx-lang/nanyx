/// The docs site's examples (see `RunDocExamples`), a module for each of the sections that take longest and one for the
/// rest, so that each is a test collection of its own and they run side by side (#2553).
namespace TranspilerWasmTests.Features.Docs

open Xunit

module StdlibDocExamples =
    let examples () = RunDocExamples.docExamplesIn ((=) "stdlib")

    [<Theory>]
    [<MemberData(nameof examples)>]
    let ``Docs example compiles and runs`` (section: string, page: string, line: int) = RunDocExamples.check section page line

module TourDocExamples =
    let examples () = RunDocExamples.docExamplesIn ((=) "tour")

    [<Theory>]
    [<MemberData(nameof examples)>]
    let ``Docs example compiles and runs`` (section: string, page: string, line: int) = RunDocExamples.check section page line

module WalkthroughDocExamples =
    let examples () = RunDocExamples.docExamplesIn ((=) "walkthroughs")

    [<Theory>]
    [<MemberData(nameof examples)>]
    let ``Docs example compiles and runs`` (section: string, page: string, line: int) = RunDocExamples.check section page line

module LanguageGuideDocExamples =
    let examples () = RunDocExamples.docExamplesIn ((=) "language-guide")

    [<Theory>]
    [<MemberData(nameof examples)>]
    let ``Docs example compiles and runs`` (section: string, page: string, line: int) = RunDocExamples.check section page line

/// The examples of every other section.
module OtherDocExamples =
    let private own = set [ "stdlib"; "tour"; "walkthroughs"; "language-guide" ]
    let examples () = RunDocExamples.docExamplesIn (own.Contains >> not)

    [<Theory>]
    [<MemberData(nameof examples)>]
    let ``Docs example compiles and runs`` (section: string, page: string, line: int) = RunDocExamples.check section page line
