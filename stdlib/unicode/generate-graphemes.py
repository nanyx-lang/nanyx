#!/usr/bin/env python3
"""Writes stdlib/nanyx/string.graphemes.tables.nyx, the tables the grapheme segmenter in
stdlib/nanyx/string.graphemes.nyx reads, from the Unicode data files in the directory of the version below.

Run it from the repository's root with `python3 stdlib/unicode/generate-graphemes.py`, after putting a new version's
GraphemeBreakProperty.txt, emoji-data.txt, DerivedCoreProperties.txt and GraphemeBreakTest.txt in stdlib/unicode/<version>/
and changing VERSION. It writes the file as the formatter would, so `nanyx format --check` passes on it.

Each code point has three properties the segmenter reads: its Grapheme_Cluster_Break, whether it is
Extended_Pictographic, and its Indic_Conjunct_Break. Each combination of them that occurs is a class, and a code point's
class is found through three tables. Every code point from plane 4 to plane 16 is of the class of an unassigned code
point but for those from U+E0000 to U+E0FFF (tags and variation selectors), so the tables cover planes 0 to 3 and that
block after them, and the segmenter gives every other code point the class of U+40000 without reading them.
"""

import os

VERSION = "18.0.0"

ROOT = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(ROOT, VERSION)
OUT = os.path.join(ROOT, "..", "nanyx", "string.graphemes.tables.nyx")

# How many code points a leaf covers, and how many leaves a middle block covers.
LEAF = 16
MIDDLE = 32
# The table's digits: a value from 0 to 31 is the character '0' + value, from '0' to 'O', none of which a string literal
# escapes.
BASE = 32
ZERO = ord("0")

BREAKS = ["Other", "CR", "LF", "Control", "Extend", "ZWJ", "Regional_Indicator", "Prepend", "SpacingMark", "L", "V", "T",
          "LV", "LVT"]
TAGS = {"Other": "#other", "CR": "#cr", "LF": "#lf", "Control": "#control", "Extend": "#extend", "ZWJ": "#zwj",
        "Regional_Indicator": "#regionalIndicator", "Prepend": "#prepend", "SpacingMark": "#spacingMark", "L": "#l",
        "V": "#v", "T": "#t", "LV": "#lv", "LVT": "#lvt"}
CONJUNCTS = {"None": "#none", "Linker": "#linker", "Consonant": "#consonant", "Extend": "#extend"}


def ranges(file_name, property_name=None, field=1):
    """Each code point a data file gives a value, with that value: the first field after the code points, or `field`.
    With `property_name`, only the lines whose first field is that name, giving the field after it."""
    values = {}
    with open(os.path.join(DATA, file_name), encoding="utf-8") as f:
        for line in f:
            line = line.split("#", 1)[0].strip()
            if not line:
                continue
            fields = [part.strip() for part in line.split(";")]
            if property_name is not None:
                if fields[1] != property_name:
                    continue
                value = fields[field + 1] if len(fields) > field + 1 else fields[1]
            else:
                value = fields[field]
            first, _, last = fields[0].partition("..")
            for code_point in range(int(first, 16), int(last or first, 16) + 1):
                values[code_point] = value
    return values


def covered():
    """The code points the tables cover, in the order they index them."""
    return list(range(0x40000)) + list(range(0xE0000, 0xE1000))


def digits(value, count):
    """`value` as `count` digits of the table's base, the most significant first."""
    assert 0 <= value < BASE ** count, value
    out = []
    for _ in range(count):
        out.append(chr(ZERO + value % BASE))
        value //= BASE
    return "".join(reversed(out))


