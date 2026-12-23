// The page's side of the browser host's runner: `start` runs the program that `nanyx build` wrote beside this script
// in a web worker (`nanyx-worker.js`), draws each view the program gives into a container, patching what is there,
// tells the program which handler fired when one does, and sends the requests the program makes with `fetch`, since
// the worker, blocked while the program waits, can't. How the two share what passes between them is in
// `nanyx-worker.js`.
//
// A view comes as JSON. A text node is a string; an element is an array of its tag, its properties as pairs, the names
// of its flags that are there, its styles as one declaration list, its key or `null`, its handlers as pairs of event
// and number, and its children. The numbers count the view's handlers in order, so they hold for that view only.
// A lazy part is `["lazy", key, scope, part]`, whose handlers are numbered from 0 within its scope, or `["same", key]`
// when the part of that key is unchanged since the page drew it, which the page leaves as it is (see `patchChildren`).
//
// A click or an input is heard on its element. A key is heard on the document (see `listenForKeys`), and goes to the
// element with a handler for it nearest the focus, or to the view's outermost element when nothing of the app's has it.

/** Where an answer's text starts in the shared buffer, after its numbers, and how much of it fits. */
const header = 20;
const textCapacity = 64 * 1024;

/** What kind of answer a request had, as the host reads it: a response, or why there is none. */
const answerKind = { response: 0, timeout: 1, connectionFailed: 2, invalidUrl: 3, other: 4 };

const encoder = new TextEncoder();
const decoder = new TextDecoder();

/** The control characters a view's strings may hold, which JSON can't, as `\u` escapes. */
const escapeControls = (json) =>
  json.replace(/[\u0000-\u001f]/g, (c) => "\\u" + c.charCodeAt(0).toString(16).padStart(4, "0"));

/** The numbers of the host's commands to its timeline (see its `Command`). */
const commandCodes = { count: 1, message: 2, answers: 3, model: 4, view: 5, pause: 6, show: 7, resume: 8, resumeFrom: 9, save: 10, carry: 11, timeline: 12 };

/**
 * Runs the program in `container`, an element the page owns, on a page titled and styled as its manifest's settings
 * say (see `dress`). Gives a promise that resolves to `{ code }` when the program ends, with `trap`, the trap's message,
 * if it trapped. In development, served by `nanyx run`, the app keeps a timeline, which `globalThis.nanyxTimeline`
 * asks for (see `timelineOf`), and keeps its model when the page reloads for a new build (see `reloadOnRebuild`).
 */
