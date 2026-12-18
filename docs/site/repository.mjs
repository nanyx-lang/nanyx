// Where the repository is, for the docs site's scripts and pages to find its examples and the demos the build
// unpacks. It imports only Node's own modules, so a script that needs no more, such as `demos.mjs list` in the Compiler
// workflow, runs where the site's dependencies aren't installed.

import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

/**
 * The repository, the first directory above this file, or above the directory the build runs in, with the console
 * host's package: the build bundles the files that import it into the site's own chunks, which are elsewhere.
 */
export const repository = (() => {
  for (let directory of [dirname(fileURLToPath(import.meta.url)), process.cwd()]) {
    for (;;) {
      if (existsSync(join(directory, "packages", "nanyx.cli.host"))) return directory;
      if (dirname(directory) === directory) break;
      directory = dirname(directory);
    }
  }
  throw new Error("The repository's packages/nanyx.cli.host wasn't found above the docs site.");
})();
