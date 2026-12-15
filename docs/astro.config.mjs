// @ts-check
import { defineConfig } from "astro/config";
import react from "@astrojs/react";
import sitemap from "@astrojs/sitemap";
import { rehypeHeadingIds, unified } from "@astrojs/markdown-remark";
import { inkNight, nanyxLanguage, paperWhite } from "./site/shiki-themes.mjs";
import nominalTypes from "./src/content/stdlib/nominal-types.json";
import {
  rehypeDiagnosticCodeIds,
  rehypeHeadingAnchors,
  rehypeNominalTypes,
  rehypeShiftHeadings,
} from "./site/rehype-plugins.mjs";
import { sectionRedirects } from "./site/sections.mjs";
import { unpackPlaygroundCompiler } from "./site/playground-compiler.mjs";
import { unpackDemos } from "./site/demos.mjs";
import { rehypePlaygroundReload, remarkPlaygroundLinks } from "./site/playground-examples.mjs";
import { remarkTestedExamples } from "./site/tested-examples.mjs";
import { remarkDiagrams } from "./site/diagrams.mjs";

export default defineConfig({
  site: "https://nanyx.dev",
  trailingSlash: "never",
  // Fetch a page when its link is hovered, so the client router can swap it in at once.
  prefetch: true,
  build: {
    format: "file",
  },
  redirects: {
    ...sectionRedirects(),
    // The Advanced section is now the Language guide.
    "/docs/advanced": "/docs/language-guide",
    "/docs/advanced/async": "/docs/language-guide/async",
    "/docs/advanced/attached-definitions": "/docs/language-guide/attached-definitions",
    "/docs/advanced/contexts": "/docs/language-guide/contexts",
    "/docs/advanced/custom-patterns": "/docs/language-guide/custom-patterns",
    "/docs/advanced/memory": "/docs/language-guide/memory",
    "/docs/advanced/nominal-and-protected-types": "/docs/language-guide/nominal-and-protected-types",
    "/docs/advanced/sequences-and-queries": "/docs/language-guide/sequences-and-queries",
    "/docs/advanced/sized-numbers": "/docs/language-guide/sized-numbers",
    "/docs/advanced/stack-vs-heap-allocation": "/docs/language-guide/stack-vs-heap-allocation",
    "/docs/advanced/string-patterns": "/docs/language-guide/string-patterns",
    "/docs/advanced/type-arguments": "/docs/language-guide/type-arguments",
    "/docs/advanced/types-in-depth": "/docs/language-guide/types-in-depth",
    "/docs/advanced/units-of-measure": "/docs/language-guide/units-of-measure",
    "/docs/advanced/workflows": "/docs/language-guide/workflows",
    // Pages that have moved to another section.
    "/docs/overview/changelog": "/docs/meta/changelog",
    "/docs/getting-started/basics": "/docs/tour/variables",
    "/docs/coming-from-other-languages": "/docs/meta/options",
    "/docs/coming-from-other-languages/options": "/docs/meta/options",
    "/docs/coming-from-other-languages/classes": "/docs/meta/classes",
    "/docs/coming-from-other-languages/currying": "/docs/meta/currying",
    "/docs/coming-from-other-languages/contexts-vs-interfaces": "/docs/meta/contexts-vs-interfaces",
    "/docs/coming-from-other-languages/overloading": "/docs/meta/overloading",
    "/docs/coming-from-other-languages/arbitrary-unions": "/docs/meta/arbitrary-unions",
    "/docs/advanced/hosts": "/docs/standard-tools/hosts",
    "/docs/advanced/linters": "/docs/standard-tools/linters",
    "/docs/advanced/option-like-types": "/docs/tour/error-handling#option-like-types",
    "/docs/advanced/reference-counting": "/docs/deep-dives/reference-counting",
    "/docs/advanced/associated-types-and-constraints": "/docs/language-guide/contexts#associated-types",
    "/docs/work-in-progress/type-arguments-and-reflection": "/docs/deep-dives/type-descriptions",
    "/docs/work-in-progress/sized-numbers": "/docs/language-guide/sized-numbers",
    "/docs/work-in-progress/printing-values": "/docs/language-guide/contexts#tostringa",
  },
  integrations: [
    react(),
    sitemap(),
    {
      // The build unpacks the playground's compiler into public/ before anything reads it.
      name: "playground-compiler",
      hooks: {
        "astro:config:setup": async ({ command }) => {
          if (command === "build") await unpackPlaygroundCompiler();
        },
      },
    },
    {
      // And the demos, from the same release, which `/demos` lists.
      name: "demos",
      hooks: {
        "astro:config:setup": async ({ command }) => {
          if (command === "build") await unpackDemos();
        },
      },
    },
  ],
  markdown: {
    processor: unified({
      remarkPlugins: [remarkPlaygroundLinks, remarkTestedExamples, remarkDiagrams],
      rehypePlugins: [
        rehypeShiftHeadings,
        rehypeDiagnosticCodeIds,
        rehypeHeadingIds,
        rehypeHeadingAnchors,
        rehypePlaygroundReload,
        [rehypeNominalTypes, nominalTypes],
      ],
    }),
    shikiConfig: {
      themes: {
        light: /** @type {any} */ (paperWhite),
        dark: /** @type {any} */ (inkNight),
      },
      langs: [/** @type {any} */ (nanyxLanguage)],
    },
  },
  vite: {
    server: {
      fs: {
        allow: [".."],
      },
    },
  },
});
