/// Make a parameter named or positional: on a parameter of a def's signature, or of the lambda that is the def's value,
/// the signature names the parameter, or stops naming it, and every call of the def passes it so. Positions are
/// character offsets into the source as the parser saw it, with line endings normalised to `\n`, as for `Hover`.
module NyxCompiler.Refactorings.NamedParameter

open System
open System.IO
open Parser.Program
open NyxCompiler
open Nanyx.Formatter
open NyxCompiler.Refactorings.RefactoringText

/// A parameter of a def's signature: its name, if it is named, its default value, and where it is written, from its
/// name, or its type, to the end of its type or its default.
type private Parameter =
    { Name: string option
      Default: Expression option
      Start: int
      End: int }

/// An argument written in a call's brackets.
type private Argument =
    | Positional of Expression
    | Named of name: string * value: Expression

/// Where a label written before `at` with `separator` after it starts, as `name` in `name: string` or `name = value`.
let private labelStart (source: string) (at: int) (separator: char) =
    let rec skipSpaces (i: int) = if i > 0 && Char.IsWhiteSpace source[i - 1] then skipSpaces (i - 1) else i
    let rec skipName (i: int) = if i > 0 && (Char.IsLetterOrDigit source[i - 1] || source[i - 1] = '_') then skipName (i - 1) else i
    let beforeSeparator = skipSpaces at
    if beforeSeparator > 0 && source[beforeSeparator - 1] = separator && (beforeSeparator < 2 || source[beforeSeparator - 2] <> separator) then
        let nameEnd = skipSpaces (beforeSeparator - 1)
        let nameStart = skipName nameEnd
        if nameStart < nameEnd then Some nameStart else None
    else None

/// The parameters of a signature, `arguments` being what its function type takes, or why they can't be read.
let private parametersOf (source: string) (arguments: TypeExpr) : Result<Parameter list, string> =
    let positional (typeExpr: TypeExpr) = Ok { Name = None; Default = None; Start = typeExpr.Span.Start; End = typeExpr.Span.End }
    let unreadable = Error "A parameter of its signature is written in a way this refactoring can't read"
    let all (parameters: Result<Parameter, string> list) =
        match parameters |> List.tryPick (function Error reason -> Some reason | Ok _ -> None) with
        | Some reason -> Error reason
        | None -> Ok (parameters |> List.map (function Ok parameter -> parameter | Error _ -> failwith "unreachable"))
    match arguments.Kind with
    | TypeUnit -> Ok []
    | TypeTuple items -> items |> List.map positional |> all
    | TypeRecord fields ->
        fields
        |> List.map (function
            | TypeField(name, false, Some typeExpr, None) when name |> Seq.forall Char.IsDigit -> positional typeExpr
            | TypeField(name, false, Some typeExpr, defaultValue) ->
                match labelStart source typeExpr.Span.Start ':' with
                | Some start ->
                    let finish = defaultValue |> Option.map (fun value -> value.Span.End) |> Option.defaultValue typeExpr.Span.End
                    Ok { Name = Some name; Default = defaultValue; Start = start; End = finish }
                | None -> unreadable
            | _ -> unreadable)
        |> all
    | TypeOpenRecord _ -> unreadable
    | _ -> positional arguments |> List.singleton |> all

/// Where each parameter of `lambda` is written, from the `{` to its `->`: none if it has no `->`.
let private lambdaParameterSpans (source: string) (lambda: Expression) =
    let rec scan (at: int) (depth: int) (segmentStart: int) (segments: (int * int) list) =
        if at + 1 >= lambda.Span.End then None
        else
            match source[at] with
            | '(' | '[' | '{' -> scan (at + 1) (depth + 1) segmentStart segments
            | ')' | ']' | '}' -> scan (at + 1) (depth - 1) segmentStart segments
            | ',' when depth = 0 -> scan (at + 1) depth (at + 1) ((segmentStart, at) :: segments)
            | '-' when depth = 0 && source[at + 1] = '>' -> Some (List.rev ((segmentStart, at) :: segments))
            | _ -> scan (at + 1) depth segmentStart segments
    let trimmed (start: int, finish: int) =
        let text = source.Substring(start, finish - start)
        let leading = text.Length - text.TrimStart().Length
        start + leading, start + text.TrimEnd().Length
    if lambda.Span.Start < source.Length && source[lambda.Span.Start] = '{' then
        scan (lambda.Span.Start + 1) 0 (lambda.Span.Start + 1) [] |> Option.map (List.map trimmed)
    else None

