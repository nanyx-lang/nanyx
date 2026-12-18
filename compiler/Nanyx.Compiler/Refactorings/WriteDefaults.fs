/// Write out the defaults: in a record literal or a call that type-checks and leaves out fields or parameters with
/// defaults, write each with its default, as `x = default`, `#none` for one marked optional, so that what is filled in
/// is written (see `FieldDefaults`). Where one leaves out one it must give, the mismatch it is reported as has the fixes
/// that fill those in instead (see `FieldDefaults.withFillFixes`). Positions are character offsets into the source as
/// the parser saw it, with line endings normalised to `\n`, as for `Hover`.
module NyxCompiler.Refactorings.WriteDefaults

open NyxCompiler

let private title = "Write out the defaults"

/// The refactoring in the innermost literal or call at `offset` in `source`, compiled as `result`, that leaves out only
/// fields or parameters with defaults. None where there is none.
let at (source: string) (result: CompileResult) (offset: int) : Offer option =
    let source = source.Replace("\r\n", "\n").Replace("\r", "\n")
    result.Typed
    |> Option.bind (fun typed ->
        typed.MissingFields
        |> Map.toList
        |> List.filter (fun (span, (required, withDefaults)) ->
            required.IsEmpty && not withDefaults.IsEmpty && span.Start <= offset && offset <= span.End && span.End <= source.Length)
        |> List.sortBy (fun (span, _) -> span.End - span.Start)
        |> List.tryHead)
    |> Option.map (fun (span, (_, withDefaults)) ->
        Available { Title = title; Kind = RefactoringKind.Rewrite; Edits = [ FieldDefaults.fillEdit source span withDefaults ]; Rename = None })