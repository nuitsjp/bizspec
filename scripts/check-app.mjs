// 試作アプリを起動し、WebView2 の画面を操作して、判定、一時停止、停止、異常終了、録画への映り込みを確かめる。
import assert from "node:assert/strict";
import { execFileSync, spawn, spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer, request } from "node:http";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { chromium } from "playwright-core";

const app = path.resolve("src/BizSpec.App/bin/Release/net10.0-windows/BizSpec.App.exe");
const framework = "bin/Release/net10.0-windows10.0.22621.0";
const purchase = path.resolve("examples/purchase/tests", framework, "PurchaseIntegration.exe");
const counter = path.resolve("tests/CounterTests", framework, "CounterTests.exe");
const work = path.resolve("out/app-tests");
mkdirSync(work, { recursive: true });

async function until(what, check, seconds = 40) {
  const end = Date.now() + seconds * 1000;
  while (Date.now() < end) {
    const value = await check();
    if (value) return value;
    await sleep(150);
  }
  throw new Error("Timeout: " + what);
}
const processes = name => execFileSync("tasklist", ["/FI", `IMAGENAME eq ${name}`, "/FO", "CSV", "/NH"], { encoding: "utf8" })
  .split(/\r?\n/).filter(l => l.startsWith('"')).map(l => +l.split('","')[1]);
const freePort = () => new Promise(resolve => {
  const server = createServer().listen(0, "127.0.0.1", () => {
    const { port } = server.address();
    server.close(() => resolve(port));
  });
});

function diagnose(child) {
  console.log("App exit code:", child.exitCode);
  const { stdout, stderr } = spawnSync("powershell", ["-NoProfile", "-Command", `
    Get-Process | Where-Object MainWindowTitle | Format-Table Id, ProcessName, MainWindowTitle | Out-String -Width 200
    Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Select-Object -First 1 -ExpandProperty CommandLine
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-2) } -ErrorAction SilentlyContinue |
      Where-Object ProviderName -in '.NET Runtime', 'Application Error' | Select-Object -First 2 -ExpandProperty Message
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $i = New-Object Drawing.Bitmap $b.Width, $b.Height
    [Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size)
    $i.Save('${path.join(work, "screen.png")}')`], { encoding: "utf8" });
  console.log(stdout, stderr);
}

async function open(tests, env = {}, { data = mkdtempSync(path.join(work, "run-")), results = path.join(data, "results"), model = "examples/purchase/model" } = {}) {
  // 管理者権限で動く CI では環境変数が効かないため、ポリシーで決めたポートを使う。
  const port = process.env.WEBVIEW2_DEBUG_PORT || await freePort();
  const child = spawn(app, [model, "--tests", tests, "--data", data, "--results", results], {
    stdio: "ignore",
    env: { ...process.env, ...env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: "--remote-debugging-port=" + port },
  });
  const browser = await until("WebView2", () => chromium.connectOverCDP("http://127.0.0.1:" + port).catch(() => null))
    .catch(error => { diagnose(child); throw error; });
  const page = await until("page", () => browser.contexts()[0].pages().find(p => p.url().startsWith("http://127.0.0.1")));
  const base = new URL(page.url()).origin;
  assert.match(await page.title(), /備品購入/);
  await page.goto(base + "/run");
  await until("scenarios", async () => {
    const message = await page.locator("#message").textContent();
    if (message) throw new Error(message);
    return page.locator("#scenario option").count();
  });
  const session = {
    child, page, base, data,
    record: () => page.evaluate(async () => (await fetch("/api/tests/runs/current")).status === 200
      ? (await fetch("/api/tests/runs/current")).json() : null),
    async start(id, mode) {
      const previous = (await session.record())?.id;
      await page.selectOption("#scenario", id);
      await page.selectOption("#mode", mode);
      await page.click("#start");
      return until(id + " started", async () => { const r = await session.record(); return r && r.id !== previous && r; });
    },
    // 画面の判定欄が、その手順の判定を求めているか。
    asked: async target => await page.locator("#judge").isVisible()
      && await page.locator("#target").textContent() === (target === "database" ? "DB 照合" : "手順 " + target.slice(5)),
    waiting: target => until("waiting for " + target, async () => {
      const r = await session.record();
      if (r.finishedAt) throw new Error(`Finished before ${target}: ${r.status} ${r.failure}`);
      return r.waiting === target && await session.asked(target) && r;
    }),
    finished: () => until("finish", async () => { const r = await session.record(); return r?.finishedAt && r; }, 90),
    saved: id => JSON.parse(readFileSync(path.join(data, "runs", id, "record.json"), "utf8")),
    close: async () => {
      if (child.exitCode === null) spawnSync("taskkill", ["/PID", String(child.pid)]);
      await until("app exit", () => child.exitCode !== null);
    },
  };
  return session;
}

