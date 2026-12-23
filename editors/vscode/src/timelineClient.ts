import * as http from "http";

/**
 * Commands for a browser app's timeline, sent to the server `nanyx run` serves it from, which relays them to the app's
 * page, where the timeline is, and its answers back (`SiteServer` in the compiler's runtime): the editor can't reach the
 * page, but both can reach the server.
 */

/** Where the server relays the editor's commands. */
export const timelinePath = "/__nanyx/timeline";

/** Where the server is asked to have the app's page replay its messages from the start (`SiteServer.replayPath`). */
export const replayPath = "/__nanyx/replay";

/** The address the browser host serves an app at unless its manifest gives another port. */
export const defaultAddress = "http://localhost:3000/";

/** What a command was answered with: the page's answer, or why there is none, as when no page of the app is open. */
export type Answer = { ok: true; text: string } | { ok: false; reason: string };

/** The address `nanyx run` says it serves an app at in a line it writes, `Serving http://localhost:3000/ (…)`, if it says one. */
export function servedAddress(line: string): string | undefined {
  return /^Serving (http:\/\/\S+?\/?)[ ,]/.exec(line)?.[1];
}

/** The command `name` for step `step`, as the relay passes it to the page: `model 3`, or `count`. */
export function commandLine(name: string, step?: number): string {
  return step === undefined ? name : `${name} ${step}`;
}

/** Sends the command `line` to the app served at `address`, and gives what its page answered. */
export function send(address: string, line: string): Promise<Answer> {
  return post(address, timelinePath, line);
}

/**
 * Asks the server of the app served at `address` to have its page reload, replaying the app's messages from the first model even
 * when its model's type is unchanged; gives how many times it has been asked, or why it couldn't be.
 */
export function replayFromStart(address: string): Promise<Answer> {
  return post(address, replayPath, "");
}

/** Posts `body` to `path` of the server at `address`, and gives its answer. */
function post(address: string, path: string, body: string): Promise<Answer> {
  return new Promise((resolve) => {
    let url: URL;
    try {
      url = new URL(path, address);
    } catch {
      return resolve({ ok: false, reason: `${address} isn't an address` });
    }
    const request = http.request(url, { method: "POST", headers: { "Content-Type": "text/plain; charset=utf-8" }, timeout: 15000 }, (response) => {
      let text = "";
      response.setEncoding("utf8");
      response.on("data", (chunk: string) => (text += chunk));
      response.on("end", () => {
        if (response.statusCode === 200) resolve({ ok: true, text });
        else if (response.statusCode === 404) resolve({ ok: false, reason: `Nothing at ${address} relays a timeline: serve the app with nanyx run` });
        else resolve({ ok: false, reason: text.trim() || `The server answered ${response.statusCode}` });
      });
    });
    request.on("timeout", () => request.destroy(new Error("timed out")));
    request.on("error", () => resolve({ ok: false, reason: `Nothing is serving at ${address}: start the app with nanyx run` }));
    request.end(body);
  });
}
