// The external scanner: the layout tokens, comments and string contents that a context-free grammar can't lex.
//
// It follows the compiler's layout pass (compiler/Nanyx.Parser/Layout.fs, whose rules are numbered on the parser's
// Deep dives page). It keeps a stack of blocks, each at a column, with a marker for each bracket or brace open inside
// them, and makes the block structure explicit as zero-width tokens:
//
// - `_indent` where an opener (`=`, `->`, `{`, `then`, `else`, `do`, `in`, `match ...`) ends its line and the next
//   line is indented further, or where a line starting `|` opens a block of arms;
// - `_newline` before each further item of a block at the block's column, and between the items of a bracket written
//   one per line;
// - `_dedent` where a line indented less closes a block, or a closing bracket closes the blocks opened inside it;
// - `_open_bracket`, `_open_brace` and `_close` around the contents of brackets and braces.
//
// The grammar asks for `_indent` only after an opener, so a line indented further anywhere else continues the item.

#include "tree_sitter/parser.h"

#include <stdint.h>
#include <stdlib.h>
#include <string.h>

enum TokenType {
  INDENT,
  NEWLINE,
  DEDENT,
  OPEN_BRACKET,
  OPEN_BRACE,
  CLOSE,
  COMMENT,
  DOC_COMMENT,
  BLOCK_COMMENT,
  STRING_CONTENT,
  TRIPLE_STRING_CONTENT,
  ERROR_SENTINEL,
};

typedef enum { BLOCK, ARMS, BRACKET, BRACE } Kind;

#define UNSET 0xFFFF
#define MAX_DEPTH 255

typedef struct {
  uint16_t column;
  uint8_t kind;
} Entry;

typedef struct {
  Entry entries[MAX_DEPTH];
  uint32_t depth;
  // Where the last layout token was emitted, when it was at the start of a line. A zero-width token takes the
  // whitespace before it, so the next scan starts after the line's indentation, and this says it is still the line's
  // start.
  bool after_layout;
  uint16_t layout_column;
} Scanner;

static inline void advance(TSLexer *lexer) { lexer->advance(lexer, false); }
static inline void skip(TSLexer *lexer) { lexer->advance(lexer, true); }
static inline bool is_line_end(int32_t c) { return c == '\n' || c == '\r'; }
static inline bool is_space(int32_t c) { return c == ' ' || c == '\t'; }
static inline bool is_closer(int32_t c) { return c == ')' || c == ']' || c == '}'; }
static inline bool is_word_char(int32_t c) {
  return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
}

static void push(Scanner *s, uint16_t column, Kind kind) {
  if (s->depth < MAX_DEPTH) {
    s->entries[s->depth].column = column;
    s->entries[s->depth].kind = (uint8_t)kind;
    s->depth++;
  }
}

// The top level, a block at the first column (rule 1), which is never closed and so never on the stack.
static Entry top_level = {0, BLOCK};

static Entry *top(Scanner *s) { return s->depth > 0 ? &s->entries[s->depth - 1] : &top_level; }

static void skip_to_line_end(TSLexer *lexer) {
  while (!lexer->eof(lexer) && !is_line_end(lexer->lookahead)) advance(lexer);
}

// The rest of a `--` comment, its first two dashes read. `column` is where it starts, `starts_line` whether only
// spaces come before it: then a line of three or more dashes and nothing else opens a block comment, which runs to
// the next line holding the same dashes, and `--|` a doc comment, which runs on over the lines after it indented
// further, across blank lines.
static bool scan_comment(TSLexer *lexer, uint16_t column, bool starts_line) {
  uint32_t dashes = 2;
  while (lexer->lookahead == '-') {
    advance(lexer);
    dashes++;
  }
  if (starts_line && dashes >= 3) {
    while (is_space(lexer->lookahead)) advance(lexer);
    if (is_line_end(lexer->lookahead) || lexer->eof(lexer)) {
      lexer->mark_end(lexer);
      while (!lexer->eof(lexer)) {
        while (is_line_end(lexer->lookahead)) advance(lexer);
        while (is_space(lexer->lookahead)) advance(lexer);
        uint32_t count = 0;
        while (lexer->lookahead == '-') {
          advance(lexer);
          count++;
        }
        while (is_space(lexer->lookahead)) advance(lexer);
        bool closes = count == dashes && (is_line_end(lexer->lookahead) || lexer->eof(lexer));
        skip_to_line_end(lexer);
        lexer->mark_end(lexer);
        if (closes) break;
      }
      lexer->result_symbol = BLOCK_COMMENT;
      return true;
    }
  }
  if (starts_line && dashes == 2 && lexer->lookahead == '|') {
    skip_to_line_end(lexer);
    lexer->mark_end(lexer);
    for (;;) {
      if (lexer->eof(lexer)) break;
      while (is_line_end(lexer->lookahead)) advance(lexer);
      uint16_t indent = 0;
      while (is_space(lexer->lookahead)) {
        advance(lexer);
        indent++;
      }
      if (is_line_end(lexer->lookahead)) continue;
      if (lexer->eof(lexer) || indent <= column) break;
      skip_to_line_end(lexer);
      lexer->mark_end(lexer);
    }
    lexer->result_symbol = DOC_COMMENT;
    return true;
  }
  skip_to_line_end(lexer);
  lexer->mark_end(lexer);
  lexer->result_symbol = COMMENT;
  return true;
}

