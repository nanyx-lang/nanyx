/// How each function the lowering to the core IR makes is lowered, and what names refer to in the expression being
/// lowered (see `CoreIrLower`).
module internal Transpiler.Wasm.CoreIrLowerScope

open NyxCompiler
open Transpiler.Wasm.CoreIr

/// How a function is lowered.
type internal Lowering =
    /// As its definition says.
    | AsDefined
    /// As a lifted lambda whose closure captures values of these types, and these captured locals generic in type
    /// variables of their own (see `Scope.CapturedLocals`).
    | LiftedCapturing of IrType list * Map<string, Ty * (IrType list * int) list>
    /// As the wrapper of a top-level function, which it calls at this type, with the members of the contexts it
    /// requires: those of these keys and types, which the closure captures, and those its value's type requires, which
    /// each call passes.
    | WrapperCalling of string * Ty * (ContextMemberKey * IrType) list
    /// As a function value of the second type that calls one of the first, which its closure holds, with the members
    /// the first requires: each passed to it, or captured after the value where it was made (see `CoreIrLowerMembers.coerce`).
    | Adapting of IrType * IrType
    /// As a function value of this type that calls the member of this key that it is passed, rather than one it holds:
    /// a context's member named as a value, which requires the context where it is called (see `CoreIrLower`).
    | MemberCalling of ContextMemberKey * IrType
    /// As the function that makes a value of the first type, a recursive one, a value of the second, which differs from
    /// it in the contexts its functions require (see `CoreIrLowerMembers.coerce`).
    | ValueAdapting of IrType * IrType
    /// As the function a box of a value of this type is a closure over (see `CoreIrLowerBoxes`).
    | BoxReading of IrType
    /// As the function that converts a list of values of the first type to one of the second, element by element (see
    /// `CoreIrLowerBoxes`).
    | ListConverting of IrType * IrType
    /// As the function that converts a value of the first recursive type to one of the second (see `CoreIrLowerBoxes`).
    | RecursiveConverting of IrType * IrType
    /// As the function a call of a definition past its cap on specialisations calls (see
    /// `CoreIrLowerModule.boxedInstead`): of the third type, it calls the definition's specialisation of this name, of
    /// the second type, with its type arguments' values boxed, converting its arguments and its result.
    | BoxedCalling of string * IrType * IrType
    /// As the function a stand-in for a context member of this type is a closure over (see
    /// `CoreIrLowerInstances.neverCalled`).
    | StandingIn of IrType
    /// As a function that writes values as text for `dbg` (see `CoreIrLowerDbg`).
    | Printing of CoreIrLowerDbg.Printer
    /// As the module's function that builds the description of the type of a number (see `CoreIrLowerTypeMatch`).
    | Describing
    /// As the `get` of the field of this name of this record type, in its description (see `CoreIrLowerTypeMatch`).
    | FieldGetting of Ty * string
    /// As the `get` of the case of this name of this union, in its description (see `CoreIrLowerTypeMatch`).
    | CaseGetting of Ty * string
    /// As the function that gives the elements of a value of this collection type boxed, in their canonical form (see
    /// `CoreIrLowerTypeMatch`).
    | Canonicalising of Ty
    /// As the function that gives a value of this collection type from its elements boxed in their canonical form.
    | Decanonicalising of Ty
    /// As the function a closure that boxes a value of this type in its canonical form is over, which the prelude is
    /// passed to box a map's keys and values in place (see `Maps.convertedStore`).
    | CanonicalisingValue of Ty
    /// As the function a closure that unboxes a value of this type from its canonical form is over.
    | DecanonicalisingValue of Ty
    /// As the function that makes a value of this record type from its fields' values, boxed, in its description.
    | MakingRecord of Ty
    /// As the `build` of the case of this name of this union, in its description.
    | CaseBuilding of Ty * string
    /// As the function a record description's `build`, of this type, is a closure over (see `CoreIrLowerTypeMatch`).
    | Building of IrType
    /// As the function that gives each field's value a record description's `build`, of this type, is given, or the
    /// first failure.
    | BuildingFields of IrType
    /// As the start function, from the module's top-level expressions.
    | AsStart

/// Lowers the closure of a local function generic in type variables of its own at some type arguments, given what they
/// bind, and passes it on.
type internal LocalClosure = Map<int, Ty> -> IrType list -> (Expr -> Expr) -> Expr

/// What names refer to in the expression being lowered.
type internal Scope =
    { Vars: Map<string, Var>
      /// In a debug build, the locals a `def` binds in scope that a probe can write, the one bound last first (see
      /// `CoreIrProbes`).
      Probed: Var list
      /// How many scrutinees enclose the expression: the next `match` holds its own from this number on.
      MatchDepth: int
      /// The names of the pattern-bound locals of the arms that enclose the expression, which a nested arm must not
      /// reuse.
      LivePayloads: Set<string>
      /// How many interpolated strings' holes enclose the expression (see `Interpolation.holeLocalName`).
      InterpolationDepth: int
      /// The context members in scope, by key (and by the other names they can be called by): each a variable holding
      /// the member's closure.
      Members: Map<ContextMemberKey, Var>
      /// In a lifted lambda, the captured locals that hold context members (`__ctx_<key>`), each with the keys and other
      /// names the member is in scope by once the local is bound.
      CapturedMembers: Map<string, ContextMemberKey list>
      /// How many loops enclose the expression, which names a `for` loop's locals and a `while` loop's labels.
      ForDepth: int
      /// The closures of each local function generic in type variables of its own, by the variable its name is bound
      /// to: its type, a closure for each type arguments it is used at (see `Block`), and how to make it at others where
      /// that can be done.
      LocalInstances: Map<int, Ty * (IrType list * Var) list * LocalClosure option>
      /// In a lifted lambda, the captured locals that hold a local function generic in type variables of its own: its
      /// type, and the field of the environment that holds its closure at each type arguments it is used at here.
      CapturedLocals: Map<string, Ty * (IrType list * int) list> }

/// The context member the name `name`, at the node `node`, calls or names, if one in `scope` is: the member of the
/// context without parameters the type checker found it to name (see `LowerInput.MemberContexts`), or else the one in
/// scope by the name, a `use` of a record's or a parameterised context's member's own name, or else the one member of a
/// context without parameters of that name.
let memberNamed (memberContexts: LowerReads.Table<Parser.Program.NodeId, string>) (scope: Scope) (node: Parser.Program.NodeId) (name: string) : (ContextMemberKey * Var) option =
    let inScope (key: ContextMemberKey) = scope.Members |> Map.tryFind key |> Option.map (fun var -> key, var)
    memberContexts.TryFind node
    |> Option.bind (fun context -> inScope (ContextMemberKey.plain context name))
    |> Option.orElseWith (fun () -> inScope (NamedMember name))
    |> Option.orElseWith (fun () ->
        match scope.Members |> Map.toList |> List.filter (fun (key, _) -> match key with PlainMember(_, memberName) -> memberName = name | _ -> false) with
        | [ one ] -> Some one
        | _ -> None)
