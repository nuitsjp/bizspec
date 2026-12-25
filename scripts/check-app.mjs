// アプリを起動し、起動画面と WebView2 の画面を操作して、セットの選択、実行と判定、履歴、結果の共有、異常終了、録画への映り込みを確かめる。
import assert from "node:assert/strict";
import { execFileSync, spawn, spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { createServer, request } from "node:http";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { chromium } from "playwright-core";

// 配布用の ZIP を展開したアプリも、同じ検査で確かめる。
const app = path.resolve(process.env.BIZSPEC_APP || "src/BizSpec.App/bin/Release/net10.0-windows/BizSpec.App.exe");
const framework = "bin/Release/net10.0-windows10.0.22621.0";
const purchaseTests = path.resolve("examples/purchase/tests", framework, "PurchaseIntegration.exe");
const counter = path.resolve("tests/CounterTests", framework, "CounterTests.exe");
const work = path.resolve("out/app-tests");
mkdirSync(work, { recursive: true });

const purchase = { file: path.resolve("examples/purchase.bizspec"), product: "備品購入" };
const orders = { file: path.resolve("examples/order-management.bizspec"), product: "法人受注・出荷管理" };
const spec = { file: path.resolve("bizspec.bizspec"), product: "bizspec" };
// 検査用のモデルとテスト用プログラムを組み合わせる。
const newSet = (folder, model, tests) => {
  const file = path.join(folder, "check.bizspec");
  mkdirSync(folder, { recursive: true });
  writeFileSync(file, JSON.stringify({ model: path.resolve(model), tests }));
  return { file, product: "備品購入" };
};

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

// 利用者の設定を変えないように、設定と作業中のデータは検査用のフォルダー（data）に置く。
async function launch(args, env, data) {
  // 管理者権限で動く CI では環境変数が効かないため、ポリシーで決めたポートを使う。
  const port = process.env.WEBVIEW2_DEBUG_PORT || await freePort();
  const child = spawn(app, [...args, "--data", data], {
    stdio: "ignore",
    env: { ...process.env, ...env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: "--remote-debugging-port=" + port },
  });
  return { pid: child.pid, port, child };
}

const folderOf = (data, set) => {
  const sets = path.join(data, "sets");
  return !existsSync(sets) ? undefined : readdirSync(sets).map(name => path.join(sets, name)).find(folder =>
    existsSync(path.join(folder, "set.json")) && JSON.parse(readFileSync(path.join(folder, "set.json"), "utf8")).file === set.file);
};
const saveTo = (data, set, results) => {
  mkdirSync(path.join(data, "products"), { recursive: true });
  writeFileSync(path.join(data, "products", set.product + ".json"), JSON.stringify({ results }));
};
const consent = "テスト用プログラムの確認", startWindow = "セットを開く — bizspec";
const allow = pid => until("confirmation of the test program", () => press(pid, consent, "開く"));

async function open(set, env = {}, { data = mkdtempSync(path.join(work, "run-")), results = path.join(data, "results") } = {}) {
  saveTo(data, set, results);
  const known = folderOf(data, set);
  const started = await launch([set.file], env, data);
  if (!known) await allow(started.pid);
  return attach(started, set, data, results);
}

const connections = new Map();
async function attach({ pid, port, child }, set, data, results, { built = true } = {}) {
  const connect = async () => connections.get(port) ?? await chromium.connectOverCDP("http://127.0.0.1:" + port)
    .then(browser => { connections.set(port, browser); return browser; }).catch(() => null);
  const browser = await until("WebView2", connect).catch(error => { if (child) diagnose(child); throw error; });
  const page = await until("page of " + set.product, async () => {
    for (const page of browser.contexts()[0].pages())
      if (page.url().startsWith("http://127.0.0.1") && (await page.title().catch(() => "")).startsWith(set.product + " —")) return page;
  });
  const base = new URL(page.url()).origin;
  const list = async () => {
    await page.goto(base + "/run");
    return until("list of tests", async () => +await page.locator("#total").textContent());
  };
  const total = built ? await list() : 0;
  const session = {
    pid, port, child, page, base, data, list, total, folder: folderOf(data, set),
    record: () => page.evaluate(async () => {
      const response = await fetch("/api/tests/runs/current");
      return response.status === 200 ? response.json() : null;
    }),
    async start(id, mode) {
      const previous = (await session.record())?.id;
      // 終わったばかりの画面が結果に切り替わってから、実行前の画面を開く。
      await page.waitForFunction(() => !running(state.live));
      await page.evaluate(id => openScenario(id), id);
      await until(id + " opened", () => page.locator("[data-action=start]").isEnabled());
      if (mode) await page.selectOption("#mode", mode);
      await page.click("[data-action=start]");
      return until(id + " started", async () => { const r = await session.record(); return r && r.id !== previous && r; });
    },
    // 画面が、その行の判定を求めているか。
    asked: async target => await page.locator("#steps [data-verdict=ok]").isVisible()
      && await page.locator("#decision").getAttribute("data-target") === target,
    waiting: target => until("waiting for " + target, async () => {
      const r = await session.record();
      if (r.finishedAt) throw new Error(`Finished before ${target}: ${r.status} ${r.failure}`);
      return r.waiting === target && await session.asked(target) && r;
    }),
    async judge(target, comment = "") {
      await session.waiting(target);
      await page.fill("#comment", comment);
      await page.click("#steps [data-verdict=ok]");
      await until("judged " + target, async () => (await session.record()).waiting !== target);
    },
    finished: () => until("finish", async () => { const r = await session.record(); return r?.finishedAt && r; }, 90),
    // 終了した記録は、手元から保存先へ移る。
    saved: id => until("record " + id, () => {
      const [found] = stored(results).filter(run => run.endsWith("-" + id));
      return found && JSON.parse(readFileSync(path.join(found, "record.json"), "utf8"));
    }),
    // 検査が途中で失敗して実行中のままなら、中断して閉じる。
    close: async ({ last = true } = {}) => {
      spawnSync("taskkill", ["/PID", String(pid)]);
      await until("app exit", () => !alive(pid) || dialog(session, "bizspec", "OK") && false);
      if (last) await released(port);
    },
  };
  return session;
}

const stored = results => !existsSync(results) ? [] : readdirSync(results).flatMap(product => readdirSync(path.join(results, product))
  .flatMap(test => readdirSync(path.join(results, product, test)).map(run => path.join(results, product, test, run))).filter(run => existsSync(path.join(run, "record.json"))));

const alive = pid => processes("BizSpec.App.exe").includes(pid);
// 画面のプロセスが終わってから、同じポートを次の検査で使う。
const released = async port => {
  connections.delete(port);
  await until("WebView2 exit", () => fetch(`http://127.0.0.1:${port}/json/version`).then(() => false, () => true));
};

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
  await session.judge("step-1", "画面を確認");
  await session.waiting("step-2");
  await page.evaluate(() => api("tests/runs/current/pause", {}));
  await page.click("#steps [data-verdict=ok]");
  await until("paused", async () => (await session.record()).paused);
  await sleep(1000);
  assert.equal((await session.record()).calls[0].steps[2].status ?? null, null);
  await page.click("[data-action=resume]");
  while (true) {
    const record = await until("next judgment", async () => { const r = await session.record(); return (r.waiting || r.finishedAt) && r; });
    if (record.finishedAt) break;
    await session.waiting(record.waiting);
    if (record.waiting === "database") await page.locator("#database table").first().waitFor();
    else assert.ok(await page.locator("#still").evaluate(image => image.decode().then(() => image.naturalWidth > 0)));
    console.log("judge", record.waiting);
    await session.judge(record.waiting);
  }
  const record = await session.finished();
  assert.equal(record.status, "合格", record.failure);
  const saved = await session.saved(record.id);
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
  await session.page.click("[data-action=stop]");
  await session.page.click("[data-action=end]");
  const record = await session.finished();
  assert.equal(record.status, "中断");
  assert.ok(cleaned(await session.saved(record.id)));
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
  assert.equal((await session.saved(record.id)).status, "エラー");
  await until("target closed", () => processes("PurchaseApp.exe").length === 0);
  assert.ok(alive(session.pid));
  await session.start("F-02", "auto");
  assert.equal((await session.finished()).status, "合格");
  console.log("The app survived a killed test process, recorded the error and ran the next test");
}

