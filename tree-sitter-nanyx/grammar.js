/**
 * @file A Tree-sitter grammar for Nanyx, for editors' highlighting, outlines and indentation.
 *
 * The compiler's own parser (compiler/Nanyx.Parser) is the definition of the language: this grammar reads what it
 * reads, more loosely, since an editor wants a tree for code that is still being written. Patterns are read as
 * expressions, and the block structure that indentation gives comes from the external scanner (src/scanner.c), which
 * follows the compiler's layout pass.
 */

/// <reference types="tree-sitter-cli/dsl" />
// @ts-check

const PREC = {
  assign: 1,
  pipe: 2,
  or: 3,
  and: 4,
  is: 5,
  bind: 6,
  equality: 7,
  compare: 8,
  coalesce: 9,
  compose: 10,
  concat: 11,
  add: 12,
  multiply: 13,
  power: 14,
  with: 15,
  prefix: 16,
  postfix: 17,
};

const BINARY = [
  ['**', PREC.power, 'right'],
  ['*', PREC.multiply, 'left'],
  ['/', PREC.multiply, 'left'],
  ['//', PREC.multiply, 'left'],
  ['%', PREC.multiply, 'left'],
  ['^', PREC.multiply, 'left'],
  ['<*>', PREC.multiply, 'left'],
  ['+', PREC.add, 'left'],
  ['-', PREC.add, 'left'],
  ['<+>', PREC.add, 'left'],
  ['++', PREC.concat, 'right'],
  ['<>', PREC.concat, 'right'],
  ['>>', PREC.compose, 'left'],
  ['<<', PREC.compose, 'right'],
  ['??', PREC.coalesce, 'right'],
  ['<', PREC.compare, 'left'],
  ['>', PREC.compare, 'left'],
  ['<=', PREC.compare, 'left'],
  ['>=', PREC.compare, 'left'],
  ['~', PREC.compare, 'left'],
  ['==', PREC.equality, 'left'],
  ['!=', PREC.equality, 'left'],
  ['>>=', PREC.bind, 'left'],
  ['=<<', PREC.bind, 'right'],
  ['and', PREC.and, 'left'],
  ['or', PREC.or, 'left'],
  ['+=', PREC.assign, 'right'],
  ['&', PREC.is, 'left'],
  [':=', PREC.assign, 'right'],
];

/**
 * Items separated by commas or written one per line, with a trailing comma allowed.
 * @param {RuleOrLiteral} rule
 * @param {RuleOrLiteral} separator
 */
const sep = (rule, separator) => optional(seq(rule, repeat(seq(separator, rule)), optional(',')));

/** @param {RuleOrLiteral} rule */
const commaSep1 = (rule) => seq(rule, repeat(seq(',', rule)));

