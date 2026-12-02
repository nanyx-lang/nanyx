/// The keys the backend knows context members by.
namespace Transpiler.Wasm

/// A type as an instance of a parameterised context is written with it: its name and its type arguments
/// (`ToString(int)`, `list(a)`). A structural type is keyed by a name no type can have, with its parts: `(,)` for a
/// tuple, `#x` for a tag, `|` for a union (see `Identifiers.typeKeyOf`).
type TypeKey = TypeKey of name: string * arguments: TypeKey list

/// The key a context member is known by in the backend, in scope and among the members a function takes.
type ContextMemberKey =
    /// A member known by its name alone: one a `use` of a record binds, or another name a member is in scope by, as a
    /// member of a context without parameters is by its own name where no other context in scope has a member of it.
    | NamedMember of string
    /// The member of a context without parameters, by the context's name, unqualified, and the member's (`write` of
    /// `Console`): two such contexts may each have a member of the same name (#3480).
    | PlainMember of context: string * memberName: string
    /// The member of an instance of a parameterised context (`toString` of `ToString(int)`).
    | InstanceMember of instance: TypeKey * memberName: string

/// The members of each context, by the context's name, in the order the context's layout stores them: what a function
/// value that requires the context takes (see `CoreIrLowerTypes.toIrTypeIn`).
type ContextLayouts =
    { /// Of each context without parameters: each member's key and declared type.
      Plain: Map<string, (ContextMemberKey * NyxCompiler.Ty) list>
      /// Of each parameterised context: its parameters, and each member's name and declared type in them.
      Parameterised: Map<string, NyxCompiler.TyVar list * (string * NyxCompiler.Ty) list>
      /// The names `nanyx/async`'s `Async` is known by: a function that requires it can wait.
      Waiting: Set<string> }

module ContextMemberKey =
    /// A name in a key's text, with each `_` written `-5F-`, so that `_` only ever separates the parts.
    let private part (name: string) = name.Replace("_", "-5F-")

    let rec private typeText (TypeKey(name, arguments)) =
        part name :: (arguments |> List.map typeText) |> String.concat "_"

    /// `key` as text, for the names of the parameters and locals that hold its member: the member's name, `<context>-<member>`
    /// for a plain context's member (`Console-write`), or `<context>_<type arguments>_<member>` for an instance's member
    /// (`ToString_int_toString`). Two keys never have the same text, since a `_` in a name is written `-5F-`
    /// (`To_Text_a_to_text` is `To-5F-Text_a_to-5F-text`), and no name has a `-`.
    let text (key: ContextMemberKey) =
        match key with
        | NamedMember name -> part name
        | PlainMember(context, memberName) -> $"{part context}-{part memberName}"
        | InstanceMember(instance, memberName) -> $"{typeText instance}_{part memberName}"

    /// The name of the member `key` is the key of, as a call names it.
    let memberName (key: ContextMemberKey) =
        match key with
        | NamedMember name
        | PlainMember(_, name)
        | InstanceMember(_, name) -> name

    /// Whether `available` is the member `required` is, at other type arguments maybe: the same member of the same
    /// context (a required `toString` of `ToString(a)` and an available one of `ToString(int)`).
    let sameMember (required: ContextMemberKey) (available: ContextMemberKey) =
        match required, available with
        | InstanceMember(TypeKey(context, _), memberName), InstanceMember(TypeKey(context', _), memberName') ->
            context = context' && memberName = memberName'
        | _ -> false
