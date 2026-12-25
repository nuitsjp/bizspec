// シナリオ数、作業を共有する業務数、継承でつながるオブジェクト数を別々に変えて測る。
import { execFileSync } from "node:child_process";
import { appendFileSync, cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { parseArgs } from "node:util";
import { dll, withViewer } from "./viewer-session.mjs";

function measure(...args) {
  return JSON.parse(execFileSync("python", [path.resolve("scripts/measure-cli.py"), dll, ...args], {
    windowsHide: true, encoding: "utf8", cwd: work,
  }));
}

const { values } = parseArgs({ options: {
  runs: { type: "string", default: "3" },
  output: { type: "string", default: "out" },
} });
const runs = Number(values.runs);
if (!Number.isSafeInteger(runs) || runs < 1) throw new Error("--runs must be a positive integer");

const work = mkdtempSync(path.join(tmpdir(), "bizspec-benchmark-"));
const model = path.join(work, "model");
const file = path.join(work, "spec.html");

function fixture(count) {
  const write = (name, body) => {
    const target = path.join(model, name);
    mkdirSync(path.dirname(target), { recursive: true });
    writeFileSync(target, body);
  };
  write("bizspec.yaml", 'schema_version: "0.1"\nname: 規模別の計測\n');
  write("business/actors.yaml", "actors: [{id: staff, name: 担当者}]\n");
  write("business/objects.yaml", "objects: []\n");
  write("business/tasks/read.yaml", "id: read\nname: 申請を確認する\nkind: manual\nactor: staff\noutcomes: [{id: ok, name: 受付済み}]\n");
  const cases = Array.from({ length: count }, (_, i) =>
    `  - id: case-${i + 1}\n    name: 受付の確認 ${i + 1}\n    path: [receive, accept]\n    expected: 申請の受付が完了する。\n`);
  write("business/use-cases/flow.yaml", `id: flow
name: 申請の受付
nodes:
  - {id: start, kind: start}
  - {id: read, kind: task, task: read}
  - {id: end, kind: end, name: 受付完了}
transitions:
  - {id: receive, from: start, to: read}
  - {id: accept, from: read, outcome: ok, to: end}
scenarios:
${cases.join("")}`);
}

function prepareOrders(count) {
  const orders = path.join(work, "orders");
  cpSync("examples/order-management", orders, { recursive: true });
  const folder = path.join(orders, "business/use-cases");
  const sample = readFileSync(path.join(folder, "order-fulfillment.yaml"), "utf8");
  for (let i = 2; i <= count; i++) {
    const id = "orders-" + i;
    writeFileSync(path.join(folder, id + ".yaml"), sample
      .replace("id: order-fulfillment", "id: " + id)
      .replace("name: 受注から出荷まで", "name: 受注から出荷まで " + i)
      .replace("name: 既存顧客の通常受注を出荷する", "name: 既存顧客の通常受注を出荷する 番号" + i));
  }
  return orders;
}

async function measureViewer(page, base, { route, query, testRoute, caseId }) {
  await page.goto(base + "/#/business/use-cases/" + route);
  const heading = page.locator(".view.is-active h1 .editable");
  await heading.waitFor({ state: "visible" });
  const initial = await page.evaluate(async () => {
    await document.fonts.ready;
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    return {
      initialMs: Math.round(performance.now()),
      initialTransferKiB: Math.round(performance.getEntriesByType("navigation")[0].encodedBodySize / 1024),
      elements: document.getElementsByTagName("*").length,
      templateElements: [...document.querySelectorAll("template[data-body]")]
        .reduce((sum, template) => sum + template.content.querySelectorAll("*").length, 0),
    };
  });
  const initialSearchMs = await page.evaluate(({ term, testRoute, caseId }) => {
    const field = document.querySelector("[data-nav-search]");
    field.value = term;
    const start = performance.now();
    field.dispatchEvent(new Event("input", { bubbles: true }));
    const elapsed = performance.now() - start;
    if (!document.querySelector('[data-results] a[href="#/tests/business/' + testRoute + '?case=' + caseId + '"]'))
      throw new Error("First search did not find the requested test");
    field.value = "";
    field.dispatchEvent(new Event("input", { bubbles: true }));
    return Math.round(elapsed * 10) / 10;
  }, { term: query, testRoute, caseId });
  await page.locator("[data-edit-toggle]").first().click();
  await heading.click();
  await page.locator(".inline-editor input").fill("更新後の業務名");
  const snapshot = page.waitForResponse(response => response.url().includes("/api/snapshot?since="));
  const saveMs = await page.evaluate(() => new Promise((resolve, reject) => {
    const before = performance.now();
    const original = document.querySelector(".view.is-active");
    const timer = setTimeout(() => reject(new Error("Save did not refresh the viewer")), 30000);
    const observer = new MutationObserver(() => {
      if (original.isConnected || document.querySelector(".view.is-active h1")?.textContent !== "更新後の業務名") return;
      observer.disconnect();
      clearTimeout(timer);
      requestAnimationFrame(() => requestAnimationFrame(() => resolve(Math.round(performance.now() - before))));
    });
    observer.observe(document.getElementById("app"), { childList: true, subtree: true });
    document.querySelector(".inline-editor .save-btn").click();
  }));
  const response = await snapshot;
  const text = await response.text();
  const patch = JSON.parse(text);
  const timing = await page.evaluate(url => {
    const entry = performance.getEntriesByName(url).at(-1);
    if (!entry?.encodedBodySize) throw new Error("Missing snapshot transfer size");
    const edit = performance.getEntriesByName(new URL("/api/edit", location.origin).href).at(-1);
    const timing = Object.fromEntries(entry.serverTiming.map(t => [t.name + "Ms", t.duration]));
    if (timing.pagesMs == null || timing.snapshotMs == null) throw new Error("Missing snapshot server timing");
    return {
      ...timing,
      editMs: Math.round(edit.duration),
      snapshotWaitMs: Math.round(entry.responseStart - entry.requestStart),
      snapshotTransferKiB: Math.round(entry.encodedBodySize / 1024),
    };
  }, response.url());
  // 初期表示の処理が初回操作にどれだけ移ったかも同じ画面で測る。
  const tabs = await page.evaluate(async () => {
    const flow = document.querySelector(".view.is-active [data-business-flow]");
    async function open(index, selector) {
      const start = performance.now();
      flow.querySelector('[data-tab-target="' + index + '"]').click();
      await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
      const ms = Math.round(performance.now() - start);
      const count = flow.querySelector("[data-flow-scenario]").options.length - 1;
      if (flow.querySelectorAll(selector).length !== count) throw new Error("Incomplete tab " + index);
      return ms;
    }
    return {
      scenariosTabMs: await open(1, ".flow-index-item"),
      testsTabMs: await open(4, '[data-tab-panel="4"] li a'),
    };
  });
  // 未表示の手順表を検索し、末尾のテストへの直接リンクを開く。
  const navigation = await page.evaluate(async ({ query, testRoute, id }) => {
    const painted = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const search = document.querySelector("[data-nav-search]");
    const start = performance.now();
    search.value = query;
    search.dispatchEvent(new Event("input", { bubbles: true }));
    const searchAfterSaveMs = Math.round((performance.now() - start) * 10) / 10;
    await painted();
    const searchMs = Math.round(performance.now() - start);
    const link = document.querySelector('[data-results] a[href="#/tests/business/' + testRoute + '?case=' + id + '"]');
    if (!link) throw new Error("Test not found by its steps: " + id);
    const before = performance.now();
    const navigated = new Promise(resolve => addEventListener("hashchange", resolve, { once: true }));
    link.click();
    await navigated;
    await painted();
    const testCaseMs = Math.round(performance.now() - before);
    const card = document.activeElement;
    const rect = card.getBoundingClientRect();
    if (card.dataset.case !== id || !card.querySelector("table") || rect.top >= innerHeight || rect.bottom <= 0)
      throw new Error("Test case not in view: " + id);
    return { searchAfterSaveMs, searchMs, testCaseMs };
  }, { query, testRoute, id: caseId });
  return { ...initial, saveMs, initialSearchMs, ...timing, ...tabs, ...navigation,
    updatedPages: (patch.appHtml.match(/<article class="view"/g) ?? []).length,
    snapshotKiB: Math.round((await response.body()).length / 1024),
  };
}

function median(rows) {
  return Object.fromEntries(Object.keys(rows[0]).map(key => {
    const values = rows.map(row => row[key]);
    if (typeof values[0] !== "number") return [key, values[0]];
    values.sort((a, b) => a - b);
    const mid = Math.floor(values.length / 2);
    return [key, values.length % 2 ? values[mid] : (values[mid - 1] + values[mid]) / 2];
  }));
}

function writeReport(name, data) {
  mkdirSync(values.output, { recursive: true });
  writeFileSync(path.join(values.output, name + ".json"), JSON.stringify(data, null, 2) + "\n");
}

function appendSummary(groups) {
  if (!process.env.GITHUB_STEP_SUMMARY) return;
  const rows = groups.map(({ median: m }) => [
    m.orderFlows ? "受注業務 " + m.orderFlows + "件" : m.scenarios + " シナリオ",
    m.validateMs, m.exportMs, m.initialMs, m.saveMs, m.pagesMs, m.snapshotMs, m.initialSearchMs, m.searchAfterSaveMs,
  ]);
  appendFileSync(process.env.GITHUB_STEP_SUMMARY, [
    "## ベンチマーク（" + runs + "回の中央値、ミリ秒）",
    "",
    "| 対象 | 検証 | HTML出力 | 初期表示 | 保存後の反映 | ページ生成 | 差分作成 | 初回検索 | 保存後の検索 |",
    "|---|---:|---:|---:|---:|---:|---:|---:|---:|",
    ...rows.map(row => "| " + row.join(" | ") + " |"),
    "",
    "ページ生成と差分作成は保存後の反映時間に含まれます。検索は入力から結果の更新までを測り、描画待ちは含めません。",
    "",
  ].join("\n"));
}

async function runViewer(source, target, size) {
  const validation = measure("validate", source);
  const html = measure("export", source, "-o", file);
  let timings;
  await withViewer(source, ({ run, base }) => { timings = run(measureViewer, base, target); });
  return { ...size, validateMs: validation.ms, validateMiB: validation.peakMiB,
    exportMs: html.ms, exportMiB: html.peakMiB, htmlKiB: Math.round(statSync(file).size / 1024), ...timings };
}

async function repeat(action) {
  const samples = [];
  for (let run = 1; run <= runs; run++) {
    const row = await action();
    console.log(JSON.stringify({ run, ...row }));
    samples.push(row);
  }
  return { samples, median: median(samples) };
}

// 起動とファイル入出力を含める。init の設定と照合用の架空の合格記録は一時フォルダーに閉じ込める。
async function measureCommands() {
  const orders = path.resolve("examples/order-management");
  const spec = path.resolve("spec");
  const results = [];
  const commands = [
    ["--help"], ["--version"], ["init"], ["export-schemas", "-o", "schema-export"],
    ["validate", spec],
    ["validate", orders, "--json", "--suggest", "--prime-paths", "--baseline", orders],
    ["export", spec, "-o", "self.html"],
    ["export", orders, "--site", "-o", "site"],
    ["export-uml", orders, "-o", "model.xmi"],
    ...["business", "classes", "systems/order-sys/ui/order-portal", "systems/order-sys/activities/credit-check"]
      .map(id => ["render-uml", "model.xmi", "--diagram", id, "-o", "uml.svg"]),
    ["export-bpmn", orders, "-o", "model.bpmn"],
    ["render-bpmn", "model.bpmn", "--diagram", "uc_order-fulfillment_collaboration_diagram", "-o", "flow.svg"],
    ["export-template", orders, "-o", "template.json"],
    ["export-tests", orders, "-o", "tests.csv"],
    ["export-results-template", orders, "-o", "results.json"],
    ["export-results-template", orders, "-o", "results.csv"],
    ["verify-tests", orders, "--results", "passed.json"],
    ["export", orders, "--results", "passed.json", "--baseline", orders, "-o", "review.html"],
  ];
  for (const args of commands) {
    const command = args.map(arg => arg === spec || arg === orders ? path.basename(arg) : arg).join(" ");
    const group = await repeat(() => {
      const row = measure(...args);
      if (args[0] === "init") {
        for (const dir of ["spec", ".vscode", "schemas"]) rmSync(path.join(work, dir), { recursive: true });
      } else if (args[0] === "export-results-template") {
        const file = path.join(work, args.at(-1));
        if (file.endsWith(".json")) {
          const data = JSON.parse(readFileSync(file, "utf8"));
          for (const entry of data.results) entry.status = "passed";
          writeFileSync(path.join(work, "passed.json"), JSON.stringify(data));
        }
        rmSync(file);
      }
      return { command, ...row };
    });
    results.push(group);
  }
  writeReport("benchmark-cli", results);
}

try {
  await measureCommands();
  const flows = [];
  for (const scenarios of [100, 500, 1000]) {
    fixture(scenarios);
    const target = { route: "flow", query: "受付の確認 " + scenarios + " マニュアル作業",
      testRoute: "flow", caseId: "case-" + scenarios };
    flows.push(await repeat(() => runViewer(model, target, { scenarios })));
  }
  writeReport("benchmark", flows.map(row => row.median));

  // 同じ作業や画面を複数の業務から使い、分岐・並行処理・中止を含む業務を1件だけ編集する。
  const count = 40;
  const orders = prepareOrders(count);
  const target = { route: "order-fulfillment", query: "番号" + count + " 既存顧客",
    testRoute: "orders-" + count, caseId: "happy-auto-approved" };
  const branched = await repeat(() => runViewer(orders, target, { orderFlows: count }));
  writeReport("benchmark-orders", branched.median);

  // 作業から参照する親を1件に固定し、間接的に使用する子だけを増やす。
  fixture(1);
  writeFileSync(path.join(model, "business/tasks/read.yaml"),
    "objects: [{ object: base, access: [read] }]\n", { flag: "a" });
  function inheritance(count, shape) {
    const children = Array.from({ length: count - 1 }, (_, i) => {
      const parent = shape === "chain" && i > 0 ? "obj-" + i : "base";
      return `  - {id: obj-${i + 1}, name: 申請${i + 1}, extends: ${parent}}\n`;
    });
    writeFileSync(path.join(model, "business/objects.yaml"),
      "objects:\n  - {id: base, name: 申請, stereotype: abstract}\n" + children.join(""));
    const validation = measure("validate", model);
    return { shape, objects: count, validateMs: validation.ms, validateMiB: validation.peakMiB };
  }
  const objects = [];
  for (const n of [1000, 5000, 10000]) objects.push(await repeat(() => inheritance(n, "siblings")));
  objects.push(await repeat(() => inheritance(3000, "chain")));
  writeReport("benchmark-objects", objects.map(row => row.median));
  const environment = { platform: process.platform, arch: process.arch, node: process.version,
    dotnet: execFileSync("dotnet", ["--version"], { encoding: "utf8", windowsHide: true }).trim() };
  writeReport("benchmark-samples", { runs, environment, flows, branched, objects });
  appendSummary([...flows, branched]);
} finally {
  rmSync(work, { recursive: true, force: true });
}