module.exports = grammar({
  name: 'nanyx',

  externals: ($) => [
    $._indent,
    $._newline,
    $._dedent,
    $._open_bracket,
    $._open_brace,
    $._close,
    $.comment,
    $.doc_comment,
    $.block_comment,
    $._string_content,
    $._triple_string_content,
    $._error_sentinel,
  ],

  extras: ($) => [/\s/, $.comment, $.doc_comment, $.block_comment],

  word: ($) => $.identifier,

  conflicts: ($) => [
    [$._type, $.function_type, $.tuple_type],
    [$.bare_tuple, $._body],
    [$.function_type, $.tuple_type],
    [$._keyword_name, $.workflow_expression],
    [$._expression, $._name],
    [$._type, $.function_type],
  ],

  supertypes: ($) => [$._expression, $._type],

  rules: {
    source_file: ($) => seq(optional($.shebang), optional($._items)),

    shebang: (_) => token(seq('#!', /[^\n]*/)),

    _items: ($) => seq($._item, repeat(seq(choice($._newline, ';'), $._item)), optional(choice($._newline, ';'))),

    _item: ($) =>
      choice(
        $.directive,
        $.attribute,
        $.module_declaration,
        $.import_declaration,
        $.export_declaration,
        $.function_definition,
        $.type_definition,
        $.context_definition,
        $.dimension_definition,
        $.unit_definition,
        $.pattern_definition,
        $.mut_definition,
        $.assignment,
        $.signature,
        $._expression,
      ),

    // ::name arguments, a line the compiler reads before the code
    directive: (_) => token(seq('::', /[^\n]*/)),

    attribute: ($) =>
      prec.right(
        seq(
          '@',
          field('name', alias(token.immediate(/[A-Za-z_][A-Za-z0-9_]*/), $.identifier)),
          optional(field('arguments', $._call_arguments)),
          optional($._item),
        ),
      ),

    // ---------------------------------------------------------------------------------------------------- modules

    module_declaration: ($) =>
      prec.right(seq('module', field('name', $.module_path), optional(seq('=', $._indent, $._items, $._dedent)))),

    module_path: ($) =>
      prec.right(seq($._name, repeat(seq(choice(token.immediate('.'), token.immediate('/')), $._name)))),

    import_declaration: ($) =>
      prec.right(seq('import', choice(seq(field('path', $._import_source), optional($._import_names)), $.import_list))),

    _import_source: ($) => choice($.module_path, $.string),

    _import_names: ($) =>
      choice(
        seq('as', choice(field('alias', $.identifier), $.import_list), optional(seq('&', $.import_list))),
        $.import_list,
      ),

    import_list: ($) =>
      seq(
        choice('(', token.immediate('(')),
        $._open_bracket,
        sep(choice($.import_item, $.attribute), choice(',', $._newline)),
        $._close,
        ')',
      ),

    import_item: ($) => prec.right(seq(choice($._import_source, $.operator_name), optional($._import_names))),

    export_declaration: ($) =>
      prec.right(
        seq(
          'export',
          choice(
            $.function_definition,
            $.type_definition,
            $.context_definition,
            $.dimension_definition,
            $.unit_definition,
            $.pattern_definition,
            $.module_declaration,
            seq(field('path', $.module_path), optional($._import_names)),
          ),
        ),
      ),

    // ---------------------------------------------------------------------------------------------------- definitions

    function_definition: ($) =>
      prec.right(
        seq(
          optional($.visibility),
          'def',
          optional(choice('rec', 'mut')),
          choice(field('name', $._definition_name), field('pattern', $._definition_pattern)),
          optional(seq(':', field('type', choice($._type, $.tuple_type)))),
          optional(seq('=', field('value', choice($._body, $.bare_tuple)))),
          optional($.where_clause),
        ),
      ),

    // 10, 20: a tuple without its brackets, as a def's value
    bare_tuple: ($) => prec.right(seq($._expression, repeat1(seq(',', $._expression)))),

    visibility: (_) => choice('private', 'protected'),

    _definition_name: ($) => choice($._name, $.qualified_name),

    qualified_name: ($) =>
      prec.left(
        1,
        seq(field('qualifier', choice($._name, $.qualified_name)), token.immediate('.'), field('name', $._name)),
      ),

    _definition_pattern: ($) =>
      choice(
        $.tag_pattern,
        $.constructor_pattern,
        $.tuple,
        $.list,
        $.wildcard,
        prec(1, seq(choice($._name, $.tuple), repeat1(seq(',', choice($._name, $.tuple))))),
      ),

    constructor_pattern: ($) => seq($._definition_name, $._call_arguments),

    tag_pattern: ($) => prec.right(seq($.tag, optional($._call_arguments))),

    where_clause: ($) => prec.right(seq('where', commaSep1($._expression))),

    type_definition: ($) =>
      prec.right(
        seq(
          optional('scoped'),
          'type',
          field('name', $._type_head),
          optional(seq('=', field('value', $._type_body))),
          optional($.where_clause),
        ),
      ),

    context_definition: ($) =>
      prec.right(
        seq(
          optional('scoped'),
          'context',
          field('name', $._type_head),
          optional(seq('=', field('value', $._type_body))),
          optional($.where_clause),
        ),
      ),

    _type_head: ($) =>
      prec.right(
        2,
        seq(
          optional($.context_list),
          choice(alias($.identifier, $.type_identifier), alias($.qualified_name, $.qualified_type)),
          optional($.type_parameters),
        ),
      ),

    type_parameters: ($) =>
      seq(token.immediate('('), $._open_bracket, sep($._type, choice(',', $._newline)), $._close, ')'),

    _type_body: ($) => choice($._type, $.union_block),

    union_block: ($) => seq($._indent, '|', $._union_member, repeat(seq($._newline, '|', $._union_member)), $._dedent),

    _union_member: ($) => choice($._type_term, $.union_type),

    dimension_definition: ($) =>
      prec.right(
        seq(
          'dimension',
          field('name', alias($.identifier, $.type_identifier)),
          optional(seq(token.immediate('('), $._open_bracket, $._type, $._close, ')')),
          optional(seq('=', $._expression)),
        ),
      ),

    unit_definition: ($) =>
      prec.right(
        seq(
          'unit',
          field('name', $.identifier),
          optional(seq(':', field('type', $._type))),
          optional(seq('=', field('value', $._expression))),
        ),
      ),

    // pattern int -> #Even | #Odd = { n -> ... }: a custom pattern
    pattern_definition: ($) =>
      prec.right(seq('pattern', field('type', $._type), optional(seq('=', field('value', $._body))))),

    use_expression: ($) =>
      prec.right(seq('use', commaSep1($._expression), optional(seq('in', field('body', $._body))))),

    // mut count = 0: a cell
    mut_definition: ($) =>
      prec.right(
        1,
        seq(
          choice('mut', 'rec'),
          field('name', $._name),
          optional(seq(':', field('type', $._type))),
          '=',
          field('value', $._body),
        ),
      ),

    // list.map: [c] list(a), ([c] a -> b) -> list(b): a signature, as the docs write one
    signature: ($) => prec.dynamic(-1, seq(field('name', $._definition_name), ':', field('type', $._type))),

    // name = value: a manifest's setting
    assignment: ($) => prec.right(1, seq(field('name', $._name), '=', field('value', $._body))),

    // ---------------------------------------------------------------------------------------------------- types

    _type: ($) => choice($.function_type, $.union_type, $.contexted_type, $._type_term),

    function_type: ($) =>
      prec.right(
        seq(
          optional(field('contexts', $.context_list)),
          field('parameters', commaSep1(choice($._type_term, $.union_type))),
          '->',
          field('result', $._type),
        ),
      ),

    tuple_type: ($) => prec.right(seq($._type_term, repeat1(seq(',', $._type_term)))),

    contexted_type: ($) => prec.left(seq($.context_list, optional($._type_term))),

    context_list: ($) => seq('[', $._open_bracket, sep($._type, ','), $._close, ']'),

    union_type: ($) =>
      prec.left(
        choice(
          seq($._type_term, repeat1(seq(choice('|', '&'), $._type_term))),
          seq('|', $._type_term, repeat(seq('|', $._type_term))),
        ),
      ),

    _type_term: ($) =>
      choice(
        $.type_name,
        $.generic_type,
        $.type_member,
        $.tag_type,
        $.ok,
        $.record_type,
        $.modified_type,
        $.typeof_type,
        $.dimension_type,
        $.string,
        $.number,
        $.type_kind,
        alias('...', $.ellipsis),
      ),

    type_name: ($) => choice($._name, alias($.qualified_name, $.qualified_type)),

    generic_type: ($) =>
      prec(
        1,
        seq(
          field('name', $.type_name),
          token.immediate('('),
          $._open_bracket,
          sep(choice($._type, $.record_field, $.named_type_argument), choice(',', $._newline)),
          $._close,
          ')',
        ),
      ),

    // Iterable(c).elem: a context's type member
    type_member: ($) => prec(1, seq(choice($.generic_type, $.type_member), token.immediate('.'), $._name)),

    named_type_argument: ($) => seq(field('name', $._name), '=', field('value', $._type)),

    tag_type: ($) =>
      prec.right(
        seq(
          $.tag,
          optional(
            seq(
              token.immediate('('),
              $._open_bracket,
              sep(choice($._type, $.record_field), choice(',', $._newline)),
              $._close,
              ')',
            ),
          ),
        ),
      ),

    record_type: ($) =>
      seq(
        '(',
        $._open_bracket,
        sep(choice($.record_field, $._type, $.attribute, $.spread_type), choice(',', $._newline)),
        $._close,
        ')',
      ),

    type_kind: ($) => prec.right(seq('type', optional($._name))),

    spread_type: ($) => seq('...', $._name),

    record_field: ($) =>
      prec.right(
        seq(
          field('name', choice($._name, $.operator_name, $._keyword_name)),
          optional(token.immediate('?')),
          ':',
          field('type', $._type),
          optional(seq('=', field('default', $._expression))),
        ),
      ),

    modified_type: ($) => prec.right(seq(choice('protected', 'private', 'mut'), $._type_term)),

    // Length / Time: a dimension made of others
    dimension_type: ($) => prec.left(seq($._type_term, choice('/', '*'), $._type_term)),

    typeof_type: ($) => prec.right(seq('typeof', $._expression)),

    // ---------------------------------------------------------------------------------------------------- bodies

    // What follows an opener: an expression on the same line, or a block of statements indented on the lines after.
    _body: ($) => choice($.block, $._expression),

    block: ($) => seq($._indent, $._items, $._dedent),

    // ---------------------------------------------------------------------------------------------------- expressions

    _expression: ($) =>
      choice(
        $.identifier,
        $.backtick_name,
        $.number,
        $.string,
        $.raw_string,
        $.boolean,
        $.ok,
        $.wildcard,
        $.tag,
        $.tuple,
        $.list,
        $.typed_list,
        $.lambda,
        $.call,
        $.member_expression,
        $.pipe_expression,
        $.pipe_match,
        $.member_section,
        $.pipe_section,
        $.binary_expression,
        $.prefix_expression,
        $.range_expression,
        $.spread,
        $.is_expression,
        $.as_expression,
        $.with_expression,
        $.except_expression,
        $.if_expression,
        $.match_expression,
        $.for_expression,
        $.while_expression,
        $.do_expression,
        $.use_expression,
        $.type_expression,
        $.workflow_expression,
        $.bang_expression,
        $.mut_expression,
        $.optional_expression,
        $.placeholder,
        $.ellipsis,
        $.operator_name,
      ),

    _name: ($) => choice($.identifier, $.backtick_name),

    identifier: (_) => /[A-Za-z_][A-Za-z0-9_]*/,

    backtick_name: (_) => /`[^`\n]+`/,

    operator_name: (_) =>
      token(
        seq(
          '`',
          choice(
            '**',
            '*',
            '/',
            '//',
            '%',
            '^',
            '<*>',
            '+',
            '-',
            '<+>',
            '++',
            '<>',
            '>>',
            '<<',
            '<',
            '>',
            '<=',
            '>=',
            '~',
            '==',
            '!=',
            '>>=',
            '=<<',
            '+=',
            '[]',
          ),
          '`',
        ),
      ),

    wildcard: (_) => '_',

    boolean: (_) => choice('true', 'false'),

    // `ok`, the reserved word for `#some()`, in a value, a pattern or a type.
    ok: (_) => 'ok',

    placeholder: (_) => '???',

    ellipsis: (_) => '...',

    number: (_) =>
      token(
        choice(/0x[0-9A-Fa-f_]+/, /0o[0-7_]+/, /0b[01_]+/, /[0-9][0-9_]*(\.[0-9][0-9_]*)?([eE][+-]?[0-9]+)?[A-Za-z]*/),
      ),

    tag: (_) => /#[A-Za-z_][A-Za-z0-9_]*/,

    string: ($) =>
      choice(
        seq('"', repeat(choice($._string_content, $.escape_sequence, $.interpolation)), token.immediate('"')),
        seq('"""', repeat(choice($._triple_string_content, $.escape_sequence, $.interpolation)), '"""'),
      ),

    raw_string: (_) => token(choice(/'''([^']|'[^']|''[^'])*'''/, /'[^'\n]*'/)),

    escape_sequence: (_) => token.immediate(choice(/\\u\{[0-9A-Fa-f]*\}/, /\\./)),

    interpolation: ($) => seq(token.immediate('{'), $._expression, optional($.format_spec), '}'),

    format_spec: (_) => token(seq(':', /[^}\n]*/)),

    tuple: ($) => seq('(', $._open_bracket, sep($._element, choice(',', $._newline)), $._close, ')'),

    list: ($) =>
      seq('[', $._open_bracket, sep(choice($._element, $.table_row), choice(',', $._newline)), $._close, ']'),

    table_row: ($) => prec.right(seq('|', repeat1(choice($._expression, '|')))),

    // Array[1, 2, 3]: a literal of the type named
    typed_list: ($) =>
      prec(
        PREC.postfix,
        seq(
          field('type', choice($.identifier, $.member_expression)),
          token.immediate('['),
          $._open_bracket,
          sep($._element, choice(',', $._newline)),
          $._close,
          ']',
        ),
      ),

    _element: ($) => choice($._expression, $.named_argument, $.map_entry, $.attribute, $.typed_expression),

    named_argument: ($) =>
      prec.right(
        1,
        seq(
          field('name', choice($._name, $.operator_name, $._keyword_name)),
          optional(token.immediate('?')),
          '=',
          field('value', $._body),
        ),
      ),

    _keyword_name: ($) => alias(choice('type', 'try', 'return', 'yield', 'match', 'for', 'with', 'do'), $.identifier),

    map_entry: ($) => prec.right(seq(field('key', $._expression), '=>', field('value', $._expression))),

    arguments: ($) =>
      seq(choice('(', token.immediate('(')), $._open_bracket, sep($._element, choice(',', $._newline)), $._close, ')'),

    _call_arguments: ($) => alias($._immediate_arguments, $.arguments),

    _immediate_arguments: ($) =>
      seq(token.immediate('('), $._open_bracket, sep($._element, choice(',', $._newline)), $._close, ')'),

    call: ($) =>
      prec(
        PREC.postfix,
        choice(
          seq(field('function', $._expression), field('arguments', $._call_arguments)),
          seq(field('function', $._expression), field('lambda', $.lambda)),
        ),
      ),

    member_expression: ($) =>
      prec(
        PREC.postfix,
        seq(field('object', $._expression), token.immediate('.'), field('member', choice($._name, $.field_index))),
      ),

    field_index: (_) => token.immediate(/[0-9]+/),

    // x \f(args): a pipeline's step
    pipe_expression: ($) =>
      prec.left(
        PREC.pipe,
        seq(
          field('value', $._expression),
          '\\',
          field('function', choice($.identifier, $.backtick_name, $.qualified_name)),
          optional(field('arguments', $._call_arguments)),
          optional(field('lambda', $.lambda)),
        ),
      ),

    binary_expression: ($) =>
      choice(
        ...BINARY.map(([operator, precedence, associativity]) =>
          (associativity === 'right' ? prec.right : prec.left)(
            precedence,
            seq(field('left', $._expression), field('operator', operator), field('right', $._expression)),
          ),
        ),
      ),

    prefix_expression: ($) =>
      prec(PREC.prefix, seq(field('operator', choice('-', 'not', '+')), field('operand', $._expression))),

    range_expression: ($) =>
      prec.left(
        PREC.compare,
        choice(
          seq($._expression, choice('..', '..<'), optional($._expression)),
          seq(choice('..', '..<'), $._expression),
        ),
      ),

    spread: ($) => prec(PREC.prefix, seq('...', $._expression)),

    is_expression: ($) => prec.left(PREC.is, seq($._expression, 'is', field('pattern', $._expression))),

    as_expression: ($) => prec.left(PREC.is, seq($._expression, 'as', field('name', $._expression))),

    with_expression: ($) => prec.left(PREC.with, seq($._expression, 'with', choice($.tuple, $.lambda))),

    typed_expression: ($) => seq($._expression, ':', field('type', $._type)),

    mut_expression: ($) => prec(PREC.prefix, seq('mut', $._expression)),

    optional_expression: ($) => prec(PREC.postfix, seq($._expression, token.immediate('?'))),

    // try x, yield x, return x, await x
    workflow_expression: ($) =>
      prec.right(seq(choice('try', 'try!', 'yield', 'return', 'typeof'), optional($._expression))),

    // start! work: a workflow's own keyword
    bang_expression: ($) => prec.right(PREC.prefix, seq(/[a-z_][A-Za-z0-9_]*!/, optional($._expression))),

    except_expression: ($) =>
      prec.right(
        PREC.assign,
        seq(
          field('value', $._expression),
          'except',
          choice($._arms, seq(field('pattern', $._expression), '->', field('body', $._body))),
        ),
      ),

    if_expression: ($) =>
      prec.right(
        choice(
          seq(
            'if',
            field('condition', $._expression),
            'then',
            field('consequence', $._body),
            optional(seq('else', field('alternative', $._body))),
          ),
          seq('if', $._arms),
        ),
      ),

    match_expression: ($) => prec.right(seq('match', optional(field('value', commaSep1($._expression))), $._arms)),

    // x \\match | ...: a match of a pipeline's value
    pipe_match: ($) => prec.left(PREC.pipe, seq(field('value', $._expression), '\\', 'match', $._arms)),

    _arms: ($) => choice(alias($._inline_arms, $.arms), seq($._indent, $.arms, $._dedent)),

    _inline_arms: ($) => prec.right(repeat1($.arm)),

    arms: ($) => seq($.arm, repeat(seq($._newline, $.arm))),

    arm: ($) =>
      prec.right(
        seq(
          '|',
          field(
            'pattern',
            choice(alias('else', $.wildcard), seq(commaSep1($._pattern), repeat(seq('|', commaSep1($._pattern))))),
          ),
          optional(seq('if', field('guard', $._expression))),
          '->',
          field('body', $._body),
        ),
      ),

    // An arm's pattern: an expression, read as a pattern, or a test of the value written as an operator and its right
    // operand, | > 100, or a tag and the name its payload binds, | #ok data.
    _pattern: ($) => choice($._expression, $.comparison_pattern, $.tag_binding_pattern),

    comparison_pattern: ($) => prec(PREC.prefix, seq(choice('<', '>', '<=', '>=', '==', '!='), $._expression)),

    tag_binding_pattern: ($) => seq($.tag, $._name),

    for_expression: ($) =>
      prec.right(
        seq('for', field('source', commaSep1($._expression)), choice($._arms, seq('->', field('body', $._body)))),
      ),

    while_expression: ($) =>
      prec.right(seq('while', field('condition', $._expression), choice(seq('->', field('body', $._body)), $._arms))),

    do_expression: ($) => seq('do', $.block),

    // type T: a type where a value is expected
    type_expression: ($) => prec.right(seq('type', $._type_term)),

    // ---------------------------------------------------------------------------------------------------- lambdas

    lambda: ($) =>
      seq(
        '{',
        $._open_brace,
        optional(
          choice(
            seq(optional(field('parameters', $.parameters)), '->', optional($._lambda_body)),
            $._arms,
            $.operator_section,
            $._lambda_body,
          ),
        ),
        $._close,
        '}',
      ),

    _lambda_body: ($) =>
      choice($.block, seq($._lambda_statement, repeat(seq(';', $._lambda_statement)), optional(';'))),

    _lambda_statement: ($) => choice($._expression, $.function_definition, $.mut_definition),

    parameters: ($) => commaSep1(choice($._expression, $.typed_parameter, $.context_parameter, $.named_argument)),

    context_parameter: ($) => prec.right(seq('context', optional($.identifier), optional(seq(':', $._type)))),

    typed_parameter: ($) => seq($._expression, ':', $._type),

    // { + }, { * 2 }: an operator with its left operand missing
    operator_section: ($) =>
      choice(
        prec.right(
          seq(
            field('operator', choice(...BINARY.map(([operator]) => operator).filter((o) => o !== '-'))),
            optional($._expression),
          ),
        ),
        field('operator', '-'),
      ),

    // { .name }, { \math.abs }: a member or a pipeline's step with its value missing
    member_section: ($) => prec.right(seq('.', choice($._name, $.field_index))),

    pipe_section: ($) =>
      prec.right(
        PREC.pipe,
        seq(
          '\\',
          field('function', choice($.identifier, $.backtick_name, $.qualified_name)),
          optional(field('arguments', $._call_arguments)),
          optional(field('lambda', $.lambda)),
        ),
      ),
  },
});
