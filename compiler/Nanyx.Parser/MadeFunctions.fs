namespace Nanyx

open System

/// The names of the functions the backend makes for a definition: a lambda lifted out of it, a local function that
/// calls itself, the wrapper that lets it be called as a value, its owning entry, its second version that returns the
/// parts of a tag, the one that fills a hole in a new object, and its specialisations. Each is the definition's name with what it was made as after it, a type
/// it is specialised at after a `#` and any other part after a `$`: `total$lambda0`, `id#int`, `count$rec0_go#int`.
///
/// So a made name is read back by its parts, whatever the definition is called: no definition's name has a `#` or a
/// `$`, but for one written in backticks with one in it, which is then read as a made name's.
module MadeFunctions =
    let private lambdaPart = "lambda"
    let private recPart = "rec"

    /// The `number`th lambda lifted out of the definition `owner`.
    let lambda (owner: string) (number: int) = $"{owner}${lambdaPart}{number}"

    /// The local function `local` of the definition `owner` that calls itself, the `number`th name made for `owner`.
    let recursive (owner: string) (number: int) (local: string) = $"{owner}${recPart}{number}_{local}"

    /// The wrapper that lets the function `name` be called as a function value.
    let wrapper (name: string) = name + "$fn"

    /// The owning entry of the function `name`.
    let owned (name: string) = name + "$owned"

    let private partsSuffix = "$parts"

    /// The second version of the function `name`, which returns the parts of a tag.
    let parts (name: string) = name + partsSuffix

    /// The function `name` is the second version of, if it is one (see `parts`).
    let ofParts (name: string) : string option =
        if name.EndsWith(partsSuffix, StringComparison.Ordinal) then Some(name.Substring(0, name.Length - partsSuffix.Length)) else None

    let private fillingSuffix = "$into"

    /// The second version of the function `name`, which fills a hole in a new object with its result.
    let filling (name: string) = name + fillingSuffix

    /// Whether `name` is of a second version that fills a hole (see `filling`).
    let isFilling (name: string) = name.EndsWith(fillingSuffix, StringComparison.Ordinal)

    /// The function `name` specialised on context members that are known.
    let known (name: string) = name + "$known"

    /// The function `name` specialised at `types`, each written as a name's part is.
    let at (types: string list) (name: string) = name + (types |> List.map (fun written -> "#" + written) |> String.concat "")

    /// Whether `name` is of a function made for a definition.
    let isMade (name: string) = name.IndexOfAny [| '#'; '$' |] >= 0

    /// The name of the definition the function `name` is, or was made for.
    let definitionOf (name: string) =
        match name.IndexOfAny [| '#'; '$' |] with
        | -1 -> name
        | index -> name.Substring(0, index)

    /// What the function `name` was made as, each part after a `$`, without the types it is specialised at.
    let private partsOf (name: string) =
        name.Split '$' |> Array.skip 1 |> Array.map (fun part -> match part.IndexOf '#' with -1 -> part | index -> part.Substring(0, index))

    let private numbered (prefix: string) (part: string) =
        part.StartsWith prefix && part.Length > prefix.Length && Char.IsDigit part[prefix.Length]

    /// Whether `name` is of a function lifted out of a definition or wrapped around one, which no source names: a
    /// lambda, a local function that calls itself, or the wrapper that makes a function a value.
    let isLifted (name: string) =
        partsOf name |> Array.exists (fun part -> numbered lambdaPart part || numbered recPart part || part = "fn")

    /// Whether `name` is of a lambda lifted out of a definition.
    let isLambda (name: string) = partsOf name |> Array.exists (numbered lambdaPart)

    /// The local function that calls itself that `name` is of, by the name it was written with, if it is of one.
    let localOf (name: string) : string option =
        partsOf name
        |> Array.tryFind (numbered recPart)
        |> Option.bind (fun part ->
            match part.IndexOf '_' with
            | -1 -> None
            | index -> Some(part.Substring(index + 1)))