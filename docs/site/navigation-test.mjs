// The headless test of the docs' navigation across the client router's page swaps: on a phone-sized window the menu
// button opens and closes the sidebar, and on a wide one the search button opens the search, on a docs page reached
// from the home page, from another docs page, from the home page a second time, and from a page whose header has no
// menu button. From `docs/`, with the site built (`npm run build`):
//
//   node site/navigation-test.mjs
//
// It needs Playwright and its Chromium, as `playground-test.mjs` does. It exits with 1 when a check fails.

import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { preview } from "astro";

const docs = dirname(dirname(fileURLToPath(import.meta.url)));
const { chromium } = createRequire(join(docs, "package.json"))("playwright");

const tour = "/docs/tour/variables";
const nextTourPage = "/docs/tour/functions";
/** The pages visited in turn, by links, in one visit that starts on the home page. */
const visit = [tour, nextTourPage, "/", tour, "/performance", tour];

const server = await preview({ root: docs, logLevel: "error", server: { host: "127.0.0.1", port: 0 } });
const origin = `http://127.0.0.1:${server.port}`;
const browser = await chromium.launch();

try {
  await walk({ width: 390, height: 844 }, checkMenu);
  await walk({ width: 1280, height: 800 }, checkSearch);
  console.log("The menu and the search open on every docs page of the visit.");
} finally {
  await browser.close();
  await server.stop();
}

/** Makes the visit in a window of this size, and runs the check on each docs page it reaches. */
async function walk(viewport, check) {
  const page = await browser.newPage({ viewport });
  await page.goto(origin + "/", { waitUntil: "networkidle" });
  await page.evaluate(() => (window.sameVisit = true));
  let from = "/";
  for (const path of visit) {
    await follow(page, path);
    assert.ok(await page.evaluate(() => window.sameVisit), `${path} was loaded afresh, not swapped in by the client router`);
    if (path.startsWith("/docs/")) await check(page, `on ${path}, reached from ${from}`);
    from = path;
  }
  await page.close();
}

/** Clicks a link to the page, one added for the purpose, since not every page links to the next, and waits for the swap. */
async function follow(page, path) {
  await page.evaluate(
    (path) =>
      new Promise((resolve) => {
        document.addEventListener("astro:page-load", resolve, { once: true });
        const link = document.createElement("a");
        link.href = path;
        document.body.append(link);
        link.click();
      }),
    path,
  );
  assert.equal(new URL(page.url()).pathname, path);
}

async function checkMenu(page, where) {
  const toggle = page.locator("#sidebar-toggle");
  assert.equal(await toggle.count(), 1, `There is no menu button ${where}`);
  await toggle.click();
  assert.equal(await sidebarState(page), "true", `The menu button didn't open the sidebar ${where}`);
  assert.equal(
    await page.locator('#docs-sidebar [aria-current="page"]').getAttribute("href"),
    new URL(page.url()).pathname,
    `The sidebar marks another page as the current one ${where}`,
  );
  await page.locator("#docs-sidebar-overlay").click({ position: { x: 380, y: 600 } });
  assert.equal(await sidebarState(page), "false", `A click beside the sidebar didn't close it ${where}`);
}

function sidebarState(page) {
  return page.locator("#docs-sidebar").getAttribute("data-open");
}

async function checkSearch(page, where) {
  // The dialog is an island that hydrates when the page is idle.
  await page.waitForFunction(() => !document.querySelector("astro-island[ssr]"));
  await page.locator("#search-trigger").click();
  const dialog = page.getByRole("dialog");
  await dialog.waitFor({ timeout: 5000 }).catch(() => assert.fail(`The search button didn't open the search ${where}`));
  await page.keyboard.press("Escape");
  await dialog.waitFor({ state: "hidden" });
}