/// The def `name`, written at `span` with the type `typeOpt` and the value `value`, if its value is a lambda that takes
/// parameters, each written as a name.
let private defOf (source: string) (name: string) (span: SourceSpan) (typeOpt: TypeExpr option) (value: Expression) =
    match value.Kind with
    | Lambda(parameters, _, _) when not parameters.IsEmpty && parameters |> List.forall (fst >> MadeUpNames.isMadeUp >> not) ->
        match lambdaParameterSpans source value with
        | Some spans when spans.Length = parameters.Length ->
            let signature =
                let rec functionType (typeExpr: TypeExpr) =
                    match typeExpr.Kind with
                    | TypeWithContext(_, inner) -> functionType inner
                    | TypeFunc(arguments, _) -> Some arguments
                    | _ -> None
                typeOpt
                |> Option.bind functionType
                |> Option.map (fun arguments ->
                    parametersOf source arguments
                    |> Result.map (fun parameters ->
                        let first = parameters |> List.tryHead |> Option.map (fun parameter -> parameter.Start) |> Option.defaultValue arguments.Span.Start
                        parameters, source.Substring(0, first).TrimEnd().EndsWith "("))
            Some (List.zip parameters spans |> List.map (fun ((parameter, _), (start, finish)) -> parameter, start, finish), signature)
        | _ -> None
    | _ -> None

/// The defs of `syntax` whose values are lambdas: at the top level and in blocks.
let private defsIn (source: string) (syntax: Module) =
    let topLevel =
        syntax
        |> List.choose (fun item ->
            match item.Kind with
            | Def (ValueDef(_, name, typeOpt, value)) -> defOf source name item.Span typeOpt value |> Option.map (fun def -> name, item.Span, value, def)
            | _ -> None)
    let local =
        topLevelValues syntax
        |> List.collect within
        |> List.collect (fun expr -> match expr.Kind with Block statements -> statements | _ -> [])
        |> List.choose (fun statement ->
            match statement.Kind with
            | DefStatement(_, name, typeOpt, value) -> defOf source name statement.Span typeOpt value |> Option.map (fun def -> name, statement.Span, value, def)
            | _ -> None)
    topLevel @ local

/// The symbol a def named `name`, written at `span` of `file`, declares.
let private symbolOf (file: string) (typed: TypedModule) (name: string) (span: SourceSpan) =
    typed.Symbols
    |> Map.values
    |> Seq.filter (fun symbol ->
        symbol.Name = name
        && symbol.Declaration.File = file
        && (symbol.Kind = TopLevelValue || symbol.Kind = LocalValue)
        && SourceSpan.contains span symbol.Declaration)
    |> Seq.sortBy (fun symbol -> symbol.Declaration.Start)
    |> Seq.tryHead

/// The expressions of `moduleFile` that name `symbol`, each once.
let private usesIn (symbol: Symbol) (moduleFile: Rename.ModuleFile) =
    match moduleFile.Result.Syntax, moduleFile.Result.Typed with
    | Some syntax, Some typed ->
        Hover.allExpressions syntax
        |> List.filter (fun expr ->
            not (SourceSpan.isNone expr.Span) && WrittenReferences.symbolOf typed expr.Id |> Option.exists (Definition.sameSymbol symbol))
        |> List.distinctBy (fun expr -> expr.Span.Start, expr.Span.End)
    | _ -> []

