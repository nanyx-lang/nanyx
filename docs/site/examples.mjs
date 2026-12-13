// The programs in the repository's `examples` directory, which stay the single
// source of truth: the docs' Examples page lists them, each opening in the
// playground, and so does the playground's Examples menu. This module lists
// them, grouped by theme, with the title and one-line description each shows.
// Plain JS so that both astro.config.mjs and the site code can import it.
import path from "node:path";
import { fileURLToPath } from "node:url";

export const EXAMPLES_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../examples");

export const EXAMPLES_SOURCE_URL = "https://github.com/nanyx-lang/nanyx/blob/main/examples";

/** Slug of the Examples section's one page, generated, which lists every example. */
export const EXAMPLES_OVERVIEW_SLUG = "all-examples";

/**
 * @typedef {{ file: string; slug: string; title: string; description: string; skip?: number }} Example
 * `slug` names it in the playground's Examples menu, as `example-<slug>`.
 * An example the compiler gets wrong in the playground has `skip`, the issue that says so: the playground shows it
 * read-only, naming the issue, as a docs block fenced ```nanyx skip=#<issue> isn't run.
 * @typedef {{ title: string; description: string; examples: Example[] }} ExampleGroup
 */

/** @type {ExampleGroup[]} */
export const exampleGroups = [
  {
    title: "First steps",
    description: "Short programs that show the everyday shape of Nanyx code.",
    examples: [
      {
        file: "zipping.nyx",
        slug: "zipping",
        title: "Zipping in for loops",
        description: "A script module whose for loops walk several lists at once.",
      },
      {
        file: "fizzbuzzbaz.nyx",
        slug: "fizzbuzzbaz",
        title: "Fizzbuzzbaz",
        description: "Fizzbuzz with the rules supplied at runtime, built from pipes and a returned lambda.",
      },
      {
        file: "eightQueens.nyx",
        slug: "eight-queens",
        title: "Eight queens",
        description: "A recursive backtracking search with a local rec function and tagged results.",
      },
      {
        file: "stringTransformation.nyx",
        slug: "string-transformation",
        title: "String casing",
        description: "Convert between camel, pascal, kebab, snake, title and sentence case.",
      },
      {
        file: "directives.nyx",
        slug: "directives",
        title: "Script directives",
        description: "A script that turns on a lint rule and sets its formatting with directives before its code.",
      },
      {
        file: "regex-matching.nyx",
        slug: "regex-matching",
        title: "Regex matching with custom patterns",
        description: "Custom patterns that wrap regular expressions so a match reads like a literal.",
      },
      {
        file: "semanticVersionParsing.nyx",
        slug: "semantic-version-parsing",
        title: "Semantic version parsing",
        description: "Parse a version string into a record with optional tag and build metadata.",
      },
    ],
  },
  {
    title: "Modelling data",
    description: "Records, tagged unions and protected types standing in for classes and refinement types.",
    examples: [
      {
        file: "constraints.nyx",
        slug: "constraints",
        title: "Constrained values",
        description: "Protected nominal types whose only constructors check an invariant.",
      },
      {
        file: "money.nyx",
        slug: "money",
        title: "A module block",
        description: "A protected money type in a module block that the rest of its file imports.",
      },
      {
        file: "vendingMachine.nyx",
        slug: "vending-machine",
        title: "Vending machine",
        description: "An immutable state machine whose operations return the next state or a typed error.",
      },
      {
        file: "teamColours.nyx",
        slug: "team-colours",
        title: "Volleyball scoring",
        description: "Custom patterns decide what the latest point means, so scoring is a plain match.",
      },
      {
        file: "wallet.nyx",
        slug: "wallet",
        title: "Bitcoin address classification",
        description: "Classify addresses by their prefix and resolve a wallet's aliases.",
      },
      {
        file: "functional-argument-parsing.nyx",
        slug: "argument-parsing",
        title: "Argument parsing",
        description: "Walk a list of command-line arguments into a config record, with proc reporting the first error.",
      },
      {
        file: "traitsAndTypeclasses.nyx",
        slug: "traits-and-typeclasses",
        title: "Traits and typeclasses",
        description: "Structural record types for is-a abstractions, contexts for typeclass-style instances, and instance synthesis.",
      },
      {
        file: "oo-class.nyx",
        slug: "oo-class",
        title: "From a class to a record",
        description: "Translate a caching manager class into a record, attached functions and contexts.",
      },
    ],
  },
  {
    title: "Contexts and effects",
    description: "Contexts as implicit parameters: dependency injection, effects and state.",
    examples: [
      {
        file: "Contexts-as-effects.nyx",
        slug: "contexts-as-effects",
        title: "Contexts as effects",
        description: "A Caesar cipher cracker, then reader and state effects expressed as contexts.",
      },
      {
        file: "Nim.nyx",
        slug: "nim",
        title: "Nim",
        description: "The game of Nim from the effect handlers paper, reworked for Nanyx contexts.",
      },
      {
        file: "sql-utils.nyx",
        slug: "sql-utils",
        title: "SQL utilities",
        description: "Database access through a connection context the caller supplies with use.",
      },
      {
        file: "todo-web-app.nyx",
        slug: "todo-server",
        title: "Todo app server",
        description: "A server whose store and protocol are contexts, run here over an in-memory map.",
      },
    ],
  },
  {
    title: "Processing data",
    description: "Tables, trees, images and generated source.",
    examples: [
      {
        file: "csv.nyx",
        slug: "csv",
        title: "CSV from a table literal",
        description: "A table literal of records written out as CSV, then read back and parsed.",
      },
      {
        file: "pairing.nyx",
        slug: "device-pairing",
        title: "Device pairing from XML",
        description: "Extract a pairing payload from an XML tree, with proc collecting the required elements.",
      },
      {
        file: "pixel-sorting.nyx",
        slug: "pixel-sorting",
        title: "Pixel sorting",
        description: "A glitch-art effect that reorders the pixels of each image row by colour.",
      },
      {
        file: "source-generator.nyx",
        slug: "source-generator",
        title: "Source generator",
        description: "Generate C# source with raw strings and interpolation side by side.",
      },
    ],
  },
  {
    title: "Talking to services",
    description: "API clients and error chaining with proc.",
    examples: [
      {
        file: "EventSubscription.nyx",
        slug: "event-subscription",
        title: "Event ingestion client",
        description: "A small API client with optional fields, a record of functions as an object, and its transport as a context.",
      },
    ],
  },
  {
    title: "Larger programs",
    description: "Longer examples that bring several features together.",
    examples: [
      {
        file: "editor.nyx",
        slug: "editor-lines",
        title: "Editor line navigation",
        description: "Find the nearest line with content and the next change of indentation.",
      },
      {
        file: "whisper_decoding.nyx",
        slug: "whisper-decoding",
        title: "Speech model decoding loop",
        description: "A greedy decoder as a pure step function and a sampling loop over immutable state.",
      },
      {
        file: "shop.nyx",
        slug: "corner-shop",
        title: "Corner shop",
        description: "Orders checked with proc, receipts, a stock report and an RPN calculator, all runnable today.",
      },
    ],
  },
];