export async function start(container) {
  const base = new URL(".", import.meta.url);
  const program = await (await fetch(new URL("program.json", base))).json();
  const stylesheets = dress(program, base);
  // What the app keeps for the next build, asked for just before the page reloads, once there is an app to ask.
  const leaving = { save: async () => null };
  reloadOnRebuild(stylesheets, (replay) => leaving.save(replay));
  // Served by `nanyx run`, which answers the number of its build, the page is in development.
  const development = (await textOf(reloadPath)) !== null;
  if (!globalThis.crossOriginIsolated) {
    container.textContent =
      "This page has to be served cross-origin isolated, with the headers Cross-Origin-Opener-Policy: same-origin " +
      "and Cross-Origin-Embedder-Policy: require-corp, for the program to wait for events. `nanyx run` serves it so.";
    return { code: 1 };
  }
  const module = await WebAssembly.compileStreaming(fetch(new URL(program.module, base)));
  const shapes = shapesOf(module);
  // What the last build kept for this one, or else a saved timeline `nanyx run --replay` opens.
  const carried = development ? carriedFrom(shapes) ?? (await openedTimeline()) : undefined;
  const shared = new SharedArrayBuffer(header + textCapacity);
  const numbers = new Int32Array(shared, 0, 5);
  const answerText = new Uint8Array(shared, header, textCapacity);
  const worker = new Worker(new URL("nanyx-worker.js", base));

  /** Tells the program something it may be waiting for has happened, waking the worker if it waits. */
  const wake = () => {
    Atomics.add(numbers, 0, 1);
    Atomics.notify(numbers, 0);
  };

  /** Answers the worker's question with `first`, `second` and `third`, and wakes it. */
  const answer = (first, second, third = 0) => {
    Atomics.store(numbers, 2, first);
    Atomics.store(numbers, 3, second);
    Atomics.store(numbers, 4, third);
    Atomics.store(numbers, 1, 1);
    Atomics.notify(numbers, 1);
  };

  // The events that came, which the program takes one at a time, after it has drawn the view before them.
  const pending = [];
  // The commands to the timeline waiting for the program to take them, those it took and hasn't answered, in order,
  // and whether the app is paused, when an event goes nowhere.
  const commands = [];
  const asked = [];
  let paused = false;

  // An event an element's handler is for, with a key's name: queued, with a later input of the same element taking the
  // place of one still waiting, since it reads the element's value when it is given, and a key pressed again, as a
  // held key repeats, dropped while the same key of the same element is still waiting. While the app is paused, it is
  // dropped.
  const fire = (element, type, key = "") => {
    if (paused) return;
    if (pending.some((event) => event.element === element && event.type === type && (type === "input" || (keyTypes.has(type) && event.key === key)))) return;
    pending.push({ element, type, key });
    wake();
  };
  listenForKeys(container, fire);

  // The next pending event whose element is still drawn and still has a handler for it, as its handler's number, its
  // text, written for the worker, and its handler's scope; or -1 when there is none.
  const nextEvent = () => {
    while (pending.length > 0) {
      const { element, type, key } = pending.shift();
      const number = element.isConnected ? element.__nanyx?.events[type] : undefined;
      if (number === undefined) continue;
      const text = encoder.encode(type === "input" ? element.value ?? "" : key).subarray(0, textCapacity);
      answerText.set(text);
      return answer(number, text.length, element.__nanyx.scope);
    }
    answer(-1, 0);
  };

  // The requests the program started, by number: each one's `AbortController` while it is in flight, and its answer,
  // as the host reads it, once it has one. And the answer the program is reading.
  const requests = new Map();
  let reading;

  const send = async (request, wire) => {
    const controller = new AbortController();
    requests.set(request, { controller });
    const answered = await answerTo(wire, controller);
    // Forgotten meanwhile, as a request a cancelled task made is.
    if (requests.get(request)?.controller !== controller) return;
    requests.set(request, { answer: answered });
    wake();
  };

  let finish;
  const done = new Promise((resolve) => (finish = resolve));
  worker.onmessage = ({ data }) => {
    switch (data.kind) {
      case "render":
        patchChildren(container, [JSON.parse(escapeControls(data.view))], fire, 0);
        forgetUndrawnLazyParts();
        break;
      case "ask":
        switch (data.question) {
          case "event":
            nextEvent();
            break;
          case "command": {
            const command = commands.shift();
            if (command === undefined) answer(-1, 0);
            else {
              asked.push(command);
              answer(command.code, command.step);
            }
            break;
          }
          case "answer": {
            const answered = requests.get(data.request)?.answer;
            if (answered === undefined) answer(-1, 0);
            else {
              reading = { request: data.request, ...answered };
              answer(answered.bytes.length, answered.kind);
            }
            break;
          }
          case "answerPart": {
            const part = reading.bytes.subarray(data.offset, data.offset + textCapacity);
            answerText.set(part);
            answer(part.length, 0);
            break;
          }
        }
        break;
      case "fetch":
        send(data.request, data.wire);
        break;
      case "received":
        requests.delete(reading.request);
        reading = undefined;
        break;
      case "forget":
        requests.get(data.request)?.controller?.abort();
        requests.delete(data.request);
        break;
      case "answer": {
        const command = asked.shift();
        if (command?.code === commandCodes.pause || command?.code === commandCodes.show) paused = data.text.startsWith("paused") || data.text.startsWith("showing");
        if (command?.code === commandCodes.resume || command?.code === commandCodes.resumeFrom) paused = !data.text.startsWith("resumed");
        command?.resolve(data.text);
        break;
      }
      case "paused":
        paused = data.paused;
        break;
      case "note":
        console.warn(data.text);
        break;
      case "reloaded":
        console.info(`[reload] ${data.text}`);
        if (globalThis.nanyxTimeline) globalThis.nanyxTimeline.lastReload = data.text;
        fetch(reloadedPath, { method: "POST", body: data.text }).catch(() => {});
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
  if (development) {
    const send = (code, step) =>
      new Promise((resolve) => {
        commands.push({ code, step, resolve });
        wake();
      });
    globalThis.nanyxTimeline = timelineOf(send, shapes);
    relayTimeline(globalThis.nanyxTimeline);
    // The app writes its model and its messages, and the page keeps them, with the module's shapes, for the next build.
    leaving.save = async (replay) => {
      const saved = await Promise.race([send(commandCodes.save, 0), new Promise((resolve) => setTimeout(() => resolve(null), saveTimeout))]);
      if (saved === null || !saved.startsWith("(")) return;
      try {
        sessionStorage.setItem(carriedKey, JSON.stringify({ shapes, saved, replay }));
      } catch {
        // Too big for the page's storage: the next build starts from the first model.
      }
    };  }
  worker.postMessage({ module, shared, development, carried });
  return done;
}

/** Where the page keeps what the app wrote for the next build while it reloads, and how long it waits for it. */
const carriedKey = "nanyx.carried";
const saveTimeout = 2000;

/** The shape hashes `nanyx run` wrote into the module, its model's and its messages', one to a line. */
function shapesOf(module) {
  const [section] = WebAssembly.Module.customSections(module, "nanyx.shapes");
  return section === undefined ? [] : new TextDecoder().decode(section).split("\n");
}

/**
 * What the page kept of the last build when it reloaded, for the app to start from, as the host reads it:
 * `(mode=#same,saved=…)`, with `#same` where the model's shape hash is the same as this module's, `#changed` where it
 * isn't, and `#replay` where the page was asked to replay from the start. Undefined where it kept nothing.
 */
function carriedFrom(shapes) {
  const kept = sessionStorage.getItem(carriedKey);
  sessionStorage.removeItem(carriedKey);
  if (kept === null) return undefined;
  const last = JSON.parse(kept);
  const mode = last.replay ? "replay" : last.shapes[0] !== undefined && last.shapes[0] === shapes[0] ? "same" : "changed";
  return `(mode=#${mode},saved=${last.saved})`;
}

/** What a saved timeline's file says it is, and the version of its layout. */
const timelineFormat = "nanyx-timeline";
const timelineVersion = 1;

/** Where `nanyx run --replay <file>` gives the page the timeline it opens, which it has checked fits this build. */
const openedPath = "/__nanyx/opened";

/**
 * The saved timeline `nanyx run --replay` opens, for the app to start from, as the host reads it: `(mode=#opened,saved=…)`,
 * whose messages it replays from the first model before it pauses at the last step. Undefined where none is opened.
 */
async function openedTimeline() {
  const text = await textOf(openedPath);
  if (text === null || text === "") return undefined;
  return `(mode=#opened,saved=${JSON.parse(text).saved})`;
}

/**
 * The timeline's commands, each a promise of the host's answer, which `send` gives it: how many steps there are; a
 * step's message, what its effects were answered with and its model, as `dbg` writes them; its model's view, as the page
 * draws it; to pause the app, pause it showing a step, and resume it from where it was or from a step, dropping the
 * steps after it; to reload the page replaying the app's messages from the first model, even when its model's type is
 * unchanged; to save the timeline, the file's text, its messages and their effects' answers as the host writes them,
 * with the module's `shapes`, or to download that file; and a step to debug, its model before and its message as
 * `browser.carry` writes them, with what its effects were answered with, which `nanyx run --debug --step` runs
 * `update` on. A step is numbered from 0, the first model's. Each answer says what went wrong, for a step there isn't.
 * `lastReload` is what the page's last reload did, as `nanyx run` prints it: `Kept the model`.
 */
function timelineOf(send, shapes) {
  return {
    count: async () => Number(await send(commandCodes.count, 0)),
    message: (step) => send(commandCodes.message, step),
    answers: (step) => send(commandCodes.answers, step),
    model: (step) => send(commandCodes.model, step),
    view: async (step) => {
      const text = await send(commandCodes.view, step);
      return text.startsWith("[") || text.startsWith('"') ? JSON.parse(escapeControls(text)) : text;
    },
    pause: () => send(commandCodes.pause, 0),
    show: (step) => send(commandCodes.show, step),
    resume: () => send(commandCodes.resume, 0),
    resumeFrom: (step) => send(commandCodes.resumeFrom, step),
    carry: (step) => send(commandCodes.carry, step),
    replayFromStart: () => fetch(replayPath, { method: "POST" }).then(() => undefined),
    save: async () => JSON.stringify({ format: timelineFormat, version: timelineVersion, shapes, saved: await send(commandCodes.timeline, 0) }, null, 2),
    download: async function (name = "timeline.nyxtimeline") {
      const link = document.createElement("a");
      link.href = URL.createObjectURL(new Blob([await this.save()], { type: "application/json" }));
      link.download = name;
      link.click();
      URL.revokeObjectURL(link.href);
    },
    lastReload: null,
  };
}

/** Where `nanyx run` relays the editor's commands for the timeline: the page asks for the next, and sends its answer. */
const nextCommandPath = "/__nanyx/timeline/next";
const answerPath = "/__nanyx/timeline/answer";

/**
 * Runs the commands the editor's Timeline view sends `timeline`, which `nanyx run` relays, since the editor can't reach
 * the page: asks the server for the next, which it waits a while to give, runs it, and sends back its answer, for as long
 * as the page is open. A command is a line of its name and a step, `model 3`, and a view is answered as its JSON.
 */
async function relayTimeline(timeline) {
  const pause = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));
  const run = async (name, step) => {
    switch (name) {
      case "count":
        return String(await timeline.count());
      case "view":
        return JSON.stringify(await timeline.view(step));
      case "message":
      case "answers":
      case "model":
      case "show":
      case "resumeFrom":
      case "carry":
        return timeline[name](step);
      case "pause":
      case "resume":
      case "save":
        return timeline[name]();
      default:
        return `There is no command ${name}`;
    }
  };
  for (;;) {
    let response;
    try {
      response = await fetch(nextCommandPath, { cache: "no-store" });
    } catch {
      await pause(1000);
      continue;
    }
    // No command came while the server waited; anything else is a server that doesn't relay, asked again later.
    if (response.status === 204) continue;
    if (response.status !== 200) {
      await pause(5000);
      continue;
    }
    const text = await response.text();
    const lineEnd = text.indexOf("\n");
    const [name, step] = text.slice(lineEnd + 1).trim().split(" ");
    let answer;
    try {
      answer = await run(name, Number(step ?? 0));
    } catch (error) {
      answer = String(error);
    }
    await fetch(answerPath, { method: "POST", body: `${text.slice(0, lineEnd)}\n${answer}` }).catch(() => {});
  }
}

