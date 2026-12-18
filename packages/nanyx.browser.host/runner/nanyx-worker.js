// The worker's side of the browser host's runner: it runs the program, which was built with its start exported
// (`start = #exported` in the host's manifest), and implements the host's imports, `nanyx:browser`.
//
// The program blocks the worker while it waits, in `Atomics.wait`, so the worker's own event loop never runs: what it
// waits for, an event, a request's answer or a timer, is the page's to do. `shared`, a `SharedArrayBuffer` the page
// gave it, holds, as `Int32`s:
//
//   0. a counter the page adds one to, and wakes the worker on, whenever something the program may be waiting for has
//      happened: an event, or a request's answer;
//   1. whether the page has answered the worker's last question (see `ask`);
//   2, 3, 4. the page's answer, up to three numbers;
//
// and from `header` on, the text of an answer, up to `textCapacity` bytes.
//
// The program asks the page for an event, a request's answer and its bytes with `ask`: the worker posts the question
// and waits until the page has written the answer and set the flag. The page answers at once, so that wait is short.
// In development, served by `nanyx run`, it asks for the page's commands to its timeline the same way, and gives the
// answers back as messages (see the host's `Command`).
//
// In development it also keeps what the host's effects answered with while `update` runs, as JSON, a list of
// `["random", bits]`, `["now", milliseconds]`, `["ticks", milliseconds]` and `["http", "METHOD url", kind, answer]`,
// the answer's bytes in base64, which the host keeps with the step. A reload that replays the timeline gives each step's back (`replayBegin`), and the
// effects are answered from it, in order, until one asks for what the next isn't, from which they go on live; the host
// reads where that was (`replayEnd`).

/** Where the answer's text starts in `shared`, after its numbers, and how much of it fits. */
const header = 20;
const textCapacity = 64 * 1024;

/** Thrown by `proc_exit`, so that the program unwinds to the code that called its start. */
class Exit {
  constructor(code) {
    this.code = code;
  }
}

const decoder = new TextDecoder();

/** `bytes` in base64, as a recorded answer keeps them. */
function base64Of(bytes) {
  let binary = "";
  for (let at = 0; at < bytes.length; at += 0x8000) binary += String.fromCharCode(...bytes.subarray(at, at + 0x8000));
  return btoa(binary);
}

/** The bytes `text`, base64, holds. */
function bytesOfBase64(text) {
  return Uint8Array.from(atob(text), (c) => c.charCodeAt(0));
}

