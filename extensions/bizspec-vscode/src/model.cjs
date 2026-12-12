const { isMap, isScalar, isSeq, parseDocument } = require("yaml");

const GLOBAL = "";
const idPattern = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const completionMarker = "bizspec-completion-location";
const at = (value, ...keys) => keys.reduce((node, key) =>
  isMap(node) || isSeq(node) ? node.get(key, true) : undefined, value);
const raw = (value, ...keys) => at(value, ...keys)?.value;
const rows = (value, ...keys) => at(value, ...keys)?.items ?? [];
const uiPath = (file, id) => "systems/" + file.system + "/ui/" + id + ".yaml";
const taskPath = (id) => "business/tasks/" + id + ".yaml";
const objectKey = (kind, owner, id) => JSON.stringify([kind, owner, id]);

function fileKind(path) {
  if (path === "bizspec.yaml") return "manifest";
  if (path === "business/actors.yaml") return "actors";
  if (path === "business/objects.yaml") return "objects";
  if (path === "layouts/class-diagram.yaml") return "classLayout";
  if (path === "layouts/bpmn.yaml") return "bpmnLayout";
  if (path === "layouts/screens.yaml") return "screenLayout";
  if (/^business\/tasks\/[^/]+\.yaml$/.test(path)) return "task";
  if (/^business\/use-cases\/[^/]+\.yaml$/.test(path)) return "businessCase";
  if (/^business\/bpmn\/[^/]+\.yaml$/.test(path)) return "bpmn";
  if (/^systems\/[^/]+\/system\.yaml$/.test(path)) return "system";
  if (/^systems\/[^/]+\/ui\/[^/]+\.yaml$/.test(path)) return "ui";
  if (/^systems\/[^/]+\/ui\/[^/]+\/[^/]+\.yaml$/.test(path)) return "screenSpec";
  if (/^systems\/[^/]+\/use-cases\/[^/]+\.yaml$/.test(path)) return "systemCase";
}

function scalarValue(node) {
  if (!isScalar(node) || node.value === null) return undefined;
  if (typeof node.value === "string") return node.value;
  return node.source;
}

function property(map, key) {
  return map.items.find((entry) => scalarValue(entry.key) === key);
}

function parseFile(path, text) {
  const kind = fileKind(path);
  if (!kind) return undefined;
  const doc = parseDocument(text, { strict: false });
  const system = path.startsWith("systems/") ? path.split("/")[1] : undefined;
  return { path, kind, text, doc, system, root: doc.contents };
}

