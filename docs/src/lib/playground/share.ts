// Share links: the program in the URL's fragment, compressed with raw deflate and written in base64url. A program of
// one file is `#code=` and its code; one of several is `#files=` and a JSON array of `[path, text]` pairs, in the tree's
// order. A fragment isn't sent to the server, so the code isn't in its logs and has no length limit there. The docs
// build writes the same forms for the "Open in the playground" links (`shareFragment` and `filesFragment` in
// `site/playground-examples.mjs`).

import { scriptName, type ProgramFile } from "./files";

async function through(bytes: Uint8Array, stream: CompressionStream | DecompressionStream) {
  const piped = new Blob([bytes as BlobPart]).stream().pipeThrough(stream as TransformStream<Uint8Array, Uint8Array>);
  return new Uint8Array(await new Response(piped).arrayBuffer());
}

function toBase64Url(bytes: Uint8Array) {
  let binary = "";
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function fromBase64Url(text: string) {
  const binary = atob(text.replace(/-/g, "+").replace(/_/g, "/"));
  return Uint8Array.from(binary, (ch) => ch.charCodeAt(0));
}

/** The link that opens `files` in the playground. */
export async function shareLink(files: ProgramFile[]) {
  const [key, text] = files.length === 1 && files[0].path === scriptName ? ["code", files[0].text] : ["files", JSON.stringify(files.map((file) => [file.path, file.text]))];
  const compressed = await through(new TextEncoder().encode(text), new CompressionStream("deflate-raw"));
  return `${location.origin}/playground#${key}=${toBase64Url(compressed)}`;
}

/**
 * The program a share link's fragment holds: `null` when `hash` isn't a share link's, and `{ error }` when it is but
 * what it holds doesn't decode.
 */
export async function filesOf(hash: string): Promise<ProgramFile[] | null | { error: string }> {
  const match = /^#?(code|files)=(.*)$/.exec(hash);
  if (!match) return null;
  try {
    const bytes = await through(fromBase64Url(match[2]), new DecompressionStream("deflate-raw"));
    const text = new TextDecoder("utf-8", { fatal: true }).decode(bytes);
    if (match[1] === "code") return [{ path: scriptName, text }];
    const pairs: unknown = JSON.parse(text);
    if (!Array.isArray(pairs) || pairs.length === 0 || !pairs.every((pair) => Array.isArray(pair) && pair.length === 2 && typeof pair[0] === "string" && typeof pair[1] === "string"))
      throw new Error("its files aren't a list of [path, text] pairs");
    return (pairs as [string, string][]).map(([path, text]) => ({ path, text }));
  } catch (error) {
    return { error: String(error) };
  }
}