async function close(session) {
  const { id } = await session.start("F-01", "guided");
  await session.waiting("step-1");
  const ask = async answer => {
    spawnSync("taskkill", ["/PID", String(session.pid)]);
    await until("confirmation before closing", () => dialog(session, "bizspec", answer));
  };
  await ask("キャンセル");
  await sleep(500);
  assert.equal((await session.record()).waiting, "step-1");
  await ask("OK");
  await until("app exit", () => !alive(session.pid));
  const record = await session.saved(id);
  assert.equal(record.status, "中断");
  assert.ok(cleaned(record));
  await until("test process exit", () => processes("PurchaseIntegration.exe").length === 0 && processes("PurchaseApp.exe").length === 0);
  console.log("Closing the app asked first, stopped the run, removed its test data and stored the record");
}

// アプリが開いた確認のダイアログに答える。ダイアログがまだなければ false を返す。
const dialog = ({ pid }, title, answer) => execFileSync("powershell", ["-NoProfile", "-Command", `
  Add-Type -Namespace Win -Name Dialog -MemberDefinition '
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);'
  $h = [IntPtr]::Zero; $owner = 0
  while (($h = [Win.Dialog]::FindWindowEx([IntPtr]::Zero, $h, '#32770', '${title}')) -ne [IntPtr]::Zero) {
    $null = [Win.Dialog]::GetWindowThreadProcessId($h, [ref]$owner)
    if ($owner -eq ${pid}) { if ([Win.Dialog]::PostMessage($h, 0x111, [IntPtr]${answer === "OK" ? 1 : 2}, [IntPtr]::Zero)) { 'done' }; break }
  }`], { encoding: "utf8", timeout: 30_000 }).includes("done");

