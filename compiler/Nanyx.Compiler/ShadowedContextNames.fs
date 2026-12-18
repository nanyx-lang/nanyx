namespace NyxCompiler

/// The names of the contexts a program renames because another of the same name takes their place where it writes
/// the name: the host's `Clock` beside the program's own `Clock` (see `ShadowedContexts`, #3415). A renamed context is
/// its name, `@` and its module, `Clock@nanyx/clock`, which no source can write, and a reader sees it qualified by its
/// module, `nanyx/clock.Clock`.
module ShadowedContextNames =
    let private marker = '@'

    /// The name the context `name` of the module a reader knows as `moduleName` is renamed to.
    let renamed (moduleName: string) (name: string) = $"{name}{marker}{moduleName}"

    /// Whether `name` is a renamed context's.
    let isRenamed (name: string) = name.IndexOf marker > 0

    /// `name` as a reader sees it: a renamed context's qualified by its module, `nanyx/clock.Clock`, and any other as
    /// it is.
    let written (name: string) =
        match name.IndexOf marker with
        | at when at > 0 -> $"{name.Substring(at + 1)}.{name.Substring(0, at)}"
        | _ -> name

    let private renamedInText =
        System.Text.RegularExpressions.Regex(@"\b([A-Za-z_][A-Za-z0-9_]*)@([A-Za-z0-9_-]+(?:[./][A-Za-z0-9_-]+)*)")

    /// `text` with each renamed context's name in it as a reader sees it (see `written`).
    let writtenInText (text: string) =
        if text.IndexOf marker < 0 then text else renamedInText.Replace(text, "$2.$1")
