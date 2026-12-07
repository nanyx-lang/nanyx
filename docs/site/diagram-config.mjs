// How Mermaid draws the docs' diagrams, but for their colours: the same for the site (src/lib/diagrams.ts) and for the
// check that every diagram draws (diagrams-test.mjs).

/** @type {import("mermaid").MermaidConfig} */
export const mermaidConfig = {
  startOnLoad: false,
  securityLevel: "strict",
  // Mermaid 12 lays a flowchart out with ELK unless told otherwise, which loads 1.5 MB of script on every page with a
  // diagram; dagre lays out the small ones the docs draw as well.
  layout: "dagre",
  // Wide enough for a label of a few words on a line, narrow enough for a diagram to fit a phone.
  flowchart: { wrappingWidth: 180 },
};
