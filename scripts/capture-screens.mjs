// bizspec 自身のモデル（spec/）にある画面イメージを、ライブ UI から一括で撮り直す。
// mise run spec:screens から実行する（ビルド済みの BizSpec.Cli を使う）。
import { spawn, spawnSync } from "node:child_process";
import { closeSync, cpSync, existsSync, mkdtempSync, openSync, readFileSync, rmSync } from "node:fs";
import os from "node:os";
import path from "node:path";

const port = 5079;
const base = `http://127.0.0.1:${port}/`;
const outDir = path.join("spec", "systems", "bizspec-tool", "ui", "bizspec-cli-viewer");
const cliDll = path.join("src", "BizSpec.Cli", "bin", "Debug", "net10.0", "bizspec.dll");
// package.json で版を固定して導入した playwright-cli を使う
const playwrightCli = path.join("node_modules", ".bin", "playwright-cli");
const session = "-s=bizspec-screens";

// 画面 ID（画面仕様の image のファイル名）と、その画面を表示するライブ UI のルート
const routes = {
  "business-top": "/",
  "business-objects": "/business/objects",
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

async function waitForServer() {
  for (let i = 0; i < 60; i++) {
    try {
      if ((await fetch(base)).ok) return;
    } catch {
      // 起動待ち
    }
    await sleep(500);
  }
  throw new Error(`ライブ UI が起動しません: ${base}`);
}

if (!existsSync(cliDll)) throw new Error(`${cliDll} がありません。先に mise run build を実行してください。`);
// 撮った画像を spec/ へ書くとライブ UI が再読み込みの通知を出すため、spec/ のコピーを配信する
const modelCopy = mkdtempSync(path.join(os.tmpdir(), "bizspec-screens-"));
cpSync("spec", modelCopy, { recursive: true });
const server = spawn("dotnet", [cliDll, "serve", modelCopy, "--port", String(port), "--no-open"], { stdio: "ignore" });
try {
  await waitForServer();
  playwright("open", base);
  try {
    playwright("resize", "1280", "800");
    for (const [screen, route] of Object.entries(routes)) {
      playwright("goto", `${base}#${route}`);
      await sleep(1000);
      const file = path.join(outDir, `${screen}.png`);
      playwright("screenshot", `--filename=${file}`);
      console.log(`撮り直しました: ${file}`);
    }
  } finally {
    // 撮影中のエラーを閉じる処理のエラーで隠さない
    spawnSync(`"${playwrightCli}" ${session} close`, { stdio: "ignore", shell: true });
  }
} finally {
  const exited = new Promise((resolve) => server.once("exit", resolve));
  server.kill();
  await exited;
  rmSync(modelCopy, { recursive: true, force: true });
}
