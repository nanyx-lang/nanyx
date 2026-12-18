// Draws the diagrams on a page: each `figure.diagram` the build wrote for a block fenced ```mermaid
// (site/diagrams.mjs). Mermaid is loaded the first time a page has one, so a page without a diagram never loads it. A
// diagram is drawn in the site's colours, read from its CSS variables, and drawn again when the page turns dark or
// light. One that doesn't draw keeps its source showing.

import { mermaidConfig } from "../../site/diagram-config.mjs";

type Mermaid = typeof import("mermaid").default;

let mermaid: Promise<Mermaid> | undefined;
/** The least a drawing is scaled by to fit a narrow screen. */
const minimumScale = 0.8;

/** How many diagrams have been drawn, which names each drawing uniquely. */
let drawn = 0;

function loadMermaid(): Promise<Mermaid> {
  mermaid ??= import("mermaid").then((module) => module.default);
  return mermaid;
}

function isDark() {
  return document.documentElement.classList.contains("dark");
}

/** The colour the site's CSS variable `--name` holds, `262 83% 58%`, as Mermaid reads one. */
function colour(style: CSSStyleDeclaration, name: string) {
  const [hue, saturation, lightness] = style.getPropertyValue(`--${name}`).trim().split(/\s+/);
  return `hsl(${hue}, ${saturation}, ${lightness})`;
}

/** Mermaid's `base` theme, in the site's colours as they are now. */
function themeVariables() {
  const style = getComputedStyle(document.documentElement);
  const site = (name: string) => colour(style, name);
  return {
    darkMode: isDark(),
    fontFamily: '"Inter", system-ui, sans-serif',
    fontSize: "14px",
    background: site("background"),
    textColor: site("foreground"),
    lineColor: site("muted-foreground"),
    // A node.
    primaryColor: site("accent"),
    primaryTextColor: site("foreground"),
    primaryBorderColor: site("primary"),
    mainBkg: site("accent"),
    nodeBorder: site("primary"),
    nodeTextColor: site("foreground"),
    secondaryColor: site("muted"),
    secondaryTextColor: site("foreground"),
    secondaryBorderColor: site("border"),
    tertiaryColor: site("card"),
    tertiaryTextColor: site("foreground"),
    tertiaryBorderColor: site("border"),
    // A subgraph, an edge's label and a note.
    clusterBkg: site("muted"),
    clusterBorder: site("border"),
    titleColor: site("foreground"),
    edgeLabelBackground: site("background"),
    noteBkgColor: site("muted"),
    noteTextColor: site("foreground"),
    noteBorderColor: site("border"),
    // A sequence diagram's participants and messages.
    actorBkg: site("accent"),
    actorBorder: site("primary"),
    actorTextColor: site("foreground"),
    actorLineColor: site("muted-foreground"),
    signalColor: site("foreground"),
    signalTextColor: site("foreground"),
    labelBoxBkgColor: site("muted"),
    labelBoxBorderColor: site("border"),
    labelTextColor: site("foreground"),
    loopTextColor: site("foreground"),
    activationBkgColor: site("muted"),
    activationBorderColor: site("primary"),
  };
}

/** The theme the diagrams on the page were last drawn in. */
let drawnDark: boolean | undefined;

/** Draws each diagram on the page, in the page's theme as it is now. */
async function drawAll() {
  const figures = [...document.querySelectorAll<HTMLElement>("figure[data-diagram]")];
  if (figures.length === 0) return;
  const loaded = await loadMermaid();
  // Mermaid sizes each label by measuring its text, which comes out short in a fallback font, clipping the label.
  await document.fonts.ready;
  drawnDark = isDark();
  loaded.initialize({ ...mermaidConfig, theme: "base", themeVariables: themeVariables() });
  for (const figure of figures) await draw(loaded, figure);
}

async function draw(loaded: Mermaid, figure: HTMLElement) {
  const source = figure.querySelector("pre.diagram-source")?.textContent ?? "";
  const id = `diagram-${++drawn}`;
  try {
    const { svg, bindFunctions } = await loaded.render(id, source);
    let drawing = figure.querySelector<HTMLElement>(".diagram-drawing");
    if (!drawing) {
      drawing = document.createElement("div");
      drawing.className = "diagram-drawing";
      figure.prepend(drawing);
    }
    drawing.innerHTML = svg;
    bindFunctions?.(drawing);
    // On a narrow screen a drawing is scaled down to fit, but not past where its text is too small to read: the box
    // scrolls instead.
    const width = drawing.querySelector("svg")?.viewBox.baseVal?.width;
    if (width) drawing.style.setProperty("--diagram-min-width", `${Math.round(width * minimumScale)}px`);
    figure.dataset.drawn = "";
  } catch (error) {
    // What Mermaid left behind it in the body while it tried.
    document.getElementById(`d${id}`)?.remove();
    delete figure.dataset.drawn;
    console.error(`A diagram didn't draw, so its source is shown:`, error);
  }
}

/** The drawing under way, which the next waits for, so that two never draw the same figure at once. */
let queue = Promise.resolve();

function redraw() {
  queue = queue.then(drawAll).catch((error) => console.error("Mermaid didn't load, so the diagrams' sources are shown:", error));
}

// This script runs once per visit, and the client router swaps each page in under it.
document.addEventListener("astro:page-load", redraw);

// The page turns dark or light with the system's setting (see `Base.astro`), and the diagrams with it.
new MutationObserver(() => {
  if (drawnDark !== undefined && drawnDark !== isDark()) redraw();
}).observe(document.documentElement, { attributes: true, attributeFilter: ["class"] });
