namespace NyxCompiler

/// How a measured value is written as text, as its derived `toString` writes it (see `StructuralInstances`) and as `dbg`'s
/// printers do (see the backend's `CoreIrLowerDbg`): which prelude function writes it, passed which of its dimension's
/// units, chosen from the units the writing module sees (see the docs' Units of measure page). Each writes the call its
/// own way, the checker as Nanyx and the backend as its IR, from the one plan, so the two write a value the same.
module MeasuredText =
    /// What a measured value's number is stored as, as the plan for writing it needs to know.
    type Stored =
        /// An `int`, or a sized integer that converts to one and loses nothing.
        | StoredInt
        /// A `float`, or a `Float32`, which converts to one.
        | StoredFloat
        /// Any other storage, as a type variable's: written through the storage's own text.
        | StoredOther

    /// How a measured value is written.
    type Plan =
        /// `__measuredIntToString` of its number of default storage units, an `int`, with the units it may be written
        /// in, largest last, their scales, the default display unit for zero, the units to write a decimal of where the
        /// default storage unit is made up, with their scales, and what is written around a number of default storage
        /// units.
        | IntUnits of
            names: string list *
            scales: bigint list *
            display: string *
            decimalNames: string list *
            decimalScales: bigint list *
            before: string *
            after: string
        /// `__measuredFloatToString` of its number of default storage units, a `float`, with the units it may be written
        /// in, their scales, the default display unit for zero, and what is written around a number of default storage
        /// units.
        | FloatUnits of names: string list * scales: float list * display: string * before: string * after: string
        /// `__measuredRatioToString` of its number of its parts' default storage units, an `int`, with the name of its
        /// parts' default display units, how many of the one the other is, as a numerator and a denominator, and what
        /// is written around a number of default storage units.
        | RatioUnits of name: string * numerator: bigint * denominator: bigint * before: string * after: string
        /// Its number of default storage units, as its storage writes it, between `before` and `after`.
        | Framed of before: string * after: string

    /// The prelude functions a plan calls (see `Plan`).
    let intFunction = InterpolationHoles.measuredIntFunction

    let floatFunction = InterpolationHoles.measuredFloatFunction

    let ratioFunction = InterpolationHoles.measuredRatioFunction

    /// The prelude's conversion of a sized integer's value to an `int`, for one that loses nothing, narrower than 64 bits.
    let toIntFunction (integer: SizedInteger) = $"{SizedInteger.name integer}.toInt"

    /// The prelude's conversion of a `Float32` to a `float`.
    let f32ToFloatFunction = $"{Float32.name}.toFloat"

    /// What `dbg`'s printers call to write a measured value, which a program that has measured values keeps however
    /// it is compiled, as it can't know which values a debugger will show (see `holdMeasured`).
    let printerFunctions =
        [ intFunction; floatFunction; ratioFunction; f32ToFloatFunction ]
        @ (SizedInteger.all |> List.filter (fun integer -> SizedInteger.bits integer < 64) |> List.map toIntFunction)

    /// The `toString` attached to each dimension that has one, among the definitions of `types`, by name, each with the
    /// dimension: `GBP.toString`, or `m.GBP.toString` as an import's alias qualifies it, of type `GBP -> string` and
    /// requiring no context. It is the dimension's `ToString`, in place of writing a value in its units, and `dbg`'s
    /// printers write a value of it with it too, so a program with measured values keeps it however it is compiled, as it
    /// does `printerFunctions` (#3788).
    let attachedPrinters (types: Map<string, Ty>) : (NominalId * string) list =
        types
        |> Map.toList
        |> List.choose (fun (name, ty) ->
            match ty with
            | TyFunc(TyMeasure([ id, 1 ], _), TyPrimitive "string", []) when name = $"{id.Name}.{InterpolationHoles.memberName}" || name.EndsWith $".{id.Name}.{InterpolationHoles.memberName}" ->
                Some (id, name)
            | _ -> None)

    /// Whether one of `types`, with the type variables `subst` solves read as what they were solved to, holds a
    /// measured value, as a part or a part of a part: whether a program whose values are of `types` keeps
    /// `printerFunctions`. One that doesn't keeps none, so its code is as it would be without them, and a printer of a
    /// measured value its library code holds writes it as its dimension around its number (see `CoreIrLowerDbg`). A
    /// function's type is not looked into, as a function is printed by its type alone, and a call's result is a value
    /// of its own; nor are the contexts a function requires, which every program's `main` names. Each type is looked at
    /// once, however many hold it.
    let holdMeasured (subst: Map<int, Ty>) (types: Ty seq) : bool =
        let seen = System.Collections.Generic.HashSet<Ty>(HashIdentity.Reference)
        let rec holds (ty: Ty) =
            seen.Add ty
            && (match ty with
                | TyMeasure _ -> true
                | TyVar v -> subst |> Map.tryFind v.Id |> Option.exists (fun solved -> solved <> ty && holds solved)
                | TyFunc _
                | TyContexts _ -> false
                | _ -> Ty.children ty |> List.exists holds)
        types |> Seq.exists holds

    /// The units among `units` of `dimension`, the largest first.
    let largestFirst (units: UnitInfo seq) (dimension: Dimension) : UnitInfo list =
        units
        |> Seq.filter (fun info -> info.Dimension = dimension)
        |> Seq.toList
        |> List.sortWith (fun a b -> compare (b.Scale.Numerator * a.Scale.Denominator) (a.Scale.Numerator * b.Scale.Denominator))

    /// The units a measured value of `dimension` is written in, of the units `seen` gives for each dimension: the
    /// dimension's own, or a derived dimension's parts' default display and default storage units.
    let unitsFor (seen: Dimension -> UnitInfo list) (dimension: Dimension) : UnitInfo list =
        if Dimension.isDerived dimension then
            dimension
            |> List.collect (fun (id, _) -> seen (Dimension.ofBase id))
            |> List.filter (fun info -> UnitInfo.isStorage info || info.IsDisplay)
        else seen dimension

    /// The unit of a part of a derived dimension, `id`, among `units`, that `pick` picks.
    let private partUnit (units: UnitInfo list) (pick: UnitInfo -> bool) (id: NominalId) =
        units |> List.tryFind (fun info -> pick info && info.Dimension = Dimension.ofBase id)

    /// What a measured value of `dimension` is written between when it is written as its number of default storage
    /// units: nothing before and the unit after, `500ms`, or, if the module sees no default storage unit, its
    /// dimension around it, `Time(500)`. A derived dimension's default storage units are its parts', `1500mm*mm`.
    let frame (dimension: Dimension) (units: UnitInfo list) : string * string =
        let storageOf = partUnit units UnitInfo.isStorage
        match units |> List.tryFind (fun info -> UnitInfo.isStorage info && info.Dimension = dimension) with
        | _ when Dimension.isDerived dimension && dimension |> List.forall (fst >> storageOf >> Option.isSome) ->
            "", Dimension.writtenWith (fun id -> (storageOf id).Value.Name) "*" "/" dimension
        | Some storageUnit when not (Dimension.isDerived dimension) -> "", storageUnit.Name
        | _ -> $"{Dimension.applied dimension}(", ")"

    /// The name a derived dimension's value is written in, its parts' default display units multiplied and divided,
    /// `m/s`, and how many of its parts' default storage units that is, if the module sees a display unit of each part.
    let derivedDisplay (dimension: Dimension) (units: UnitInfo list) : (string * Rational) option =
        let displayOf = partUnit units _.IsDisplay
        match dimension |> List.choose (fun (id, power) -> displayOf id |> Option.map (fun info -> info.Scale, power)) with
        | displayed when displayed.Length = dimension.Length ->
            let name = Dimension.writtenWith (fun id -> (displayOf id).Value.Name) "*" "/" dimension
            Some (name, displayed |> List.fold (fun scale (part, power) -> Rational.multiply scale (Rational.power part power)) Rational.one)
        | _ -> None

    /// How a measured value of `dimension`, its number stored as `stored`, is written by a module that sees `units`:
    /// its number of default storage units, in the largest of the units it is a whole number of for an integer, and in
    /// the largest its magnitude is at least 1 of for a float. Zero is written in the dimension's default display unit,
    /// `0s`. Where the default storage unit is made up, as no declared unit is one, an integer no unit fits is written as
    /// an exact decimal of the smallest unit it is one of, `2.6mm`. An integer no unit fits and a value of any other
    /// storage are written in the default storage unit, or as its dimension around the number, `Time(500)`, if the
    /// module sees no default storage unit. A value of a derived dimension is written in its parts' default display
    /// units, multiplied and divided, `10.4m/s`, and never in its own units: an integer that is no whole number of them
    /// in its parts' default storage units, `1500mm*mm`, and any value in its parts' default storage units if the module
    /// sees no default display unit of a part.
    let plan (dimension: Dimension) (stored: Stored) (units: UnitInfo list) : Plan =
        let before, after = frame dimension units
        if Dimension.isDerived dimension then
            match derivedDisplay dimension units, stored with
            | Some (name, scale), StoredInt -> RatioUnits(name, scale.Numerator, scale.Denominator, before, after)
            | Some (name, scale), StoredFloat -> FloatUnits([ name ], [ Rational.toFloat scale ], name, before, after)
            | _ -> Framed(before, after)
        else
            let display = units |> List.tryFind (fun info -> info.IsDisplay && info.Dimension = dimension) |> Option.map _.Name |> Option.defaultValue ""
            let units = units |> List.filter (fun info -> info.Dimension = dimension)
            match stored with
            | StoredInt ->
                let whole = units |> List.filter (fun info -> Rational.isWhole info.Scale)
                // Where the default storage unit is made up, a value no unit fits is written as a decimal of one.
                let decimals =
                    if units |> List.exists UnitInfo.isStorage then []
                    else whole |> List.sortBy (fun info -> info.Scale.Numerator)
                IntUnits(
                    whole |> List.map _.Name,
                    whole |> List.map _.Scale.Numerator,
                    display,
                    decimals |> List.map _.Name,
                    decimals |> List.map _.Scale.Numerator,
                    before,
                    after
                )
            | StoredFloat -> FloatUnits(units |> List.map _.Name, units |> List.map (_.Scale >> Rational.toFloat), display, before, after)
            | StoredOther -> Framed(before, after)
