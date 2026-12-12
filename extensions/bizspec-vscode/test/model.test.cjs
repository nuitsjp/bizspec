const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { parseDocument } = require("yaml");
const { buildIndex, completionAt, findOccurrence, fileKind, related, renamePaths, idText } = require("../src/model.cjs");
const { validate, diagnosticOffsets } = require("../src/cli.cjs");
const { tasks, requestDraft } = require("../src/ai.cjs");

const repository = path.resolve(__dirname, "../../..");
const models = path.join(repository, "examples", "order-management");
const businessCase = "business/use-cases/order-fulfillment.yaml";
const task = "business/tasks/register-order.yaml";
const ui = "systems/order-sys/ui/order-portal.yaml";
const screen = "systems/order-sys/ui/order-portal/order-form.yaml";
const systemCase = "systems/order-sys/use-cases/register-order.yaml";

function modelSources() {
  const files = new Map();
  for (const entry of fs.readdirSync(models, { recursive: true, withFileTypes: true })) {
    if (!entry.isFile()) continue;
    const filename = path.join(entry.parentPath, entry.name);
    const relative = path.relative(models, filename).split(path.sep).join("/");
    if (fileKind(relative)) files.set(relative, fs.readFileSync(filename, "utf8"));
  }
  return files;
}

function inText(index, file, text, id) {
  const source = index.files.get(file).text;
  const lineStart = source.indexOf(text);
  assert.notEqual(lineStart, -1, text);
  const offset = lineStart + text.indexOf(id);
  const reference = findOccurrence(index, file, offset);
  assert.ok(reference, text);
  assert.equal(reference.id, id);
  return reference;
}

test("モデル全体で作業の定義と参照を探し、同名のユースケースと区別する", () => {
  const index = buildIndex(modelSources());
  const occurrence = inText(index, systemCase, "refines: register-order", "register-order");
  const references = related(index, occurrence, true);
  assert.equal(references[0].file, task);
  assert.ok(references.some(({ file }) => file === businessCase));
  assert.ok(references.some(({ file, definition }) => file === systemCase && !definition));
  assert.ok(!references.some(({ file, definition }) => file === systemCase && definition));
  assert.deepEqual(renamePaths(index, references[0], "enter-order"), [[task, "business/tasks/enter-order.yaml"]]);
});

test("表示中の画面からシナリオの入力項目、入力チェックと画面遷移を解決する", () => {
  const index = buildIndex(modelSources());
  const item = inText(index, systemCase, "item: customer-code,", "customer-code");
  assert.equal(related(index, item, true)[0].file, screen);
  const validation = inText(index, systemCase, "violates: customer-code-required", "customer-code-required");
  assert.equal(related(index, validation, true)[0].file, screen);
  const transition = inText(index, systemCase, "transition: tr-submit-ok", "tr-submit-ok");
  assert.equal(related(index, transition, true)[0].file, ui);
});

test("同一モデルの判断規則を、作業で絞って解決する", () => {
  const index = buildIndex(modelSources());
  const file = "systems/order-sys/use-cases/credit-check.yaml";
  const rule = inText(index, file, "rules: [r1]", "r1");
  assert.equal(related(index, rule, true)[0].file, "business/tasks/credit-check.yaml");
});

test("空のフィールドや配列でも参照の候補を絞る", () => {
  const sources = modelSources();
  const source = sources.get(systemCase).replace("refines: register-order", "refines:")
    .replace("path: [tr-open-form, tr-submit-ok]", "path: [tr-open-form, ]");
  sources.set(systemCase, source);
  const index = buildIndex(sources);
  const pending = completionAt(index, systemCase, source.indexOf("refines:") + "refines:".length);
  assert.equal(pending.reference.kind, "task");
  assert.equal(pending.prefix, " ");
  const transition = completionAt(index, systemCase, source.indexOf("tr-open-form, ]") + "tr-open-form, ".length);
  assert.equal(transition.reference.kind, "transition");
  assert.equal(transition.reference.owner, ui);
  assert.deepEqual([...transition.reference.allowed], ["tr-open-form", "tr-submit-ok", "tr-submit-err", "tr-cancel-form"]);
  assert.equal(idText("123", "", { start: 0, end: 0 }), '"123"');
});