function buildIndex(sources) {
  const files = new Map();
  const definitions = new Map();
  const occurrences = new Map();
  const references = [];
  for (const [path, text] of sources) {
    const file = parseFile(path, text);
    if (file) files.set(path, file);
  }

  function mark(file, node, kind, owner, definition = false, { segment, allowed } = {}) {
    if (!isScalar(node) || !node.range) return;
    const id = segment?.id ?? scalarValue(node);
    const [start, end] = segment?.range ?? node.range;
    const occurrence = { file: file.path, start, end, id, kind, owner, definition, allowed,
      key: objectKey(kind, owner, id), segment: Boolean(segment) };
    let locations = occurrences.get(file.path);
    if (!locations) occurrences.set(file.path, locations = []);
    locations.push(occurrence);
    if (definition) {
      let entries = definitions.get(occurrence.key);
      if (!entries) definitions.set(occurrence.key, entries = []);
      entries.push(occurrence);
    } else {
      references.push(occurrence);
    }
  }

  function markRows(file, root, collection, kind, owner) {
    for (const row of rows(root, collection)) mark(file, at(row, "id"), kind, owner, true);
  }

  function markValues(file, root, field, kind, owner, allowed) {
    for (const node of rows(root, field)) mark(file, node, kind, owner, false, { allowed });
  }

  function markPairs(file, root, owner, allowed) {
    for (const pair of rows(root, "excluded_pairs")) {
      mark(file, at(pair, "first"), "transition", owner, false, { allowed });
      mark(file, at(pair, "second"), "transition", owner, false, { allowed });
    }
  }

  function markFlow(file, root, task, ui) {
    const isBusiness = file.kind === "businessCase";
    const owner = ui ?? file.path;
    const scope = ui ? new Set(rows(root, "scope").map(scalarValue)) : undefined;
    markRows(file, root, "nodes", "node", file.path);
    markRows(file, root, "transitions", "transition", file.path);
    const nodes = new Map(rows(root, "nodes").map((node) => [scalarValue(at(node, "id")), node]));
    for (const node of nodes.values()) {
      if (isBusiness) mark(file, at(node, "task"), "task", GLOBAL);
      if (task) mark(file, at(node, "outcome"), "outcome", task);
    }
    for (const transition of rows(root, "transitions")) {
      mark(file, at(transition, "from"), "node", file.path);
      mark(file, at(transition, "to"), "node", file.path);
      const fromTask = scalarValue(at(nodes.get(scalarValue(at(transition, "from"))), "task"));
      if (isBusiness && fromTask) mark(file, at(transition, "outcome"), "outcome", taskPath(fromTask));
    }
    markPairs(file, root, owner, scope);
    markRows(file, root, "scenarios", "scenario", file.path);
    for (const scenario of rows(root, "scenarios")) {
      markValues(file, scenario, "path", "transition", owner, scope);
      if (task) {
        mark(file, at(scenario, "outcome"), "outcome", task);
        markValues(file, scenario, "rules", "rule", task);
      }
      if (isBusiness) {
        for (const rule of rows(scenario, "rules")) {
          mark(file, at(rule, "task"), "task", GLOBAL);
          mark(file, at(rule, "rule"), "rule", taskPath(scalarValue(at(rule, "task"))));
        }
      }
      if (ui) markInputs(file, scenario, ui, scalarValue(at(root, "entry")));
    }
  }

  function markInputs(file, scenario, ui, entry) {
    const uiRoot = files.get(ui)?.root;
    const transitions = new Map(rows(uiRoot, "transitions").map((row) => [scalarValue(at(row, "id")), row]));
    const path = rows(scenario, "path").map(scalarValue);
    const before = new Map();
    let screen = scalarValue(at(transitions.get(entry), "from"));
    if (screen === "*") screen = scalarValue(at(uiRoot, "initial_screen"));
    for (const step of path) {
      let screens = before.get(step);
      if (!screens) before.set(step, screens = []);
      const transition = transitions.get(step);
      const from = scalarValue(at(transition, "from"));
      screens.push(from === "*" ? screen : from);
      const to = scalarValue(at(transition, "to"));
      if (to !== "*") screen = to;
    }
    for (const input of rows(scenario, "inputs")) {
      const id = scalarValue(at(input, "transition"));
      mark(file, at(input, "transition"), "transition", ui, false, { allowed: new Set(path) });
      const screenId = before.get(id)?.[(raw(input, "occurrence") ?? 1) - 1];
      if (!screenId) continue;
      const screenFile = ui.slice(0, -5) + "/" + screenId + ".yaml";
      for (const value of rows(input, "values")) {
        mark(file, at(value, "item"), "item", screenFile);
        mark(file, at(value, "violates"), "validation",
          objectKey("item", screenFile, scalarValue(at(value, "item"))));
      }
    }
  }

  function markItems(file, root, ui) {
    for (const item of rows(root, "items")) {
      const id = at(item, "id");
      mark(file, id, "item", file.path, true);
      mark(file, at(item, "object"), "object", GLOBAL);
      const owner = objectKey("item", file.path, scalarValue(id));
      markRows(file, item, "validations", "validation", owner);
      for (const validation of rows(item, "validations")) {
        mark(file, at(validation, "message"), "message", file.path);
      }
      markValues(file, item, "transitions", "transition", ui);
      markItems(file, item, ui);
    }
  }

  for (const file of files.values()) {
    const { kind, root, path } = file;
    switch (kind) {
      case "actors":
        markRows(file, root, "actors", "actor", GLOBAL);
        break;
      case "objects":
        markRows(file, root, "objects", "object", GLOBAL);
        for (const object of rows(root, "objects")) {
          mark(file, at(object, "extends"), "object", GLOBAL);
          for (const relation of rows(object, "relations")) mark(file, at(relation, "to"), "object", GLOBAL);
        }
        break;
      case "task":
        mark(file, at(root, "id"), kind, GLOBAL, true);
        mark(file, at(root, "actor"), "actor", GLOBAL);
        markRows(file, root, "outcomes", "outcome", path);
        markRows(file, at(root, "decision_table"), "rules", "rule", path);
        for (const rule of rows(root, "decision_table", "rules")) mark(file, at(rule, "outcome"), "outcome", path);
        markFlow(file, at(root, "process"), path);
        break;
      case "businessCase":
        mark(file, at(root, "id"), kind, GLOBAL, true);
        markFlow(file, root);
        break;
      case "system":
      case "bpmn":
        mark(file, at(root, "id"), kind, GLOBAL, true);
        break;
      case "systemCase": {
        const ui = raw(root, "kind") === "user" ? uiPath(file, scalarValue(at(root, "ui"))) : undefined;
        const task = taskPath(scalarValue(at(root, "refines")));
        mark(file, at(root, "id"), kind, file.system, true);
        mark(file, at(root, "refines"), "task", GLOBAL);
        if (ui) {
          mark(file, at(root, "ui"), "ui", file.system);
          mark(file, at(root, "entry"), "transition", ui, false, { allowed: new Set(rows(root, "scope").map(scalarValue)) });
          markValues(file, root, "scope", "transition", ui);
        }
        markFlow(file, root, task, ui);
        break;
      }
      case "ui":
        mark(file, at(root, "id"), kind, file.system, true);
        markRows(file, root, "screens", "screen", path);
        markRows(file, root, "transitions", "transition", path);
        mark(file, at(root, "initial_screen"), "screen", path);
        for (const transition of rows(root, "transitions")) {
          mark(file, at(transition, "from"), "screen", path);
          mark(file, at(transition, "to"), "screen", path);
        }
        markPairs(file, root, path);
        break;
      case "screenSpec": {
        const ui = path.slice(0, path.lastIndexOf("/")) + ".yaml";
        mark(file, at(root, "id"), "screen", ui);
        markRows(file, root, "messages", "message", path);
        markItems(file, root, ui);
        break;
      }
      case "classLayout":
        for (const view of rows(root, "views")) {
          for (const key of ["nodes", "inheritances"]) {
            for (const entry of rows(view.value, key)) mark(file, entry.key, "object", GLOBAL);
          }
          for (const entry of rows(view.value, "inheritances")) {
            for (const key of ["child_sides", "child_anchors"]) {
              for (const child of rows(entry.value, key)) mark(file, child.key, "object", GLOBAL);
            }
          }
          for (const edge of rows(view.value, "edges")) {
            mark(file, at(edge, "from"), "object", GLOBAL);
            mark(file, at(edge, "to"), "object", GLOBAL);
          }
        }
        break;
      case "bpmnLayout":
        for (const view of rows(root, "views")) {
          const match = /^diagrams\/([^/]+)\//.exec(scalarValue(view.key) ?? "");
          if (!match || !view.key.range) continue;
          const id = match[1];
          const [start, end] = view.key.range;
          const from = file.text.indexOf("diagrams/", start) + "diagrams/".length;
          if (from >= start && from + id.length <= end) mark(file, view.key, "bpmn", GLOBAL, false, {
            segment: { id, range: [from, from + id.length] },
          });
        }
        break;
      case "screenLayout":
        for (const item of rows(root, "items")) {
          const system = scalarValue(at(item, "system"));
          const ui = scalarValue(at(item, "ui"));
          const screen = scalarValue(at(item, "screen"));
          const owningUi = uiPath({ system }, ui);
          const screenFile = owningUi.slice(0, -5) + "/" + screen + ".yaml";
          mark(file, at(item, "system"), "system", GLOBAL);
          mark(file, at(item, "ui"), "ui", system);
          mark(file, at(item, "screen"), "screen", owningUi);
          mark(file, at(item, "item"), "item", screenFile);
        }
        break;
    }
    if (kind === "task" || kind === "systemCase") {
      for (const object of rows(root, "objects")) mark(file, at(object, "object"), "object", GLOBAL);
    }
  }

  return { files, definitions, occurrences, references };
}

