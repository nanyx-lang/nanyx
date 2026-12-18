// The playground's file tree: a column beside the editor listing a program's files, in their order (`files.ts`), under
// a heading for each folder, the open one marked, and a dot on each that has errors. Clicking a file opens it; the open
// file, unless it is the manifest, can be renamed or deleted. A program of one file has no column.

/** What the tree asks the page to do with a file. */
export interface TreeActions {
  open(path: string): void;
  rename(path: string): void;
  remove(path: string): void;
}

export class FileTree {
  constructor(
    private readonly column: HTMLElement,
    private readonly actions: TreeActions,
  ) {}

  /**
   * Shows `paths`, in their order, `current` open and those of `withErrors` marked; with no way to change them when
   * `readOnly`. One path or none hides the column.
   */
  render(paths: string[], current: string, withErrors: ReadonlySet<string>, readOnly: boolean) {
    this.column.hidden = paths.length <= 1;
    if (this.column.hidden) {
      this.column.replaceChildren();
      return;
    }
    const list = document.createElement("ul");
    list.className = "pg-file-list";
    let folder = "";
    for (const path of paths) {
      const parts = path.split("/");
      const inFolder = parts.slice(0, -1).join("/");
      if (inFolder !== folder && inFolder !== "") {
        const heading = document.createElement("li");
        heading.className = "pg-folder";
        heading.textContent = inFolder + "/";
        list.append(heading);
      }
      folder = inFolder;
      const item = document.createElement("li");
      const button = document.createElement("button");
      button.type = "button";
      button.className = "pg-file";
      button.dataset.file = path;
      button.style.paddingLeft = `${0.75 + (parts.length - 1) * 0.75}rem`;
      button.textContent = parts[parts.length - 1];
      button.title = path;
      if (path === current) button.setAttribute("aria-current", "true");
      if (withErrors.has(path)) {
        const dot = document.createElement("span");
        dot.className = "pg-file-error";
        dot.title = "Has errors";
        dot.setAttribute("aria-label", "has errors");
        button.append(dot);
      }
      button.addEventListener("click", () => this.actions.open(path));
      item.append(button);
      list.append(item);
    }
    const tools = document.createElement("div");
    tools.className = "pg-file-tools";
    if (!readOnly && !current.endsWith(".nyxp")) {
      tools.append(this.tool("Rename", `Rename ${current}`, () => this.actions.rename(current)), this.tool("Delete", `Delete ${current}`, () => this.actions.remove(current)));
    }
    this.column.replaceChildren(list, tools);
  }

  private tool(text: string, label: string, act: () => void) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "pg-link-button";
    button.textContent = text;
    button.setAttribute("aria-label", label);
    button.dataset.fileTool = text.toLowerCase();
    button.addEventListener("click", act);
    return button;
  }
}