/// The arguments a call written with `args` has in its brackets, and whether it passes a trailing lambda after them.
let private bracketArguments (source: string) (args: Expression list) =
    let isTrailing (arg: Expression) =
        match arg.Kind with
        | Lambda _ ->
            let before = source.Substring(0, arg.Span.Start).TrimEnd()
            not (before.EndsWith "," || before.EndsWith "(")
        | _ -> false
    let trailing = args |> List.tryLast |> Option.exists isTrailing
    let inBrackets = if trailing then List.take (args.Length - 1) args else args
    let arguments =
        inBrackets
        |> List.collect (fun arg ->
            match arg.Kind with
            | TupleExpr items -> items |> List.map Positional
            | RecordExpr fields -> fields |> List.map (function PositionalField value -> Positional value | NamedField(name, value) -> Named(name, value))
            | UnitExpr -> []
            | _ -> [ Positional arg ])
    arguments, trailing

/// The edits to `call`, a call or pipe of the def in `source`, that pass its `index`th parameter, the last positional
/// one, by the name `name`, or why it can't be.
let private namedAt (source: string) (index: int) (name: string) (call: Expression) =
    let piped, args =
        match call.Kind with
        | FunctionCall(_, _, args) -> false, args
        | Pipe(_, _, _, args) -> true, args
        | _ -> false, []
    let arguments, trailing = bracketArguments source args
    let positional = arguments |> List.choose (function Positional value -> Some value | Named _ -> None)
    let inBrackets = if piped then index - 1 else index
    if inBrackets < 0 then Error $"A pipe passes `{name}`, and a pipe's value is positional"
    elif inBrackets >= positional.Length then
        if trailing then Error $"A call passes `{name}` as a trailing lambda" else Error "A call doesn't pass it"
    else
        let value = positional[inBrackets]
        Ok [ value.Span.Start, value.Span.Start, $"{name} = " ]

/// The edits to `call`, a call or pipe of the def in `source`, that pass its parameter `name` by position, after its
/// positional arguments, or why it can't be: where its argument would move past another, and either `hasEffects`, they
/// would run in another order.
let private positionalAt (hasEffects: Expression -> bool) (source: string) (name: string) (call: Expression) =
    let args =
        match call.Kind with
        | FunctionCall(_, _, args)
        | Pipe(_, _, _, args) -> args
        | _ -> []
    let arguments, trailing = bracketArguments source args
    let positional = arguments |> List.choose (function Positional value -> Some value | Named _ -> None)
    let fieldStart (argument: Argument) =
        match argument with
        | Positional value -> Some value.Span.Start
        | Named(_, value) -> labelStart source value.Span.Start '='
    match arguments |> List.tryFindIndex (function Named(named, _) -> named = name | Positional _ -> false) with
    | None -> Error "A call doesn't pass it"
    | Some _ when trailing -> Error "A call passes a trailing lambda, after which no positional argument can be written"
    | Some at ->
        let valueOf (argument: Argument) = match argument with Named(_, value) | Positional value -> value
        let value = valueOf arguments[at]
        let target = arguments |> List.tryFindIndexBack (function Positional _ -> true | Named _ -> false) |> Option.map ((+) 1) |> Option.defaultValue 0
        let passed = if at < target then arguments[at + 1 .. target - 1] else arguments[target .. at - 1]
        match fieldStart arguments[at] with
        | Some _ when not passed.IsEmpty && (value :: List.map valueOf passed) |> List.exists hasEffects ->
            Error "A call's arguments would run in another order, and one of them calls a function that requires a context"
        | None -> Error "A call's argument is written in a way this refactoring can't read"
        | Some start when positional.IsEmpty && at = 0 -> Ok [ start, value.Span.Start, "" ]
        | Some start ->
            let rec skipSpaces (i: int) = if i < source.Length && Char.IsWhiteSpace source[i] then skipSpaces (i + 1) else i
            let rec skipSpacesBack (i: int) = if i > 0 && Char.IsWhiteSpace source[i - 1] then skipSpacesBack (i - 1) else i
            let afterValue = skipSpaces value.Span.End
            let removal =
                if afterValue < source.Length && source[afterValue] = ',' then start, skipSpaces (afterValue + 1)
                else skipSpacesBack start - 1, value.Span.End
            let text = SourceSpan.textIn source value.Span
            let insertion =
                match List.tryLast positional with
                | Some last -> last.Span.End, last.Span.End, $", {text}"
                | None ->
                    let first = arguments |> List.head |> fieldStart |> Option.defaultValue start
                    first, first, $"{text}, "
            Ok [ fst removal, snd removal, ""; insertion ]

