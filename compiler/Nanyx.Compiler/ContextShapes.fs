namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// Contexts are structural: an instance of one context is also an instance of any other whose members it has, each at
/// the same type. So a function that requires `[Num(a)]` can call one that requires `[Add(a)]`, and pass it its `Num`
/// (see "Num(a)" on the docs' Contexts page).
module internal ContextShapes =
    /// The contexts other than `ctxName` that have every member `ctxName` has, each at the same type, when their
    /// parameters are the same types: those whose instances are also instances of `ctxName`. `membersOf` gives a
    /// context's members at those types, each with its type, if it is a context with that many parameters. For a
    /// protected or private context they are only the names it has besides `ctxName`, as `db.Gate` beside `Gate`: only an
    /// instance of itself serves for it, or any module could forge one (#4008).
    let wider (state: InferState) (membersOf: Identifier -> (Identifier * Ty) list option) (ctxName: Identifier) : Identifier list =
        let nominal =
            state.TypeDefs |> Map.tryFind ctxName |> Option.filter _.IsNominal |> Option.map TypeDefInfo.nominalId
        let serves (info: TypeDefInfo) =
            info.IsContext && (nominal.IsNone || Some (TypeDefInfo.nominalId info) = nominal)
        match membersOf ctxName with
        | None -> []
        | Some members ->
            [ for KeyValue(other, info) in state.TypeDefs do
                if other <> ctxName && serves info then
                    match membersOf other with
                    | Some otherMembers when members |> List.forall (fun m -> List.contains m otherMembers) -> yield other
                    | _ -> () ]
