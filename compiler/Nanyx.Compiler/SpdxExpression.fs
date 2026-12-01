namespace NyxCompiler

open System.Text.RegularExpressions

/// SPDX license expressions, which a manifest's `license` is: a license's id, as `MIT`, or several joined with `AND` and
/// `OR`, grouped with brackets, with `+` for "this version or a later one" and `WITH` an exception, as
/// `(MIT OR Apache-2.0) AND GPL-2.0-only WITH Classpath-exception-2.0`. Only the grammar is checked, not that each id
/// is on the SPDX license list, which changes, and which `LicenseRef-` ids, a package's own, are not on.
module SpdxExpression =
    let private licenseId = Regex(@"^(DocumentRef-[A-Za-z0-9.\-]+:)?[A-Za-z0-9.\-]+\+?$")

    let private exceptionId = Regex(@"^[A-Za-z0-9.\-]+$")

    let private operators = set [ "AND"; "OR"; "WITH" ]

    let private isLicense (token: string) = not (operators.Contains token) && licenseId.IsMatch token

    let private isException (token: string) = not (operators.Contains token) && exceptionId.IsMatch token

    /// Whether `text` is an SPDX license expression.
    let isValid (text: string) : bool =
        let tokens = Regex.Matches(text, @"\(|\)|[^\s()]+") |> Seq.map _.Value |> List.ofSeq
        // Each reads an expression from the start of `tokens`, giving the tokens after it, or None if there is none.
        // `OR` binds more loosely than `AND`, and `AND` than `WITH`.
        let rec either tokens = both tokens |> Option.bind (joined "OR" both)
        and both tokens = one tokens |> Option.bind (joined "AND" one)
        and joined operator next tokens =
            match tokens with
            | first :: rest when first = operator -> next rest |> Option.bind (joined operator next)
            | _ -> Some tokens
        and one tokens =
            match tokens with
            | "(" :: rest ->
                match either rest with
                | Some(")" :: rest) -> Some rest
                | _ -> None
            | license :: "WITH" :: except :: rest when isLicense license && isException except -> Some rest
            | license :: rest when isLicense license -> Some rest
            | _ -> None
        either tokens = Some []
