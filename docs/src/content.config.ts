import path from "node:path";
import { defineCollection } from "astro:content";
import { glob, type Loader, type LoaderContext } from "astro/loaders";
import { z } from "astro/zod";
import { EXAMPLES_DIR, EXAMPLES_OVERVIEW_SLUG, EXAMPLES_SOURCE_URL, exampleGroups, examplePackages, exampleWorkspaces } from "../site/examples.mjs";
import { filesFragment, repositoryExampleGroups } from "../site/playground-examples.mjs";

const EXAMPLES_SECTION = "examples";

const markdownPages = glob({ pattern: "**/*.md", base: "./src/content" });

/**
 * The docs collection: every markdown page under `src/content`, plus the
 * Examples section's one page, generated from the repository's `examples`
 * directory (listed and described in `site/examples.mjs`).
 */
const docsLoader: Loader = {
  name: "docs-loader",
  async load(context) {
    await markdownPages.load(context);
    await loadExamples(context);

    // In dev, regenerate the examples page when an example changes.
    if (context.watcher) {
      context.watcher.add(EXAMPLES_DIR);
      const onChange = (changed: string) => {
        if (path.resolve(changed).startsWith(EXAMPLES_DIR)) {
          loadExamples(context).catch((error) => context.logger.error(String(error)));
        }
      };
      context.watcher.on("change", onChange);
      context.watcher.on("add", onChange);
      context.watcher.on("unlink", onChange);
    }
  },
};

async function loadExamples({ store, renderMarkdown }: LoaderContext) {
  const body = overviewMarkdown();
  store.set({
    id: `${EXAMPLES_SECTION}/${EXAMPLES_OVERVIEW_SLUG}`,
    data: {
      title: "Examples",
      description: "Complete Nanyx programs from the repository, grouped by theme, each opening in the playground.",
      order: 0,
    },
    body,
    rendered: await renderMarkdown(body),
  });
}

/**
 * The Examples section's page: each program in the repository's `examples` directory, grouped as `exampleGroups` groups
 * them and its packages after them, linked to the playground with it open, as the playground's Examples menu opens it, and its workspaces last, linked to their source
 * (`repositoryExampleGroups`, whose groups are these, in this order), and to its source; with why the playground shows
 * it read-only, for one it can't run.
 */
function overviewMarkdown(): string {
  const groups = repositoryExampleGroups();
  const lines = [
    "The programs in the `examples` directory of the",
    "[Nanyx repository](https://github.com/nanyx-lang/nanyx/tree/main/examples), grouped by theme. Each link opens one",
    "in the [playground](/playground), where you can read it, run it and change it; the packages open with all their",
    "files. They are meant to be read for the shape of idiomatic Nanyx, or copied as a starting point. For step-by-step",
    "walkthroughs with a goal in mind, see the Walkthroughs instead.",
    "",
  ];
  const sections = [
    ...exampleGroups.map((group) => ({ ...group, sources: group.examples.map((example) => example.file) })),
    {
      title: "Packages",
      description: "Programs of a manifest and several source files, as `nanyx new` makes them.",
      examples: examplePackages,
      sources: examplePackages.map((example) => example.directory),
    },
  ];
  sections.forEach((section, index) => {
    lines.push(`# ${section.title}`, "", section.description, "");
    groups[index].examples.forEach((example, at) => {
      const { description } = section.examples[at];
      const source = section.sources[at];
      const kind = source.endsWith(".nyx") ? "blob" : "tree";
      const readOnly = example.readOnly ? ` The playground shows it read-only: ${example.readOnly[0].toLowerCase()}${example.readOnly.slice(1)}` : "";
      lines.push(
        `- [${example.title}](/playground#${filesFragment(example.files)}) — ${description}${readOnly} ` +
          `([source](${EXAMPLES_SOURCE_URL.replace("/blob/", `/${kind}/`)}/${source}))`,
      );
    });
    lines.push("");
  });
  // The workspaces, which the playground can't run: linked to their source.
  lines.push("# Workspaces", "", "Packages that depend on each other by their paths, run together where you clone them.", "");
  for (const workspace of exampleWorkspaces) {
    lines.push(`- [${workspace.title}](${EXAMPLES_SOURCE_URL.replace("/blob/", "/tree/")}/${workspace.directory}) — ${workspace.description}`);
  }
  lines.push("");
  return lines.join("\n");
}
const docs = defineCollection({
  loader: docsLoader,
  schema: z.object({
    title: z.string(),
    description: z.string().optional(),
    order: z.number().default(99),
  }),
});

export const collections = { docs };