// アプリのウィンドウの文字を返す。メニューの名前を渡すと、それを選ぶ。
const window = ({ pid }, menu) => execFileSync("powershell", ["-NoProfile", "-Command", `
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $w = [Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id ${pid}).MainWindowHandle)
  foreach ($e in $w.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
    $e.Current.Name
    foreach ($m in $e.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
      if ('${menu}' -and $m.Current.Name -eq '${menu}') { $m.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
    }
  }`], { encoding: "utf8", timeout: 30_000 });

// 起動画面とダイアログを操作する。$all は、指定した題名のウィンドウの中の要素。ウィンドウがまだなければ空の文字列を返す。
const automate = (pid, title, script) => execFileSync("powershell", ["-NoProfile", "-Command", `
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $a = [Windows.Automation.AutomationElement]; $true_ = [Windows.Automation.Condition]::TrueCondition
  $own = New-Object Windows.Automation.PropertyCondition($a::ProcessIdProperty, ${pid})
  $named = New-Object Windows.Automation.PropertyCondition($a::NameProperty, '${title}')
  $type = New-Object Windows.Automation.PropertyCondition($a::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
  $w = $null
  foreach ($top in $a::RootElement.FindAll('Children', $own)) {
    if ($top.Current.Name -eq '${title}') { $w = $top }
    $inner = $top.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition($named, $type)))
    if ($inner) { $w = $inner; break }
  }
  if ($w) { $all = $w.FindAll('Descendants', $true_)
  ${script} }`], { encoding: "utf8", timeout: 30_000 });
const press = (pid, title, name) => automate(pid, title, `
  foreach ($e in $all) { if ($e.Current.Name -eq '${name}' -and $e.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' -and $e.Current.IsEnabled) {
    $e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); 'done'; break } }`).includes("done");
const choose = (pid, name) => automate(pid, startWindow, `
  foreach ($e in $all) { if ($e.Current.Name -like '${name}*' -and $e.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem') {
    $e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); 'done'; break } }`).includes("done");
