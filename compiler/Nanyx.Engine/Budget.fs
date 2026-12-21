namespace Nanyx.Engine

open System

/// Budgets: how much the compiler may work out in a named scenario, written down where a change to it is seen (see
/// Guards, in The compiler's architecture). A budget is counted, not timed: how many answers of each kind the engine
/// worked out (`Engine.Measure`). So it is exact, and a change that makes an edit reach further than it did fails a
/// test, on any machine, every time.
///
/// A budgets file is text. A scenario is a line in square brackets, and under it one line for each kind of answer it
/// may work out, the kind's name and how many. A kind it doesn't list may not be worked out at all. A line that
/// starts with `#`, and a blank one, say nothing.
///
///     [an edit to one function's body]
///     Parsed 1
///     Checked 1
module Budget =
    /// The scenarios `text`, a budgets file's, has, each with what it may work out.
    let read (text: string) : Map<string, Map<string, int>> =
        let lines = text.Replace("\r\n", "\n").Split('\n') |> Array.map _.Trim() |> Array.filter (fun line -> line <> "" && not (line.StartsWith "#"))
        ((Map.empty, None), lines)
        ||> Array.fold (fun (budgets, scenario) line ->
            if line.StartsWith "[" && line.EndsWith "]" then
                let name = line.Substring(1, line.Length - 2)
                if budgets |> Map.containsKey name then failwith $"The scenario '{name}' is written twice"
                budgets |> Map.add name Map.empty, Some name
            else
                match scenario, line.LastIndexOf ' ' with
                | None, _ -> failwith $"'{line}' is under no scenario"
                | Some name, space when space > 0 ->
                    match Int32.TryParse(line.Substring(space + 1)) with
                    | true, count -> budgets |> Map.add name (budgets[name] |> Map.add (line.Substring(0, space).Trim()) count), scenario
                    | false, _ -> failwith $"'{line}' doesn't end in a number"
                | Some _, _ -> failwith $"'{line}' is not a kind and a number")
        |> fst

    /// `scenario` with what it worked out, `work`, as a budgets file writes it.
    let write (scenario: string) (work: Map<string, int>) : string =
        let kinds = work |> Map.filter (fun _ count -> count <> 0) |> Map.toList |> List.map (fun (kind, count) -> $"{kind} {count}")
        String.Join("\n", $"[{scenario}]" :: kinds)

    /// What to say of `scenario` having worked out `work`, where `budgets` doesn't allow exactly that; none where it
    /// does. A kind worked out no times is the same as one not listed.
    let over (budgets: Map<string, Map<string, int>>) (scenario: string) (work: Map<string, int>) : string option =
        let counted (counts: Map<string, int>) = counts |> Map.filter (fun _ count -> count <> 0)
        match budgets |> Map.tryFind scenario with
        | None -> Some $"No budget is written for this scenario. If this is what it should work out, add:\n\n{write scenario work}\n"
        | Some allowed when counted allowed = counted work -> None
        | Some allowed ->
            let kinds = Seq.append allowed.Keys work.Keys |> Seq.distinct |> Seq.sort
            let differing =
                [ for kind in kinds do
                      let may = allowed |> Map.tryFind kind |> Option.defaultValue 0
                      let did = work |> Map.tryFind kind |> Option.defaultValue 0
                      if may <> did then yield $"  {kind}: {did} worked out, {may} allowed" ]
            Some(
                $"'{scenario}' did not work out what its budget allows:\n"
                + String.Join("\n", differing)
                + $"\n\nIf the change is meant, the budget becomes:\n\n{write scenario work}\n"
            )
