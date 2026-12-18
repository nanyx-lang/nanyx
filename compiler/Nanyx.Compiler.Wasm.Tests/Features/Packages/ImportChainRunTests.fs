module TranspilerWasmTests.Features.Packages.ImportChains

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a module checked as a file of the package compiles where an import beneath another imports it`` () =
    // `catalogue` is checked first, as a file of its own, and again as `loans` imports it beneath `main`'s import.
    // The second check's `Book.toString` reached the backend without a type, NYX0301 (#3289).
    let catalogue =
        """
module catalogue

export type Book = (title: string)

export def Book.toString: Book -> string = { book -> "<{book.title}>" }
"""
    let loans =
        """
module loans

import catalogue

export type Loan = (book: Book, due: int)

export def loans: list(Loan) = [Loan(book = Book(title = "SPQR"), due = 3)]
"""
    let report =
        """
module report

import (
  catalogue
  loans
)

export def describe: Loan -> string = { loan -> "{loan.book}, {loan.due}" }
"""
    let main =
        """
module main

import (
  loans
  report
)

@entry
def main = {
  for loans | loan -> println(describe(loan))
}
"""
    let files =
        [ "catalogue.nyx", catalogue; "loans.nyx", loans; "report.nyx", report; "main.nyx", main ]
        |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n")
    let outcome, _ = nanyxOnPackage files [ "run"; "{package}" ]
    assertRan "<SPQR>, 3\n" outcome