/**
 * The request `wire` says, written as `nanyx.http`'s `wire` writes one, sent with `fetch`, and its answer: a response,
 * written the same way, or why there is none, as `{ kind, bytes }`. A URL that isn't absolute is read against the
 * page's, so a program can ask its own server for `/todos`. `controller` aborts it.
 */
async function answerTo(wire, controller) {
  // The request's lines are UTF-8, each ended by a newline: its method, URL, timeout, the number of headers and each
  // header's name and value. Its body is the bytes after them.
  const lines = [];
  let at = 0;
  while (lines.length < 4 || lines.length < 4 + 2 * Number(lines[3])) {
    const end = wire.indexOf(10, at);
    if (end < 0) break;
    lines.push(decoder.decode(wire.subarray(at, end)));
    at = end + 1;
  }
  const [method, url, timeout, count] = lines;
  const headers = new Headers();
  for (let i = 0; i < Number(count); i++) headers.append(lines[4 + 2 * i], lines[5 + 2 * i]);
  const body = wire.subarray(at);
  const failed = (kind, text = "") => ({ kind, bytes: encoder.encode(text) });
  let target;
  try {
    target = new URL(url, location.href);
  } catch {
    return failed(answerKind.invalidUrl);
  }
  if (target.protocol !== "http:" && target.protocol !== "https:") return failed(answerKind.invalidUrl);
  const signals = [controller.signal];
  if (Number(timeout) > 0) signals.push(AbortSignal.timeout(Number(timeout)));
  try {
    const response = await fetch(target, {
      method,
      headers,
      body: method === "GET" || method === "HEAD" ? undefined : body,
      signal: AbortSignal.any(signals),
    });
    const received = new Uint8Array(await response.arrayBuffer());
    const named = [...response.headers];
    const written = named.map(([name, value]) => `${name}\n${value}\n`).join("");
    const head = encoder.encode(`${response.status}\n${named.length}\n${written}`);
    const answer = new Uint8Array(head.length + received.length);
    answer.set(head);
    answer.set(received, head.length);
    return { kind: answerKind.response, bytes: answer };
  } catch (error) {
    if (error?.name === "TimeoutError") return failed(answerKind.timeout);
    if (error instanceof TypeError) return failed(answerKind.connectionFailed, error.message);
    return failed(answerKind.other, String(error));
  }
}

