/// Where in two types a mismatch is, and what a mismatch of two records says (#3729). The unifier compares two types
/// part by part, and a part that differs is reported with the steps from the outside of the types to it: "in field
/// 'init': '(count: int)' has no 'message: string'". A tuple is a record whose fields are its items' positions.
namespace NyxCompiler

/// One step into a type, from the outside in.
type MismatchStep =
    /// A record's field, or a tuple's item, whose field is its position from 0.
    | FieldStep of string
    /// A function's input: all its parameters, as one tuple when it has several.
    | InputStep
    /// A function's result.
    | ResultStep
    /// The payload of the tag of this name.
    | PayloadStep of string
    /// The argument at this position, from 0, of the type of this name, as `list` is to `list(int)`.
    | ArgumentStep of string * int

module MismatchPaths =
    /// How many fields a message lists before it says how many more there are.
    let listedFields = 4

    let private isItem (name: string) = name <> "" && name |> Seq.forall System.Char.IsDigit

    /// The part of a type `path` leads to, from the outside in, as a message names it: `field 'init'`, `field
    /// 'position.x'`, `the input of field 'step'`, `item 2 of the payload of '#ok'`. Consecutive fields are written as
    /// one dotted name. Empty for an empty path.
    let describe (path: MismatchStep list) : string =
        let within (outer: string option) (here: string) =
            match outer with
            | Some outer -> $"{here} of {outer}"
            | None -> here
        let rec go (outer: string option) (steps: MismatchStep list) =
            match steps with
            | [] -> defaultArg outer ""
            | FieldStep name :: rest when isItem name -> go (Some (within outer $"item {int name + 1}")) rest
            | FieldStep name :: rest ->
                let fields = rest |> List.takeWhile (function FieldStep next -> not (isItem next) | _ -> false)
                let dotted = name :: (fields |> List.map (function FieldStep next -> next | _ -> "")) |> String.concat "."
                go (Some (within outer $"field '{dotted}'")) (List.skip fields.Length rest)
            | InputStep :: rest -> go (Some (within outer "the input")) rest
            | ResultStep :: rest -> go (Some (within outer "the result")) rest
            | PayloadStep tag :: rest -> go (Some (within outer $"the payload of '#{tag}'")) rest
            | ArgumentStep(name, index) :: rest -> go (Some (within outer $"argument {index + 1} of '{name}'")) rest
        go None path

    /// `text`, a mismatch's message, said of the part `path` leads to: `in field 'init': ...`, or `text` itself where the
    /// mismatch is of the types as a whole.
    let within (path: MismatchStep list) (text: string) =
        match path with
        | [] -> text
        | _ -> $"in {describe path}: {text}"

    /// `text`, a mismatch's message said of a part of a call's arguments (see `within`), said instead at the argument the
    /// part is in, which the error is reported at: without the item the path starts with, which is that argument.
    /// `in item 2: ...` is `...`, and `in the result of item 2: ...` is `in the result: ...`.
    let atArgument (text: string) =
        let outermostItem = System.Text.RegularExpressions.Regex(@"^in (?:(?<inner>.*?) of )?item \d+: ")
        let found = outermostItem.Match text
        let inner = found.Groups.["inner"]
        let rest = text.Substring found.Length
        if not found.Success then text
        elif inner.Success then $"in {inner.Value}: {rest}"
        else rest

    /// `items` as a message lists them, the first `listedFields` of them and then how many more there are: `'a', 'b',
    /// 'c', 'd' and 2 more`.
    let private listedShort (items: string list) =
        if items.Length <= listedFields then Diagnostics.listed items
        else String.concat ", " (List.truncate listedFields items) + $" and {items.Length - listedFields} more"

    /// What makes two records differ, each written by `named`, which writes a record by the name of the type it was
    /// written as, where it was: the fields each has no place for, written with their types by `tyToString`, then the
    /// fields of both whose types differ, `differing`, each with its type in the first and in the second. `'State' has no
    /// 'message: string'`, `'(x: int)' has no 'y: int', and 'z' is 'int' vs 'string'`. Each list is cut short after
    /// `listedFields`, with how many more there are.
    let fieldsDiffer (tyToString: Ty -> string) (named: Ty -> string) (left: Ty) (right: Ty) (onlyLeft: (string * Ty) list) (onlyRight: (string * Ty) list) (differing: (string * Ty * Ty) list) =
        let fieldList (fields: (string * Ty) list) =
            fields |> List.sortBy fst |> List.map (fun (name, ty) -> $"'{name}: {tyToString ty}'") |> listedShort
        let lacks (record: Ty) (fields: (string * Ty) list) =
            if List.isEmpty fields then None else Some $"{named record} has no {fieldList fields}"
        let differs =
            match differing |> List.sortBy (fun (name, _, _) -> name) with
            | [] -> None
            | fields ->
                fields
                |> List.map (fun (name, l, r) -> $"'{name}' is '{tyToString l}' vs '{tyToString r}'")
                |> listedShort
                |> Some
        [ lacks left onlyRight; lacks right onlyLeft; differs ] |> List.choose id |> String.concat ", and "