const text = (pid, title = startWindow) => automate(pid, title, "foreach ($e in $all) { $e.Current.Name }");
const click = (pid, title, name) => until(name, () => press(pid, title, name));
// ファイルを選ぶダイアログに、フルパスを入力して決定する。ファイル名の欄は UI オートメーションで取得できないため、ウィンドウとして探す。
const pick = (pid, title, file) => until(title, () => { const out = execFileSync("powershell", ["-NoProfile", "-Command", `
  Add-Type -Namespace Win -Name Picker -MemberDefinition '
public delegate bool Found(IntPtr h, IntPtr p);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
[DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
[DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, Found f, IntPtr p);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
[DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessage")] public static extern IntPtr Select(IntPtr h, uint m, IntPtr w, IntPtr l);
[DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessage")] public static extern IntPtr Read(IntPtr h, uint m, IntPtr w, System.Text.StringBuilder l);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
public static string List(IntPtr dialog) {
  var all = new System.Text.StringBuilder();
  EnumChildWindows(dialog, (h, p) => {
    var c = new System.Text.StringBuilder(64); GetClassName(h, c, 64);
    if (c.ToString() == "Edit") { var t = new System.Text.StringBuilder(1024); Read(h, 0xD, (IntPtr)1024, t); var q = new System.Text.StringBuilder(64); GetClassName(GetParent(h), q, 64);
      all.Append("EDIT id=" + GetDlgCtrlID(h) + " visible=" + IsWindowVisible(h) + " parent=" + q + " text=" + t + "; "); }
    return true; }, IntPtr.Zero);
  return all.ToString(); }
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
public static IntPtr Name(IntPtr dialog) {
  IntPtr name = IntPtr.Zero;
  EnumChildWindows(dialog, (h, p) => {
    var c = new System.Text.StringBuilder(64); GetClassName(h, c, 64); int id = GetDlgCtrlID(h);
    if (c.ToString() == "Edit" && (id == 1148 || id == 1001)) { name = h; return false; }
    return true; }, IntPtr.Zero);
  return name; }'
  $h = [IntPtr]::Zero; $owner = 0
  while (($h = [Win.Picker]::FindWindowEx([IntPtr]::Zero, $h, '#32770', '${title}')) -ne [IntPtr]::Zero) {
    $null = [Win.Picker]::GetWindowThreadProcessId($h, [ref]$owner)
    $name = [Win.Picker]::Name($h)
    if ($owner -eq ${pid} -and $name -ne [IntPtr]::Zero) {
      Start-Sleep -Milliseconds 300
      [Win.Picker]::List($h)
      # 文字列をまとめて設定すると、保存のダイアログが既定のファイル名を使うことがある。全体を選択し、1文字ずつ入力する。
      $null = [Win.Picker]::Select($name, 0xB1, [IntPtr]::Zero, [IntPtr](-1))
      foreach ($c in '${file}'.ToCharArray()) { $null = [Win.Picker]::Select($name, 0x102, [IntPtr][int]$c, [IntPtr]1) }
      Start-Sleep -Milliseconds 300
      [Win.Picker]::List($h)
      if ([Win.Picker]::PostMessage($h, 0x111, [IntPtr]1, [IntPtr]::Zero)) { 'done' }; break } }`],
  { encoding: "utf8", timeout: 30_000 }); if (out.trim()) console.log("PICK", title, out); return out.includes("done"); });

