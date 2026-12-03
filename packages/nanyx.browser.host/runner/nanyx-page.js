// The page's side of the browser host's runner: `start` runs the program that `nanyx build` wrote beside this script
// in a web worker (`nanyx-worker.js`), draws each view the program gives into a container, patching what is there,
// and tells the program which handler fired when one does.
//
// A view comes as JSON. A text node is a string; an element is an array of its tag, its properties as pairs, the names
// of its flags that are there, its styles as one declaration list, its key or `null`, its handlers as pairs of event
// and number, and its children. The numbers count the view's handlers in order, so they hold for that view only.

/** Where the event's text starts in the shared buffer, after its numbers, and how much of it fits. */
const header = 12;
const textCapacity = 64 * 1024;

const encoder = new TextEncoder();

/** The control characters a view's strings may hold, which JSON can't, as `\u` escapes. */
const escapeControls = (json) =>
  json.replace(/[\u0000-\u001f]/g, (c) => "\\u" + c.charCodeAt(0).toString(16).padStart(4, "0"));

/**
 * Runs the program in `container`, an element the page owns. Gives a promise that resolves to `{ code }` when the
 * program ends, with `trap`, the trap's message, if it trapped.
 */
export async function start(container) {
  reloadOnRebuild();
  if (!globalThis.crossOriginIsolated) {
    container.textContent =
      "This page has to be served cross-origin isolated, with the headers Cross-Origin-Opener-Policy: same-origin " +
      "and Cross-Origin-Embedder-Policy: require-corp, for the program to wait for events. `nanyx run` serves it so.";
    return { code: 1 };
  }
  const base = new URL(".", import.meta.url);
  const program = await (await fetch(new URL("program.json", base))).json();
  const module = await WebAssembly.compileStreaming(fetch(new URL(program.module, base)));
  const shared = new SharedArrayBuffer(header + textCapacity);
  const numbers = new Int32Array(shared, 0, 3);
  const worker = new Worker(new URL("nanyx-worker.js", base));

  // Whether the program waits for an event, and the events that came while it didn't, which it gets one at a time.
  let waiting = false;
  const pending = [];

  // Gives the program the next pending event whose element is still drawn and still has a handler for it.
  const deliver = () => {
    while (waiting && pending.length > 0) {
      const { element, type } = pending.shift();
      const number = element.isConnected ? element.__nanyx?.events[type] : undefined;
      if (number === undefined) continue;
      const text = type === "input" ? encoder.encode(element.value ?? "").subarray(0, textCapacity) : new Uint8Array();
      new Uint8Array(shared, header, text.length).set(text);
      Atomics.store(numbers, 1, number);
      Atomics.store(numbers, 2, text.length);
      Atomics.store(numbers, 0, 1);
      Atomics.notify(numbers, 0);
      waiting = false;
    }
  };

  // An event an element's handler is for: queued, with a later input of the same element taking the place of one
  // still waiting, since it reads the element's value when it is given.
  const fire = (element, type) => {
    if (type === "input" && pending.some((event) => event.element === element && event.type === type)) return;
    pending.push({ element, type });
    deliver();
  };

  let finish;
  const done = new Promise((resolve) => (finish = resolve));
  worker.onmessage = ({ data }) => {
    switch (data.kind) {
      case "render":
        patchChildren(container, [JSON.parse(escapeControls(data.view))], fire);
        waiting = true;
        deliver();
        break;
      case "stdout":
        console.log(data.text.replace(/\n$/, ""));
        break;
      case "stderr":
        console.error(data.text.replace(/\n$/, ""));
        break;
      case "exit":
        worker.terminate();
        if (data.trap !== undefined) console.error(`The program stopped: ${data.trap}`);
        finish(data.trap === undefined ? { code: data.code } : { code: data.code, trap: data.trap });
        break;
    }
  };
  worker.postMessage({ module, shared });
  return done;
}

/** Where `nanyx run` answers the number of the build it serves, which goes up each time it builds the program again. */
const reloadPath = "/__nanyx/reload";

