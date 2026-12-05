// bizspec 自身のモデル（spec/）にある画面イメージを、ライブ UI から一括で撮り直す。
// mise run spec:screens から実行する（ビルド済みの BizSpec.Cli を使う）。
import { spawn, spawnSync } from "node:child_process";
import { closeSync, copyFileSync, cpSync, existsSync, mkdtempSync, openSync, readFileSync, rmSync } from "node:fs";
import os from "node:os";
import path from "node:path";

const outDir = path.join("spec", "systems", "bizspec-tool", "ui", "bizspec-cli-viewer");
const cliDll = path.join("src", "BizSpec.Cli", "bin", "Debug", "net10.0", "bizspec.dll");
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
};

function playwright(...args) {
  // Windows では npm の .cmd を起動するためにシェルを通す。引数はここで引用符に入れる
  const command = [playwrightCli, session, ...args].map((a) => `"${a}"`).join(" ");
  // 出力をパイプで受けると常駐するブラウザーが閉じるまで戻らないため、ファイルへ書かせる
  const log = path.join(modelCopy, "playwright-cli.log");
  const fd = openSync(log, "w");
  const r = spawnSync(command, { stdio: ["ignore", fd, fd], shell: true });
  closeSync(fd);
  if (r.status !== 0) throw new Error(`playwright-cli ${args.join(" ")} が失敗しました（終了コード ${r.status}）\n${readFileSync(log, "utf8")}`);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// ライブ UI は空いているポートで待ち受けを始めると、その URL を標準出力に書く。
// 別のサーバーに接続しないよう、固定のポートではなくこの URL を使う
function waitForServer() {
  return new Promise((resolve, reject) => {
    let output = "";
    const timer = setTimeout(() => reject(new Error(`ライブ UI が起動しません。\n${output}`)), 30000);
    server.stdout.setEncoding("utf8").on("data", (chunk) => {
      output += chunk;
      const url = output.match(/http:\/\/127\.0\.0\.1:\d+/)?.[0];
      if (url) {
        clearTimeout(timer);
        resolve(url);
      }
    });
    server.stderr.setEncoding("utf8").on("data", (chunk) => (output += chunk));
    exited.then((reason) => {
      clearTimeout(timer);
      reject(new Error(`ライブ UI が起動の前に終了しました（${reason}）。\n${output}`));
    });
  });
}

if (!existsSync(cliDll)) throw new Error(`${cliDll} がありません。先に mise run build を実行してください。`);
// 撮った画像を spec/ へ書くとライブ UI が再読み込みの通知を出すため、spec/ のコピーを配信する
const modelCopy = mkdtempSync(path.join(os.tmpdir(), "bizspec-screens-"));
cpSync("spec", modelCopy, { recursive: true });
const server = spawn("dotnet", [cliDll, "serve", modelCopy, "--no-open"], { stdio: ["ignore", "pipe", "pipe"] });
// 起動の失敗や早い終了も取りこぼさないよう、起動した直後から終了を見張る
const exited = new Promise((resolve) => {
  server.once("exit", (code, signal) => resolve(`終了コード ${code ?? signal}`));
  server.once("error", (error) => resolve(error.message));
});
try {
  const base = await waitForServer();
  playwright("open", base);
  try {
    playwright("resize", "1280", "800");
    // 画面仕様のページは画面イメージを埋め込んで表示する。1回目に撮った画像を配信中のコピーへ反映し、2回目で撮り直す
    for (const pass of [1, 2]) {
      for (const [screen, route] of Object.entries(routes)) {
        // # の後ろだけが違う URL ではページを読み込み直さず、サイドメニューの開閉が前の画面から残る。
        // 画面ごとにクエリーを変えて、毎回読み込み直した状態で撮る
        playwright("goto", `${base}/?screen=${screen}#${route}`);
        await sleep(1000);
        playwright("screenshot", `--filename=${path.join(outDir, `${screen}.png`)}`);
      }
      if (pass === 1) {
        for (const screen of Object.keys(routes)) {
          const file = path.join(outDir, `${screen}.png`);
          copyFileSync(file, path.join(modelCopy, path.relative("spec", file)));
        }
        // ライブ UI が画像の変更を読み込み、そのときに出す通知が消えるまで待つ
        await sleep(4000);
      }
    }
    for (const screen of Object.keys(routes)) console.log(`撮り直しました: ${path.join(outDir, `${screen}.png`)}`);
  } finally {
    // 撮影中のエラーを閉じる処理のエラーで隠さない
    spawnSync(`"${playwrightCli}" ${session} close`, { stdio: "ignore", shell: true });
  }
} finally {
  server.kill();
  await exited;
  rmSync(modelCopy, { recursive: true, force: true });
}