const status = (url, options = {}) => new Promise((resolve, reject) => {
  const call = request(url, options, response => { response.resume(); resolve(response.statusCode); });
  call.on("error", reject);
  call.end(options.body);
});

async function access(session) {
  const start = { method: "POST", headers: { "Content-Type": "application/json" }, body: '{"scenario":"F-02","mode":"auto"}' };
  for (const target of ["/", "/run", "/api/snapshot", "/api/tests/runs"]) assert.equal(await status(session.base + target), 403, target);
  assert.equal(await status(session.base + "/api/tests/runs", start), 403);
  const cookies = await session.page.context().cookies(session.base);
  const cookie = cookies.map(c => c.name + "=" + c.value).join("; ");
  assert.equal(await status(session.base + "/run", { headers: { Cookie: cookie } }), 200);
  const foreign = { ...start, headers: { ...start.headers, Cookie: cookie, Origin: "http://127.0.0.1:1" } };
  assert.equal(await status(session.base + "/api/tests/runs", foreign), 403);
  assert.equal(await session.page.evaluate(() => document.cookie), "");
  assert.equal(await session.record(), null);
  console.log("Requests without the app's cookie or from another origin were refused");
}

async function guided(session) {
  const { page } = session;
  await session.start("F-01", "guided");
  await session.waiting("step-1");
  await page.fill("#comment", "画面を確認");
  await page.click("#pass");
  await session.waiting("step-2");
  await page.click("#pause");
  await page.click("#pass");
  await until("paused", async () => (await session.record()).paused);
  await sleep(1000);
  assert.equal((await session.record()).calls[0].steps[2].status ?? null, null);
  await page.click("#resume");
  for (const target of ["step-3", "step-4", "step-5", "step-6", "database", "step-7"]) {
    const record = await until("next judgment", async () => { const r = await session.record(); return (r.waiting || r.finishedAt) && r; });
    if (record.finishedAt) break;
    await until("judge form", () => session.asked(record.waiting));
    assert.ok(await page.locator("#screen").evaluate(image => image.decode().then(() => image.naturalWidth > 0)));
    console.log("judge", record.waiting, "expected around", target);
    await page.click("#pass");
    await until("judged", async () => (await session.record()).waiting !== record.waiting);
  }
  const record = await session.finished();
  assert.equal(record.status, "合格", record.failure);
  const saved = session.saved(record.id);
  assert.equal(saved.mode, "guided");
  assert.match(saved.environment.app, /^\d+\.\d+\.\d+/);
  assert.ok(saved.calls[0].steps.every(s => s.judgment.passed));
  assert.equal(saved.calls[0].steps[0].judgment.comment, "画面を確認");
  assert.equal(saved.calls[0].database.status, "ok");
  console.log("Guided run with pause and resume passed");
}

const cleaned = record => record.calls.at(-1).after.slice(1).every(p => p.status === "ok");

async function stop(session) {
  await session.start("F-01", "guided");
  await session.waiting("step-1");
  await session.page.click("#stop");
  const record = await session.finished();
  assert.equal(record.status, "中断");
  assert.ok(cleaned(session.saved(record.id)));
  console.log("Stopped run removed its test data");
}

async function crash(session) {
  await session.start("F-01", "guided");
  await session.waiting("step-1");
  const [pid] = processes("PurchaseIntegration.exe");
  assert.equal(processes("PurchaseApp.exe").length, 1);
  spawnSync("taskkill", ["/F", "/PID", String(pid)]);
  const record = await session.finished();
  assert.equal(record.status, "エラー");
  assert.match(record.failure, /途中で終了しました/);
  assert.equal(session.saved(record.id).status, "エラー");
  await until("target closed", () => processes("PurchaseApp.exe").length === 0);
  assert.equal(session.child.exitCode, null);
  await session.start("F-02", "auto");
  assert.equal((await session.finished()).status, "合格");
  console.log("The app survived a killed test process, recorded the error and ran the next test");
}