/**
 * Gives the page what the program's manifest says of it, in the host's settings in `program.json`: its title, or the
 * program's name, and a `<link>` to each of its stylesheets, which are files beside the page, as a package's `static`
 * directory puts them. Gives the links.
 */
function dress(program, base) {
  const settings = program.settings ?? {};
  document.title = settings.title || program.module.replace(/\.wasm$/, "");
  return (settings.stylesheets ?? []).map((path) => {
    const link = document.createElement("link");
    link.rel = "stylesheet";
    link.href = new URL(path, base).href;
    document.head.append(link);
    return link;
  });
}

/** Where `nanyx run` answers the number of the build it serves, which goes up each time it builds the program again. */
const reloadPath = "/__nanyx/reload";

/** Where `nanyx run` answers how many times the page has been asked to replay from the start, and is asked again. */
const replayPath = "/__nanyx/replay";

/** Where the page tells `nanyx run` what its last reload did. */
const reloadedPath = "/__nanyx/reloaded";

/** The text of `url`, as it is now, or null where it can't be read. */
async function textOf(url) {
  try {
    const response = await fetch(url, { cache: "no-store" });
    return response.ok ? await response.text() : null;
  } catch {
    return null;
  }
}

/**
 * Reloads the page when `nanyx run` has built the program again: asks for the build's number twice a second, and
 * reloads when it changes, once `save`, given whether to replay, has kept what the app carries to the next build. It
 * reloads the same way, replaying, when the number of times it has been asked to replay from the start changes. A
 * stylesheet of `stylesheets`, the page's links, whose text changed is loaded again in its place, so the page is
 * restyled and the app keeps its model. Served any other way, nothing answers there, and the page never asks again.
 */
