// bizspec 自身のモデル（spec/）にある画面イメージを、ライブ UI から一括で撮り直す。
// mise run spec:screens から実行する（ビルド済みの BizSpec.Cli を使う）。
import { spawn, spawnSync } from "node:child_process";
import { closeSync, copyFileSync, cpSync, existsSync, mkdtempSync, openSync, readFileSync, rmSync, statSync } from "node:fs";
import os from "node:os";
import path from "node:path";

const outDir = path.join("spec", "systems", "bizspec-tool", "ui", "bizspec-cli-viewer");
// package.json で版を固定して導入した playwright-cli を使う
const playwrightCli = path.join("node_modules", ".bin", "playwright-cli");
const session = "-s=bizspec-screens";

// 画面 ID（画面仕様の image のファイル名）と、その画面を表示するライブ UI のルート
const routes = {
  "business-top": "/",
  "business-objects": "/business/objects",
  "business-object": "/business/objects/business-object",
  "business-uc": "/business/use-cases/specification-agreement",
  "business-scenario": "/business/use-cases/specification-agreement/scenarios/happy-path",
  "systems-top": "/systems",
  "system-detail": "/systems/bizspec-tool",
  "ui-transitions": "/systems/bizspec-tool/ui/bizspec-cli-viewer",
  "screen-spec": "/systems/bizspec-tool/ui/bizspec-cli-viewer/screens/business-objects",
  "system-uc": "/systems/bizspec-tool/use-cases/refine-system-layer",
  "system-scenario": "/systems/bizspec-tool/use-cases/refine-system-layer/scenarios/refine-system-happy",
  "tests-top": "/tests",
  "tests-detail": "/tests/business/specification-agreement",
};

// 画面仕様ページが埋め込む撮影済みイメージの対応（2 回目はこの依存画面だけ撮り直す）
const embeddedImageScreen = "business-objects";
const screenSpecRouteKey = "screen-spec";

function resolveCliDll() {
  if (process.env.BIZSPEC_CLI_DLL) return process.env.BIZSPEC_CLI_DLL;
  const candidates = [
    path.join("src", "BizSpec.Cli", "bin", "Debug", "net10.0", "bizspec.dll"),
    path.join("src", "BizSpec.Cli", "bin", "Release", "net10.0", "bizspec.dll"),
  ].filter((p) => existsSync(p));
  if (candidates.length === 0) {
    throw new Error("bizspec.dll がありません。先に mise run build を実行してください。");
  }
  candidates.sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
  return candidates[0];
}

const cliDll = resolveCliDll();
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// ライブ UI は空いているポートで待ち受けを始めると、その URL を標準出力に書く。
// 別のサーバーに接続しないよう、固定のポートではなくこの URL を使う
function waitForServer(server, exited) {
  return new Promise((resolve, reject) => {
    let output = "";
    let settled = false;
    const cleanup = () => {
      clearTimeout(timer);
      server.stdout.off("data", onStdout);
      server.stderr.off("data", onStderr);
    };
    const onStdout = (chunk) => {
      output += chunk;
      const url = output.match(/http:\/\/127\.0\.0\.1:\d+/)?.[0];
      if (url && !settled) {
        settled = true;
        cleanup();
        resolve(url);
      }
    };
    const onStderr = (chunk) => {
      output += chunk;
    };
    const timer = setTimeout(() => {
      if (settled) return;
      settled = true;
      cleanup();
      reject(new Error(`ライブ UI が起動しません。\n${output}`));
    }, 30000);
    server.stdout.setEncoding("utf8").on("data", onStdout);
    server.stderr.setEncoding("utf8").on("data", onStderr);
    exited.then((reason) => {
      if (settled) return;
      settled = true;
      cleanup();
      reject(new Error(`ライブ UI が起動の前に終了しました（${reason}）。\n${output}`));
    });
  });
}

// ログとコピー先を別の一時ディレクトリーに分け、playwright-cli.log の書き込みで監視イベントを起こさないようにする
const workDir = mkdtempSync(path.join(os.tmpdir(), "bizspec-screens-"));
const modelCopy = path.join(workDir, "model");
const logFile = path.join(workDir, "playwright-cli.log");

function playwright(...args) {
  // Windows では npm の .cmd を起動するためにシェルを通す。引数はここで引用符に入れる
  const command = [playwrightCli, session, ...args].map((a) => `"${a}"`).join(" ");
  // 出力をパイプで受けると常駐するブラウザーが閉じるまで戻らないため、ファイルへ書かせる
  const fd = openSync(logFile, "w");
  let r;
  try {
    r = spawnSync(command, { stdio: ["ignore", fd, fd], shell: true });
  } finally {
    closeSync(fd);
  }
  if (r.status !== 0) {
    const logText = existsSync(logFile) ? readFileSync(logFile, "utf8") : "";
    throw new Error(`playwright-cli ${args.join(" ")} が失敗しました（終了コード ${r.status}）\n${logText}`);
  }
}

let server = null;
let exited = null;
let browserOpened = false;

try {
  // 撮った画像を spec/ へ書くとライブ UI が再読み込みの通知を出すため、spec/ のコピーを配信する
  cpSync("spec", modelCopy, { recursive: true });
  server = spawn("dotnet", [cliDll, "serve", modelCopy, "--no-open"], { stdio: ["ignore", "pipe", "pipe"] });
  // 起動の失敗や早い終了も取りこぼさないよう、起動した直後から終了を見張る
  exited = new Promise((resolve) => {
    server.once("exit", (code, signal) => resolve(`終了コード ${code ?? signal}`));
    server.once("error", (error) => resolve(error.message));
  });

  const base = await waitForServer(server, exited);
  playwright("open", base);
  browserOpened = true;
  playwright("resize", "1280", "800");

  // 1 回目: 全画面を撮影する
  for (const [screen, route] of Object.entries(routes)) {
    // # の後ろだけが違う URL ではページを読み込み直さず、サイドメニューの開閉が前の画面から残る。
    // 画面ごとにクエリーを変えて、毎回読み込み直した状態で撮る
    playwright("goto", `${base}/?screen=${screen}#${route}`);
    await sleep(600);
    playwright("screenshot", `--filename=${path.join(outDir, `${screen}.png`)}`);
  }

  // 2 回目: 画面仕様ページが埋め込む business-objects.png だけを配信コピーへ反映し、screen-spec のみ撮り直す
  const embeddedSrc = path.join(outDir, `${embeddedImageScreen}.png`);
  copyFileSync(embeddedSrc, path.join(modelCopy, path.relative("spec", embeddedSrc)));
  // ライブ UI が画像の変更を読み込み、通知トーストが消えるまで待つ
  await sleep(3000);
  playwright("goto", `${base}/?screen=${screenSpecRouteKey}-p2#${routes[screenSpecRouteKey]}`);
  await sleep(600);
  playwright("screenshot", `--filename=${path.join(outDir, `${screenSpecRouteKey}.png`)}`);

  for (const screen of Object.keys(routes)) {
    console.log(`撮り直しました: ${path.join(outDir, `${screen}.png`)}`);
  }
} finally {
  if (browserOpened) {
    // 撮影中のエラーを閉じる処理のエラーで隠さない
    spawnSync(`"${playwrightCli}" ${session} close`, { stdio: "ignore", shell: true });
  }
  if (server && exited) {
    server.kill();
    await Promise.race([exited, sleep(5000)]);
  }
  rmSync(workDir, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
}
