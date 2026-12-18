/// Calls of a conversion of one number type to another marked `@keepsDimension` (see
/// `Attributes.keepsDimensionAttribute`) with a measured value: `int.toFloat(t)` and `t \toFloat` of a `Time(int)` are a
/// `Time(float)`, and `float.toInt(t, #round)` of a `Time(float)` a `Time(int)`. A measured value is its number of default
/// storage units at run time, so the call converts that number as it converts any, and only its type keeps the
/// dimension.
module internal NyxCompiler.MeasuredConversions

open Parser.Program
open NyxCompiler
open NyxCompiler.InferState
open NyxCompiler.TypeResolution

/// Whether `name` is a def marked `@keepsDimension`, as `env` and `state` know it.
let marks (env: TypeEnv) (state: InferState) (name: Identifier) =
    match TypeEnv.tryFind name env with
    | Some { Symbol = Some symbol } -> state.KeepsDimension.Contains symbol
    | _ -> false

/// `expr`, a call of `name` at `spanOpt` with `args`, if `name` is marked `@keepsDimension` and its first argument is a
/// measured value: the call of `name` with the value's number in its place, `__nanyx_measured_storage(t)` (see
/// `Units.storageIntrinsic`), inferred as any call is and recorded in `ReadAs` to be written as it, whose result is a
/// value of the dimension. `None` for any other call, which is inferred as calls are.
let tryInfer
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (expr: Expression) (name: Identifier) (spanOpt: SourceSpan option) (args: Expression list)
    : Result<TypedExpr * InferState, Diagnostic list> option =
    // `f(a, b)` passes its arguments as one tuple, whose first item is the number.
    let first, withNumber =
        match args with
        | [ Kind (TupleExpr(first :: rest)) as tuple ] -> Some first, (fun number -> [ { tuple with Kind = TupleExpr(number :: rest) } ])
        | first :: rest -> Some first, (fun number -> number :: rest)
        | [] -> None, (fun _ -> args)
    match first with
    | Some first when marks env state name ->
        match inferExpr env state first with
        | Ok (typedFirst, next) ->
            match Unifier.unalias (resolveSoFar next typedFirst.Type) with
            | TyMeasure(dimension, _) ->
                let number = Expression.from first (FunctionCall(Units.storageIntrinsic, None, [ first ]))
                let converted = { expr with Kind = FunctionCall(name, spanOpt, withNumber number) }
                inferExpr env state converted
                |> Result.map (fun (typed, next) ->
                    { typed with Expr = expr; Type = TyMeasure(dimension, typed.Type) },
                    { next with ReadAs = next.ReadAs |> Map.add expr.Id converted })
                |> Some
            | _ -> None
        | Error _ -> None
    | _ -> None