function findOccurrence(index, file, offset) {
  return index.occurrences.get(file)?.find((entry) => entry.start <= offset && entry.end >= offset);
}

function related(index, reference, includeDefinition) {
  const definitions = index.definitions.get(reference.key);
  if (definitions?.length !== 1) return [];
  const references = index.references.filter((entry) => entry.key === reference.key);
  return includeDefinition ? [...definitions, ...references] : references;
}

function completionAt(index, path, offset) {
  const file = index.files.get(path);
  if (!file) return undefined;
  let reference = findOccurrence(index, path, offset);
  if (!reference || !reference.id) {
    const previous = file.text[offset - 1];
    const prefix = previous === ":" || previous === "-" ? " " : "";
    const sources = new Map([...index.files].map(([name, value]) => [name, value.text]));
    sources.set(path, file.text.slice(0, offset) + prefix + completionMarker + file.text.slice(offset));
    reference = findOccurrence(buildIndex(sources), path, offset + prefix.length);
    if (reference?.id !== completionMarker) return undefined;
    if (prefix) return { reference, start: offset, end: offset, prefix };
    if (reference) return { reference, start: offset, end: offset, prefix: "" };
  }
  if (!reference || reference.definition) return undefined;
  return { reference, start: reference.start, end: reference.end, prefix: "" };
}

function idText(id, text, occurrence) {
  if (occurrence.segment) return id;
  const source = text.slice(occurrence.start, occurrence.end);
  if (source.startsWith("'")) return "'" + id + "'";
  if (source.startsWith('"') || /^[0-9]/.test(id) || /^(null|true|false)$/.test(id)) return '"' + id + '"';
  return id;
}

function renamePaths(index, definition, newId) {
  const file = index.files.get(definition.file);
  const oldId = definition.id;
  if (definition.kind === "system") return [[
    "systems/" + file.system, "systems/" + newId,
  ]];
  if (definition.kind === "screen") {
    const directory = file.path.slice(0, -5);
    const oldPath = directory + "/" + oldId + ".yaml";
    return index.files.has(oldPath) ? [[oldPath, directory + "/" + newId + ".yaml"]] : [];
  }
  const kind = definition.kind;
  if (kind !== file.kind || kind === "node" || kind === "scenario") return [];
  const dir = file.path.slice(0, file.path.lastIndexOf("/") + 1);
  const paths = [[file.path, dir + newId + ".yaml"]];
  if (kind === "ui" && [...index.files.keys()].some((path) => path.startsWith(dir + oldId + "/"))) {
    paths.push([dir + oldId, dir + newId]);
  }
  return paths;
}

module.exports = { buildIndex, completionAt, fileKind, findOccurrence, idPattern, idText, objectKey, related, renamePaths, at, rows, property, scalarValue, parseFile };