async function reloadOnRebuild(stylesheets, save) {
  const ask = async (path) => (await textOf(path))?.trim() ?? null;
  const served = await ask(reloadPath);
  if (served === null) return;
  const replays = await ask(replayPath);
  const sheets = await Promise.all(stylesheets.map(async (link) => ({ link, url: link.href, text: await textOf(link.href) })));
  let leaving = false;
  setInterval(async () => {
    if (leaving) return;
    const now = await ask(reloadPath);
    const replaysNow = await ask(replayPath);
    const replay = replaysNow !== null && replaysNow !== replays;
    if (replay || (now !== null && now !== served)) {
      leaving = true;
      await save(replay);
      return location.reload();
    }
    for (const sheet of sheets) {
      const text = await textOf(sheet.url);
      if (text === null || text === sheet.text) continue;
      sheet.text = text;
      sheet.link.href = `${sheet.url}?${Date.now()}`;
    }
  }, 500);
}

/** The events of keys, which the document hears for the app's elements (see `listenForKeys`). */
const keyTypes = new Set(["keydown", "keyup"]);

/** The events of a pointer pressed and let go, which `listenForPointer` hears. */
const pointerTypes = new Set(["pointerdown", "pointerup"]);

/**
 * Hears a pointer pressed on `node` (`pointerdown`) or let go (`pointerup`), and gives `fire` each one. A pointer lets
 * go when it is lifted, when the browser cancels it, or when it leaves the node, so that a finger dragged off a button
 * lets it go; and only a pointer pressed on the node lets go of it, so a mouse passing over gives nothing. The first
 * pointer listener on a node also keeps a touch on it from scrolling or zooming the page, or opening its menu when held,
 * as a game's on-screen pad wants.
 */
