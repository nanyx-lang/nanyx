// The diagrams on a page: a block fenced ```mermaid is a Mermaid diagram (https://mermaid.js.org). The build leaves its
// source on the page, as a code block in a `figure.diagram`, and the browser draws it there (`src/lib/diagrams.ts`),
// loading Mermaid only on a page that has one, configured as `diagram-config.mjs` says. Without scripts, the source is
// what the reader sees. `diagrams-test.mjs` checks that every diagram on every page draws. The conventions are in
// src/content/deep-dives/compilation.md#diagrams.

import { visit } from "unist-util-visit";

/** The language a diagram's fence names. */
export const diagramLanguage = "mermaid";

/** @param {string} text */
function escaped(text) {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}

/**
 * The HTML a diagram whose source is `source` is written as: its source, in a code block the browser replaces with the
 * drawing.
 *
 * @param {string} source
 */
export function diagramHtml(source) {
  return `<figure class="diagram" data-diagram><pre class="diagram-source"><code>${escaped(source)}</code></pre></figure>`;
}

/** A remark plugin that writes each block fenced ```mermaid as `diagramHtml` does. */
export function remarkDiagrams() {
  return (/** @type {any} */ tree) => {
    visit(tree, "code", (/** @type {any} */ node, /** @type {number | undefined} */ index, /** @type {any} */ parent) => {
      if (parent && index !== undefined && node.lang === diagramLanguage) {
        parent.children[index] = { type: "html", value: diagramHtml(node.value) };
      }
    });
  };
}

/**
 * The diagrams in `markdown`, the text of a page: each block fenced ```mermaid, with the line its fence is on, from 1.
 *
 * @param {string} markdown
 * @returns {{ line: number, source: string }[]}
 */
export function diagramsIn(markdown) {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  /** @type {{ line: number, source: string }[]} */
  const found = [];
  for (let index = 0; index < lines.length; index++) {
    const fence = /^(\s*)(`{3,}|~{3,})\s*(\S*)/.exec(lines[index]);
    if (!fence) continue;
    const [, , marks, language] = fence;
    let close = index + 1;
    while (close < lines.length && !lines[close].trim().startsWith(marks)) close++;
    if (language === diagramLanguage) found.push({ line: index + 1, source: lines.slice(index + 1, close).join("\n") });
    index = close;
  }
  return found;
}
