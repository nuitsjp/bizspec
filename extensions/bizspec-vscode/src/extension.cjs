const vscode = require("vscode");
const path = require("node:path");
const { buildIndex, completionAt, fileKind, findOccurrence, idPattern, idText, objectKey, related, renamePaths } = require("./model.cjs");
const { validate, diagnosticOffsets } = require("./cli.cjs");
const { tasks, requestDraft } = require("./ai.cjs");

const selector = { language: "yaml", scheme: "file" };
const uriAt = (root, relative) => vscode.Uri.joinPath(root, relative);
const relativeTo = (root, uri) => path.relative(root.fsPath, uri.fsPath).split(path.sep).join("/");
const toRange = (document, start, end) => new vscode.Range(document.positionAt(start), document.positionAt(end));

function inRoot(root, uri) {
  const relative = relativeTo(root, uri);
  return relative && relative !== ".." && !relative.startsWith("../") && !path.isAbsolute(relative);
}

async function stat(uri) {
  try {
    return await vscode.workspace.fs.stat(uri);
  } catch (error) {
    if (error.code === "FileNotFound") return undefined;
    throw error;
  }
}

async function rootFor(uri) {
  if (uri.scheme !== "file") return undefined;
  const workspace = vscode.workspace.getWorkspaceFolder(uri);
  let directory = path.dirname(uri.fsPath);
  while (directory !== path.dirname(directory)) {
    const root = vscode.Uri.file(directory);
    if ((await stat(uriAt(root, "bizspec.yaml")))?.type & vscode.FileType.File) return root;
    if (directory === workspace?.uri.fsPath) break;
    directory = path.dirname(directory);
  }
}

async function commandRoot() {
  const editor = vscode.window.activeTextEditor;
  const current = editor && await rootFor(editor.document.uri);
  if (current) return current;
  const manifests = await vscode.workspace.findFiles("**/bizspec.yaml", "**/{.git,node_modules,out,bin,obj}/**");
  const candidates = manifests.map((uri) => {
    const root = vscode.Uri.file(path.dirname(uri.fsPath));
    return { label: vscode.workspace.asRelativePath(root, true) || path.basename(root.fsPath), root };
  });
  if (candidates.length === 1) return candidates[0].root;
  if (candidates.length > 1) return (await vscode.window.showQuickPick(candidates, { placeHolder: "対象のBizSpecモデルを選択" }))?.root;
  vscode.window.showInformationMessage("bizspec.yaml があるモデルを開いてください。");
}

async function* filesUnder(uri, depth) {
  if (depth < 0 || !await stat(uri)) return;
  for (const [name, type] of await vscode.workspace.fs.readDirectory(uri)) {
    const child = uriAt(uri, name);
    if (type === vscode.FileType.File && name.endsWith(".yaml")) yield child;
    if (type === vscode.FileType.Directory) yield* filesUnder(child, depth - 1);
  }
}

async function sourcesFor(root) {
  const sources = new Map();
  const openDocuments = new Map(vscode.workspace.textDocuments.filter((doc) => doc.uri.scheme === "file" && inRoot(root, doc.uri))
    .map((doc) => [relativeTo(root, doc.uri), doc]));
  async function read(uri) {
    const relative = relativeTo(root, uri);
    if (!fileKind(relative)) return;
    const content = openDocuments.get(relative)?.getText();
    if (content !== undefined) sources.set(relative, content);
    else sources.set(relative, Buffer.from(await vscode.workspace.fs.readFile(uri)).toString("utf8"));
  }
  await Promise.all([read(uriAt(root, "bizspec.yaml")), ...[["business", 1], ["systems", 3], ["layouts", 0]]
    .map(async ([directory, depth]) => {
      const reads = [];
      for await (const uri of filesUnder(uriAt(root, directory), depth)) reads.push(read(uri));
      await Promise.all(reads);
    })]);
  return sources;
}