// Text in a `"` string up to its end, a hole or an escape.
static bool scan_string_content(TSLexer *lexer) {
  bool any = false;
  while (!lexer->eof(lexer) && lexer->lookahead != '"' && lexer->lookahead != '{' && lexer->lookahead != '\\' &&
         !is_line_end(lexer->lookahead)) {
    advance(lexer);
    any = true;
  }
  lexer->mark_end(lexer);
  lexer->result_symbol = STRING_CONTENT;
  return any;
}

// Text in a `"""` string up to its closing quotes, a hole or an escape: a quote or two inside it are text.
static bool scan_triple_string_content(TSLexer *lexer) {
  bool any = false;
  for (;;) {
    lexer->mark_end(lexer);
    if (lexer->eof(lexer) || lexer->lookahead == '{' || lexer->lookahead == '\\') break;
    if (lexer->lookahead == '"') {
      uint32_t quotes = 0;
      while (lexer->lookahead == '"' && quotes < 3) {
        advance(lexer);
        quotes++;
      }
      if (quotes == 3) break;
      any = true;
      continue;
    }
    advance(lexer);
    any = true;
  }
  lexer->result_symbol = TRIPLE_STRING_CONTENT;
  return any;
}

// Whether the word at the lexer, read past `mark_end`, is `word`, and not the start of a longer name.
static bool reads_word(TSLexer *lexer, const char *word) {
  for (const char *p = word; *p; p++) {
    if (lexer->lookahead != *p) return false;
    advance(lexer);
  }
  return !is_word_char(lexer->lookahead);
}

// The column of the next line holding code after a bracket opens, read past `mark_end`, or UNSET when code follows
// the bracket on its own line or the next code closes it. Comments are skipped, and a doc comment's lines with it.
static uint16_t bracket_item_column(TSLexer *lexer) {
  while (is_space(lexer->lookahead)) advance(lexer);
  if (lexer->lookahead == '-') {
    advance(lexer);
    if (lexer->lookahead != '-') return UNSET;
    skip_to_line_end(lexer);
  }
  if (!is_line_end(lexer->lookahead)) return UNSET;
  int32_t doc_column = -1;
  for (;;) {
    while (is_line_end(lexer->lookahead)) advance(lexer);
    if (lexer->eof(lexer)) return UNSET;
    uint16_t column = 0;
    while (is_space(lexer->lookahead)) {
      advance(lexer);
      column++;
    }
    if (is_line_end(lexer->lookahead)) continue;
    if ((int32_t)column > doc_column && doc_column >= 0) {
      skip_to_line_end(lexer);
      continue;
    }
    doc_column = -1;
    if (lexer->lookahead == '-') {
      advance(lexer);
      if (lexer->lookahead == '-') {
        advance(lexer);
        if (lexer->lookahead == '|') doc_column = column;
        skip_to_line_end(lexer);
        continue;
      }
    }
    return is_closer(lexer->lookahead) ? UNSET : column;
  }
}

static bool emit(TSLexer *lexer, enum TokenType token) {
  lexer->result_symbol = token;
  return true;
}

static bool emit_layout(Scanner *s, TSLexer *lexer, enum TokenType token, uint16_t column) {
  s->after_layout = true;
  s->layout_column = column;
  return emit(lexer, token);
}

