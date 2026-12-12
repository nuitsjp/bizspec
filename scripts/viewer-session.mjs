// 画面テスト、画像の撮影、性能計測は、同じ版の CLI と独立したブラウザーを使う。
import { spawn, spawnSync } from "node:child_process";
import { closeSync, cpSync, mkdtempSync, openSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

export const dll = path.resolve(process.env.BIZSPEC_CLI_DLL || "src/BizSpec.Cli/bin/Release/net10.0/bizspec.dll");
const playwright = path.resolve("node_modules/@playwright/cli/playwright-cli.js");

export async function withViewer(source, action, prepareModel) {
  const work = mkdtempSync(path.join(tmpdir(), "bizspec-view-"));
  const model = path.join(work, "model");
  const log = path.join(work, "playwright.log");
  const session = "-s=" + path.basename(work);
  const snippet = path.join(work, "check.js");
  let server, exited, opened = false;

  function browser(...args) {
    // 常駐プロセスが持つパイプの終了を待たないように、出力をファイルで受け取る。
    const fd = openSync(log, "w");
    let command;
    try {
      command = spawnSync(process.execPath, [playwright, session, ...args], {
        stdio: ["ignore", fd, fd], windowsHide: true, timeout: 120000,
      });
    } finally {
      closeSync(fd);
    }
    const output = readFileSync(log, "utf8");
    if (command.error) throw command.error;
    if (command.status !== 0 || /^### Error/m.test(output)) throw new Error(output);
    return output;
  }

  function run(test, ...args) {
    writeFileSync(snippet, "async page => (" + test.toString() + ")(page, ..." + JSON.stringify(args) + ")");
    const output = browser("run-code", "--filename=" + snippet);
    const result = output.match(/### Result\r?\n([\s\S]*?)\r?\n### /);
    if (!result) throw new Error(output);
    return JSON.parse(result[1]);
  }

  try {
    cpSync(source, model, { recursive: true });
    if (prepareModel) prepareModel(model);
    // Windows ではバージョン管理ツールのラッパーを経由せず、終了対象のプロセスを直接起動する。
    const windows = process.platform === "win32";
    server = spawn(windows ? dll.replace(/\.dll$/i, ".exe") : "dotnet", [...(windows ? [] : [dll]), "serve", model, "--no-open"], {
      stdio: ["ignore", "pipe", "pipe"], windowsHide: true,
    });
    exited = new Promise(resolve => {
      server.once("exit", (code, signal) => resolve(String(code ?? signal)));
      server.once("error", error => resolve(error.message));
    });
    const base = await new Promise((resolve, reject) => {
      let output = "";
      const timer = setTimeout(() => reject(new Error("Server timeout\n" + output)), 30000);
      server.stdout.setEncoding("utf8").on("data", chunk => {
        output += chunk;
        const url = output.match(/http:\/\/127\.0\.0\.1:\d+/);
        if (url) { clearTimeout(timer); resolve(url[0]); }
      });
      server.stderr.setEncoding("utf8").on("data", chunk => { output += chunk; });
      exited.then(reason => {
        clearTimeout(timer);
        reject(new Error("Server stopped (" + reason + ")\n" + output));
      });
    });
    browser("open", "about:blank");
    opened = true;
    browser("resize", "1600", "900");
    await action({ base, model, browser, run, work });
  } finally {
    try {
      if (opened) browser("close");
    } finally {
      if (server && exited) {
        server.kill();
        await exited;
      }
      rmSync(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    }
  }
}
