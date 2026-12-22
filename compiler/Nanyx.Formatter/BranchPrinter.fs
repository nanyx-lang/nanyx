/// Printing the constructs that branch: `match`, `except`, `if` and `for`, with their arms.
module internal Nanyx.Formatter.BranchPrinter

open Parser.Program
open Nanyx.Formatter.SourceText
open Nanyx.Formatter.Position
open Nanyx.Formatter.CommentPlacement
open Nanyx.Formatter.ExpressionParts

/// What an `if` arm tests: a condition, or a value against a pattern (`if x is #some(y) then ...`).
type IfHead =
    | Condition of Expression
    | Binding of Expression * Pattern

/// Prints branching constructs and their arms, with the comments among the arms put back by `placement`, and their
/// parts printed through `parts`.
type BranchPrinter(indentSize: int, sourceText: SourceText, placement: CommentPlacement, parts: ExpressionParts) =
    let text = Doc.text
    let cat = Doc.concat
    let hard = Doc.hardLine
    let nest doc = Doc.nest indentSize doc
    let commaJoin docs = Doc.join (text ", ") docs
    let sequence = placement.Sequence
    let expr = parts.Expression
    let isWrittenBlock = parts.IsWrittenBlock
    let block = parts.Block
    let pattern = parts.Pattern

    /// Where the code of `body` starts: its first statement, for a block, whose span may start before the comments
    /// above that statement.
    let bodyStartOf (body: Expression) =
        match body.Kind with
        | Block (first :: _) when sourceText.Valid first.Span -> first.Span.Start
        | _ -> body.Span.Start

    /// The comments not yet placed between `after`, where what comes before `body` ends, and `body`'s code, placed as
    /// `CommentPlacement.PlaceAfter` places them: one on the line `after` is on stays at its end, and any other goes on
    /// a line of its own.
    let commentsBefore (after: int) (body: Expression) : Doc list =
        let bodyStart = bodyStartOf body
        if sourceText.Valid body.Span && after < bodyStart && placement.HasCommentsIn(after, bodyStart) then placement.PlaceAfter after bodyStart
        else []

    /// The patterns of one of an arm's alternatives.
    let armPatterns (tuples: ArmTuples) (patterns: Pattern list) : Doc =
        match tuples, patterns with
        | Unbracketed, [ { Kind = TuplePattern(items, false) } ] -> commaJoin (List.map pattern items)
        | _ -> commaJoin (List.map pattern patterns)

    /// Match arms one per line. Arms that share one body are the alternatives of an or-pattern, `| a | b -> body`.
    let rec armsInSequence (tuples: ArmTuples) (start: int) (finish: int) (arms: MatchArm list) : Doc =
        let groups =
            arms
            |> List.fold
                (fun groups (patterns, body: Expression) ->
                    match groups with
                    | (alternatives, shared: Expression) :: rest when obj.ReferenceEquals(shared, body) -> (alternatives @ [ patterns ], shared) :: rest
                    | _ -> ([ patterns ], body) :: groups)
                []
            |> List.rev
        groups
        |> List.map (fun (alternatives, body) ->
            let armStart =
                match alternatives with
                | (first :: _) :: _ when sourceText.Valid first.Span -> first.Span.Start
                | _ -> body.Span.Start
            // Where the last pattern ends, before the arm's `->`.
            let patternsEnd =
                alternatives |> List.concat |> List.filter (fun p -> sourceText.Valid p.Span) |> List.tryLast |> Option.map _.Span.End
            armStart, body.Span.End, fun () ->
                let patterns = alternatives |> List.map (armPatterns tuples) |> Doc.join (text " | ")
                cat [ text "| "; patterns; armBodyAfter patternsEnd body ])
        |> sequence false start finish

    /// `-> body` after patterns that end at `patternsEnd`, as `armBody` writes it, but for a comment between the `->` and
    /// the body, which stays there, as a lambda's does (`LambdaPrinter`): one at the end of the `->`'s line stays at its
    /// end, and one on a line of its own stays on it, at the body's indent; the body goes on the line after them (#3247).
    and armBodyAfter (patternsEnd: int option) (body: Expression) : Doc =
        match patternsEnd |> Option.map (fun after -> commentsBefore after body) with
        | Some (_ :: _ as comments) ->
            let bodyDoc = if isWrittenBlock body then block body else expr statementPosition body
            cat [ text " ->"; nest (cat (comments @ [ hard; bodyDoc ])) ]
        | _ -> armBody body

    /// `-> body`: an indented block on the lines after it, or an expression on the same line. Statements separated by
    /// `;` stay on the same line if they fit there, and are otherwise a block. An `if` or a `match` needs no brackets
    /// before another arm: that arm is on a line of its own, which ends this one (the parser's layout rule 5).
    and armBody (body: Expression) : Doc =
        match parts.SemicolonLine body with
        | Some line -> Doc.group (cat [ text " ->"; nest (cat [ Doc.line; line () ]) ])
        | None when isWrittenBlock body -> cat [ text " ->"; nest (cat [ hard; block body ]) ]
        | None -> cat [ text " -> "; expr statementPosition body ]

    let matchDoc (e: Expression) (scrutinees: Expression list) (arms: MatchArm list) : Doc =
        let armsDoc = nest (cat [ hard; armsInSequence Unbracketed e.Span.Start e.Span.End arms ])
        match scrutinees with
        // A block scrutinee is indented more than the arms, which are indented more than the `match`.
        | [ scrutinee ] when (match scrutinee.Kind with Block _ -> true | _ -> false) ->
            cat [ text "match"; Doc.nest (2 * indentSize) (cat [ hard; block scrutinee ]); armsDoc ]
        | [ { Kind = TupleExpr _ } as tuple ] -> cat [ text "match "; parts.UnbracketedTuple tuple; armsDoc ]
        | [ scrutinee ] -> cat [ text "match "; expr { full with Tail = false } scrutinee; armsDoc ]
        // Several values are matched as their tuple is, so they are written as it is.
        | several ->
            let span = SourceSpan.between (List.head several).Span (List.last several).Span
            cat [ text "match "; parts.UnbracketedTuple (Expression.at span (TupleExpr several)); armsDoc ]

    /// The patterns of arms that all share one body, joined as alternatives `a | b`, and that body.
    let singleArm (tuples: ArmTuples) (arms: MatchArm list) : (Doc * Expression) option =
        match List.distinctBy (fun (_, body: Expression) -> body.Id) arms with
        | [ _, body ] -> Some(arms |> List.map (fst >> armPatterns tuples) |> Doc.join (text " | "), body)
        | _ -> None

    /// `value except pattern -> replacement` when there is one arm (perhaps with alternatives), and otherwise `value
    /// except` with the arms on the lines after it, as a match has them.
    let exceptDoc (position: Position) (e: Expression) (value: Expression) (arms: MatchArm list) : Doc =
        let valueDoc = expr { position with Tail = false; Prec = 0 } value
        match singleArm Bracketed arms with
        | Some(patterns, body) -> cat [ valueDoc; text " except "; patterns; armBody body ]
        | None -> cat [ valueDoc; text " except"; nest (cat [ hard; armsInSequence Bracketed value.Span.End e.Span.End arms ]) ]

    /// An `if` as its head, its `then` branch and its `else` branch if it has one (a left-out `else` is `()` made up at
    /// the `then` branch). `if x is pattern then a else b` is parsed as a match of `x` against the pattern and `_`.
    let ifArm (e: Expression) : (IfHead * Expression * Expression option) option =
        let elseOf (thenBranch: Expression) (elseBranch: Expression) =
            if IfSyntax.isLeftOut thenBranch elseBranch then None else Some elseBranch
        match e.Kind with
        | IfExpr(condition, thenBranch, elseBranch) -> Some(Condition condition, thenBranch, elseOf thenBranch elseBranch)
        | Match([ value ], [ [ p ], thenBranch; [ wildcard ], elseBranch ]) when
            wildcard.Kind = WildcardPattern
            && wildcard.Span = elseBranch.Span
            && (sourceText.StartsWith e.Span "if" || sourceText.StartsWith e.Span "|")
            && not (obj.ReferenceEquals(thenBranch, elseBranch))
            ->
            Some(Binding(value, p), thenBranch, elseOf thenBranch elseBranch)
        | _ -> None

    let ifHead (head: IfHead) : Doc =
        match head with
        | Condition condition -> expr { full with Tail = false } condition
        | Binding(value, p) -> cat [ expr { full with Tail = false } value; text " is "; pattern p ]

    /// The comments around an `if`'s `else`, placed, those before it and those after it. Before it, one on the `then`
    /// branch's last line stays at the end of it, and one on a line of its own goes on a line of its own before the
    /// `else`, at its indent. After it, one on the `else`'s line stays at the end of that line, and any other goes on a
    /// line of its own before the branch.
    let commentsAroundElse (thenBranch: Expression) (elseBranch: Expression) : Doc list * Doc list =
        if not (sourceText.Valid thenBranch.Span && sourceText.Valid elseBranch.Span) then [], []
        else
            let start, finish = thenBranch.Span.End, elseBranch.Span.Start
            let inComment offset =
                placement.UnplacedIn(start, finish)
                |> List.exists (fun i ->
                    let _, span = placement.Comment i
                    span.Start <= offset && offset < span.End)
            match sourceText.WordOffsets "else" start finish |> List.filter (inComment >> not) |> List.tryLast with
            | Some elseKeyword ->
                let before = placement.PlaceAfter start elseKeyword
                before, placement.PlaceAfter (elseKeyword + 4) finish
            | None -> [], []

    let ifDoc (e: Expression) : Doc =
        let head, thenBranch, elseBranch = (ifArm e).Value
        // `if | a -> x | b -> y | else -> z` is parsed as nested ifs, each after the first spanning from its `|`.
        if sourceText.StartsWith e.Span "if" && sourceText.NextChar (e.Span.Start + 2) = '|' then
            let rec chain arms (head, body, rest: Expression option) =
                match rest with
                | Some r when sourceText.StartsWith r.Span "|" && (ifArm r).IsSome -> chain ((head, body) :: arms) (ifArm r).Value
                | _ -> List.rev ((head, body) :: arms), rest
            let arms, elseBranch = chain [] (head, thenBranch, elseBranch)
            let headStart head =
                match head with
                | Condition condition -> condition.Span.Start
                | Binding(value, _) -> value.Span.Start
            let conditionArms =
                arms
                |> List.map (fun (head, body: Expression) ->
                    headStart head, body.Span.End, fun () -> cat [ text "| "; ifHead head; armBody body ])
            let elseArm =
                match elseBranch with
                | Some body -> [ body.Span.Start, body.Span.End, fun () -> cat [ text "| else"; armBody body ] ]
                | None -> []
            cat [ text "if"; nest (cat [ hard; sequence false e.Span.Start e.Span.End (conditionArms @ elseArm) ]) ]
        else
            let isBlock (x: Expression) = match x.Kind with Block _ -> true | _ -> false
            let isSemicolonLine (x: Expression) = (parts.SemicolonLine x).IsSome
            let branches = thenBranch :: Option.toList elseBranch
            let anyBlock = branches |> List.exists isBlock
            // Two expressions go on the `if`'s line if they fit, or else `then` and `else` start lines of their own,
            // indented once, which parses the same.
            if not anyBlock then
                let thenPart = cat [ Doc.line; text "then "; expr { full with Tail = elseBranch.IsNone } thenBranch ]
                let elsePart =
                    match elseBranch with
                    | Some elseBranch -> cat [ Doc.line; text "else "; expr full elseBranch ]
                    | None -> Doc.empty
                Doc.group (cat [ text "if "; ifHead head; nest (cat [ thenPart; elsePart ]) ])
            // Branches of statements separated by `;` go on the `if`'s line if they fit, with any branch that is an
            // expression, or else each is a block on the lines after its keyword, and the `else` starts a line.
            elif branches |> List.exists isSemicolonLine && branches |> List.forall (fun branch -> isSemicolonLine branch || not (isBlock branch)) then
                let branchDoc (branch: Expression) (isLast: bool) =
                    match parts.SemicolonLine branch with
                    | Some line -> nest (cat [ Doc.line; line () ])
                    | None -> cat [ text " "; expr { full with Tail = isLast } branch ]
                let elsePart =
                    match elseBranch with
                    | Some elseBranch -> cat [ Doc.line; text "else"; branchDoc elseBranch true ]
                    | None -> Doc.empty
                Doc.group (cat [ text "if "; ifHead head; text " then"; branchDoc thenBranch elseBranch.IsNone; elsePart ])
            else
                // A comment between the head and the `then` branch's first statement stays at the start of the branch,
                // or at the end of the `then`'s line, as a match arm's does (#3474).
                let headEnd =
                    match head with
                    | Condition condition -> condition.Span.End
                    | Binding(_, p) -> p.Span.End
                let thenDoc =
                    if isBlock thenBranch then cat [ text " then"; nest (cat (commentsBefore headEnd thenBranch @ [ hard; block thenBranch ])) ]
                    else cat [ text " then "; expr { full with Tail = elseBranch.IsNone } thenBranch ]
                let elseDoc =
                    match elseBranch with
                    | None -> Doc.empty
                    | Some elseBranch ->
                        let beforeElse, afterElse = commentsAroundElse thenBranch elseBranch
                        let keyword =
                            if not beforeElse.IsEmpty then cat [ cat beforeElse; hard; text "else" ]
                            elif isBlock thenBranch then cat [ hard; text "else" ]
                            else text " else"
                        if isBlock elseBranch then cat [ keyword; nest (cat [ cat afterElse; hard; block elseBranch ]) ]
                        else cat [ keyword; text " "; expr full elseBranch; cat afterElse ]
                cat [ text "if "; ifHead head; thenDoc; elseDoc ]

    /// `for xs, ys | arms` and `for xs -> body`, parsed as a call to `__for` with a lambda of the elements. One arm
    /// (perhaps with alternatives) stays on the head's line, `for xs | x -> body`; several go on the lines after it.
    let forDoc (iterables: Expression list) (loop: Expression) : Doc =
        let head = cat [ text "for "; commaJoin (iterables |> List.map (expr { full with Tail = false })) ]
        match loop.Kind with
        | Lambda(parameters, body, _) ->
            match body.Kind with
            | Match(elements, arms) when elements |> List.map _.Kind = (parameters |> List.map (fst >> IdentifierExpr)) && body.Span = loop.Span ->
                match singleArm Unbracketed arms with
                | Some(patterns, armBodyExpr) -> cat [ head; text " | "; patterns; armBody armBodyExpr ]
                | None -> cat [ head; nest (cat [ hard; armsInSequence Unbracketed loop.Span.Start loop.Span.End arms ]) ]
            | _ -> cat [ head; armBody body ]
        | _ -> head

    member _.ArmsInSequence tuples start finish arms = armsInSequence tuples start finish arms

    member _.ArmBody body = armBody body

    member _.MatchDoc e scrutinees arms = matchDoc e scrutinees arms

    member _.ExceptDoc position e value arms = exceptDoc position e value arms

    member _.IfArm e = ifArm e

    member _.IfDoc e = ifDoc e

    member _.ForDoc iterables loop = forDoc iterables loop