async function close(session) {
  const { id } = await session.start("F-01", "guided");
  await session.waiting("step-1");
  await session.close();
  const file = path.join(session.data, "runs", id, "record.json");
  await until("record after close", () => existsSync(file) && readFileSync(file, "utf8").trim().endsWith("}"));
  const record = session.saved(id);
  assert.equal(record.status, "中断");
  assert.ok(cleaned(record));
  await until("test process exit", () => processes("PurchaseIntegration.exe").length === 0 && processes("PurchaseApp.exe").length === 0);
  console.log("Closing the app stopped the run and removed its test data");
}

// アプリのウィンドウの文字を返す。メニューの名前を渡すと、それを選ぶ。
const window = ({ child }, menu) => execFileSync("powershell", ["-NoProfile", "-Command", `
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $w = [Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id ${child.pid}).MainWindowHandle)
  foreach ($e in $w.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
    $e.Current.Name
    foreach ($m in $e.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
      if ('${menu}' -and $m.Current.Name -eq '${menu}') { $m.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
    }
  }`], { encoding: "utf8", timeout: 30_000 });

// 2台の PC の代わりに、作業フォルダーが異なるアプリを順に使い、同じ保存先を指定する。
async function share() {
  const folder = mkdtempSync(path.join(work, "share-"));
  const results = path.join(folder, "results"), model = path.join(folder, "model");
  const first = path.join(folder, "first"), second = path.join(folder, "second");
  cpSync("examples/purchase/model", model, { recursive: true });
  const stored = id => existsSync(path.join(results, "備品購入", id)) ? readdirSync(path.join(results, "備品購入", id)) : [];
  const use = async (data, action, { env = {}, target = results } = {}) => {
    const session = await open(purchase, env, { data, results: target, model });
    try { return await action(session); } finally { await session.close(); }
  };
  const run = async (session, id, expected) => {
    await session.start(id, "auto");
    const record = await session.finished();
    assert.equal(record.status, expected, record.failure);
    return record;
  };
  // 合格したテストは後ろに並び、画面に入るまで描画されない。
  const shown = async ({ page, base }, status) => {
    await page.goto(base + "/#/tests/systems/purchase/apply?case=f-01");
    return until("specification showing " + status, async () => {
      const text = await page.evaluate(() => {
        const card = document.querySelector('.view.is-active [data-case="f-01"]');
        card?.scrollIntoView();
        return card?.innerText ?? "";
      });
      return text.match(/実行結果\s+(\S+)/)?.[1] === status && text;
    });
  };

  await use(first, async session => {
    await shown(session, "未実行");
    await session.page.goto(session.base + "/run");
    await until("scenarios", () => session.page.locator("#scenario option").count());
    await run(session, "F-01", "合格");
    await shown(session, "合格");
  });
  await use(second, async session => {
    await shown(session, "合格");
    await session.page.goto(session.base + "/run");
    await until("scenarios", () => session.page.locator("#scenario option").count());
    await run(session, "F-01", "不合格");
    const text = await shown(session, "不合格");
    assert.match(text, /DB 照合で差分が 1 件ありました。/);
    assert.match(text, /期待 承認待ち\s+実際 下書き/);
  }, { env: { PURCHASEAPP_DEFECT: "status" } });
  assert.equal(stored("F-01").length, 2);

  await use(first, async session => {
    await shown(session, "不合格");
    const file = path.join(model, "systems/purchase/use-cases/apply.yaml");
    const original = readFileSync(file, "utf8");
    writeFileSync(file, original.replace("27インチ", "24インチ"));
    assert.match(await shown(session, "再確認"), /品名：24インチ/);
    writeFileSync(file, original);
    await shown(session, "不合格");
  });
  console.log("Both records were kept, and the specification followed the latest verdict and the edited model");

  // 保存先に接続できない間の記録は手元に残り、接続できるようになってから保存できる。
  const offline = path.join(folder, "offline");
  writeFileSync(offline, "");
  await use(first, async session => {
    await run(session, "F-02", "合格");
    await shown(session, "不合格");
    await until("notice", () => window(session, "").includes("実行結果はこの PC に残っています"));
    rmSync(offline);
    window(session, "結果を更新");
    await until("notice to disappear", () => !window(session, "").includes("実行結果はこの PC に残っています"));
  }, { target: path.join(offline, "results") });
  assert.equal(readdirSync(path.join(offline, "results", "備品購入", "F-02")).length, 1);
  console.log("A record made while the folder was unavailable was stored after reconnecting");
}