function imports(memory, shared, development, carried) {
  const numbers = new Int32Array(shared, 0, 5);
  const answerText = new Uint8Array(shared, header, textCapacity);
  // The module's memory, read afresh each time, since it can grow.
  const bytes = (address, length) => new Uint8Array(memory().buffer, address, length);
  const text = (address, length) => decoder.decode(bytes(address, length));
  const started = performance.now();

  /** Asks the page `question`, and waits for its answer, the numbers it gives back. */
  const ask = (question) => {
    Atomics.store(numbers, 1, 0);
    postMessage({ kind: "ask", ...question });
    Atomics.wait(numbers, 1, 0);
    return [Atomics.load(numbers, 2), Atomics.load(numbers, 3), Atomics.load(numbers, 4)];
  };

  // The page's counter as the program last saw it, and the numbers of the tasks `later` started that have finished,
  // in the order they did, which the program takes one at a time.
  let seen = 0;
  const finished = [];
  // The requests the program has started, by number, and the length of the event text the page last gave, with the
  // scope of its handler: 0 outside every lazy part of the view, else the part's.
  let nextRequest = 0;
  let eventTextLength = 0;
  let eventScope = 0;
  // The step of the command the page last gave, and whether the app is paused, when a task that finishes is held.
  let commandStep = 0;
  let paused = false;
  // What the host's effects answered with while `update` runs, in development, as `dbg` writes them and as a replay
  // reads them, and the text the host takes next (see `keep`).
  let answering = false;
  let told = [];
  let raw = [];
  let kept = new Uint8Array();
  /** Keeps `text` for the host to take, and gives its length in bytes. */
  const keep = (text) => {
    kept = new TextEncoder().encode(text);
    return kept.length;
  };
  // While a step is replayed, the answers left to give, and where the new code first asked for one they don't have.
  let replay = null;
  let divergence = "";
  // The answers a replay gave requests, by number, and the request whose answer the program is reading, with its
  // `METHOD url`.
  const replayedRequests = new Map();
  const requestLines = new Map();
  let polled;
  /** The next answer of the replay, if it is of `kind` and `matches` it; else where the replay went live. */
  const replayed = (kind, call, matches = () => true) => {
    if (replay === null || divergence !== "") return undefined;
    const next = replay[0];
    if (next !== undefined && next[0] === kind && matches(next)) return replay.shift();
    divergence = next === undefined ? `${call} is past the recording` : `${call} differs`;
    replay = null;
    return undefined;
  };
  /** `value`, an effect's answer of `kind`, kept for a replay while `update` runs. */
  const recorded = (kind, value) => {
    if (answering) raw.push([kind, String(value)]);
    return value;
  };

  return {
    "nanyx:browser": {
      render: (address, length) => postMessage({ kind: "render", view: text(address, length) }),
      // The host's wait: it gives back at once when something has happened since the program last looked, or a task
      // has finished, and otherwise waits for the page, for `timeout` milliseconds, or for good with -1.
      wait: (timeout) => {
        if (finished.length > 0 && !paused) return;
        const now = Atomics.load(numbers, 0);
        if (now === seen) Atomics.wait(numbers, 0, seen, timeout < 0 ? Infinity : timeout);
        seen = Atomics.load(numbers, 0);
      },
      nextEvent: () => {
        const [number, length, scope] = ask({ question: "event" });
        eventTextLength = length;
        eventScope = scope;
        return number;
      },
      eventScope: () => eventScope,
      eventTextLength: () => eventTextLength,
      takeEventText: (address) => bytes(address, eventTextLength).set(answerText.subarray(0, eventTextLength)),
      taskFinished: (number) => {
        finished.push(number);
      },
      finishedTask: () => (finished.length > 0 ? finished.shift() : -1),
      // A request a replay answers is never sent: its answer is there at once.
      fetchStart: (address, length) => {
        const request = nextRequest++;
        // The request's bytes, its body among them, which the page sends as they are; its first lines are its method and URL.
        const wire = bytes(address, length).slice();
        const [method, url] = decoder.decode(wire).split("\n");
        const line = `${method} ${url}`;
        requestLines.set(request, line);
        const answer = replayed("http", `Http ${line}`, (next) => next[1] === line);
        if (answer !== undefined) replayedRequests.set(request, { kind: answer[2], bytes: bytesOfBase64(answer[3]) });
        else postMessage({ kind: "fetch", request, wire });
        return request;
      },
      // -1 while the request is in flight; once it is answered, the answer's length, with its kind written at `kind`.
      fetchPoll: (request, kind) => {
        const given = replayedRequests.get(request);
        const [length, answered] = given !== undefined ? [given.bytes.length, given.kind] : ask({ question: "answer", request });
        if (length >= 0) {
          new DataView(memory().buffer).setInt32(kind, answered, true);
          polled = { request, kind: answered };
        }
        return length;
      },
      fetchForget: (request) => {
        requestLines.delete(request);
        if (!replayedRequests.delete(request)) postMessage({ kind: "forget", request });
      },
      // Copies the answer of the request last polled into the module's memory at `address`, a part at a time.
      fetchReceive: (address) => {
        const given = replayedRequests.get(polled.request);
        let offset = 0;
        if (given !== undefined) {
          bytes(address, given.bytes.length).set(given.bytes);
          offset = given.bytes.length;
          replayedRequests.delete(polled.request);
        } else {
          for (;;) {
            const [count] = ask({ question: "answerPart", offset });
            bytes(address + offset, count).set(answerText.subarray(0, count));
            offset += count;
            if (count < textCapacity) break;
          }
          postMessage({ kind: "received" });
        }
        if (answering) raw.push(["http", requestLines.get(polled.request), polled.kind, base64Of(bytes(address, offset))]);
        requestLines.delete(polled.request);
      },
      development: () => (development ? 1 : 0),
      nextCommand: () => {
        const [code, step] = ask({ question: "command" });
        commandStep = step;
        return code;
      },
      commandStep: () => commandStep,
      answerCommand: (address, length) => postMessage({ kind: "answer", text: text(address, length) }),
      note: (address, length) => postMessage({ kind: "note", text: text(address, length) }),
      // The page is told too, which drops the events that come while the app is paused, as one opened from a file is.
      paused: (flag) => {
        paused = flag !== 0;
        postMessage({ kind: "paused", paused });
      },
      answersBegin: () => {
        answering = true;
        told = [];
        raw = [];
      },
      answered: (address, length) => {
        if (answering) told.push(text(address, length));
      },
      answersEnd: () => {
        answering = false;
        return keep(told.join("\n"));
      },
      rawAnswers: () => keep(JSON.stringify(raw)),
      takeKept: (address) => bytes(address, kept.length).set(kept),
      // What the page kept of the last build when it reloaded for this one, or -1 when it kept nothing.
      carried: () => (carried === undefined ? -1 : keep(carried)),
      replayBegin: (address, length) => {
        replay = JSON.parse(text(address, length));
        divergence = "";
      },
      replayEnd: () => {
        replay = null;
        return keep(divergence);
      },
      replaying: () => (replay !== null && divergence === "" ? 1 : 0),
      reloaded: (address, length) => postMessage({ kind: "reloaded", text: text(address, length) }),
      randomBits: () => recorded("random", BigInt(replayed("random", "Random.bits()")?.[1] ?? crypto.getRandomValues(new BigInt64Array(1))[0])),
      now: () => recorded("now", BigInt(replayed("now", "Clock.now()")?.[1] ?? Date.now())),
      // The clock's `ticks`, which a replay answers, and the host's own, which its `sleep` waits by.
      clockTicks: () => recorded("ticks", BigInt(replayed("ticks", "Clock.ticks()")?.[1] ?? Math.floor(performance.now() - started))),
      ticks: () => BigInt(Math.floor(performance.now() - started)),
    },
    // The runtime's own code writes `dbg`, a deferred error's or a crash's message, and exits, through these two.
    wasi_snapshot_preview1: {
      fd_write: (fd, iovs, count, written) => {
        const view = new DataView(memory().buffer);
        let total = 0;
        let out = "";
        for (let i = 0; i < count; i++) {
          const address = view.getUint32(iovs + i * 8, true);
          const length = view.getUint32(iovs + i * 8 + 4, true);
          out += text(address, length);
          total += length;
        }
        view.setUint32(written, total, true);
        postMessage({ kind: fd === 1 ? "stdout" : "stderr", text: out });
        return 0;
      },
      proc_exit: (code) => {
        throw new Exit(code);
      },
    },
  };
}

onmessage = async ({ data: { module, shared, development, carried } }) => {
  let instance;
  try {
    instance = await WebAssembly.instantiate(module, imports(() => instance.exports.memory, shared, development, carried));
    instance.exports.__nanyx_start();
    postMessage({ kind: "exit", code: 0 });
  } catch (error) {
    if (error instanceof Exit) postMessage({ kind: "exit", code: error.code });
    else postMessage({ kind: "exit", code: 1, trap: String(error) });
  }
};
