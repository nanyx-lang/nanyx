/// The keys the backend knows context members by.
namespace Transpiler.Wasm

/// A type as an instance of a parameterised context is written with it: its name and its type arguments
/// (`ToString(int)`, `list(a)`). A structural type is keyed by a name no type can have, with its parts: `(,)` for a
/// tuple, `#x` for a tag, `|` for a union (see `Identifiers.typeKeyOf`).
type TypeKey = TypeKey of name: string * arguments: TypeKey list

/// The key a context member is known by in the backend, in scope and among the members a function takes.
type ContextMemberKey =
    /// A member known by its name alone: one a `use` of a record binds, or another name a member is in scope by, such
    /// as a parameterised context's member by its own name.
    | NamedMember of string
    /// The member of a context without parameters, by the context's own name and the member's (`write` of
    /// `Console`): two such contexts may have members of the same name (#3480).
    | PlainMember of context: string * memberName: string
    /// The member of an instance of a parameterised context (`toString` of `ToString(int)`).
    | InstanceMember of instance: TypeKey * memberName: string
    /// The version of a context's member generic in a context variable of its own (`try` of `Proc`, `[c] ... ([c] a ->
    /// ...) -> ...`) where that variable holds `Async`: one that can wait, for a call whose functions do. A context
    /// without parameters lays out both (see `CoreIrLowerTypes.waitingMemberType`), and each call picks one (#3506). It
    /// is keyed by the context, as the member is (see `PlainMember`).
    | WaitingMember of context: string * memberName: string

/// The members of each context, by the context's name, in the order the context's layout stores them: what a function
/// value that requires the context takes (see `CoreIrLowerTypes.toIrTypeIn`).
type ContextLayouts =
    { /// Of each context without parameters: each member's key and declared type.
      Plain: Map<string, (ContextMemberKey * NyxCompiler.Ty) list>
      /// Of each parameterised context: its parameters, and each member's name and declared type in them.
      Parameterised: Map<string, NyxCompiler.TyVar list * (string * NyxCompiler.Ty) list>
      /// The names `nanyx/async`'s `Async` is known by: a function that requires it can wait. In a module with a
      /// context that has a capturing member, the prelude's `Resuming` is among them (see `ResumesSyntax.resuming`).
      Waiting: Set<string>
      /// The contexts with a member that captures its continuation and may resume it (see `Resumes`), by name: a
      /// function that requires one can stop at a call of the member, as one that waits can.
      Capturing: Set<string> }

module ContextLayouts =
    /// Whether a function that requires `context` can stop: it is `Async`, or a context with a capturing member.
    let canStop (layouts: ContextLayouts) (context: NyxCompiler.Ty) : bool =
        match context with
        | NyxCompiler.TyApply(name, [])
        | NyxCompiler.TyAlias(name, [], _) -> layouts.Waiting.Contains name || layouts.Capturing.Contains name
        | NyxCompiler.TyApply(name, _) -> layouts.Capturing.Contains name
        | _ -> false

