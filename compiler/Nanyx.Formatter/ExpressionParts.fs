/// What the printers of lambdas, branches and other constructs that hold expressions print those parts with.
module internal Nanyx.Formatter.ExpressionParts

open Parser.Program
open Nanyx.Formatter.Position

/// How a tuple pattern that is all of an arm's pattern is written.
type ArmTuples =
    /// `| a, b -> ...`: in a `match` and a `for`, which take several patterns and a tuple of them alike (see
    /// `PatternSpace.ofArm`).
    | Unbracketed
    /// `| (a, b) -> ...`: in a lambda, `{ | ... }`, which takes as many arguments as its arms have patterns, and in an
    /// `except`.
    | Bracketed

/// The expression printer's functions that the printers taken out of it call back into, as `TypePrinter` and
/// `CallPrinter` call back into `expr`.
type ExpressionParts =
    { /// An expression at a position, in parentheses if it needs them there.
      Expression: Position -> Expression -> Doc
      /// Whether an expression needs parentheses at a position.
      NeedsParentheses: Position -> Expression -> bool
      /// Whether an expression is a block of statements as written.
      IsWrittenBlock: Expression -> bool
      /// An indented block: its statements, or an expression that is not one.
      Block: Expression -> Doc
      /// Statements one per line, with blank lines kept if the first argument says so, and the comments between the
      /// offsets put back among them.
      StatementsInSequence: bool -> int -> int -> Statement list -> Doc
      /// A block written as statements separated by `;` on one line, as `a; b` with each `;` and the space after it a
      /// line break when its group is broken: the function building it. `None` for any other expression.
      SemicolonLine: Expression -> (unit -> Doc) option
      /// A tuple without its brackets, or in them where it needs them: when it is broken over lines, or an item or a
      /// comment in it would take in what is after it.
      UnbracketedTuple: Expression -> Doc
      /// Match arms one per line, with the comments between the offsets put back among them, a tuple pattern that is a
      /// whole arm's written with or without its brackets.
      ArmsInSequence: ArmTuples -> int -> int -> MatchArm list -> Doc
      Pattern: Pattern -> Doc
      TypeExpr: TypeExpr -> Doc }