static bool scan(Scanner *s, TSLexer *lexer, const bool *valid) {
  bool recovering = valid[ERROR_SENTINEL];

  if (!recovering && valid[STRING_CONTENT]) return scan_string_content(lexer);
  if (!recovering && valid[TRIPLE_STRING_CONTENT]) return scan_triple_string_content(lexer);

  if (!recovering && (valid[OPEN_BRACKET] || valid[OPEN_BRACE])) {
    lexer->mark_end(lexer);
    if (valid[OPEN_BRACE]) {
      push(s, UNSET, BRACE);
      return emit(lexer, OPEN_BRACE);
    }
    push(s, bracket_item_column(lexer), BRACKET);
    return emit(lexer, OPEN_BRACKET);
  }

  uint16_t column = (uint16_t)lexer->get_column(lexer);
  bool line_start = column == 0 || (s->after_layout && column == s->layout_column);
  s->after_layout = false;
  for (;;) {
    if (is_space(lexer->lookahead)) {
      skip(lexer);
      column++;
    } else if (is_line_end(lexer->lookahead)) {
      skip(lexer);
      line_start = true;
      column = 0;
    } else {
      break;
    }
  }
  lexer->mark_end(lexer);

  int32_t first = lexer->lookahead;
  if (first == '-') {
    advance(lexer);
    if (lexer->lookahead == '-') {
      advance(lexer);
      return scan_comment(lexer, column, line_start);
    }
  }

  Entry *t = top(s);

  if (lexer->eof(lexer)) {
    if (s->depth > 0 && (t->kind == BLOCK || t->kind == ARMS) && valid[DEDENT]) {
      s->depth--;
      return emit(lexer, DEDENT);
    }
    if ((t->kind == BRACKET || t->kind == BRACE) && valid[CLOSE]) {
      s->depth--;
      return emit(lexer, CLOSE);
    }
    if (valid[NEWLINE] && !recovering) return emit(lexer, NEWLINE);
    return false;
  }

  // A closing bracket closes the blocks opened inside it, then itself (rule 6).
  if (is_closer(first)) {
    if ((t->kind == BLOCK || t->kind == ARMS) && s->depth > 0 && valid[DEDENT]) {
      s->depth--;
      return line_start ? emit_layout(s, lexer, DEDENT, column) : emit(lexer, DEDENT);
    }
    if ((t->kind == BRACKET || t->kind == BRACE) && valid[CLOSE]) {
      s->depth--;
      return line_start ? emit_layout(s, lexer, CLOSE, column) : emit(lexer, CLOSE);
    }
    return false;
  }

  if (!line_start) return false;

  bool starts_bar = false;
  if (first == '|') {
    advance(lexer);
    starts_bar = lexer->lookahead != '|';
  }

  // The column a line must pass to open a block: any column in a brace, since its `}` closes the block.
  int32_t reference = t->kind == BRACE ? -1 : (t->kind == BRACKET ? (t->column == UNSET ? -1 : t->column) : t->column);

  // An opener opens a block (rule 2), and so does a line starting `|` (rule 3), but in brackets, where it is a
  // table's row.
  if (valid[INDENT] && !recovering) {
    if ((int32_t)column > reference) {
      push(s, column, starts_bar ? ARMS : BLOCK);
      return emit_layout(s, lexer, INDENT, column);
    }
    if (starts_bar && t->kind == BLOCK && column == t->column) {
      push(s, column, ARMS);
      return emit_layout(s, lexer, INDENT, column);
    }
  }

  if (t->kind == BLOCK || t->kind == ARMS) {
    // A line indented less closes the block, and so does a line at a block of arms' column that isn't an arm
    // (rule 4).
    if (s->depth > 0 && valid[DEDENT] &&
        (column < t->column || (t->kind == ARMS && column == t->column && !starts_bar))) {
      s->depth--;
      return emit_layout(s, lexer, DEDENT, column);
    }
    // A line at the block's column starts its next item, unless it starts with `then` or `else` (rule 5).
    if (column == t->column && valid[NEWLINE]) {
      if (first == 't' && reads_word(lexer, "then")) return false;
      if (first == 'e' && reads_word(lexer, "else")) return false;
      return emit_layout(s, lexer, NEWLINE, column);
    }
    return false;
  }

  // In brackets, an item written one per line ends at its line's end.
  if (t->kind == BRACKET && t->column != UNSET && column == t->column && valid[NEWLINE]) {
    return emit_layout(s, lexer, NEWLINE, column);
  }
  return false;
}

void *tree_sitter_nanyx_external_scanner_create(void) { return calloc(1, sizeof(Scanner)); }

void tree_sitter_nanyx_external_scanner_destroy(void *payload) { free(payload); }

unsigned tree_sitter_nanyx_external_scanner_serialize(void *payload, char *buffer) {
  Scanner *s = (Scanner *)payload;
  unsigned size = 0;
  buffer[size++] = (char)s->after_layout;
  buffer[size++] = (char)(s->layout_column & 0xFF);
  buffer[size++] = (char)(s->layout_column >> 8);
  for (uint32_t i = 0; i < s->depth && size + 3 <= TREE_SITTER_SERIALIZATION_BUFFER_SIZE; i++) {
    buffer[size++] = (char)(s->entries[i].column & 0xFF);
    buffer[size++] = (char)(s->entries[i].column >> 8);
    buffer[size++] = (char)s->entries[i].kind;
  }
  return size;
}

void tree_sitter_nanyx_external_scanner_deserialize(void *payload, const char *buffer, unsigned length) {
  Scanner *s = (Scanner *)payload;
  s->depth = 0;
  s->after_layout = false;
  s->layout_column = 0;
  if (length < 3) return;
  s->after_layout = buffer[0] != 0;
  s->layout_column = (uint16_t)((uint8_t)buffer[1] | ((uint8_t)buffer[2] << 8));
  for (unsigned i = 3; i + 2 < length && s->depth < MAX_DEPTH; i += 3) {
    s->entries[s->depth].column = (uint16_t)((uint8_t)buffer[i] | ((uint8_t)buffer[i + 1] << 8));
    s->entries[s->depth].kind = (uint8_t)buffer[i + 2];
    s->depth++;
  }
}

bool tree_sitter_nanyx_external_scanner_scan(void *payload, TSLexer *lexer, const bool *valid_symbols) {
  return scan((Scanner *)payload, lexer, valid_symbols);
}