function listenForPointer(node, type, fire) {
  if (node.__pressed === undefined) {
    node.__pressed = new Set();
    // A touch is captured by the element it started on, which would hear no `pointerleave` till it lifts.
    node.addEventListener("pointerdown", (event) => {
      node.__pressed.add(event.pointerId);
      if (node.hasPointerCapture(event.pointerId)) node.releasePointerCapture(event.pointerId);
    });
    node.addEventListener("touchstart", (event) => event.preventDefault(), { passive: false });
    node.addEventListener("contextmenu", (event) => event.preventDefault());
  }
  if (type === "pointerdown") {
    node.addEventListener("pointerdown", () => fire(node, type));
    return;
  }
  const letGo = (event) => {
    if (node.__pressed.delete(event.pointerId)) fire(node, type);
  };
  for (const ending of ["pointerup", "pointercancel", "pointerleave"]) node.addEventListener(ending, letGo);
}

/** The keys that scroll the page, as `KeyboardEvent.key` names them. */
const scrollingKeys = new Set([" ", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "PageUp", "PageDown", "Home", "End"]);

/** Whether `element` does something of its own with the keys that scroll: a field, a button, a link or editable text. */
const usesKeys = (element) =>
  element instanceof Element &&
  (["INPUT", "TEXTAREA", "SELECT", "BUTTON"].includes(element.tagName) || (element.tagName === "A" && element.hasAttribute("href")) || element.isContentEditable);

/**
 * Hears the keys pressed and let go on the page, and gives `fire` each one the app has a handler for: the handler's
 * element is the nearest to the focus, from the focused element out to `container`'s, or, when the focus is outside
 * the app, as it is on the page's body when nothing has it, the view's outermost element, if it has a handler. The
 * page doesn't scroll for a key that scrolls it that a handler hears, unless the focus is on an element that uses the
 * key (see `usesKeys`) or Ctrl, Alt or Meta is held, so a game's arrows and space bar move it and not the page. Every
 * other key does what it always does.
 */
function listenForKeys(container, fire) {
  const hear = (event) => {
    const target = event.target instanceof Node && container.contains(event.target) ? event.target : container.firstChild;
    let element = target;
    while (element && element !== container && element.__nanyx?.events[event.type] === undefined) element = element.parentNode;
    if (!element || element === container) return;
    if (scrollingKeys.has(event.key) && !usesKeys(event.target) && !event.ctrlKey && !event.altKey && !event.metaKey) event.preventDefault();
    fire(element, event.type, event.key);
  };
  for (const type of keyTypes) document.addEventListener(type, hear);
}

/**
 * The lazy parts the page has drawn, by key: each part's node, which a `["same", key]` view keeps as it is, wherever it
 * is in the view, as a keyed element is kept.
 */
const lazyParts = new Map();

/** Forgets the lazy parts no longer in the page, which the next view can't have kept. */
function forgetUndrawnLazyParts() {
  for (const [key, node] of lazyParts) if (!node.isConnected) lazyParts.delete(key);
}

/** Whether `view` is a lazy part, drawn, `["lazy", key, scope, part]`, or kept, `["same", key]`. */
const isLazy = (view) =>
  Array.isArray(view) && ((view[0] === "lazy" && view.length === 4) || (view[0] === "same" && view.length === 2));

/** The key a lazy part of `key` is known by among its siblings, apart from any element's. */
const lazyKey = (key) => "\u0000lazy:" + key;

