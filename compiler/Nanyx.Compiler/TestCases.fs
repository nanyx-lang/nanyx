namespace NyxCompiler

open Parser.Program

/// `@test(#cases(rows))`: a test that runs once for each row of a list of records, each row a test of its own (#3597).
/// The rows are written out, so that the editor and `nanyx test --list` know them without running anything: a list
/// written in the attribute, or the name of a def of the module whose value is one, as a table literal is.
module TestCases =
    /// The argument of `@test` that runs the test for each row: `@test(#cases(rows))`.
    let argument = "cases"

    /// The rows of a test marked `@test(#cases(rows))`: `Written`, the attribute's argument, the def's name or the list
    /// written in it, and `Rows`, the items of that list. `Helper` is the def `applyAttributes` gives the module to run
    /// the test with one of them (see `helper`).
    type Cases =
        { Helper: Identifier
          Written: Expression
          Rows: Expression list }

    /// The name of the def that runs the module's test at `position`, among its tests, with one of its rows.
    let helperName (position: int) = TestCasesSyntax.helper position

    /// Whether `name` is the name of a def `helper` made.
    let isHelper (name: Identifier) = TestCasesSyntax.isHelper name

    /// The rows `written`, `#cases`'s argument, names in `module'`: the items of the list it is, or of the list that is
    /// the value of the top-level def it names. Or why it names none: `#cases` takes the rows written out.
    let rowsIn (module': Module) (written: Expression) : Result<Expression list, string> =
        let listed =
            match written.Kind with
            | ListExpr rows -> Some rows
            | IdentifierExpr name ->
                module'
                |> List.tryPick (function
                    | Kind (Def (ValueDef(_, defName, _, { Kind = ListExpr rows }))) when defName = name -> Some rows
                    | _ -> None)
            | _ -> None
        match listed with
        | Some [] -> Error "It has no rows: the test would run for none"
        | Some rows -> Ok rows
        | None ->
            Error "It takes the rows written out, a list of records, as a table literal is, or the name of a def of this module whose value is one, so that the editor lists them without running anything"

    /// `test`, the value of a test marked `@test(#cases(rows))`, taking its row apart by the fields of `rows`. A lambda
    /// whose parameter is a tuple pattern, `{ (input, expected) -> ... }`, reads a record's fields by name where its
    /// value is known to be a record that has them (see `Pattern.tupleElementField`), but the test is inferred before
    /// the rows it is called with. The rows are written out, so their fields are known: the pattern names them, as
    /// `{ (input = input, expected = expected) -> ... }` would. Any other value, and any test of rows that aren't records,
    /// is left as it is.
    let withRowFields (rows: Expression list) (test: Expression) : Expression =
        let fields =
            rows
            |> List.collect (fun row ->
                match row.Kind with
                | RecordExpr fields -> fields |> List.choose (function NamedField(name, _) -> Some name | PositionalField _ -> None)
                | _ -> [])
            |> Set.ofList
        // A name the rows have no field of is still read as a field, so that the error names it.
        let named (pattern: Pattern) =
            match pattern.Kind with
            | TuplePattern(elements, hasRest) when not fields.IsEmpty ->
                let names = elements |> List.choose (function Kind (IdentifierPattern name) -> Some name | _ -> None) |> Set.ofList
                let members = elements |> List.mapi (fun index element -> Pattern.tupleElementField (Set.union fields names) index element, element)
                Some { pattern with Kind = RecordMemberPattern(members, hasRest) }
            | _ -> None
        match test.Kind with
        | Lambda([ parameter, None ], ({ Kind = Match([ Kind (IdentifierExpr scrutinee) ] as scrutinees, [ [ pattern ], body ]) } as matched), takesUnit) when scrutinee = parameter ->
            match named pattern with
            | Some pattern -> { test with Kind = Lambda([ parameter, None ], { matched with Kind = Match(scrutinees, [ [ pattern ], body ]) }, takesUnit) }
            | None -> test
        | _ -> test

    /// `if index < k then ... else ...` over `items`, each at its place, which gives the one at `index`: halved at each
    /// `if`, so that it is only as deep as the logarithm of their number, and lowering it doesn't recurse once for each
    /// (#3317). Where `exact`, the one an `if` leaves is given only if `index` is its position, and `()` otherwise.
    let internal byIndex (index: Identifier) (exact: bool) (items: (SourceSpan * Expression) list) : Expression =
        let compared (at: SourceSpan) (operator: string) (position: int) =
            let expr kind = Expression.at at kind
            expr (BinaryOp(operator, None, expr (IdentifierExpr index), expr (LiteralExpr(IntLit(bigint position)))))
        let rec choose (items: (int * (SourceSpan * Expression)) list) =
            match items with
            | [ position, (at, item) ] when exact -> Expression.at at (IfExpr(compared at "==" position, item, Expression.at at UnitExpr))
            | [ _, (_, item) ] -> item
            | _ ->
                let lower, upper = List.splitAt (items.Length / 2) items
                let first, (at, _) = upper.Head
                Expression.at at (IfExpr(compared at "<" first, choose lower, choose upper))
        choose (List.indexed items)

    /// The def that runs `test` with its row at an index, written at `at`, the attribute's argument, where a row the test
    /// can't take is reported: `def __cases0 = { index -> match rows | [__row0, __row1] -> test(if index < 1 then __row0
    /// else __row1) | _ -> () }`. Every build has it, so that every build checks the rows against the test, and the
    /// module's `Attributes.testDispatcher` calls it in a test build. The rows are named once, and the test called
    /// once, so that a row it can't take is one error.
    ///
    /// The lambda and the match are written at the start of `at`, not over it: an error deferred to run time replaces
    /// the outermost expression written at its span (see `DeferredErrors.deferErrors`), and a row the test can't take is
    /// reported at `at`, so that it is the rows, or the call, that stop the row's run, and the helper stays a function.
    let helper (cases: Cases) (test: Identifier) (at: SourceSpan) : TopLevelItem =
        let expr kind = Expression.at at kind
        let around kind = Expression.at { at with End = at.Start } kind
        let names = cases.Rows |> List.mapi (fun index _ -> $"__row{index}")
        let pattern = Pattern.at at (ListPattern(names |> List.map (IdentifierPattern >> Pattern.at at), None))
        let row = byIndex "index" false (names |> List.map (fun name -> at, expr (IdentifierExpr name)))
        let run = expr (FunctionCall(test, None, [ row ]))
        let body = around (Match([ cases.Written ], [ [ pattern ], run; [ Pattern.at at WildcardPattern ], expr UnitExpr ]))
        TopLevelItem.at at (Def (ValueDef(false, cases.Helper, None, around (Lambda([ "index", None ], body, false)))))

    /// The values of `row`, as `source`, the text of its file, writes them, on one line: a record's fields each with its
    /// name, `(input = "42", expected = 42.0)`, as a table literal's row is, and any other row as it is written.
    let valuesOf (source: string) (row: Expression) =
        let text (expr: Expression) =
            if expr.Span.Start >= 0 && expr.Span.End <= source.Length && expr.Span.Start < expr.Span.End then
                System.Text.RegularExpressions.Regex.Replace(SourceSpan.textIn source expr.Span, @"\s*\r?\n\s*", " ")
            else
                "..."
        match row.Kind with
        | RecordExpr fields ->
            fields
            |> List.map (function
                | NamedField(name, value) -> $"{name} = {text value}"
                | PositionalField value -> text value)
            |> String.concat ", "
            |> sprintf "(%s)"
        | _ -> text row
