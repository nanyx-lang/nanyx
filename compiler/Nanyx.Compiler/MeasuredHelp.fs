/// What an error says about a plain number given where a measured value is expected, or a measured value where a plain
/// number is, to say how to make one the other (#3743): the unit to write, and the types that are plain numbers.
module internal NyxCompiler.MeasuredHelp

open Parser.Program
open NyxCompiler.InferState

/// The unit of `dimension` a help suggests writing: one the module can write, its default display unit first, then its
/// default storage unit, then the first by name. None if the module can write none.
let unitOf (state: InferState) (dimension: Dimension) : string option =
    state.Units
    |> Map.toList
    |> List.filter (fun (_, info) -> info.Dimension = dimension)
    |> List.sortBy (fun (name, info) -> not info.IsDisplay, not (UnitInfo.isStorage info), name)
    |> List.tryHead
    |> Option.map fst

/// Whether `ty` is a plain number type, as a dimension may be stored as: `int`, `float` or a sized number.
let isPlainNumber (ty: Ty) =
    match Unifier.unalias ty with
    | TyPrimitive ("int" | "float" | "F32")
    | SizedNumberType _ -> true
    | _ -> false

/// Whether `ty` is a whole number type, which `//` gives.
let isWholeNumber (ty: Ty) =
    match Unifier.unalias ty with
    | TyPrimitive "int"
    | SizedIntegerType _ -> true
    | _ -> false

/// `text`, a type as a message writes it, with its article: `a 'GBP'`, `an 'int'`.
let withArticle (text: string) =
    let article = if text <> "" && "aeiouAEIOU".Contains text.[0] then "an" else "a"
    $"{article} '{text}'"

/// The error for the plain number literal written `written`, at `span`, where a value of the dimension `dimension` is
/// expected: a number with no unit is never a measured value. Where the module can write a unit of the dimension, the
/// help writes the literal with it, and so does the fix.
let literalWithoutUnit (state: InferState) (span: SourceSpan) (written: string) (dimension: Dimension) : Diagnostic =
    let name = Dimension.text dimension
    let diagnostic = Diagnostics.at DiagnosticCodes.TypeMismatch span $"'{written}' has no unit, so it is no '{name}'"
    match unitOf state dimension with
    | Some unitName ->
        { diagnostic with
            Suggestions = [ $"write it with a unit of '{name}', '{written}{unitName}', or `zero` for nothing of it" ]
            Fixes = [ { Title = $"Write `{written}{unitName}`"; Edits = [ { Span = span; NewText = $"{written}{unitName}" } ] } ] }
    | None -> { diagnostic with Suggestions = [ $"write it with a unit of '{name}', or `zero` for nothing of it" ] }