test("画面とUIのID変更に画面仕様のファイルやディレクトリーも含める", () => {
  const index = buildIndex(modelSources());
  const reference = inText(index, screen, "id: order-form", "order-form");
  const [definition] = related(index, reference, true);
  assert.equal(definition.file, ui);
  assert.deepEqual(renamePaths(index, definition, "order-entry"), [[screen, screen.replace("order-form", "order-entry")]]);
  const uiReference = inText(index, systemCase, "ui: order-portal", "order-portal");
  const [uiDefinition] = related(index, uiReference, true);
  assert.deepEqual(renamePaths(index, uiDefinition, "portal"), [
    [ui, ui.replace("order-portal", "portal")], [ui.slice(0, -5), ui.replace("order-portal", "portal").slice(0, -5)],
  ]);
});

test("画面イメージの配置からシステム、UI、画面、画面項目の定義を解決する", () => {
  const index = buildIndex(modelSources());
  const file = "layouts/screens.yaml";
  for (const [field, id, definitionFile] of [
    ["system", "order-sys", "systems/order-sys/system.yaml"],
    ["ui", "order-portal", ui],
    ["screen", "order-form", ui],
    ["item", "customer-code", screen],
  ]) {
    const reference = inText(index, file, field + ": " + id, id);
    assert.equal(related(index, reference, true)[0].file, definitionFile);
    assert.ok(related(index, reference, false).some(({ file: source }) => source === file));
  }
});

test("診断位置をキー、ID、JSON Pointer、構文エラーの行から求める", () => {
  const source = modelSources().get(ui);
  for (const [element, text] of [
    ["initial_screen", "order-list"], ["screen:order-form", "order-form"],
    ["/transitions/0/id", "tr-open-form"], ["line 1", "id: order-portal"],
  ]) {
    const [start, end] = diagnosticOffsets(ui, source, { element });
    assert.equal(source.slice(start, end).trim(), text, element);
  }
});

test("CLIでモデルの未確認経路と診断を取得する", { skip: !process.env.BIZSPEC_TEST_EXE }, async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "bizspec-vscode-"));
  try {
    fs.cpSync(models, root, { recursive: true });
    const exe = process.env.BIZSPEC_TEST_EXE;
    const valid = await validate(exe, root, true);
    assert.equal(valid.valid, true);
    const cancel = path.join(root, "business/use-cases/cancel-order.yaml");
    const document = parseDocument(fs.readFileSync(cancel, "utf8"));
    document.set("scenarios", []);
    fs.writeFileSync(cancel, String(document));
    const incomplete = await validate(exe, root, true);
    assert.equal(incomplete.valid, true);
    const entries = incomplete.paths.suggestions;
    assert.ok(entries.some((entry) => entry.sourceFile === "business/use-cases/cancel-order.yaml" && entry.path.length));
    const taskFile = path.join(root, task);
    const source = fs.readFileSync(taskFile, "utf8").replace(/^actor: .+$/m, "actor: undefined-actor");
    fs.writeFileSync(taskFile, source);
    const invalid = await validate(exe, root, true);
    assert.equal(invalid.valid, false);
    const diagnostic = invalid.diagnostics.find((entry) => entry.file === task && entry.element === "actor");
    assert.ok(diagnostic);
    const [start, end] = diagnosticOffsets(task, source, diagnostic);
    assert.equal(source.slice(start, end), "undefined-actor");
  } finally {
    fs.rmSync(root, { recursive: true });
  }
});

test("AIへの各依頼は、送信前に内容を表示し、同意後にだけ下書きを生成する", async () => {
  for (const task of Object.keys(tasks)) {
    const source = "テスト用の資料\nactor: sales";
    let sent = 0;
    let draft;
    let confirm = false;
    const model = {
      name: "test-model", vendor: "test",
      sendRequest(messages) {
        assert.equal(messages.length, 1);
        assert.ok(messages[0].includes(tasks[task]));
        assert.ok(messages[0].endsWith(source));
        sent++;
        return { text: ["候補"] };
      },
    };
    const vscode = {
      lm: { selectChatModels: async () => [model] },
      LanguageModelChatMessage: { User: (message) => message },
      ProgressLocation: { Notification: 1 },
      window: {
        showQuickPick: async (candidates) => candidates[0],
        showWarningMessage: async (_message, { detail }, label) => {
          assert.equal(detail, source);
          return confirm ? label : undefined;
        },
        withProgress: (_options, work) => work(null, { isCancellationRequested: false }),
        showTextDocument: async (doc) => { draft = doc; },
      },
      workspace: { openTextDocument: async (doc) => doc },
    };
    await requestDraft(vscode, task, source);
    assert.equal(sent, 0);
    assert.equal(draft, undefined);
    confirm = true;
    await requestDraft(vscode, task, source);
    assert.equal(sent, 1);
    assert.equal(draft.language, "markdown");
    assert.ok(draft.content.endsWith("候補"));
  }
});