/// The parameter a refactoring changes: the def's name and where it is written, its signature's parameters and whether
/// they are in brackets, its lambda's parameters with where each is written, and the parameter, by its index in the
/// signature and its name.
type private Change =
    { Def: string
      Span: SourceSpan
      Parameters: Parameter list
      Bracketed: bool
      LambdaParameters: (string * int * int) list
      Index: int
      Name: string }

/// Where the parameters of `change`'s signature, and of its lambda, are written, each with its new text, and the edits
/// to a call of a file: making the parameter named, or making it positional.
let private changeEdits (source: string) (change: Change) =
    let parameter = change.Parameters[change.Index]
    let write (written: Parameter) = SourceSpan.textIn source { change.Span with Start = written.Start; End = written.End }
    let first, last = change.Parameters.Head.Start, (List.last change.Parameters).End
    if parameter.Name.IsNone then
        let list =
            change.Parameters
            |> List.mapi (fun index other -> if index = change.Index then $"{change.Name}: {write other}" else write other)
            |> String.concat ", "
        [ first, last, (if change.Bracketed then list else $"({list})") ],
        fun (moduleFile: Rename.ModuleFile) -> namedAt moduleFile.Source change.Index change.Name
    else
        let positionalCount = change.Parameters |> List.filter (fun other -> other.Name.IsNone) |> List.length
        let typeText =
            let text = write parameter
            text.Substring(text.IndexOf ':' + 1).Trim()
        let reordered =
            let positional = change.Parameters |> List.filter (fun other -> other.Name.IsNone) |> List.map write
            let named = change.Parameters |> List.filter (fun other -> other.Name.IsSome && other <> parameter) |> List.map write
            positional @ [ typeText ] @ named
        let lambdaTexts = change.LambdaParameters |> List.map (fun (_, start, finish) -> source.Substring(start, finish - start))
        let lambdaIndex = change.LambdaParameters |> List.findIndex (fun (named, _, _) -> named = change.Name)
        let lambdaReordered =
            let others = lambdaTexts |> List.indexed |> List.filter (fst >> (<>) lambdaIndex) |> List.map snd
            List.take positionalCount others @ [ lambdaTexts[lambdaIndex] ] @ List.skip positionalCount others
        let _, lambdaFirst, _ = change.LambdaParameters.Head
        let _, _, lambdaLast = List.last change.LambdaParameters
        [ first, last, reordered |> String.concat ", "; lambdaFirst, lambdaLast, lambdaReordered |> String.concat ", " ],
        fun (moduleFile: Rename.ModuleFile) ->
            let hasEffects (value: Expression) = moduleFile.Result.Typed |> Option.exists (fun typed -> requiresAContext typed (within value))
            positionalAt hasEffects moduleFile.Source change.Name

/// The edits to each of `files` that make `change`, `symbol` being what its def declares in `file`, or why it can't be.
let private editsIn (file: string) (source: string) (files: Rename.ModuleFile list) (symbol: Symbol) (change: Change) =
    let uses = files |> List.map (fun moduleFile -> moduleFile, usesIn symbol moduleFile)
    let notCalled = uses |> List.exists (snd >> List.exists (fun used -> match used.Kind with FunctionCall _ | Pipe _ -> false | _ -> true))
    let nested =
        uses
        |> List.exists (fun (_, calls) ->
            calls |> List.exists (fun outer -> calls |> List.exists (fun inner -> inner <> outer && SourceSpan.contains outer.Span inner.Span)))
    let named = change.Parameters[change.Index].Name.IsSome
    if notCalled then Error $"`{change.Def}` is passed as a value, and its type would change for whatever takes it"
    elif nested && named then Error $"A call of `{change.Def}` is in the arguments of another"
    else
        let ownEdits, callEdits = changeEdits source change
        let edits =
            uses
            |> List.map (fun (moduleFile, calls) ->
                calls
                |> List.fold
                    (fun edits call ->
                        match edits, callEdits moduleFile call with
                        | Ok edits, Ok more -> Ok (edits @ more)
                        | Error reason, _
                        | _, Error reason -> Error reason)
                    (Ok (if moduleFile.Path = file then ownEdits else []))
                |> Result.map (fun edits -> moduleFile, edits))
        match edits |> List.tryPick (function Error reason -> Some reason | Ok _ -> None) with
        | Some reason -> Error reason
        | None -> Ok (edits |> List.choose (function Ok edited -> Some edited | Error _ -> None))

