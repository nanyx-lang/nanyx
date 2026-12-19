; Highlighting for Nanyx. Later patterns win in most editors, so the general ones come first.

(identifier) @variable

((identifier) @type
  (#match? @type "^[A-Z]"))

; Comments

(comment) @comment

(block_comment) @comment

(doc_comment) @comment.doc

(shebang) @preproc

(directive) @preproc

; Literals

(number) @number

(boolean) @boolean

(ok) @constant.builtin

(string) @string

(raw_string) @string

(escape_sequence) @string.escape

(format_spec) @string.special

(interpolation
  "{" @punctuation.special
  "}" @punctuation.special) @embedded

(tag) @constant

(wildcard) @variable.special

(placeholder) @constant.builtin

(ellipsis) @constant.builtin

(field_index) @number

; Types

(type_identifier) @type

(type_name
  (identifier) @type)

(qualified_type
  name: (identifier) @type)

(type_member
  (identifier) @type)

(type_kind) @keyword

((type_name
  (identifier) @type.builtin)
  (#any-of? @type.builtin
    "int" "float" "string" "bool" "char" "unit" "list" "seq" "map" "set" "any" "undefined" "byte" "array"))

(record_field
  name: (_) @property)

(named_type_argument
  name: (_) @property)

(dimension_definition
  name: (_) @type)

(unit_definition
  name: (identifier) @constant)

; Definitions

(function_definition
  name: (identifier) @function)

(function_definition
  name: (qualified_name
    name: (_) @function))

(function_definition
  name: (qualified_name
    qualifier: (identifier) @type))

(signature
  name: (identifier) @function)

(signature
  name: (qualified_name
    name: (_) @function))

(mut_definition
  name: (_) @variable)

(parameters
  (identifier) @variable.parameter)

(parameters
  (typed_parameter
    .
    (identifier) @variable.parameter))

(parameters
  (named_argument
    name: (identifier) @variable.parameter))

(context_parameter
  (identifier) @variable.parameter)

; Calls

(call
  function: (identifier) @function)

(call
  function: (member_expression
    member: (identifier) @function))

((call
  function: (identifier) @constructor)
  (#match? @constructor "^[A-Z]"))

(pipe_expression
  function: (identifier) @function)

(pipe_expression
  function: (qualified_name
    name: (identifier) @function))

(pipe_section
  function: (identifier) @function)

(pipe_section
  function: (qualified_name
    name: (identifier) @function))

(bang_expression) @keyword

(member_expression
  member: (identifier) @property)

(member_section
  (identifier) @property)

(named_argument
  name: (_) @property)

(assignment
  name: (_) @property)

(map_entry
  "=>" @operator)

; Modules

(module_path
  (identifier) @title)

(attribute
  "@" @attribute
  name: (identifier) @attribute)

; Keywords

[
  "context"
  "def"
  "dimension"
  "export"
  "import"
  "module"
  "mut"
  "pattern"
  "private"
  "protected"
  "rec"
  "scoped"
  "type"
  "typeof"
  "unit"
  "use"
  "where"
  "as"
] @keyword

[
  "do"
  "else"
  "except"
  "for"
  "if"
  "in"
  "match"
  "then"
  "while"
  "with"
  "return"
  "try"
  "try!"
  "yield"
] @keyword

[
  "and"
  "or"
  "not"
  "is"
] @keyword.operator

; Operators and punctuation

[
  "!="
  "%"
  "&"
  "*"
  "**"
  "+"
  "++"
  "+="
  "-"
  "->"
  "/"
  "//"
  ":="
  "<"
  "<*>"
  "<+>"
  "<<"
  "<="
  "<>"
  "="
  "=<<"
  "=="
  "=>"
  ">"
  ">="
  ">>"
  ">>="
  "??"
  "^"
  "~"
  "|"
  "\\"
  ".."
  "..<"
  "..."
  "?"
] @operator

(operator_name) @operator

[
  "("
  ")"
  "["
  "]"
  "{"
  "}"
] @punctuation.bracket

[
  ","
  ":"
  ";"
  "."
] @punctuation.delimiter
