/// Names as the code the compiler writes out shows them: a hover's signature, the info view's headings, or a def a
/// refactoring writes.
module Parser.Program.CodeNames

/// `name`, the name of something declared, as code that names it after `def`, or in an expression, writes it: as
/// `Names.written` writes it, so an operator or a sentence is in backticks, as in `` `a turn with no room` `` or
/// `` Point.`+` ``, and a reserved word (see `Keywords.reserved`) in backticks too when it is the whole name, as in
/// `` def `with` ``, since alone it would read as the keyword. After a dot, or as a member a context lists, a reserved
/// word is a name as it is, as a workflow builder's `try` is, and `Names.written` writes the member so.
let written (name: string) =
    if Keywords.reserved.Contains name then $"`{name}`" else Names.written name
