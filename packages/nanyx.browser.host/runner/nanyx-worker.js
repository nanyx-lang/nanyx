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
//   2, 3. the page's answer, two numbers;
//
// and from `header` on, the text of an answer, up to `textCapacity` bytes.
//
// The program asks the page for an event, a request's answer and its bytes with `ask`: the worker posts the question
// and waits until the page has written the answer and set the flag. The page answers at once, so that wait is short.
// In development, served by `nanyx run`, it asks for the page's commands to its timeline the same way, and gives the
// answers back as messages (see the host's `Command`).

/** Where the answer's text starts in `shared`, after its numbers, and how much of it fits. */
const header = 16;
const textCapacity = 64 * 1024;

/** Thrown by `proc_exit`, so that the program unwinds to the code that called its start. */
class Exit {
  constructor(code) {
    this.code = code;
  }
}

const decoder = new TextDecoder();

function imports(memory, shared, development) {
  const numbers = new Int32Array(shared, 0, 4);
  const answerText = new Uint8Array(shared, header, textCapacity);
  // The module's memory, read afresh each time, since it can grow.
  const bytes = (address, length) => new Uint8Array(memory().buffer, address, length);
  const text = (address, length) => decoder.decode(bytes(address, length));
  const started = performance.now();

  /** Asks the page `question`, and waits for its answer, the two numbers it gives back. */
  const ask = (question) => {
    Atomics.store(numbers, 1, 0);
    postMessage({ kind: "ask", ...question });
    Atomics.wait(numbers, 1, 0);
    return [Atomics.load(numbers, 2), Atomics.load(numbers, 3)];
  };

  // The page's counter as the program last saw it, and the numbers of the tasks `later` started that have finished,
  // in the order they did, which the program takes one at a time.
  let seen = 0;
  const finished = [];
  // The requests the program has started, by number, and the length of the event text the page last gave.
  let nextRequest = 0;
  let eventTextLength = 0;
  // The step of the command the page last gave, and whether the app is paused, when a task that finishes is held.
  let commandStep = 0;
  let paused = false;
  // What the host's effects answered with while `update` runs, in development, and the text of the last `update`'s.
  let answering = false;
  let told = [];
  let kept = new Uint8Array();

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
        const [number, length] = ask({ question: "event" });
        eventTextLength = length;
        return number;
      },
      eventTextLength: () => eventTextLength,
      takeEventText: (address) => bytes(address, eventTextLength).set(answerText.subarray(0, eventTextLength)),
      taskFinished: (number) => {
        finished.push(number);
      },
      finishedTask: () => (finished.length > 0 ? finished.shift() : -1),
      fetchStart: (address, length) => {
        const request = nextRequest++;
        postMessage({ kind: "fetch", request, wire: text(address, length) });
        return request;
      },
      // -1 while the request is in flight; once it is answered, the answer's length, with its kind written at `kind`.
      fetchPoll: (request, kind) => {
        const [length, answered] = ask({ question: "answer", request });
        if (length >= 0) new DataView(memory().buffer).setInt32(kind, answered, true);
        return length;
      },
      fetchForget: (request) => postMessage({ kind: "forget", request }),
      // Copies the answer of the request last polled into the module's memory at `address`, a part at a time.
      fetchReceive: (address) => {
        let offset = 0;
        for (;;) {
          const [count] = ask({ question: "answerPart", offset });
          bytes(address + offset, count).set(answerText.subarray(0, count));
          offset += count;
          if (count < textCapacity) break;
        }
        postMessage({ kind: "received" });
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
      paused: (flag) => {
        paused = flag !== 0;
      },
      answersBegin: () => {
        answering = true;
        told = [];
      },
      answered: (address, length) => {
        if (answering) told.push(text(address, length));
      },
      answersEnd: () => {
        answering = false;
        kept = new TextEncoder().encode(told.join("\n"));
        return kept.length;
      },
      takeAnswers: (address) => bytes(address, kept.length).set(kept),
      randomBits: () => crypto.getRandomValues(new BigInt64Array(1))[0],
      now: () => BigInt(Date.now()),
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

onmessage = async ({ data: { module, shared, development } }) => {
  let instance;
  try {
    instance = await WebAssembly.instantiate(module, imports(() => instance.exports.memory, shared, development));
    instance.exports.__nanyx_start();
    postMessage({ kind: "exit", code: 0 });
  } catch (error) {
    if (error instanceof Exit) postMessage({ kind: "exit", code: error.code });
    else postMessage({ kind: "exit", code: 1, trap: String(error) });
  }
};