// 2台の PC の代わりに、作業フォルダーが異なるアプリを順に使い、同じ保存先を指定する。
async function share() {
  const folder = mkdtempSync(path.join(work, "share-"));
  const results = path.join(folder, "results"), model = path.join(folder, "model");
  const first = path.join(folder, "first"), second = path.join(folder, "second");
  cpSync("examples/purchase/model", model, { recursive: true });
  const set = newSet(folder, model, purchaseTests);
  const records = () => stored(results).filter(run => path.basename(path.dirname(run)) === "F-01");
  const use = async (data, action, { env = {}, target = results } = {}) => {
    const session = await open(set, env, { data, results: target });
    try { return await action(session); } finally { await session.close(); }
  };
  const run = async (session, id, expected) => {
    await session.start(id, "auto");
    const record = await session.finished();
    assert.equal(record.status, expected, record.failure);
    return record;
  };
  // 合格したテストは後ろに並び、画面に入るまで描画されない。
  const shown = async (session, status) => {
    const { page, base } = session;
    await page.goto(base + "/#/tests/systems/purchase/apply?case=f-01");
    return until("specification showing " + status, async () => {
      const text = await page.evaluate(() => {
        const card = document.querySelector('.view.is-active [data-case="f-01"]');
        card?.scrollIntoView();
        return card?.innerText ?? "";
      });
      return text.match(/実行結果\s+(\S+)/)?.[1] === status && text;
    }).catch(async error => {
      const card = await page.locator('.view.is-active [data-case="f-01"]').innerText().catch(() => "No card");
      console.log(window(session, ""), page.url(), card.slice(0, 600));
      throw error;
    });
  };

  await use(first, async session => {
    await shown(session, "未実行");
    await session.list();
    await run(session, "F-01", "合格");
    await shown(session, "合格");
  });
  await use(second, async session => {
    await shown(session, "合格");
    await session.list();
    await run(session, "F-01", "不合格");
    const text = await shown(session, "不合格");
    assert.match(text, /DB 照合で差分が 1 件ありました。/);
    assert.match(text, /期待 承認待ち\s+実際 下書き/);
  }, { env: { PURCHASEAPP_DEFECT: "status" } });
  assert.equal(records().length, 2);

  await use(first, async session => {
    await shown(session, "不合格");
    const file = path.join(model, "systems/purchase/use-cases/apply.yaml");
    const original = readFileSync(file, "utf8");
    writeFileSync(file, original.replace("27インチ", "24インチ"));
    assert.match(await shown(session, "再確認"), /品名：24インチ/);
    writeFileSync(file, original);
    await shown(session, "不合格");
    await compareAndDelete(session);
  });
  console.log("Both records were kept, and the specification followed the latest verdict and the edited model");

  // 2件の結果を比べ、1件ずつ、またはまとめて削除する。仕様書には残った記録の結果を表示する。
  async function compareAndDelete(session) {
    const { page } = session;
    const openHistory = async count => {
      await session.list();
      await page.evaluate(() => { location.hash = "#history"; });
      await until(count + " records", async () => await page.locator("[data-select]").count() === count);
    };
    await openHistory(2);
    await page.check("#selectAll");
    await page.click("[data-action=compare]");
    const text = await page.locator("table.compare").innerText();
    assert.match(text, /合格[\s\S]*不合格/);
    assert.match(text, /下書き（期待値 承認待ち）/);
    assert.ok(await page.locator("table.compare .differs").count() < await page.locator("table.compare .same").count());
    await page.screenshot({ path: path.join(work, "compare.png") });

    // 最新の記録を開いて削除する。
    await openHistory(2);
    await page.locator("[data-run]").first().click();
    await page.click("[data-action=delete]");
    await page.click("#confirmDelete");
    await until("one record", () => records().length === 1);
    await shown(session, "合格");
    await openHistory(1);
    await page.check("#selectAll");
    await page.click("[data-action=delete-selected]");
    await page.click("#confirmDelete");
    await until("no records", () => records().length === 0);
    await shown(session, "未実行");
    console.log("Two records were compared, then removed one at a time and in bulk");
  }

  // 保存先に接続できない間の記録は手元に残り、接続できるようになってから保存できる。
  const offline = path.join(folder, "offline");
  writeFileSync(offline, "");
  await use(first, async session => {
    await session.list();
    const { id } = await run(session, "F-02", "合格");
    await session.page.click("[data-action=history-of]");
    await session.page.locator(`[data-run="${id}"]`).waitFor();
    await shown(session, "未実行");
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

  const data = mkdtempSync(path.join(work, "run-"));
  const session = await open(newSet(data, "examples/purchase/model", counter), env, { data });
  let covered;
  try {
    execFileSync("powershell", powershell(`${user32}
      $w = (Get-Process -Id ${session.pid}).MainWindowHandle
      if (-not [Win.Api]::SetWindowPos($w, [IntPtr](-1), 0, 0, [Win.Api]::GetSystemMetrics(0), [Win.Api]::GetSystemMetrics(1), 0x50)) { exit 1 }`), { timeout: 30_000 });
    await session.start("C-01", "auto");
    const { id, status: verdict } = await session.finished();
    assert.equal(verdict, "不合格");
    await session.saved(id);
    covered = path.join(stored(path.join(session.data, "results"))[0], "03-after.png");
  } catch (error) { console.log(error); throw error; } finally { await session.close(); }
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

// 起動画面で新しいセットを作り、次からは一覧で開く。テスト用プログラムは、場所を確かめてから起動する。
// 保存先を選ばなければ、アプリの直下の Share に保存する。
async function first() {
  const data = mkdtempSync(path.join(work, "run-"));
  const folder = path.join(data, "product"), file = path.join(folder, "備品購入.bizspec");
  cpSync("examples/purchase/model", path.join(folder, "model"), { recursive: true });
  const share = path.join(path.dirname(app), "Share");
  const before = stored(share);
  const create = async (pid, tests) => {
    await click(pid, startWindow, "新しいセット…");
    await pick(pid, "仕様の bizspec.yaml を選択", path.join(folder, "model", "bizspec.yaml"));
    await pick(pid, "テスト用プログラムを選択", tests);
    await pick(pid, "セットのファイルの保存場所", file);
  };
  const shows = (pid, expected) => until(expected, () => text(pid).includes(expected));

  const started = await launch([], {}, data);
  try {
    await shows(started.pid, "使用したセットはありません");
    await create(started.pid, purchaseTests);
    const shown = await until("consent", () => text(started.pid, consent));
    for (const expected of ["備品購入", file, purchaseTests, share]) assert.ok(shown.includes(expected), expected);
    await click(started.pid, consent, "キャンセル");
    await shows(started.pid, "使用したセットはありません");
    assert.equal(processes("PurchaseIntegration.exe").length, 0);
    // テスト用ではないプログラムでは作れない。
    await create(started.pid, path.resolve("src/BizSpec.Cli/bin/Release/net10.0/bizspec.exe"));
    await allow(started.pid);
    await shows(started.pid, "セットを作成できませんでした。");
    assert.ok(!existsSync(file));
    await create(started.pid, purchaseTests);
    await allow(started.pid);
  } catch (error) { console.log(error, text(started.pid)); spawnSync("taskkill", ["/F", "/PID", String(started.pid)]); throw error; }
  const set = { file, product: "備品購入" };
  const session = await attach(started, set, data, share);
  try {
    assert.deepEqual(JSON.parse(readFileSync(file, "utf8")), { model: "model", tests: path.relative(folder, purchaseTests).replaceAll("\\", "/") });
    await session.start("F-02", "auto");
    const { id, status: verdict } = await session.finished();
    assert.equal(verdict, "合格");
    const added = await until("record in the default folder", () => stored(share).find(run => !before.includes(run)));
    assert.ok(added.endsWith(id));
    await session.page.evaluate(id => api("records/delete", { ids: [id] }), id);
    assert.deepEqual(stored(share), before);
  } catch (error) { console.log(error); throw error; } finally { await session.close(); }
  console.log("A new set was created, asked for permission first and stored the record under the app's folder");

  // 2回目は、選択済みの行をそのまま開く。確認は出ない。
  const again = await launch([], {}, data);
  await click(again.pid, startWindow, "開く");
  await (await attach(again, set, data, share)).close();

  rmSync(file);
  const missing = await launch([], {}, data);
  await click(missing.pid, startWindow, "開く");
  await shows(missing.pid, "セットのファイルが見つかりません。");
  await click(missing.pid, startWindow, "一覧から外す");
  await shows(missing.pid, "使用したセットはありません");
  spawnSync("taskkill", ["/PID", String(missing.pid)]);
  await until("app exit", () => !alive(missing.pid));
  console.log("The set was reopened from the list, and removed from it after its file was gone");

  // ビルド前でも仕様書を開き、ビルドした後に「結果を更新」を選ぶとテストを実行できる。
  const tests = path.join(data, "tests"), unbuilt = newSet(data, "examples/purchase/model", path.join(tests, "PurchaseIntegration.exe"));
  const early = await launch([unbuilt.file], {}, data);
  await until("missing program", () => text(early.pid, consent).includes("ファイルがありません"));
  await allow(early.pid);
  const opened = await attach(early, unbuilt, data, share, { built: false });
  try {
    await opened.page.goto(opened.base + "/run");
    await opened.page.getByText("テスト用プログラムがありません。").waitFor();
    cpSync(path.dirname(purchaseTests), tests, { recursive: true });
    window(opened, "結果を更新");
    await until("list of tests", async () => +await opened.page.locator("#total").textContent({ timeout: 1000 }).catch(() => 0) === 11);
  } catch (error) { console.log(error); throw error; } finally { await opened.close(); }
  console.log("The specification opened before the build, and the tests appeared after it");
}

// 2つのセットを同時に開き、互いの画面、実行、結果に影響しないことを確かめる。
async function sets() {
  const session = await open(purchase);
  const { data } = session;
  const others = processes("BizSpec.App.exe");
  let second;
  try {
    const results = path.join(data, "other-results");
    saveTo(data, spec, results);
    window(session, "セットを開く…");
    const pid = await until("start window", () => processes("BizSpec.App.exe").find(id => !others.includes(id)));
    await click(pid, startWindow, "セットのファイルを開く…");
    await pick(pid, "セットのファイルを開く", spec.file);
    await allow(pid);
    second = await attach({ pid, port: session.port }, spec, data, results);
    assert.notEqual(second.folder, session.folder);
    await session.start("F-01", "guided");
    await session.waiting("step-1");
    await second.start("F-bootstrap-cli-happy");
    const other = await second.finished();
    assert.equal(other.status, "合格", other.failure);
    await second.saved(other.id);
    assert.deepEqual(readdirSync(results), ["bizspec"]);
    await session.waiting("step-1");

    // 開いているセットは、もう一度開くと前面に出るだけで、一覧からも外せない。
    const repeated = await launch([purchase.file], {}, data);
    await until("second start to exit", () => repeated.child.exitCode !== null);
    const list = await launch([], {}, data);
    await until("list", () => choose(list.pid, "備品購入"));
    await click(list.pid, startWindow, "一覧から外す");
    await until("refusal", () => text(list.pid).includes("開いているセットは一覧から外せません。"));
    spawnSync("taskkill", ["/PID", String(list.pid)]);
    await until("list to close", () => !alive(list.pid));

    await second.close({ last: false });
    second = null;
    await session.page.click("[data-action=stop]");
    await session.page.click("[data-action=end]");
    const record = await session.finished();
    assert.equal(record.status, "中断");
    await session.saved(record.id);
    assert.deepEqual(readdirSync(path.join(data, "results")), ["備品購入"]);
  } catch (error) { console.log(error); throw error; } finally {
    await second?.close({ last: false });
    await session.close();
  }
  console.log("Two sets ran at the same time, kept their records apart, and the open set was neither opened twice nor removed");
}

// 書き出した一式を Web サーバーに置き、画像と動画が開くまで読み込まれないことと、編集や実行の機能、実行者の情報を含まないことを確かめる。
async function site(session, record) {
  const folder = path.join(session.data, "site");
  execFileSync(path.resolve("src/BizSpec.Cli/bin/Release/net10.0/bizspec.exe"), ["export", "examples/purchase/model", "--site", "-o", folder,
    "--definitions", path.join(session.folder, "definitions.json"), "--results", path.join(session.data, "results", "備品購入")]);
  const html = readFileSync(path.join(folder, "index.html"), "utf8");
  for (const text of [record.environment.user, record.environment.machine, "/api/", "を実行する", "data-edit-toggle", "base64,"])
    assert.ok(text && !html.includes(text), text + " is in the exported file");

  const types = { ".html": "text/html; charset=utf-8", ".png": "image/png", ".webm": "video/webm" };
  const requested = [];
  const server = createServer((request, response) => {
    const name = request.url === "/" ? "/index.html" : request.url;
    requested.push(name);
    const file = path.join(folder, name);
    if (!existsSync(file)) return response.writeHead(404).end();
    const content = readFileSync(file), range = request.headers.range?.match(/bytes=(\d+)-(\d*)/);
    const start = +(range?.[1] ?? 0), end = range?.[2] ? +range[2] : content.length - 1;
    response.writeHead(range ? 206 : 200, { "Content-Type": types[path.extname(file)], "Accept-Ranges": "bytes",
      ...range && { "Content-Range": `bytes ${start}-${end}/${content.length}` } });
    response.end(content.subarray(start, end + 1));
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_MCP_EXECUTABLE_PATH });
  try {
    const page = await browser.newPage();
    await page.goto(`http://127.0.0.1:${server.address().port}/#/tests/systems/purchase/apply?case=f-01`);
    const card = page.locator('.view.is-active [data-case="f-01"]');
    await card.getByText("実行結果　合格").waitFor();
    await sleep(500);
    const media = () => requested.filter(name => name.startsWith("/media/"));
    assert.deepEqual(media(), []);
    await card.getByRole("button", { name: "画面", exact: true }).first().click();
    const image = page.locator(".evidence-dialog img");
    await until("image", () => image.evaluate(i => i.complete && i.naturalWidth > 0));
    assert.equal(media().length, 1);
    await page.click(".evidence-dialog button");
    const button = card.getByRole("button", { name: "動画" }).last();
    const start = +await button.getAttribute("data-start");
    await button.click();
    await until("movie at " + start, () => page.locator(".evidence-dialog video").evaluate((v, start) =>
      v.duration > 1 && !v.seeking && v.readyState >= 2 && Math.abs(v.currentTime - Math.min(start, v.duration)) < 0.1, start));
    assert.match(media().at(-1), /\.webm$/);
  } finally {
    await browser.close();
    server.closeAllConnections();
    server.close();
  }
  console.log("The exported site showed the result, and loaded its images and movies only when opened");
}

// 備品購入の全件を実行し、履歴に並ぶことと、2回目の結果を前回と比べられること、Web に書き出した結果を開けることを確かめる。
async function all() {
  const session = await open(purchase);
  const { page } = session;
  try {
    assert.equal(session.total, 11);
    const ids = await page.evaluate(() => state.project.scenarios.map(s => s.scenario));
    await page.check("#keepEvidence");
    await session.start("F-01", "auto");
    const kept = await session.finished();
    assert.equal(kept.status, "合格", kept.failure);
    assert.equal((await session.saved(kept.id)).movie, "movie.webm");
    await site(session, kept);
    // 残した記録の動画を、実行前の画面で再生できる。
    await session.list();
    await page.evaluate(() => { location.hash = "#F-01"; });
    await page.locator("#transport").waitFor();
    await page.click("[data-view=movie]");
    if (!process.env.BIZSPEC_NO_CAPTURE) await until("movie", () => page.locator("#movie").evaluate(movie => movie.duration > 1));
    for (const id of ids) {
      await session.start(id, "auto");
      const record = await session.finished();
      assert.equal(record.status, "合格", `${id} ${record.failure}`);
      console.log(id, record.status);
    }
    await until("records", () => stored(path.join(session.data, "results")).length === 12);
    await page.evaluate(() => { location.hash = "#history"; });
    await until("history", async () => await page.locator("[data-select]").count() === 12);
    await page.selectOption("#filterScenario", "F-01");
    assert.equal(await page.locator("[data-select]").count(), 2);
    await page.check("#selectAll");
    await page.click("[data-action=compare]");
    assert.match(await page.locator(".history-inner:has(table.compare)").innerText(), /相違 0件/);
  } catch (error) { console.log(error); throw error; } finally { await session.close(); }
  console.log("All purchase tests passed from the app, and a rerun was compared with its previous record");
}

// bizspec と受注管理のテストを開く。自動で確かめるものと、人が操作して判定するものがある。
async function models() {
  const own = await open(spec);
  try {
    assert.equal(own.total, 62);
    await own.start("F-bootstrap-cli-happy");
    const record = await own.finished();
    assert.equal(record.status, "合格", record.failure);
    assert.equal(record.mode, "auto");
    await own.saved(record.id);
  } catch (error) { console.log(error); throw error; } finally { await own.close(); }
  const session = await open(orders);
  const { page } = session;
  try {
    assert.equal(session.total, 20);
    await session.start("B-happy-auto-approved");
    await session.waiting("c0-before-0");
    await page.click("#steps [data-verdict=ok]");
    await until("request for a comment", async () => /実測内容/.test(await page.locator("#toast").textContent()));
    let handed = false;
    while (true) {
      const record = await until("next judgment", async () => { const r = await session.record(); return (r.waiting || r.finishedAt) && r; });
      if (record.finishedAt) break;
      await session.waiting(record.waiting);
      if (record.waiting === "c1-before-0") handed = /記入 c0-after-0/.test(await page.locator("#gate").innerText());
      await session.judge(record.waiting, "記入 " + record.waiting);
    }
    const record = await session.finished();
    assert.equal(record.status, "合格", record.failure);
    assert.ok(handed, "The value handed over from the first task was not shown");
    await session.start("F-register-cancel");
    await session.judge("c0-before-0", "準備");
    await session.waiting("step-1");
    await page.fill("#comment", "開かない");
    await page.click("#steps [data-verdict=ng]");
    const failed = await session.finished();
    assert.equal(failed.status, "不合格");
    assert.equal(failed.calls[0].steps[1].status ?? null, null);
  } catch (error) { console.log(error); throw error; } finally { await session.close(); }
  console.log("The bizspec and order management tests ran from the app");
}

const steps = { access, guided, stop, crash, close };
const separate = { overlap, share, first, sets, all, models };
if (separate[process.argv[2]]) await separate[process.argv[2]]();
else {
  const selected = process.argv[2] ? [steps[process.argv[2]]] : Object.values(steps);
  const session = await open(purchase);
  try { for (const step of selected) await step(session); }
  catch (error) { console.log(error); throw error; }
  finally { await session.close(); }
}
process.exit(0);
