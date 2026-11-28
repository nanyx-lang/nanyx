namespace Nanyx.Runtime.Debugging

open System
open System.Text
open Nanyx.Runtime
open Nanyx.Runtime.Recording

/// A call a recorded or replayed run made, as the debugger's Calls scope shows it: how many calls the program had made
/// with it, the member of a context the program called that made it, when there is one, the import, and the call as the
/// recording holds it.
type ShownCall =
    { Number: int
      Member: string option
      Import: string * string
      Call: Call }

/// The calls a recorded or replayed run made, as the debugger's Calls scope shows them (see `DebugServer`): one a line,
/// `file.read → path_open('data.txt') = 0`, which expands into its arguments, the bytes it read, its results and the
/// bytes it wrote. Bytes are written within the budget locals are, and one cut short expands into the whole.
module RecordedCalls =
    /// The most characters a value of a call is written in before it is cut short.
    let budget = 256

    /// `bytes` as text: in quotes if they are text, else in hexadecimal.
    let bytesText (bytes: byte array) =
        let text = Encoding.UTF8.GetString bytes
        if text |> Seq.forall (fun c -> not (Char.IsControl c) || c = '\n' || c = '\t' || c = '\r') && not (text.Contains '\uFFFD') then
            "'" + text.Replace("\n", "\\n").Replace("\t", "\\t").Replace("\r", "\\r") + "'"
        else Convert.ToHexString bytes

    /// `text` within the budget, ending in `…` when it is cut short.
    let cut (text: string) = if text.Length <= budget then text else text.Substring(0, budget) + "…"

    /// `text` as a value of the Variables view: whole, or cut short and expanding into the whole.
    let private leaf (text: string) : ValueTree =
        if text.Length <= budget then { Text = text; Parts = [] }
        else { Text = cut text; Parts = [ "whole", { Text = text; Parts = [] } ] }

    /// The member of a context the program called that made a call at `frames`, the stack, innermost first: the
    /// outermost frame in a file of the standard library or a package, which `isLibrary` says, which is the function the
    /// program's own code called. None when the program made the call itself.
    let memberOf (isLibrary: string -> bool) (frames: Frame list) : string option =
        frames |> List.rev |> List.tryFind (fun frame -> frame.Place |> Option.exists (fst >> isLibrary)) |> Option.map _.Name

    /// `shown` on a line: the member that made it, the import, what it read, or its arguments if it read nothing, and
    /// its results.
    let summary (shown: ShownCall) =
        let given =
            if shown.Call.Inputs.IsEmpty then shown.Call.Arguments |> List.map string
            else shown.Call.Inputs |> List.map bytesText
        let results =
            match shown.Call.Results with
            | [] -> ""
            | [ one ] -> $" = {one}"
            | many -> $""" = ({many |> List.map string |> String.concat ", "})"""
        let import = RecordedImports.shownName shown.Import
        let call = cut $"""{import}({given |> String.concat ", "}){results}"""
        match shown.Member with
        | Some name -> $"{name} → {call}"
        | None -> call

    /// What `shown` expands into: its arguments, each of the bytes it read, its results, and each of the bytes it wrote,
    /// with its address.
    let details (shown: ShownCall) : (string * ValueTree) list =
        let numbers (values: int64 list) = leaf (values |> List.map string |> String.concat ", ")
        [ yield "arguments", numbers shown.Call.Arguments
          for index, bytes in List.indexed shown.Call.Inputs do
              yield $"read [{index}]", leaf (bytesText bytes)
          yield "results", numbers shown.Call.Results
          for address, bytes in shown.Call.Outputs do
              yield $"wrote at {address}", leaf (bytesText bytes) ]
