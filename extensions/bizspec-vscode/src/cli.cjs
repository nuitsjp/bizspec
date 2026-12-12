const childProcess = require("node:child_process");
const { isMap, isSeq } = require("yaml");
const { at, property, scalarValue, rows, parseFile } = require("./model.cjs");

function validate(executable, root, suggest = false, signal) {
  const args = ["validate", root, "--json"];
  if (suggest) args.push("--suggest");
  return new Promise((resolve, reject) => {
    childProcess.execFile(executable, args, { cwd: root, encoding: "utf8", windowsHide: true, maxBuffer: 16 * 1024 * 1024, signal },
      (error, stdout, stderr) => {
        if (error && error.code !== 1) {
          reject(new Error(stderr.trim() || error.message));
          return;
        }
        try {
          const result = JSON.parse(stdout);
          if (!Array.isArray(result.diagnostics)) throw new Error("diagnostics");
          resolve(result);
        } catch {
          reject(new Error("BizSpec CLIのJSON出力を読み取れませんでした。" + (stderr.trim() ? "\n" + stderr.trim() : "")));
        }
      });
  });
}

const collections = {
  actor: "actors", object: "objects", objects: "objects", outcomes: "outcomes",
  node: "nodes", transition: "transitions", screen: "screens", scenario: "scenarios",
  item: "items", message: "messages", rules: "rules", excluded_pairs: "excluded_pairs",
};

function pointer(root, location) {
  let node = root;
  for (const segment of location.replace(/^#/, "").split("/").slice(1)) {
    const key = segment.replace(/~1/g, "/").replace(/~0/g, "~");
    const next = at(node, isSeq(node) ? Number(key) : key);
    if (!next) break;
    node = next;
  }
  return node;
}

function matchingRows(root, key, id) {
  const found = rows(root, key).filter((row) =>
    (scalarValue(at(row, "id")) ?? scalarValue(at(row, "object"))) === id);
  if (key === "items") {
    for (const item of rows(root, key)) found.push(...matchingRows(item, key, id));
  }
  return found;
}

function namedElement(root, location) {
  const path = location.split(/\.(?![^\[]*\])/);
  let node = root;
  for (const segment of path) {
    if (!segment) break;
    const entity = /^([^:]+):([^:]+)$/.exec(segment);
    if (entity) {
      const [, kind, id] = entity;
      if (["task", "buc", "system", "ui", "suc"].includes(kind)) {
        node = at(root, "id") ?? root;
        continue;
      }
      const actual = matchingRows(node, collections[kind] ?? kind, id);
      if (!actual.length && at(root, "process")) {
        actual.push(...matchingRows(at(root, "process"), collections[kind] ?? kind, id));
      }
      if (actual.length) {
        node = actual[0];
        continue;
      }
    }
    const indexed = /^([^[\]]+)\[(\d+)\]$/.exec(segment);
    if (indexed) {
      node = at(node, indexed[1], Number(indexed[2])) ?? at(node, indexed[1]) ?? node;
      continue;
    }
    const field = isMap(node) && property(node, segment);
    if (field) {
      node = field.value ?? field.key;
      continue;
    }
    if (isMap(node) && at(node, "id")) return at(node, "id");
    break;
  }
  return isMap(node) ? at(node, "id") ?? node : node;
}

function diagnosticOffsets(path, text, diagnostic) {
  const location = diagnostic.element ?? "";
  const line = /^line (\d+)$/.exec(location);
  if (line) {
    let start = 0;
    for (let i = 1; i < Number(line[1]); i++) {
      const next = text.indexOf("\n", start);
      if (next === -1) return [text.length, text.length];
      start = next + 1;
    }
    const end = text.indexOf("\n", start);
    return [start, end === -1 ? text.length : end];
  }
  const root = parseFile(path, text)?.root;
  let node = /^(#?\/)/.test(location) ? pointer(root, location) : namedElement(root, location);
  // Structural diagnostics refer to the containing entity or collection.
  if (isSeq(node) || isMap(node)) {
    const end = text.indexOf("\n", node.range[0]);
    return [node.range[0], end === -1 ? text.length : end];
  }
  return node?.range?.slice(0, 2) ?? [0, Math.max(0, text.indexOf("\n"))];
}

module.exports = { validate, diagnosticOffsets };
