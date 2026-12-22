/// Where an expression is printed, and how tightly the operators the parser reads bind.
module internal Nanyx.Formatter.Position

open Parser.Program

/// Where an expression is printed, which decides whether it needs parentheses (the parser keeps none).
type Position =
    { /// On the spine of a statement, an arm's body or a top-level expression. The parser reads those without crossing
      /// lines, with an operator table that has no `..`, so a range needs parentheses there.
      Inline: bool
      /// Nothing follows it in the enclosing construct, so a construct that takes everything after it (a `match`, an
      /// `if`, a `with`) needs no parentheses.
      Tail: bool
      /// The loosest operator it may be without parentheses: 0 takes a pipe, `prefixPrecedence`
      /// only an operand of `.` or `not`.
      Prec: int }

/// Inside brackets, where anything goes.
let full = { Inline = false; Tail = true; Prec = 0 }

/// A statement, an arm's body or a top-level expression.
let statementPosition = { Inline = true; Tail = true; Prec = 0 }

/// An operand of `.` or `not`: a primary expression.
let operandPosition = { Inline = false; Tail = false; Prec = prefixPrecedence }

/// Whether `e`, an item in brackets (an argument, a field, an element or an entry), ends where the item does though
/// it takes everything after it elsewhere: a workflow keyword applied to a value, `try x`, `yield x` or `return x`,
/// which the parser ends at the item's `,` or line break. Another item may follow one without brackets.
let endsWithItsItem (e: Expression) =
    match e.Kind with
    | WorkflowBindExpr _
    | WorkflowReturnExpr _ -> true
    | _ -> false

/// An item in brackets, the last of them if `isLast` (see `endsWithItsItem`).
let itemPosition (isLast: bool) (e: Expression) = { full with Tail = isLast || endsWithItsItem e }

/// Whether `e` ends in arms, which would take in an arm written after it on the same line, or, directly in a list's
/// brackets, which have no layout in them, on the next.
let rec private endsInArms (e: Expression) =
    match e.Kind with
    | Match _
    | Except _
    | ForSyntax.Call _ -> true
    | IfExpr(_, thenBranch, elseBranch) -> IfSyntax.isLeftOut thenBranch elseBranch || endsInArms elseBranch
    | AssignSyntax.Call(_, last)
    | WhileSyntax.Call(_, last)
    | BinaryOp(_, _, _, last)
    | UseIn(_, last)
    | WorkflowBindExpr(_, last)
    | WorkflowReturnExpr last -> endsInArms last
    | _ -> false

/// Whether `e`, directly in a list's brackets, has an arm that ends in arms before another arm. Lines there don't end
/// an arm as they do everywhere else (the parser's layout rule 3), so `e` is bracketed as a whole, which gives them
/// back their meaning.
let rec needsLayoutInList (e: Expression) =
    match e.Kind with
    | Match(_, arms)
    | Except(_, arms) ->
        let bodies = arms |> List.map snd
        bodies |> List.take (bodies.Length - 1) |> List.exists endsInArms || List.exists needsLayoutInList bodies
    | IfExpr(_, thenBranch, elseBranch) -> endsInArms thenBranch || needsLayoutInList thenBranch || needsLayoutInList elseBranch
    | AssignSyntax.Call(_, last)
    | WhileSyntax.Call(_, last)
    | BinaryOp(_, _, _, last)
    | UseIn(_, last)
    | WorkflowBindExpr(_, last)
    | WorkflowReturnExpr last -> needsLayoutInList last
    | ForSyntax.Call(_, loop, _, _) ->
        match loop.Kind with
        | Lambda(_, body, _) -> needsLayoutInList body
        | _ -> false
    | _ -> false

/// How tightly the operator the parser reads as `op` binds, as the parser has it (see `binaryOperators`).
let precedence op =
    match binaryOperatorNamed op with
    | Some found -> found.Precedence
    | None -> failwith $"The formatter met the operator {op}, which the parser does not read"

/// Which way the operator `op` groups, as the parser has it.
let associativity op =
    match binaryOperatorNamed op with
    | Some found -> found.Associativity
    | None -> failwith $"The formatter met the operator {op}, which the parser does not read"
