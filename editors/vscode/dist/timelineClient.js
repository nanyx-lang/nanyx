"use strict";
var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    var desc = Object.getOwnPropertyDescriptor(m, k);
    if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
      desc = { enumerable: true, get: function() { return m[k]; } };
    }
    Object.defineProperty(o, k2, desc);
}) : (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    o[k2] = m[k];
}));
var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
    Object.defineProperty(o, "default", { enumerable: true, value: v });
}) : function(o, v) {
    o["default"] = v;
});
var __importStar = (this && this.__importStar) || (function () {
    var ownKeys = function(o) {
        ownKeys = Object.getOwnPropertyNames || function (o) {
            var ar = [];
            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
            return ar;
        };
        return ownKeys(o);
    };
    return function (mod) {
        if (mod && mod.__esModule) return mod;
        var result = {};
        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
        __setModuleDefault(result, mod);
        return result;
    };
})();
Object.defineProperty(exports, "__esModule", { value: true });
exports.defaultAddress = exports.replayPath = exports.timelinePath = void 0;
exports.servedAddress = servedAddress;
exports.commandLine = commandLine;
exports.send = send;
exports.replayFromStart = replayFromStart;
const http = __importStar(require("http"));
/**
 * Commands for a browser app's timeline, sent to the server `nanyx run` serves it from, which relays them to the app's
 * page, where the timeline is, and its answers back (`SiteServer` in the compiler's runtime): the editor can't reach the
 * page, but both can reach the server.
 */
/** Where the server relays the editor's commands. */
exports.timelinePath = "/__nanyx/timeline";
/** Where the server is asked to have the app's page replay its messages from the start (`SiteServer.replayPath`). */
exports.replayPath = "/__nanyx/replay";
/** The address the browser host serves an app at unless its manifest gives another port. */
exports.defaultAddress = "http://localhost:3000/";
/** The address `nanyx run` says it serves an app at in a line it writes, `Serving http://localhost:3000/ (…)`, if it says one. */
function servedAddress(line) {
    return /^Serving (http:\/\/\S+?\/?)[ ,]/.exec(line)?.[1];
}
/** The command `name` for step `step`, as the relay passes it to the page: `model 3`, or `count`. */
function commandLine(name, step) {
    return step === undefined ? name : `${name} ${step}`;
}
/** Sends the command `line` to the app served at `address`, and gives what its page answered. */
function send(address, line) {
    return post(address, exports.timelinePath, line);
}
/**
 * Asks the server of the app served at `address` to have its page reload, replaying the app's messages from the first model even
 * when its model's type is unchanged; gives how many times it has been asked, or why it couldn't be.
 */
function replayFromStart(address) {
    return post(address, exports.replayPath, "");
}
/** Posts `body` to `path` of the server at `address`, and gives its answer. */
function post(address, path, body) {
    return new Promise((resolve) => {
        let url;
        try {
            url = new URL(path, address);
        }
        catch {
            return resolve({ ok: false, reason: `${address} isn't an address` });
        }
        const request = http.request(url, { method: "POST", headers: { "Content-Type": "text/plain; charset=utf-8" }, timeout: 15000 }, (response) => {
            let text = "";
            response.setEncoding("utf8");
            response.on("data", (chunk) => (text += chunk));
            response.on("end", () => {
                if (response.statusCode === 200)
                    resolve({ ok: true, text });
                else if (response.statusCode === 404)
                    resolve({ ok: false, reason: `Nothing at ${address} relays a timeline: serve the app with nanyx run` });
                else
                    resolve({ ok: false, reason: text.trim() || `The server answered ${response.statusCode}` });
            });
        });
        request.on("timeout", () => request.destroy(new Error("timed out")));
        request.on("error", () => resolve({ ok: false, reason: `Nothing is serving at ${address}: start the app with nanyx run` }));
        request.end(body);
    });
}
//# sourceMappingURL=timelineClient.js.map