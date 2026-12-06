// The examples on a page that are tests: a block fenced ```nanyx test, as an example in a doc comment is, which
// `nanyx test` runs (`nanyx test --stdlib` for the standard library's, whose reference pages show them). A label after
// each says so, or, for one marked skip=#<issue>, that it doesn't run until the issue is fixed.

import { visit } from "unist-util-visit";

/** The repository's issues, which a skipped example's label links to. */
const issues = "https://github.com/nanyx-lang/nanyx/issues";

/**
 * Whether `meta`, the words after `nanyx` on a block's fence, makes it a test: `test`, `test(#io)`, `test skip=#12`.
 *
 * @param {string} meta
 */
export function isTest(meta) {
  return /^test(\(|\s|$)/.test(meta.trim());
}

/**
 * The label after a test block whose fence has `meta` after `nanyx`, as HTML.
 *
 * @param {string} meta
 */
export function testedLabel(meta) {
  const skip = /\bskip=#(\d+)/.exec(meta);
  return skip
    ? `<div class="tested-example skipped">Not run until <a href="${issues}/${skip[1]}">#${skip[1]}</a> is fixed</div>`
    : `<div class="tested-example">Checked: <code>nanyx test</code> runs this example</div>`;
}

/** A remark plugin that puts `testedLabel` after each test block (see `isTest`). */
export function remarkTestedExamples() {
  return (/** @type {any} */ tree) => {
    /** @type {[any, number, string][]} */
    const found = [];
    visit(tree, "code", (/** @type {any} */ node, /** @type {number | undefined} */ index, /** @type {any} */ parent) => {
      if (parent && index !== undefined && node.lang === "nanyx" && isTest(node.meta ?? "")) found.push([parent, index, node.meta]);
    });
    // From the last, so that inserting a label doesn't move the blocks still to come.
    for (const [parent, index, meta] of found.reverse()) {
      parent.children.splice(index + 1, 0, { type: "html", value: testedLabel(meta) });
    }
  };
}
