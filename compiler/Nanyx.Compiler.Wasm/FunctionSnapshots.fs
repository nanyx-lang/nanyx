/// A function as a cache of the backend's work keeps it, to tell whether a later build's is the same (see `EmitCache`,
/// `InlineCache`): its own equality, and where its code was made from, which `Place`'s equality leaves out.
module internal Transpiler.Wasm.FunctionSnapshots

open Transpiler.Wasm.CoreIr

/// Where a place is written, all of it: `Place`'s own equality takes every place as equal.
type Where = (string * int * int) list

let rec private where (place: Place) : Where =
    (place.File, place.Line, place.Column) :: (place.InlinedAt |> Option.map (snd >> where) |> Option.defaultValue [])

/// The places `func`'s code was made from, its own first, then in the order a walk of its body meets them.
let placesOf (func: Function) : Where list =
    let places = ResizeArray<Where>()
    func.Place |> Option.iter (where >> places.Add)
    func.Body |> CoreIrRewrite.iterExprs (fun expr -> expr.Place |> Option.iter (where >> places.Add))
    List.ofSeq places

/// A function, with its places.
type Snapshot =
    { Function: Function
      Places: Where list }

let snapshot (func: Function) = { Function = func; Places = placesOf func }

/// Whether `func` is the function `snapshot` was taken of, places and all. The same object is, which a function a cache
/// gave back again is, and needs no walk.
let isOf (snapshot: Snapshot) (func: Function) =
    obj.ReferenceEquals(func, snapshot.Function) || (func = snapshot.Function && placesOf func = snapshot.Places)
