// 同じファイルを一時フォルダーに複製し、VS Code の拡張機能ホストから run を呼ぶ。
const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { setTimeout: delay } = require("node:timers/promises");

if (require.main === module) {
  const editor = process.argv[2];
  assert(editor && path.isAbsolute(editor), "VS Code の実行ファイルの絶対パスを指定してください。");
  const repository = path.resolve(__dirname, "../../..");
  const cli = path.join(repository, "src/BizSpec.Cli/bin/Release/net10.0", process.platform === "win32" ? "bizspec.exe" : "bizspec");
  const vsix = path.join(__dirname, "../out/bizspec-vscode-" + require("../package.json").version + ".vsix");
  assert(fs.existsSync(cli) && fs.existsSync(vsix), "先にリポジトリーのルートで mise run test:vscode を実行してください。");

  const work = fs.mkdtempSync(path.join(fs.realpathSync(os.tmpdir()), "bizspec-vscode-"));
  const target = name => path.join(work, name);
  try {
    fs.cpSync(path.join(repository, "examples/order-management"), target("model"), { recursive: true });
    fs.writeFileSync(target("model/other.yaml"), "extra: 1\n");
    fs.copyFileSync(__filename, target("host.cjs"));
    fs.mkdirSync(target("profile/User"), { recursive: true });
    fs.writeFileSync(target("profile/User/settings.json"), JSON.stringify({
      "bizspec.cliPath": cli,
      "telemetry.telemetryLevel": "off",
      "extensions.autoCheckUpdates": false,
      "extensions.autoUpdate": false,
      "workbench.startupEditor": "none",
    }));
    execFileSync("python", ["-m", "zipfile", "-e", vsix, target("vsix")], { windowsHide: true });
    execFileSync(editor, [
      "--user-data-dir=" + target("profile"), "--extensions-dir=" + target("addons"),
      "--extensionDevelopmentPath=" + target("vsix/extension"), "--extensionTestsPath=" + target("host.cjs"),
      "--disable-extensions", "--skip-welcome", "--skip-release-notes", "--disable-telemetry",
      "--disable-gpu", "--disable-updates", "--disable-workspace-trust", "--new-window", target("model"),
    ], { windowsHide: true, timeout: 120000, stdio: "pipe" });
    assert(fs.existsSync(target("passed")), "拡張機能ホストのテストが完了しませんでした。");
    console.log("VS Code で補完、定義と参照の検索、名前の変更、一括保存、診断を確認しました。");
  } finally {
    fs.rmSync(work, { recursive: true, force: true, maxRetries: 10 });
  }
}

exports.run = async function () {
  const vscode = require("vscode");
  const root = vscode.workspace.workspaceFolders[0].uri;
  // このテストが用意した複製だけを変更する。
  assert.equal(path.relative(root.fsPath, path.join(__dirname, "model")), "");
  assert(path.basename(__dirname).startsWith("bizspec-vscode-"));
  await vscode.extensions.getExtension("bizspec.bizspec-vscode").activate();
  const target = file => vscode.Uri.joinPath(root, file);
  const open = file => vscode.workspace.openTextDocument(target(file));
  const run = vscode.commands.executeCommand;
  const flow = await open("business/use-cases/order-fulfillment.yaml");
  await vscode.window.showTextDocument(flow);
  const cursor = flow.positionAt(flow.getText().indexOf("task: credit-check") + 10);
  const definitions = await run("vscode.executeDefinitionProvider", flow.uri, cursor);
  assert(definitions.some(d => (d.uri ?? d.targetUri).path.endsWith("tasks/credit-check.yaml")));
  const references = await run("vscode.executeReferenceProvider", flow.uri, cursor);
  assert(references.some(r => r.uri.path.endsWith("use-cases/credit-check.yaml")));
  const completions = await run("vscode.executeCompletionItemProvider", flow.uri, cursor);
  assert(completions.items.some(item => item.label === "credit-check"));

  const unrelated = await open("other.yaml");
  const edit = new vscode.WorkspaceEdit();
  edit.insert(unrelated.uri, new vscode.Position(0, 0), "# unsaved\n");
  assert(await vscode.workspace.applyEdit(edit));
  const cli = vscode.workspace.getConfiguration("bizspec", root).get("cliPath");
  async function rename(document, position, name) {
    const change = await run("vscode.executeDocumentRenameProvider", document.uri, position, name);
    assert(await vscode.workspace.applyEdit(change));
    await run("bizspec.saveAndValidate");
    assert(unrelated.isDirty);
    assert.equal(fs.readFileSync(unrelated.uri.fsPath, "utf8"), "extra: 1\n");
    execFileSync(cli, ["validate", root.fsPath, "--strict"], { windowsHide: true });
  }
  await rename(flow, cursor, "assess-credit");
  assert(fs.existsSync(target("business/tasks/assess-credit.yaml").fsPath));
  const layout = await open("layouts/screens.yaml");
  await rename(layout, layout.positionAt(layout.getText().indexOf("order-form") + 2), "register-form");
  assert(fs.existsSync(target("systems/order-sys/ui/order-portal/register-form.yaml").fsPath));

  async function changeTask(from, to) {
    const start = flow.getText().indexOf("task: " + from) + 6;
    assert(start >= 6);
    const edit = new vscode.WorkspaceEdit();
    edit.replace(flow.uri, new vscode.Range(flow.positionAt(start), flow.positionAt(start + from.length)), to);
    assert(await vscode.workspace.applyEdit(edit));
    assert(await flow.save());
  }
  const diagnostics = () => vscode.languages.getDiagnostics().flatMap(([, items]) => items.filter(d => d.source === "BizSpec"));
  await changeTask("assess-credit", "missing-definition");
  for (let i = 0; i < 60 && !diagnostics().length; i++) await delay(250);
  assert(diagnostics().some(d => d.severity === vscode.DiagnosticSeverity.Error && d.message.includes("missing-definition")));
  await changeTask("missing-definition", "assess-credit");
  await run("bizspec.validate");
  assert.equal(diagnostics().length, 0);
  fs.writeFileSync(path.join(__dirname, "passed"), "ok");
};
