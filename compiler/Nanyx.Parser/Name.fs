namespace Nanyx

open System

/// The one name of a definition, of an instance of it, or of a function the compiler made up for it (see Names, in
/// The compiler's architecture). It is a function of the source alone: who imports the module, under what alias, in
/// what order and on what machine change nothing of it.
///
/// It is written `package/module.path:definition`, the package and module as an import writes them and the
/// definition as its module does: `warehouse/core.money:Money.`+``. An instance has the types it is used at after
/// it, as a type has its arguments: `nanyx/deque:Deque.pushBack(int)`. A function the compiler made up has what it
/// was made as after that, each part after a `$`: `warehouse/core.money:total$lambda2`.
type Name =
    { /// The package's name from its manifest: `nanyx` for the standard library, `script` for a loose script.
      Package: string
      /// The module's declared name, or its file's path in the package's source directory where it declares none.
      Module: string
      /// The definition as its module writes it: one attached to a type with the type before it, an operator in
      /// backticks.
      Definition: string
      /// For an instance, the types it is used at, as the type notation writes them between its brackets. Empty for
      /// a definition.
      Arguments: string
      /// For a function the compiler made up, what it was made as, outermost last. Empty for one that was written.
      Made: string list }

    override this.ToString() =
        let arguments = if this.Arguments = "" then "" else $"({this.Arguments})"
        let made = this.Made |> List.map (fun part -> "$" + part) |> String.concat ""
        $"{this.Package}/{this.Module}:{this.Definition}{arguments}{made}"

module Name =
    /// The name of `definition`, as `moduleName` of `package` writes it.
    let ofDefinition (package: string) (moduleName: string) (definition: string) : Name =
        { Package = package; Module = moduleName; Definition = definition; Arguments = ""; Made = [] }

    /// The instance of `name` at `arguments`, written as the type notation writes them between its brackets.
    let at (arguments: string) (name: Name) : Name = { name with Arguments = arguments }

    /// The function the compiler made as `part` for `name`: `lambda2` of a definition, `owned` of an instance.
    let made (part: string) (name: Name) : Name = { name with Made = name.Made @ [ part ] }

    /// The definition `name` is, is an instance of, or was made for.
    let definitionOf (name: Name) : Name = { name with Arguments = ""; Made = [] }

    /// `name` written out. Two names written alike are one name.
    let text (name: Name) : string = string name

    /// Where the definition that starts `text` ends: at the first `(` or `$` outside backticks, or at the text's end.
    let private definitionEnd (text: string) =
        let mutable at = 0
        let mutable quoted = false
        while at < text.Length && (quoted || (text[at] <> '(' && text[at] <> '$')) do
            if text[at] = '`' then quoted <- not quoted
            at <- at + 1
        at

    /// The name `text` writes, or none if it doesn't write one.
    let tryOfText (text: string) : Name option =
        let slash = text.IndexOf '/'
        let colon = if slash < 0 then -1 else text.IndexOf(':', slash + 1)
        if slash <= 0 || colon <= slash + 1 then None
        else
            let rest = text.Substring(colon + 1)
            let definition = rest.Substring(0, definitionEnd rest)
            let after = rest.Substring definition.Length
            // The arguments run to the last bracket: a type in them may have brackets of its own.
            let close = if after.StartsWith "(" then after.LastIndexOf ')' else 0
            let arguments = if close > 0 then after.Substring(1, close - 1) else ""
            let made = if close > 0 then after.Substring(close + 1) else after
            if definition = "" || close < 0 || (after.StartsWith "(" && arguments = "") then None
            elif made <> "" && not (made.StartsWith "$") then None
            else
                let parts = if made = "" then [] else made.Substring(1).Split('$') |> List.ofArray
                if parts |> List.contains "" then None
                else
                    Some
                        { Package = text.Substring(0, slash)
                          Module = text.Substring(slash + 1, colon - slash - 1)
                          Definition = definition
                          Arguments = arguments
                          Made = parts }

    /// The definition's part of `text`, where it writes a name, and `text` itself where it doesn't: a definition as its
    /// module writes it, whether the backend knows it by its one name or, as a module's own still are, by that alone.
    let definitionIn (text: string) : string =
        match tryOfText text with
        | Some name -> name.Definition
        | None -> text

    /// The name `text` writes. It fails for a text that doesn't write one: a name is read back only from where the
    /// compiler wrote it.
    let ofText (text: string) : Name =
        match tryOfText text with
        | Some name -> name
        | None -> invalidArg (nameof text) $"'{text}' is not a definition's name"
