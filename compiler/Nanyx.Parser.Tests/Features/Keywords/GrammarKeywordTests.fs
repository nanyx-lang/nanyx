module ParserTests.Features.Keywords

open System.IO
open System.Text.Json
open System.Text.RegularExpressions
open Xunit
open Parser.Program

/// The VS Code extension's TextMate grammar, which highlights `.nyx` files.
let private grammarPath =
    Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "editors", "vscode", "syntaxes", "nanyx.tmLanguage.json"))

/// The words the grammar's `keywords` rules highlight: each rule's `match` is an alternation, `\b(a|b|c)\b`.
let private highlightedKeywords () =
    use grammar = JsonDocument.Parse(File.ReadAllText grammarPath)
    let patterns = grammar.RootElement.GetProperty("repository").GetProperty("keywords").GetProperty("patterns")
    [ for pattern in patterns.EnumerateArray() do
          let alternation = Regex.Match(pattern.GetProperty("match").GetString(), @"\(([a-z|]+)\)")
          if alternation.Success then
              yield! alternation.Groups[1].Value.Split('|') ]
    |> Set.ofList

[<Fact>]
let ``The extension's grammar highlights every reserved word`` () =
    let missing = Keywords.reserved - highlightedKeywords () |> Set.toList
    Assert.Equal<string list>([], missing)

[<Fact>]
let ``The extension's grammar highlights scoped, which is a keyword only before context`` () =
    Assert.Contains("scoped", highlightedKeywords ())

/// The keywords the grammar's `declarations` rules highlight in `line`: what each rule captures as a declaration
/// keyword.
let private declarationKeywordsIn (line: string) =
    use grammar = JsonDocument.Parse(File.ReadAllText grammarPath)
    let patterns = grammar.RootElement.GetProperty("repository").GetProperty("declarations").GetProperty("patterns")
    [ for pattern in patterns.EnumerateArray() do
          match pattern.TryGetProperty "match", pattern.TryGetProperty "captures" with
          | (true, regex), (true, captures) ->
              for m in Regex.Matches(line, regex.GetString()) do
                  for capture in captures.EnumerateObject() do
                      if capture.Value.GetProperty("name").GetString() = "keyword.declaration.nanyx" then
                          let group = m.Groups[int capture.Name]
                          if group.Success then yield group.Value
          | _ -> () ]

[<Theory>]
[<InlineData("dimension Length(float)", "dimension")>]
[<InlineData("@dimensionless dimension Ratio", "dimension")>]
[<InlineData("export dimension Speed = Length / Time", "dimension")>]
[<InlineData("unit km: Length = 1_000m", "unit")>]
[<InlineData("@baseUnit export unit s: Time = 1_000ms", "unit")>]
let ``The extension's grammar highlights dimension and unit where they declare one`` (line: string, keyword: string) =
    Assert.Contains(keyword, declarationKeywordsIn line)

[<Theory>]
[<InlineData("def run: unit -> int = { _ -> 1 }")>]
[<InlineData("def dimension = 3")>]
[<InlineData("def f = { (u: unit) -> u }")>]
let ``The extension's grammar leaves unit as a type and dimension as a name elsewhere`` (line: string) =
    let found = declarationKeywordsIn line
    Assert.DoesNotContain("unit", found)
    Assert.DoesNotContain("dimension", found)