/**
 * The packages in the `examples` directory, each a directory with a manifest and its sources under `src`. The
 * playground's Examples menu and the Examples page list them after the files.
 *
 * @type {{ directory: string; title: string; description: string }[]}
 */
export const examplePackages = [
  { directory: "greeter", title: "Greeter", description: "A package of two files, with the official linter turned on." },
  { directory: "hello.server", title: "Hello server", description: "A package under the HTTP host, which serves its @entry." },
  { directory: "sleepers", title: "Sleepers", description: "A package whose tasks take turns while they sleep." },
  { directory: "racers", title: "Racers", description: "A package whose race cancels the loser's sleep as soon as the winner wakes." },
  { directory: "tidy", title: "Tidy", description: "A command-line tool that puts a folder's files on shelves, its core written against contexts whose handlers its command line chooses: the disk, or an overlay for a dry run, a log that is terse, verbose or journalled, and moves asked about or not, its tests run over files in memory at a time they choose." },
  { directory: "todo.api", title: "Todo API", description: "A todo API under the HTTP host, with its routes matched on the path's parts, and its todos behind a context its tests keep in memory." },
  { directory: "counter", title: "Counter", description: "A browser app under the browser host: a count, and buttons that add one to it and take one away." },
  { directory: "nim.page", title: "Nim (page)", description: "A game under the browser host: Nim, each player a strategy that is a context the game is played in, a human's clicks among them, with a switch that checks the moves, its rules tested with @test." },
  { directory: "lostping", title: "Lost Ping", description: "A game under the browser host: an endless runner, the robot Ping jumping cables and ducking packets, played with keys or a tap, its rules tested with @test." },
  { directory: "stowage", title: "Stowage", description: "A game under the browser host: a falling-crate puzzle, loads of crates lowered into a ship's hold, each full row shipped, played with keys or pads, its rules tested with @test." },
  { directory: "glowworm", title: "Glowworm", description: "A game under the browser host: a worm in a cave eating fireflies, a grid it crawls a cell at a time, steered with keys or buttons, its rules tested with @test." },
  { directory: "overdue", title: "Overdue", description: "A game under the browser host drawn in 3D with CSS: a walk through a library at closing time, finding stray books before the doors lock, its shelves one lazy part of the view." },
  { directory: "thaw", title: "Thaw", description: "A game under the browser host: a block breaker, an ember bounced off a brazier to melt a wall of ice, the brazier slid with keys or a pad held down, the wall a lazy part of the view, its rules tested with @test." },
  { directory: "unfold", title: "Unfold", description: "An app under the browser host: a JSON playground built on nanyx.json, the text read as it is typed, its mistakes shown where they are, the document a tree to fold and a small query language to ask it questions, its queries tested with @test." },
  { directory: "reckon", title: "Reckon", description: "An app under the browser host: a spreadsheet whose cells carry units, its formulas read by a recursive-descent parser, a change worked out again only in the cells that read it, in dependency order, cycles caught, changes undone and redone, each row a lazy part of the view, its sheet tested with @test." },
];

/**
 * The workspaces in the `examples` directory: each a directory of several packages that depend on each other by their
 * paths, run together, which the playground can't run. The Examples page lists them after the packages, linked to their
 * source.
 *
 * @type {{ directory: string; title: string; description: string }[]}
 */
export const exampleWorkspaces = [
  {
    directory: "todo.app",
    title: "Todo app",
    description:
      "A server under the HTTP host and a browser client, sharing a library of their types: `nanyx run --watch` in its directory, a project's, serves the API and the client's page from one origin, and builds again as either changes.",
  },
  {
    directory: "tumbler",
    title: "Tumbler",
    description:
      "A word-guessing game as a server and a browser client: the server keeps the words and scores each pick, so the page never has them, and the two share the scoring and the API's types. `nanyx run --watch` in its directory, a project's, serves both.",
  },
];