/// The refactoring titled `title` that makes `edits` to their files, laid out with `options`, or why it is refused:
/// `recompile` compiles the files' new texts, and it is refused if any has an error it did not have before. `file` is
/// the file the refactoring is made from, whose errors are not named by their file.
let private verified
    (options: Formatter.Options)
    (file: string)
    (recompile: (string * string) list -> CompileResult list)
    (title: string)
    (edits: (Rename.ModuleFile * (int * int * string) list) list)
    =
    let texts =
        edits
        |> List.map (fun (moduleFile, edits) ->
            moduleFile.Path, if edits.IsEmpty then moduleFile.Source else appliedAndFormatted options moduleFile.Path moduleFile.Source edits)
    let newError =
        List.zip3 edits texts (recompile texts)
        |> List.tryPick (fun ((before, _), (path, _), after) ->
            newError before.Result after
            |> Option.map (fun reason -> if path = file || reason = "" then reason else $"{reason} (in {Path.GetFileName path})"))
    match newError with
    | Some reason -> Refused(title, RefactoringKind.Rewrite, $"The result would not compile{reason}")
    | None ->
        let changes =
            List.zip edits texts
            |> List.filter (fun ((before, _), (_, text)) -> before.Source <> text)
            |> List.map (fun ((before, _), (path, text)) -> difference path before.Source text)
        Available { Title = title; Kind = RefactoringKind.Rewrite; Edits = changes; Rename = None }

/// The parameter at `offset` among `defs`: its def's name and where it is written, its lambda's parameters, its
/// signature, and the parameter's index in the lambda (`Choice1Of2`) or the signature (`Choice2Of2`).
let private parameterAt (offset: int) (defs: (string * SourceSpan * Expression * ((string * int * int) list * Result<Parameter list * bool, string> option)) list) =
    let touches (start: int) (finish: int) = start <= offset && offset <= finish
    defs
    |> List.tryPick (fun (name, span, _, (lambdaParameters, signature)) ->
        let inLambda = lambdaParameters |> List.tryFindIndex (fun (_, start, finish) -> touches start finish)
        let inSignature =
            match signature with
            | Some (Ok (parameters, _)) -> parameters |> List.tryFindIndex (fun parameter -> touches parameter.Start parameter.End)
            | _ -> None
        match inLambda, inSignature with
        | Some index, _ -> Some (name, span, lambdaParameters, signature, Choice1Of2 index)
        | None, Some index -> Some (name, span, lambdaParameters, signature, Choice2Of2 index)
        | None, None -> None)