/** The key of `view` among its siblings: its element's, if it is an element that has one, or its lazy part's. */
const keyOf = (view) => (isLazy(view) ? lazyKey(view[1]) : Array.isArray(view) ? view[4] : null);

/** The key of `node` among its siblings: its element's key, or its lazy part's. */
const nodeKey = (node) => (node.__lazyKey !== undefined ? lazyKey(node.__lazyKey) : node.__nanyx?.key);

/** Whether the node `node` can be patched to `view`: the same kind of node, the same tag, and the same key. */
function fits(node, view) {
  if (typeof view === "string") return node.nodeType === Node.TEXT_NODE;
  return node.nodeType === Node.ELEMENT_NODE && node.__nanyx?.tag === view[0] && node.__nanyx.key === view[4];
}

/**
 * Makes the children of `parent` `views`, whose handlers are in the scope `scope`: a child with a key is the element of
 * that key, wherever it was; one without is the next unkeyed node that fits it; and the rest are made, then each is put
 * in its place. A lazy part is its own node, wherever it was (see `lazyPart`). Nodes left over go.
 */
function patchChildren(parent, views, fire, scope) {
  const keyed = new Map();
  const unkeyed = [];
  for (const node of parent.childNodes) {
    const key = nodeKey(node);
    if (key !== undefined && key !== null) keyed.set(key, node);
    else unkeyed.push(node);
  }
  let next = 0;
  const wanted = views.map((view) => {
    if (isLazy(view)) return lazyPart(view, fire);
    const key = keyOf(view);
    let node = key !== null ? keyed.get(key) : unkeyed[next];
    if (key !== null) keyed.delete(key);
    else if (node !== undefined) next++;
    if (node === undefined || !fits(node, view)) return create(view, fire, scope);
    return patch(node, view, fire, scope);
  });
  wanted.forEach((node, index) => {
    const there = parent.childNodes[index];
    if (there !== node) parent.insertBefore(node, there ?? null);
  });
  while (parent.childNodes.length > wanted.length) parent.removeChild(parent.lastChild);
}

/**
 * The node of the lazy part `view`: one kept, `["same", key]`, is the node the page drew it as, untouched, with no
 * parsing or walking of what is in it; one drawn, `["lazy", key, scope, part]`, is that node patched to the part, or a
 * new one, with its handlers in the part's own scope.
 */
function lazyPart(view, fire) {
  const [kind, key] = view;
  const drawn = lazyParts.get(key);
  if (kind === "same") {
    if (drawn !== undefined) return drawn;
    console.error(`The lazy part "${key}" was to be kept, but the page has none`);
    return document.createTextNode("");
  }
  const [, , partScope, part] = view;
  const node = drawn !== undefined && fits(drawn, part) ? patch(drawn, part, fire, partScope) : create(part, fire, partScope);
  node.__lazyKey = key;
  lazyParts.set(key, node);
  return node;
}

/** A new node of `view`, whose handlers are in the scope `scope`. */
function create(view, fire, scope) {
  if (typeof view === "string") return document.createTextNode(view);
  const element = document.createElement(view[0]);
  element.__nanyx = { tag: view[0], key: view[4], properties: [], flags: [], events: {}, scope };
  return patch(element, view, fire, scope);
}

/** `node`, made to show `view`, which it fits, with its handlers in the scope `scope`. */
function patch(node, view, fire, scope) {
  if (typeof view === "string") {
    if (node.data !== view) node.data = view;
    return node;
  }
  const [, properties, flags, style, , events, children] = view;
  const state = node.__nanyx;
  state.scope = scope;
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
    if (!(type in state.events) && !keyTypes.has(type)) {
      if (pointerTypes.has(type)) listenForPointer(node, type, fire);
      else node.addEventListener(type, () => fire(node, type));
    }
  }
  // A listener stays once added; with no number for its event, firing it gives nothing.
  for (const type of Object.keys(state.events)) {
    if (numbers[type] === undefined) numbers[type] = undefined;
  }
  state.properties = properties;
  state.flags = flags;
  state.events = numbers;
  patchChildren(node, children, fire, scope);
  return node;
}