function activate(context) {
  const diagnostics = vscode.languages.createDiagnosticCollection("bizspec");
  const tracked = new Map();
  const running = new Map();
  const timers = new Map();
  const indexes = new Map();
  const watcher = vscode.workspace.createFileSystemWatcher("**/*.yaml");
  const output = vscode.window.createOutputChannel("BizSpec");
  context.subscriptions.push(diagnostics, watcher, output, {
    dispose() {
      for (const timer of timers.values()) clearTimeout(timer);
      for (const job of running.values()) job.abort();
    },
  });

  function invalidate(uri) {
    for (const [key, cached] of indexes) if (inRoot(cached.root, uri)) indexes.delete(key);
  }

  context.subscriptions.push(
    watcher.onDidChange(invalidate), watcher.onDidCreate(invalidate), watcher.onDidDelete(invalidate),
    vscode.workspace.onDidOpenTextDocument((document) => invalidate(document.uri)),
    vscode.workspace.onDidCloseTextDocument((document) => invalidate(document.uri)),
    vscode.workspace.onDidChangeTextDocument(({ document }) => {
      invalidate(document.uri);
      diagnostics.delete(document.uri);
    }),
    vscode.workspace.onDidSaveTextDocument(async (document) => {
      if (!vscode.workspace.isTrusted || document.languageId !== "yaml") return;
      const root = await rootFor(document.uri);
      if (!root || !fileKind(relativeTo(root, document.uri))) return;
      const key = root.toString();
      clearTimeout(timers.get(key));
      timers.set(key, setTimeout(async () => {
        timers.delete(key);
        try {
          await check(root);
        } catch (error) {
          output.appendLine(error.message);
        }
      }, 350));
    }),
  );

  async function view(document) {
    const root = await rootFor(document.uri);
    if (!root) return undefined;
    const relative = relativeTo(root, document.uri);
    if (!fileKind(relative)) return undefined;
    const key = root.toString();
    let cached = indexes.get(key);
    if (!cached) {
      cached = { root, index: sourcesFor(root).then(buildIndex) };
      indexes.set(key, cached);
      cached.index.catch(() => {
        if (indexes.get(key) === cached) indexes.delete(key);
      });
    }
    return { root, relative, index: await cached.index };
  }

  async function position(document, cursor) {
    const model = await view(document);
    if (!model) return undefined;
    const entry = findOccurrence(model.index, model.relative, document.offsetAt(cursor));
    return entry && { ...model, entry };
  }

  async function location(root, entry) {
    const uri = uriAt(root, entry.file);
    const document = await vscode.workspace.openTextDocument(uri);
    return new vscode.Location(uri, toRange(document, entry.start, entry.end));
  }

  context.subscriptions.push(
    vscode.languages.registerCompletionItemProvider(selector, {
      async provideCompletionItems(document, cursor) {
        const model = await view(document);
        if (!model) return undefined;
        const completion = completionAt(model.index, model.relative, document.offsetAt(cursor));
        if (!completion) return undefined;
        const { reference, start, end, prefix } = completion;
        return [...model.index.definitions.values()].filter(([entry, duplicate]) =>
          !duplicate && idPattern.test(entry.id) && entry.kind === reference.kind && entry.owner === reference.owner
          && (reference.allowed?.has(entry.id) ?? true))
          .map(([entry]) => {
            const item = new vscode.CompletionItem(entry.id, vscode.CompletionItemKind.Reference);
            item.detail = entry.file;
            item.insertText = prefix + idText(entry.id, document.getText(), { start, end, segment: reference.segment });
            item.range = toRange(document, start, end);
            return item;
          });
      },
    }, " ", ":", "[", ","),
    vscode.languages.registerDefinitionProvider(selector, {
      async provideDefinition(document, cursor) {
        const model = await position(document, cursor);
        if (!model || model.entry.definition) return undefined;
        const definitions = model.index.definitions.get(model.entry.key);
        if (definitions?.length === 1) return location(model.root, definitions[0]);
      },
    }),
    vscode.languages.registerReferenceProvider(selector, {
      async provideReferences(document, cursor, options) {
        const model = await position(document, cursor);
        if (!model) return undefined;
        return Promise.all(related(model.index, model.entry, options.includeDeclaration).map((entry) => location(model.root, entry)));
      },
    }),
    vscode.languages.registerRenameProvider(selector, {
      async prepareRename(document, cursor) {
        const model = await position(document, cursor);
        if (!model) return undefined;
        if (model.index.definitions.get(model.entry.key)?.length !== 1) throw new Error("IDの定義を一つに特定できません。");
        return { range: toRange(document, model.entry.start, model.entry.end), placeholder: model.entry.id };
      },
      async provideRenameEdits(document, cursor, newId) {
        const model = await position(document, cursor);
        if (!model || model.entry.id === newId) return undefined;
        if (!idPattern.test(newId)) throw new Error("IDには英小文字、数字、区切りのハイフンを使ってください。");
        const { index, root, entry } = model;
        if (index.definitions.has(objectKey(entry.kind, entry.owner, newId))) throw new Error("同じ範囲にそのIDの定義がすでにあります。");
        const edits = related(index, entry, true);
        if (!edits.length) throw new Error("IDの定義を一つに特定できません。");
        const moves = renamePaths(index, edits[0], newId);
        for (const [, to] of moves) {
          if (await stat(uriAt(root, to))) throw new Error("変更先のパスがすでに存在します。\n" + to);
        }
        const edit = new vscode.WorkspaceEdit();
        for (const [from, to] of moves) edit.renameFile(uriAt(root, from), uriAt(root, to));
        for (const occurrence of edits) {
          const locationData = await location(root, occurrence);
          const move = moves.find(([from]) => occurrence.file === from || occurrence.file.startsWith(from + "/"));
          const target = move ? uriAt(root, move[1] + occurrence.file.slice(move[0].length)) : locationData.uri;
          edit.replace(target, locationData.range, idText(newId, index.files.get(occurrence.file).text, occurrence));
        }
        return edit;
      },
    }),
  );

  function unsaved(root) {
    return vscode.workspace.textDocuments.filter((doc) =>
      doc.isDirty && doc.uri.scheme === "file" && inRoot(root, doc.uri) && fileKind(relativeTo(root, doc.uri)));
  }

  async function publishDiagnostics(root, entries, signal) {
    const next = new Map();
    for (const entry of entries) {
      const relative = (entry.file ?? "").replaceAll("\\", "/");
      const uri = relative ? uriAt(root, relative) : uriAt(root, "bizspec.yaml");
      if (!inRoot(root, uri)) continue;
      const resource = (await stat(uri))?.type & vscode.FileType.File ? uri : uriAt(root, "bizspec.yaml");
      const document = await vscode.workspace.openTextDocument(resource);
      if (document.isDirty || signal.aborted) continue;
      const [start, end] = resource === uri
        ? diagnosticOffsets(relative, document.getText(), entry) : [0, 0];
      const detail = resource === uri || !relative ? entry.message : relative + "\n" + entry.message;
      const severity = entry.severity === "Error" ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning;
      const diagnostic = new vscode.Diagnostic(toRange(document, start, end), detail, severity);
      diagnostic.source = "BizSpec";
      const key = resource.toString();
      if (!next.has(key)) next.set(key, { uri: resource, diagnostics: [] });
      next.get(key).diagnostics.push(diagnostic);
    }
    if (signal.aborted) return;
    const key = root.toString();
    for (const previous of tracked.get(key) ?? []) if (!next.has(previous)) diagnostics.delete(vscode.Uri.parse(previous));
    for (const value of next.values()) diagnostics.set(value.uri, value.diagnostics);
    tracked.set(key, new Set(next.keys()));
  }

  async function check(root, { suggest = false, manual = false, save = false } = {}) {
    if (!vscode.workspace.isTrusted) throw new Error("BizSpec CLIを実行するにはワークスペースを信頼してください。");
    const key = root.toString();
    if (save) {
      // ID 変更で編集したファイルには、エディターに表示されない文書もある。
      for (const document of unsaved(root)) {
        if (!await document.save()) throw new Error("保存できませんでした。\n" + relativeTo(root, document.uri));
      }
    }
    if (unsaved(root).length) {
      if (manual) vscode.window.showInformationMessage("未保存の変更があります。「BizSpec: 現在のモデルをすべて保存して検証」を実行してください。");
      return undefined;
    }
    const executable = vscode.workspace.getConfiguration("bizspec", root).get("cliPath");
    clearTimeout(timers.get(key));
    timers.delete(key);
    running.get(key)?.abort();
    const job = new AbortController();
    running.set(key, job);
    try {
      const result = await validate(executable, root.fsPath, suggest, job.signal);
      if (unsaved(root).length || job.signal.aborted) return undefined;
      await publishDiagnostics(root, result.diagnostics, job.signal);
      return result;
    } catch (error) {
      if (!job.signal.aborted) throw error;
    } finally {
      if (running.get(key) === job) running.delete(key);
    }
  }

  async function chooseSuggestion(root) {
    const result = await check(root, { suggest: true, manual: true });
    if (!result) return undefined;
    if (!result.valid) {
      await vscode.commands.executeCommand("workbench.actions.view.problems");
      return undefined;
    }
    const suggestions = result.paths?.suggestions ?? [];
    const unresolved = result.paths?.unresolved ?? [];
    if (result.paths?.limitReached) vscode.window.showWarningMessage("経路探索の上限に達しました。表示する候補は探索できた範囲です。");
    if (!suggestions.length && !unresolved.length) {
      vscode.window.showInformationMessage("追加できるシナリオ経路の候補はありません。");
      return undefined;
    }
    return vscode.window.showQuickPick(
      [...suggestions.map((entry) => ({ ...entry, unresolved: false, label: entry.path.join(" / "), description: entry.target })),
        ...unresolved.map((entry) => ({ ...entry, unresolved: true, label: entry.path.join(" / "),
          description: entry.target, detail: "候補なし。経路の範囲と対象外の理由を確認してください。" }))],
      { placeHolder: "未確認のシナリオ経路を選択" },
    );
  }

  function scenarioText(suggestion) {
    return ["# " + suggestion.target, "# " + suggestion.sourceFile,
      "path: [" + suggestion.path.map((id) => JSON.stringify(id)).join(", ") + "]",
      ...(suggestion.outcome ? ["outcome: " + JSON.stringify(suggestion.outcome)] : []), "",
    ].join("\n");
  }

  function command(id, action) {
    context.subscriptions.push(vscode.commands.registerCommand("bizspec." + id, async () => {
      try {
        await action();
      } catch (error) {
        vscode.window.showErrorMessage("BizSpec: " + error.message);
      }
    }));
  }

  async function validateModel(save) {
    const root = await commandRoot();
    if (!root) return;
    const result = await check(root, { manual: true, save });
    if (!result) return;
    if (result.diagnostics.length) await vscode.commands.executeCommand("workbench.actions.view.problems");
    else vscode.window.showInformationMessage("BizSpecの検証が完了しました。問題は見つかりませんでした。");
  }
  command("validate", () => validateModel(false));
  command("saveAndValidate", () => validateModel(true));

  command("suggest", async () => {
    const root = await commandRoot();
    if (!root) return;
    const candidate = await chooseSuggestion(root);
    if (!candidate || candidate.unresolved) return;
    await vscode.window.showTextDocument(await vscode.workspace.openTextDocument({
      language: "yaml", content: scenarioText(candidate),
    }));
  });

  for (const id of Object.keys(tasks)) command(id, async () => {
    const editor = vscode.window.activeTextEditor;
    const selected = editor?.document.getText(editor.selection);
    if (id === "testData") {
      const root = await commandRoot();
      if (!root) return;
      const candidate = await chooseSuggestion(root);
      if (!candidate || candidate.unresolved) return;
      await requestDraft(vscode, id, [scenarioText(candidate), selected].filter(Boolean).join("\n\n"));
    } else if (selected?.trim()) {
      await requestDraft(vscode, id, selected);
    } else {
      vscode.window.showInformationMessage("AIに渡す資料の範囲をエディターで選んでください。");
    }
  });
}

module.exports = { activate };
