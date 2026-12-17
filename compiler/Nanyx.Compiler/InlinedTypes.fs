namespace NyxCompiler

/// The types of a module's nodes as the compiles of the modules that inline its definitions read them (see
/// `Compiler.compileChecked`): each resolved by the module's own substitution, once, however many modules import it and
/// however many builds compile them. A build after an edit compiles again each file the edit reached, and each of those
/// inlines the definitions of every module it imports, most of which the edit didn't reach.
module internal InlinedTypes =
    /// What each type a module's check gave a node resolves to, by the type itself, for as long as the check is kept.
    let private resolved =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>>()

    /// `ty`, a type the check `from` gave one of its nodes, resolved by its substitution.
    let resolve (from: CheckedModule) (ty: Ty) : Ty =
        let ofModule = resolved.GetValue(from, fun _ -> System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>(HashIdentity.Reference))
        match ofModule.TryGetValue ty with
        | true, known -> known
        | false, _ ->
            let known = Unifier.apply from.Subst ty
            ofModule.[ty] <- known
            known