// 前面に全画面で重ねたウィンドウが、確認ダイアログを撮った画像に映るかを、重ねない場合と比べる。
const powershell = script => ["-NoProfile", "-STA", "-Command", script];
const user32 = `Add-Type -Namespace Win -Name Api -MemberDefinition '
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f);
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);'`;
function similarity(a, b) {
  const { stderr } = spawnSync("ffmpeg", ["-hide_banner", "-i", a, "-i", b, "-lavfi", "ssim", "-f", "null", "-"], { encoding: "utf8", stdio: ["ignore", "ignore", "pipe"], timeout: 30_000 });
  const value = stderr.match(/All:([\d.]+)/);
  if (!value) throw new Error(stderr);
  return +value[1];
}
async function overlap() {
  const env = { COUNTERAPP_DEFECT: "reset" };
  const image = folder => {
    const [run] = readdirSync(path.join(folder, "runs"));
    return path.join(folder, "runs", run, "03-after.png");
  };
  const direct = name => {
    const folder = mkdtempSync(path.join(work, name));
    const { status: code } = spawnSync(counter, ["run", "C-01"], { cwd: folder, env: { ...process.env, ...env }, stdio: "ignore", timeout: 90_000 });
    assert.equal(code, 1, name);
    return image(folder);
  };
  const plain = direct("plain-");
  console.log("Recorded without an overlapping window");

  const session = await open(counter, env);
  let covered;
  try {
    execFileSync("powershell", powershell(`${user32}
      $w = (Get-Process -Id ${session.child.pid}).MainWindowHandle
      if (-not [Win.Api]::SetWindowPos($w, [IntPtr](-1), 0, 0, [Win.Api]::GetSystemMetrics(0), [Win.Api]::GetSystemMetrics(1), 0x50)) { exit 1 }`), { timeout: 30_000 });
    await session.start("C-01", "auto");
    assert.equal((await session.finished()).status, "不合格");
    covered = image(session.data);
  } finally { await session.close(); }
  console.log("Recorded under the app");

  // 取り込みから外していないウィンドウを重ねて、この比較で映り込みを検出できることを確かめる。
  const cover = spawn("powershell", powershell(`Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $w = New-Object Windows.Forms.Form -Property @{ FormBorderStyle = 'None'; WindowState = 'Maximized'; TopMost = $true; BackColor = 'Magenta' }
    $w.Add_Shown({ [Console]::WriteLine('ready') }); $null = $w.ShowDialog()`), { stdio: ["ignore", "pipe", "ignore"] });
  let ready = false;
  cover.stdout.once("data", () => ready = true);
  let control;
  try {
    await until("covering window", () => {
      if (cover.exitCode !== null) throw new Error("The covering window closed");
      return ready;
    });
    control = direct("control-");
  } finally { cover.kill(); }

  const result = { app: similarity(plain, covered), control: similarity(plain, control) };
  console.log("Similarity to the run without an overlapping window:", result);
  assert.ok(result.app > 0.98, "The app appeared in the recording");
  if (process.env.CI) assert.ok(result.control < 0.98, "The control window was not captured, so this comparison proves nothing");
}

const steps = { access, guided, stop, crash, close };
if (process.argv[2] === "overlap") await overlap();
else if (process.argv[2] === "share") await share();
else {
  const selected = process.argv[2] ? [steps[process.argv[2]]] : Object.values(steps);
  const session = await open(purchase);
  try { for (const step of selected) await step(session); }
  finally { await session.close(); }
}
process.exit(0);
