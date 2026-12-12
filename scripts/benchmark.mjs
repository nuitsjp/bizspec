// 同じ業務フローに対するシナリオ数だけを変え、毎回新しいプロセスとブラウザーで測る。
import { execFileSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { dll, withViewer } from "./viewer-session.mjs";

function measure(...args) {
  return JSON.parse(execFileSync("python", ["scripts/measure-cli.py", dll, ...args], {
    windowsHide: true, encoding: "utf8",
  }));
}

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

async function measureViewer(page, base) {
  await page.goto(base + "/#/business/use-cases/flow");
  const heading = page.locator(".view.is-active h1 .editable");
  await heading.waitFor({ state: "visible" });
  const initial = await page.evaluate(async () => {
    await document.fonts.ready;
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    return { initialMs: Math.round(performance.now()), elements: document.getElementsByTagName("*").length };
  });
  await page.locator("[data-edit-toggle]").first().click();
  await heading.click();
  await page.locator(".inline-editor input").fill("申請を受け付ける");
  const snapshot = page.waitForResponse(response => response.url().includes("/api/snapshot?since="));
  const saveMs = await page.evaluate(() => new Promise((resolve, reject) => {
    const before = performance.now();
    const original = document.querySelector(".view.is-active");
    const timer = setTimeout(() => reject(new Error("Save did not refresh the viewer")), 30000);
    const observer = new MutationObserver(() => {
      if (original.isConnected || document.querySelector(".view.is-active h1")?.textContent !== "申請を受け付ける") return;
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
  return { ...initial, saveMs, ...tabs,
    updatedPages: (patch.appHtml.match(/<article class="view"/g) ?? []).length,
    snapshotKiB: Math.round((await response.body()).length / 1024),
  };
}

try {
  const rows = [];
  for (const scenarios of [100, 500, 1000]) {
    fixture(scenarios);
    const validation = measure("validate", model);
    const html = measure("export", model, "-o", file);
    await withViewer(model, ({ run, base }) => {
      const row = { scenarios, validateMs: validation.ms, validateMiB: validation.peakMiB,
        exportMs: html.ms, exportMiB: html.peakMiB, htmlKiB: Math.round(statSync(file).size / 1024),
        ...run(measureViewer, base) };
      rows.push(row);
      console.log(JSON.stringify(row));
    });
  }
  mkdirSync("out", { recursive: true });
  writeFileSync("out/benchmark.json", JSON.stringify(rows, null, 2) + "\n");
} finally {
  rmSync(work, { recursive: true, force: true });
}