/**
 * Reloads the page when `nanyx run` has built the program again: asks for the build's number twice a second, and
 * reloads when it changes. Served any other way, nothing answers there, and the page never asks again.
 */
async function reloadOnRebuild() {
  const ask = async () => {
    try {
      const response = await fetch(reloadPath, { cache: "no-store" });
      return response.ok ? (await response.text()).trim() : null;
    } catch {
      return null;
    }
  };
  const served = await ask();
  if (served === null) return;
  setInterval(async () => {
    const now = await ask();
    if (now !== null && now !== served) location.reload();
  }, 500);
}

/** The key of `view`, if it is an element that has one. */
const keyOf = (view) => (Array.isArray(view) ? view[4] : null);

/** Whether the node `node` can be patched to `view`: the same kind of node, the same tag, and the same key. */
function fits(node, view) {
  if (typeof view === "string") return node.nodeType === Node.TEXT_NODE;
  return node.nodeType === Node.ELEMENT_NODE && node.__nanyx?.tag === view[0] && node.__nanyx.key === view[4];
}

/**
 * Makes the children of `parent` `views`: a child with a key is the element of that key, wherever it was; one without
 * is the next unkeyed node that fits it; and the rest are made, then each is put in its place. Nodes left over go.
 */
function patchChildren(parent, views, fire) {
  const keyed = new Map();
  const unkeyed = [];
  for (const node of parent.childNodes) {
    const key = node.__nanyx?.key;
    if (key !== undefined && key !== null) keyed.set(key, node);
    else unkeyed.push(node);
  }
  let next = 0;
  const wanted = views.map((view) => {
    const key = keyOf(view);
    let node = key !== null ? keyed.get(key) : unkeyed[next];
    if (key !== null) keyed.delete(key);
    else if (node !== undefined) next++;
    if (node === undefined || !fits(node, view)) return create(view, fire);
    return patch(node, view, fire);
  });
  wanted.forEach((node, index) => {
    const there = parent.childNodes[index];
    if (there !== node) parent.insertBefore(node, there ?? null);
  });
  while (parent.childNodes.length > wanted.length) parent.removeChild(parent.lastChild);
}

/** A new node of `view`. */
function create(view, fire) {
  if (typeof view === "string") return document.createTextNode(view);
  const element = document.createElement(view[0]);
  element.__nanyx = { tag: view[0], key: view[4], properties: [], flags: [], events: {} };
  return patch(element, view, fire);
}

/** `node`, made to show `view`, which it fits. */
function patch(node, view, fire) {
  if (typeof view === "string") {
    if (node.data !== view) node.data = view;
    return node;
  }
  const [, properties, flags, style, , events, children] = view;
  const state = node.__nanyx;
  for (const [name] of state.properties) {
    if (!properties.some(([other]) => other === name)) node.removeAttribute(name);
  }
  for (const [name, value] of properties) {
    // An input's value is what is typed in it, so it is set only when it differs, which keeps the cursor where it is.
    if (name === "value") {
      if (node.value !== value) node.value = value;
    } else if (node.getAttribute(name) !== value) {
      node.setAttribute(name, value);
    }
  }
  for (const name of state.flags) {
    if (!flags.includes(name)) {
      node.removeAttribute(name);
      if (name in node && typeof node[name] === "boolean") node[name] = false;
    }
  }
  for (const name of flags) {
    if (!node.hasAttribute(name)) node.setAttribute(name, "");
    if (name in node && typeof node[name] === "boolean") node[name] = true;
  }
  if (style === "") node.removeAttribute("style");
  else if (node.getAttribute("style") !== style) node.setAttribute("style", style);
  const numbers = {};
  for (const [type, number] of events) {
    numbers[type] = number;
    if (!(type in state.events)) node.addEventListener(type, () => fire(node, type));
  }
  // A listener stays once added; with no number for its event, firing it gives nothing.
  for (const type of Object.keys(state.events)) {
    if (numbers[type] === undefined) numbers[type] = undefined;
  }
  state.properties = properties;
  state.flags = flags;
  state.events = numbers;
  patchChildren(node, children, fire);
  return node;
}