def main():
    breaks = ranges("GraphemeBreakProperty.txt")
    pictographic = ranges("emoji-data.txt", "Extended_Pictographic", 0)
    conjuncts = ranges("DerivedCoreProperties.txt", "InCB", 1)

    def properties(code_point):
        return (breaks.get(code_point, "Other"), code_point in pictographic, conjuncts.get(code_point, "None"))

    # Every code point the tables leave out has the properties of U+40000, which is class 0.
    beyond = properties(0x40000)
    for code_point in range(0x40000, 0x110000):
        if not 0xE0000 <= code_point <= 0xE0FFF:
            assert properties(code_point) == beyond, hex(code_point)
    classes = [beyond] + sorted({properties(c) for c in covered()} - {beyond})
    assert len(classes) <= BASE
    class_of = {p: i for i, p in enumerate(classes)}

    values = [class_of[properties(c)] for c in covered()]
    leaves, middle = {}, []
    for start in range(0, len(values), LEAF):
        middle.append(leaves.setdefault(tuple(values[start:start + LEAF]), len(leaves)))
    middles, top = {}, []
    for start in range(0, len(middle), MIDDLE):
        top.append(middles.setdefault(tuple(middle[start:start + MIDDLE]), len(middles)))

    top_text = "".join(digits(m, 2) for m in top)
    middle_text = "".join(digits(leaf, 2) for block in middles for leaf in block)
    leaf_text = "".join(digits(c, 1) for block in leaves for c in block)

    def literal(name, doc, text):
        # One literal on one line: pieces joined with `++` would be joined when the program runs, into a copy.
        # As the formatter writes a definition too long for one line.
        return f'--| {doc}\ndef {name}\n  : string\n  = "{text}"'

    def class_match(name, doc, result_type, value_of):
        arms = [f"    | {i} -> {value_of(p)}" for i, p in enumerate(classes)]
        arms[-1:] = [f"    | _ -> {value_of(classes[-1])}"]
        return "\n".join([f"--| {doc}", f"def {name}: int -> {result_type} = {{ c ->", "  match c", *arms, "}"])

    size = len(top_text) + len(middle_text) + len(leaf_text)
    parts = [
        f"""-- Generated by stdlib/unicode/generate-graphemes.py from the data files of Unicode {VERSION} in stdlib/unicode/{VERSION}.
-- Do not edit it: change the script, or the data, and run it again.
--
-- A code point's grapheme class is found in three tables: `graphemeTop` gives, for each {LEAF * MIDDLE} code points, a block
-- of `graphemeMiddle`, which gives, for each {LEAF} of those, a leaf of `graphemeLeaves`, which gives each code point's
-- class. The tables are strings, read a byte at a time, because a string literal is laid out in the module's data as it is,
-- a byte for each digit, where an array literal is built by code at about 35 bytes an element (#4001). Each digit is a
-- character from '0' to 'O', its value from 0 to 31; an index into a table of more than 32 blocks is two digits, the
-- more significant first. They take {size:,} bytes in all.
@partial module string""",
        literal("graphemeTop", f"The block of `graphemeMiddle` for each {LEAF * MIDDLE} code points, two digits each.", top_text),
        literal("graphemeMiddle", f"The leaf of `graphemeLeaves` for each {LEAF} code points, two digits each, in blocks of {MIDDLE}.",
                middle_text),
        literal("graphemeLeaves", f"Each code point's grapheme class, a digit each, in leaves of {LEAF}.", leaf_text),
        class_match("breakOfClass", "The Grapheme_Cluster_Break of the code points of a grapheme class.", "GraphemeBreak",
                    lambda p: TAGS[p[0]]),
        class_match("isPictographicClass", "Whether the code points of a grapheme class are Extended_Pictographic.", "bool",
                    lambda p: "true" if p[1] else "false"),
        class_match("conjunctOfClass", "The Indic_Conjunct_Break of the code points of a grapheme class.", "Conjunct",
                    lambda p: CONJUNCTS[p[2]]),
    ]
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n\n".join(parts) + "\n")
    print(f"{len(classes)} classes, {len(top)} top entries, {len(middles)} middle blocks, {len(leaves)} leaves: {size:,} bytes")


if __name__ == "__main__":
    main()
