// The worker's side of the browser host's runner: it runs the program, which was built with its start exported
// (`start = #exported` in the host's manifest), and implements the host's imports, `nanyx:browser`. The program gives
// the page each view through `render`, and waits in `nextEvent` until the page says which handler fired: the page
// writes the handler's number, and the event's text, into `shared`, a `SharedArrayBuffer`, and wakes the worker with
// `Atomics.notify`.

/** Where the numbers start in `shared`: whether an event waits, its handler's number, and its text's length in bytes. */
const header = 12;

/** Thrown by `proc_exit`, so that the program unwinds to the code that called its start. */
class Exit {
  constructor(code) {
    this.code = code;
  }
}

const decoder = new TextDecoder();

function imports(memory, shared) {
  const numbers = new Int32Array(shared, 0, 3);
  // The module's memory, read afresh each time, since it can grow.
  const bytes = (address, length) => new Uint8Array(memory().buffer, address, length);
  const text = (address, length) => decoder.decode(bytes(address, length));
  const started = performance.now();
  // What `sleep` waits on: nothing ever wakes it, so it waits for its timeout.
  const never = new Int32Array(new SharedArrayBuffer(4));
  return {
    "nanyx:browser": {
      render: (address, length) => postMessage({ kind: "render", view: text(address, length) }),
      nextEvent: () => {
        Atomics.wait(numbers, 0, 0);
        Atomics.store(numbers, 0, 0);
        return Atomics.load(numbers, 1);
      },
      eventTextLength: () => Atomics.load(numbers, 2),
      takeEventText: (address) => {
        const length = Atomics.load(numbers, 2);
        bytes(address, length).set(new Uint8Array(shared, header, length));
      },
      randomBits: () => crypto.getRandomValues(new BigInt64Array(1))[0],
      now: () => BigInt(Date.now()),
      ticks: () => BigInt(Math.floor(performance.now() - started)),
      sleep: (milliseconds) => {
        Atomics.wait(never, 0, 0, milliseconds);
      },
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

onmessage = async ({ data: { module, shared } }) => {
  let instance;
  try {
    instance = await WebAssembly.instantiate(module, imports(() => instance.exports.memory, shared));
    instance.exports.__nanyx_start();
    postMessage({ kind: "exit", code: 0 });
  } catch (error) {
    if (error instanceof Exit) postMessage({ kind: "exit", code: error.code });
    else postMessage({ kind: "exit", code: 1, trap: String(error) });
  }
};