/// The refactorings at `offset` in `source`, the text of the root module of `result` compiled as `file`, laid out with
/// `options`: on a parameter of a def whose value is a lambda, in its signature or its lambda, making it named or
/// positional. Making it named names it in the signature by the lambda's name for it, and each call passes it as
/// `name = value`; only the last positional parameter can be made named, since a signature lists its positional
/// parameters first. Making it positional writes it in the signature after the positional parameters, without its name,
/// moves the lambda's parameter there, and each call passes it after its positional arguments. Every call of the def
/// changes: in the package for a top-level def, which `package` gives every source file of, this one among them, or
/// None for a file in no package, and `recompile` compiles again, given each file's path and text, in the order given.
///
/// Refused for a def's only parameter, which its lambda would take as the whole record, for a def with no signature,
/// where the def is passed as a value (its type would change for whatever takes it), where a pipe passes the parameter
/// (a pipe's value is positional), where a call passes it as a trailing lambda, for a named parameter with a default
/// value, where an argument would move past another and either calls a function that requires a context, for an
/// exported def in a file in no package, and where the result would not compile, with the first new error. Empty
/// elsewhere, and where the module did not type-check.
let at
    (options: Formatter.Options)
    (file: string)
    (source: string)
    (result: CompileResult)
    (offset: int)
    (package: unit -> Rename.ModuleFile list option)
    (recompile: (string * string) list -> CompileResult list)
    : Offer list =
    let source = normalised source
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        match parameterAt offset (defsIn source syntax) with
        | None -> []
        | Some (name, _, lambdaParameters, None, Choice1Of2 index) ->
            let parameter, _, _ = lambdaParameters[index]
            [ Refused($"Make `{parameter}` named", RefactoringKind.Rewrite, $"`{name}` has no signature to name it in: write its type first") ]
        | Some (_, _, _, None, Choice2Of2 _) -> []
        | Some (_, _, _, Some (Error reason), _) -> [ Refused("Make the parameter named or positional", RefactoringKind.Rewrite, reason) ]
        | Some (name, span, lambdaParameters, Some (Ok (parameters, bracketed)), at) ->
            let lambdaName (index: int) = let named, _, _ = lambdaParameters[index] in named
            let positionalCount = parameters |> List.filter (fun parameter -> parameter.Name.IsNone) |> List.length
            let namedSet = parameters |> List.choose (fun parameter -> parameter.Name) |> Set.ofList
            // The lambda takes its positional parameters first, in order, and the named ones by their names.
            let lambdaMatches =
                parameters.Length = lambdaParameters.Length
                && lambdaParameters |> List.indexed |> List.forall (fun (index, (named, _, _)) -> index < positionalCount || namedSet.Contains named)
            let parameterIndex =
                match at with
                | Choice2Of2 index -> Some index
                | Choice1Of2 index when index < positionalCount -> Some index
                | Choice1Of2 index -> parameters |> List.tryFindIndex (fun parameter -> parameter.Name = Some (lambdaName index))
            match parameterIndex, symbolOf file typed name span with
            | None, _
            | _, None -> []
            | Some _, Some _ when not lambdaMatches ->
                [ Refused("Make the parameter named or positional", RefactoringKind.Rewrite, $"The lambda of `{name}` doesn't take each of its parameters by its name") ]
            | Some index, Some symbol ->
                let parameter = parameters[index]
                let change =
                    { Def = name
                      Span = span
                      Parameters = parameters
                      Bracketed = bracketed
                      LambdaParameters = lambdaParameters
                      Index = index
                      Name = parameter.Name |> Option.defaultWith (fun () -> lambdaName index) }
                let title = if parameter.Name.IsSome then $"Make `{change.Name}` positional" else $"Make `{change.Name}` named"
                let refused reason = [ Refused(title, RefactoringKind.Rewrite, reason) ]
                if parameters.Length = 1 then
                    refused $"It is the only parameter of `{name}`, and a lambda's only parameter takes the whole of a record of named ones"
                elif parameter.Name.IsNone && index < positionalCount - 1 then
                    refused "The parameters after it are positional, and a signature lists its positional parameters first: make them named first"
                elif parameter.Name.IsNone && namedSet.Contains change.Name then refused $"`{change.Name}` is a named parameter already"
                elif parameter.Default.IsSome then refused "It has a default value, which only a named parameter can have"
                elif symbol.IsExported && (package ()).IsNone then
                    refused $"`{name}` is exported, and this file is in no package, so the calls in other files can't be found"
                else
                    [ Deferred(title, RefactoringKind.Rewrite, fun () ->
                        let root = { Rename.Path = file; Rename.Source = source; Rename.Result = result }
                        let files =
                            match package () with
                            | Some files when symbol.Kind <> LocalValue ->
                                files |> List.map (fun moduleFile -> if moduleFile.Path = file then root else { moduleFile with Source = normalised moduleFile.Source })
                            | _ -> [ root ]
                        match editsIn file source files symbol change with
                        | Error reason -> Refused(title, RefactoringKind.Rewrite, reason)
                        | Ok edits -> verified options file recompile title edits) ]
    | _ -> []
