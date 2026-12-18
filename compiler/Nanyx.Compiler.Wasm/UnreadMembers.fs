/// The members of a plain context's instance that nothing in a module reads, such as the console host's `FileSystem`
/// members in a program that reads no file. Each `use C(member = { ... })` makes a closure over its lambda, and lowering
/// the lambda lowers everything it calls, though inlining later finds that nothing calls it: most of what a small
/// program lowered was the host's (#3328). A plain context's member is read by its name, since a context declares no
/// member with a body, so one whose name nothing in the module refers to is never called. Its lambda's function is
/// lowered as a trap (see `CoreIrLowerModule.lowerModule`), which calls nothing.
module Transpiler.Wasm.UnreadMembers

open NyxCompiler
open Parser.Program

/// The names `expr` itself may read a member by, not those within it: a name, a callee, a member access's member, a
/// qualified context member, and a binary operator, which may be a member's (`a == b` after `use ignoringCase`) or a
/// call to a prelude function.
let private namesRead (expr: Expression) : string list =
    match expr.Kind with
    | IdentifierExpr name
    | FunctionCall(name, _, _)
    | Pipe(_, name, _, _)
    | MemberAccess(_, name, _)
    | ContextMemberAccess(_, name)
    | ContextMemberCall(_, name, _) -> [ name ]
    | BinaryOp(op, _, _, _) -> op :: Option.toList (SyntaxTree.operatorFunction op)
    | _ -> []

/// The lambdas of `module'` that are the value of a member of an instance of one of `plainContexts` that a `use` loads,
/// `use Console(write = { ... })`, where no expression of the module reads a member of that name, by node.
let lambdas (plainContexts: Set<string>) (module': Module) : Set<NodeId> =
    let expressions = module' |> List.collect SyntaxTree.ofItem |> List.collect SyntaxTree.expressionsWithin
    let read = expressions |> Seq.collect namesRead |> Set.ofSeq
    let loaded (expr: Expression) =
        match expr.Kind with
        | Block statements -> statements |> List.choose (function { Kind = UseStatement value } -> Some value | _ -> None)
        | UseIn(value, _) -> [ value ]
        | _ -> []
    expressions
    |> List.collect loaded
    |> List.collect (fun value ->
        match value.Kind with
        | FunctionCall(context, _, [ Kind (RecordExpr fields) ]) when plainContexts.Contains context -> fields
        | _ -> [])
    |> List.choose (function
        | NamedField(name, (Kind (Lambda _) as lambda)) when not (read.Contains name) -> Some lambda.Id
        | _ -> None)
    |> Set.ofList