module ContextMemberKey =
    /// A name in a key's text, with each `_` written `-5F-`, so that `_` only ever separates the parts.
    let private part (name: string) = name.Replace("_", "-5F-")

    let rec private typeText (TypeKey(name, arguments)) =
        part name :: (arguments |> List.map typeText) |> String.concat "_"

    /// `key` as text, for the names of the parameters and locals that hold its member: the member's name,
    /// `<context>_<member>` for a context without parameters' (`Console_write`) and `<context>_<member>_waits` for its
    /// version that waits (`Proc_try_waits`), or `<context>_<type arguments>_<member>` for an instance's member
    /// (`ToString_int_toString`). Two keys never have the same text, since a `_` in a name is written `-5F-`
    /// (`To_Text_a_to_text` is `To-5F-Text_a_to-5F-text`), an instance has at least one type argument, and no context is
    /// both one without parameters and a parameterised one.
    let text (key: ContextMemberKey) =
        match key with
        | NamedMember name -> part name
        | PlainMember(context, memberName) -> $"{part context}_{part memberName}"
        | InstanceMember(instance, memberName) -> $"{typeText instance}_{part memberName}"
        | WaitingMember(context, memberName) -> $"{part context}_{part memberName}_waits"

    /// Whether `available` is the member `required` is, at other type arguments maybe: the same member of the same
    /// context (a required `toString` of `ToString(a)` and an available one of `ToString(int)`).
    let sameMember (required: ContextMemberKey) (available: ContextMemberKey) =
        match required, available with
        | InstanceMember(TypeKey(context, _), memberName), InstanceMember(TypeKey(context', _), memberName') ->
            context = context' && memberName = memberName'
        | _ -> false

    /// The member among `wanted`, those a function type requires, that a function value requiring `given` is called with
    /// for its member `key`, where it is adapted to that type: `key` itself, or else the same member of the one other
    /// instance of its context that `wanted` requires and `given` doesn't, as a block that requires
    /// `Emit(Html(#x | #y))` is given the `emit` of `Emit(Html(Msg))` by the builder that calls it. None for a member
    /// `wanted` has nothing for, which the adapter captures where it is made.
    let passedFor (given: (ContextMemberKey * 'T) list) (wanted: (ContextMemberKey * 'T) list) (key: ContextMemberKey) =
        if wanted |> List.exists (fst >> (=) key) then Some key
        else
            match wanted |> List.filter (fun (other, _) -> sameMember key other && not (given |> List.exists (fst >> (=) other))) with
            | [ other, _ ] -> Some other
            | _ -> None

    /// The member `memberName` of `context`, a context without parameters, by the name it declares itself under:
    /// `Console` for `c.Console`, the context an aliased import names.
    let plain (context: string) (memberName: string) =
        PlainMember(context.Substring(context.LastIndexOf '.' + 1), memberName)

    /// The member's own name.
    let memberName (key: ContextMemberKey) =
        match key with
        | NamedMember name
        | PlainMember(_, name)
        | WaitingMember(_, name)
        | InstanceMember(_, name) -> name

    /// Whether one of `keys` is a member by the name `memberName` that is not a parameterised context's: one a `use` of a
    /// record binds, or a context without parameters'. A parameterised context's member is in scope by its own name
    /// too only where none is.
    let hasPlainNamed (memberName: string) (keys: seq<ContextMemberKey>) =
        keys |> Seq.exists (function NamedMember name | PlainMember(_, name) | WaitingMember(_, name) -> name = memberName | InstanceMember _ -> false)

    /// The member a `use` of a record binds by the name of `required`, a context without parameters' member, if
    /// `available`, those in scope, have it: it serves for the context, whose members are found by their names.
    let recordNamed (available: seq<ContextMemberKey>) (required: ContextMemberKey) : ContextMemberKey option =
        match required with
        | PlainMember(_, memberName) when Seq.contains (NamedMember memberName) available -> Some (NamedMember memberName)
        | _ -> None

    /// The one member of another context without parameters among `available` with the name of `required`, a context
    /// without parameters' member or its version that waits: it serves for it, as a context's members serve for any
    /// context with the same ones.
    let otherPlain (available: seq<ContextMemberKey>) (required: ContextMemberKey) : ContextMemberKey option =
        let only (matches: ContextMemberKey -> bool) =
            match available |> Seq.filter matches |> List.ofSeq with
            | [ one ] -> Some one
            | _ -> None
        match required with
        | PlainMember(_, memberName) -> only (function PlainMember(_, name) -> name = memberName | _ -> false)
        | WaitingMember(_, memberName) -> only (function WaitingMember(_, name) -> name = memberName | _ -> false)
        | _ -> None

    /// The version that waits of `key`, a context without parameters' member (see `WaitingMember`).
    let waiting (key: ContextMemberKey) =
        match key with
        | PlainMember(context, memberName) -> Some (WaitingMember(context, memberName))
        | _ -> None
