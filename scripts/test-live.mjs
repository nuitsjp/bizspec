import { readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { withViewer } from "./viewer-session.mjs";

const business = "/business/use-cases/specification-agreement";
const unchanged = "/business/use-cases/project-bootstrap";

async function goOffline(page, base, business) {
  await page.goto(base + "#" + business);
  await page.locator('[data-dev-status][data-state="live"]').waitFor();
  const tab = page.locator('.view.is-active [data-tab-target="1"]');
  await tab.click();
  await tab.focus();
  await page.context().setOffline(true);
  await page.locator('[data-dev-status][data-state="stale"]').waitFor();
  return page.locator("#app").getAttribute("data-revision");
}

async function reconnect(page, expectedRevision, summary) {
  if (await page.locator(".view.is-active .lead").textContent() === summary)
    throw new Error("The offline page applied a change before reconnecting");
  await page.context().setOffline(false);
  await page.waitForFunction(revision =>
    document.querySelector("#app").dataset.revision === revision &&
    document.querySelector('[data-dev-status][data-state="live"]'), expectedRevision);
  const actual = await page.locator(".view.is-active .lead").textContent();
  if (actual !== summary) throw new Error("Reconnect showed an older version: " + actual);
  const focus = await page.evaluate(() => ({
    tab: document.activeElement.dataset.tabTarget,
    selected: document.activeElement.getAttribute("aria-selected"),
  }));
  if (focus.tab !== "1" || focus.selected !== "true")
    throw new Error("Updated page lost its active tab or focus: " + JSON.stringify(focus));
  return true;
}

async function searchDuringDraft(page, business) {
  // 初めて索引を作る時点で編集中でも、検索には保存済みの名前だけを使う。
  await page.locator("[data-edit-toggle]").click();
  await page.locator(".view.is-active h1 .editable").click();
  const draft = page.locator(".view.is-active h1 .inline-editor input");
  const saved = await draft.inputValue();
  await draft.fill("未保存の仮題");
  const field = page.locator("[data-nav-search]");
  await field.fill(saved);
  const title = page.locator('[data-results] a[href="#' + business + '"] strong');
  if (!await title.count() || await title.textContent() !== saved)
    throw new Error("The first search while editing lost the saved title");
  await field.fill("未保存の仮題");
  if (await page.locator("[data-results] a").count())
    throw new Error("The first search indexed an unsaved draft");
  await field.fill("");
  await draft.press("Escape");
  await page.locator("[data-edit-toggle]").click();
  return true;
}

async function retryWhileSearching(page, business) {
  const snapshot = /\/api\/snapshot(?:\?|$)/;
  await page.route(snapshot, route => route.fulfill({ status: 503 }), { times: 1 });
  const failed = page.waitForResponse(response => snapshot.test(response.url()) && response.status() === 503);
  await page.evaluate(() => window.dispatchEvent(new Event("online")));
  await failed;
  const retry = page.getByRole("button", { name: "再取得", exact: true });
  await retry.waitFor();
  const status = page.locator("[data-dev-status]");
  if (!(await status.textContent()).includes("更新失敗"))
    throw new Error("Snapshot failure did not report 更新失敗");

  let release;
  const held = new Promise(resolve => { release = resolve; });
  await page.route(snapshot, async route => {
    await held;
    await route.continue();
  }, { times: 1 });

  try {
    const request = page.waitForRequest(snapshot);
    await retry.click();
    await request;
    const search = page.locator("[data-nav-search]");
    await search.fill("仕様の作成と合意");
    await search.focus();
    release();
    await page.locator('[data-dev-status][data-state="live"]').waitFor();
    const preserved = await search.evaluate(input => ({
      text: input.value,
      focused: input === document.activeElement,
    }));
    if (preserved.text !== "仕様の作成と合意" || !preserved.focused || await retry.isVisible())
      throw new Error("Snapshot retry changed search or focus: " + JSON.stringify(preserved));
    await page.locator(`[data-results] a[href="#${business}"]`).first().waitFor();
    await search.fill("");
  } finally {
    release();
  }
  return true;
}

async function beginDraft(page, business, unchanged, value) {
  const go = async route => {
    await page.evaluate(route => { location.hash = "#" + route; }, route);
    await page.waitForFunction(route => document.querySelector(".view.is-active").dataset.route === route, route);
  };
  await go(unchanged);
  await page.evaluate(() => {
    window.unchangedArticle = document.querySelector(".view.is-active");
    window.unchangedHeading = window.unchangedArticle.querySelector("h1");
  });
  await go(business);

  const snapshot = /\/api\/snapshot(?:\?|$)/;
  let release;
  const held = new Promise(resolve => { release = resolve; });
  await page.route(snapshot, async route => {
    await held;
    await route.continue();
  }, { times: 1 });

  try {
    const request = page.waitForRequest(snapshot);
    await page.evaluate(() => window.dispatchEvent(new Event("online")));
    await request;
    await page.locator("[data-edit-toggle]").click();
    await page.locator(".view.is-active h1 .editable").click();
    const draft = page.locator(".view.is-active h1 .inline-editor input");
    await draft.fill(value);
    await page.locator('.nav-link[data-nav-route="/"]').click();
    await page.waitForFunction(() => document.querySelector(".view.is-active").dataset.route === "/");
    const resume = page.getByRole("button", { name: "編集中の場所", exact: true });
    await resume.click();
    if (await draft.inputValue() !== value || !await draft.evaluate(input => document.activeElement === input))
      throw new Error("Returning to the edit location lost the unsaved text or focus");
    release();
    await page.waitForFunction(() => document.querySelector("[data-dev-status]").textContent.includes("更新待ち"));
    await page.evaluate(() => {
      const toast = document.getElementById("toast");
      const observer = new MutationObserver(() => {
        if (toast.hidden || !toast.textContent.includes("仕様が変更")) return;
        window.updatedDuringDraft = true;
        observer.disconnect();
      });
      observer.observe(toast, { attributes: true, childList: true });
    });
  } finally {
    release();
  }
  return true;
}

async function finishDraft(page, value, summary, expectedRevision) {
  const draft = page.locator(".view.is-active h1 .inline-editor input");
  await page.waitForFunction(() => window.updatedDuringDraft);
  if (await draft.inputValue() !== value || !await draft.evaluate(input => document.activeElement === input))
    throw new Error("External update changed the unsaved text or stole focus");
  if (await page.locator("#app").getAttribute("data-revision") === expectedRevision)
    throw new Error("External update replaced the page while text was being edited");
  await draft.press("Escape");
  await page.waitForFunction(revision => document.querySelector("#app").dataset.revision === revision, expectedRevision);
  if (await page.locator(".view.is-active .lead").textContent() !== summary)
    throw new Error("The pending external update was not applied after cancelling the draft");
  const retained = await page.evaluate(() => window.unchangedArticle.isConnected &&
    window.unchangedHeading === window.unchangedArticle.querySelector("h1"));
  if (!retained) throw new Error("A differential update replaced the DOM of an unaffected page");
  return true;
}

async function prepareFlowState(page, business) {
  await page.evaluate(route => { location.hash = "#" + route + "?scenario=happy-path"; }, business);
  const primary = page.locator(".view.is-active [data-flow-scenario]");
  await page.waitForFunction(() => document.querySelector(".view.is-active [data-flow-scenario]").value === "happy-path");
  await primary.selectOption("revisit-business-during-refinement");
  await page.locator(".view.is-active [data-flow-compare]").selectOption("happy-path");
  const viewport = page.locator(".view.is-active [data-viewport]");
  await viewport.focus();
  await viewport.press("=");
  const step = page.locator('.view.is-active [data-flow-table="revisit-business-during-refinement"] [data-flow-step="design-business-layer"]').last();
  await step.click();
  const camera = await viewport.evaluate(view => ({
    left: view.scrollLeft, top: view.scrollTop,
    zoom: view.closest("[data-diagram]").querySelector("[data-zoom-label]").textContent,
  }));
  await page.locator(".view.is-active [data-flow-simple]").click();
  await step.focus();
  return camera;
}

async function checkRestoredFlow(page, expectedRevision, camera) {
  await page.waitForFunction(revision => document.querySelector("#app").dataset.revision === revision, expectedRevision);
  const flow = page.locator(".view.is-active [data-business-flow]");
  const [primary, secondary] = await Promise.all([
    flow.locator("[data-flow-scenario]").inputValue(),
    flow.locator("[data-flow-compare]").inputValue(),
  ]);
  if (primary !== "revisit-business-during-refinement" || secondary !== "happy-path")
    throw new Error("Live refresh changed the scenario comparison: " + [primary, secondary]);
  const step = flow.locator('[data-flow-table="revisit-business-during-refinement"] [data-flow-step="design-business-layer"]').last();
  if (await step.getAttribute("aria-pressed") !== "true" || !await step.evaluate(element => document.activeElement === element))
    throw new Error("Live refresh lost the selected step or its focus");
  if (!await flow.locator('[data-flow-detail="design-business-layer"]').isVisible() ||
      !await flow.locator('[data-flow-move="-1"]').isEnabled())
    throw new Error("Live refresh lost the work detail or the position in the repeated scenario step");
  const card = flow.locator("[data-diagram]");
  if (await card.isVisible()) throw new Error("Live refresh exited simplified mode");
  await flow.locator("[data-flow-simple]").click();
  const restored = await card.locator("[data-viewport]").evaluate(view => ({
    left: view.scrollLeft, top: view.scrollTop,
    zoom: view.closest("[data-diagram]").querySelector("[data-zoom-label]").textContent,
  }));
  if (JSON.stringify(restored) !== JSON.stringify(camera))
    throw new Error("Live refresh lost the diagram camera: " + JSON.stringify({ camera, restored }));
  return true;
}

async function checkRemovedScenarioAndAnchor(page, business, expectedRevision) {
  await page.waitForFunction(revision => document.querySelector("#app").dataset.revision === revision, expectedRevision);
  const flow = page.locator(".view.is-active [data-business-flow]");
  const primary = flow.locator("[data-flow-scenario]");
  const secondary = flow.locator("[data-flow-compare]");
  if (await primary.inputValue() !== "happy-path" || await secondary.inputValue() !== "")
    throw new Error("Live refresh did not keep the surviving scenario after removing the primary scenario");
  await page.evaluate(route => {
    location.hash = "#" + route + "?scenario=revise-business-after-review";
  }, business);
  await page.waitForFunction(() => document.querySelector(".view.is-active [data-flow-scenario]").value === "revise-business-after-review");
  if (!await primary.evaluate(element => document.activeElement === element))
    throw new Error("Explicit scenario navigation did not focus the linked scenario selector");

  await page.evaluate(route => { location.hash = "#" + route + "?transition=business-completed"; }, business);
  await flow.locator('path[data-tid="business-completed"].diagram-linked-transition').waitFor({ state: "attached" });
  await flow.locator("[data-viewport]").waitFor();
  await page.waitForFunction(() => document.activeElement.hasAttribute("data-viewport"));
  return true;
}

async function waitForRevision(base, previous) {
  const limit = Date.now() + 15000;
  while (Date.now() < limit) {
    const response = await fetch(base + "/api/snapshot?since=" + encodeURIComponent(previous));
    if (!response.ok) throw new Error("Fixture snapshot returned " + response.status);
    const snapshot = await response.json();
    if (snapshot.ok && snapshot.revision !== previous) return snapshot.revision;
    await delay(150);
  }
  throw new Error("The server did not publish a new fixture revision");
}

await withViewer("spec", async ({ base, model, run }) => {
  const file = path.join(model, "business", "use-cases", "specification-agreement.yaml");
  const source = readFileSync(file, "utf8");
  const setSummary = summary => {
    const next = source.replace(/^summary: [^\r\n]*/m, "summary: " + summary);
    if (next === source) throw new Error("The fixture summary was not changed");
    writeFileSync(file, next);
  };

  const startingRevision = run(goOffline, base, business);
  setSummary("通信断中の一回目の変更");
  const first = await waitForRevision(base, startingRevision);
  const latest = "通信断中の最新の変更";
  setSummary(latest);
  const second = await waitForRevision(base, first);
  run(reconnect, second, latest);
  console.log("Reconnected to the latest revision and preserved tab focus");

  run(searchDuringDraft, business);
  console.log("The first search during editing used the saved title and excluded the draft");

  run(retryWhileSearching, business);
  console.log("Retried a failed snapshot and preserved search and focus");

  const draft = "保存していない編集";
  run(beginDraft, business, unchanged, draft);
  const updated = "編集中に読み込んだ新しい概要";
  setSummary(updated);
  const third = await waitForRevision(base, second);
  run(finishDraft, draft, updated, third);
  console.log("Resumed the draft, applied the pending update on cancel, and retained the unaffected DOM");

  const camera = run(prepareFlowState, business);
  const flowUpdate = "業務フローを比較中に更新された概要";
  setSummary(flowUpdate);
  const fourth = await waitForRevision(base, third);
  run(checkRestoredFlow, fourth, camera);
  console.log("Preserved comparison, simplified mode, work selection, focus, and diagram camera");

  const latestYaml = readFileSync(file, "utf8");
  const removed = latestYaml.replace(/^  - id: revisit-business-during-refinement\r?\n[\s\S]*?(?=^  - id: revise-business-after-review)/m, "");
  if (removed === latestYaml) throw new Error("The fixture scenario was not removed");
  writeFileSync(file, removed);
  const fifth = await waitForRevision(base, fourth);
  run(checkRemovedScenarioAndAnchor, business, fifth);
  console.log("Kept the surviving scenario and continued to honor explicit scenario and transition links");

  writeFileSync(file, latestYaml);
  run(async (page, revision) => {
    await page.waitForFunction(r => document.getElementById("app").dataset.revision === r, revision);
    async function results() {
      await page.locator("[data-nav-search]").fill("対象業務・システムの要件が把握されている");
      return page.locator("[data-results] a").evaluateAll(links => links.map(a => a.hash));
    }
    const updated = await results();
    await page.reload();
    const reloaded = await results();
    if (!updated.some(hash => hash.endsWith("/scenarios/revisit-business-during-refinement")) ||
        JSON.stringify(updated) !== JSON.stringify(reloaded))
      throw new Error("Live insertion changed the search order: " + JSON.stringify({ updated, reloaded }));
    return true;
  }, await waitForRevision(base, fifth));
  console.log("Search order matches a fresh load after restoring a scenario in the middle of the list");
});

await withViewer("examples/order-management", async ({ base, model, run }) => {
  const route = "/business/use-cases/order-fulfillment";
  const testRoute = "/tests/business/order-fulfillment";
  const file = path.join(model, "business/use-cases/order-fulfillment.yaml");
  const revision = run(async (page, base, route) => {
    await page.goto(base + "#" + route + "/scenarios/same-route");
    await page.locator('[data-dev-status][data-state="live"]').waitFor();
    await page.locator(".view.is-active [data-action=zoom-in]").click();
    await page.locator("[data-nav-search]").fill("同じ経路の確認");
    const owner = page.locator('[data-results] a[href$="/scenarios/same-route"] small');
    if (!(await owner.innerText()).includes("受注から出荷まで"))
      throw new Error("Could not index a referenced scenario before the rename");
    return page.evaluate(() => {
      window.openScenario = document.querySelector(".view.is-active");
      window.zoomBefore = window.openScenario.querySelector("[data-zoom-label]").textContent;
      const suite = document.querySelector('[data-route="/tests/business/order-fulfillment"] template[data-body]');
      window.originalCase = suite.content.querySelector('[data-case="happy-auto-approved"]');
      if (!window.originalCase) throw new Error("Missing case in the unopened test list");
      return document.getElementById("app").dataset.revision;
    });
  }, base, route);
  writeFileSync(file, readFileSync(file, "utf8").replace(/^name: .*$/m, "name: 改名後の受注業務"));
  const latest = await waitForRevision(base, revision);
  run(async (page, route, latest, testRoute) => {
    await page.waitForFunction(r => document.getElementById("app").dataset.revision === r, latest);
    const view = page.locator(".view.is-active");
    if (!await view.evaluate(el => el === window.openScenario && el.querySelector("[data-zoom-label]").textContent === window.zoomBefore))
      throw new Error("A shared diagram update replaced the referencing scenario or lost the zoom");
    for (const key of [".back-link", ".diagram-frame-tab-label"]) {
      if (!(await view.locator(key).textContent()).includes("改名後の受注業務"))
        throw new Error("Stale shared content: " + key);
    }
    const results = page.locator("[data-results]");
    for (const suffix of ["/scenarios/same-route", "?case=same-route"]) {
      const label = results.locator('a[href$="' + suffix + '"] small');
      if (!(await label.innerText()).includes("改名後の受注業務"))
        throw new Error("Search kept the old parent title: " + suffix);
    }
    await page.locator("[data-nav-search]").fill("");
    await view.locator(".back-link").click();
    await page.waitForFunction(route => document.querySelector(".view.is-active").dataset.route === route, route);
    const primary = view.locator("[data-flow-scenario]");
    await primary.selectOption("happy-auto-approved");
    await page.locator("[data-edit-toggle]").click();
    const original = view.locator('[data-flow-path="happy-auto-approved"] .editable').first();
    await original.click();
    const editor = original.locator("input,textarea");
    await editor.fill("別のシナリオを見ても保持する");
    await primary.selectOption("register-cancelled");
    await page.locator("[data-resume]").click();
    if (!await editor.isVisible() || !await editor.evaluate(el => el === document.activeElement) ||
        await editor.inputValue() !== "別のシナリオを見ても保持する")
      throw new Error("Lost an edit inside a scenario preview");
    await editor.press("Escape");
    await page.evaluate(route => { location.hash = "#" + route; }, testRoute);
    await page.waitForFunction(route => document.querySelector(".view.is-active")?.dataset.route === route, testRoute);
    if (!await view.evaluate(el => el.querySelector('[data-case="happy-auto-approved"]') === window.originalCase))
      throw new Error("A renamed test list lost its case before the first visit");
    return true;
  }, route, latest, testRoute);
  console.log("Updated a shared figure and parent label in place and resumed a hidden scenario edit");

  const renamed = readFileSync(file, "utf8").replace(/^name: .*$/m, "name: 表示中の業務名を変更");
  writeFileSync(file, renamed);
  const displayed = await waitForRevision(base, latest);
  run(async (page, revision) => {
    await page.waitForFunction(r => document.getElementById("app").dataset.revision === r, revision);
    const view = page.locator(".view.is-active");
    if (await view.locator("h1").textContent() !== "表示中の業務名を変更" ||
        !await view.evaluate(el => el.querySelector('[data-case="happy-auto-approved"]') === window.originalCase))
      throw new Error("A heading-only update replaced the displayed test case or left a stale heading");
    return true;
  }, displayed);

  writeFileSync(file, renamed.replace(/^    purpose: .*$/m, "    purpose: 変更したテストの目的"));
  const purposeRevision = await waitForRevision(base, displayed);
  run(async (page, revision) => {
    await page.waitForFunction(r => document.getElementById("app").dataset.revision === r, revision);
    const card = page.locator('.view.is-active [data-case="happy-auto-approved"]');
    if (!(await card.textContent()).includes("変更したテストの目的"))
      throw new Error("The displayed test case did not reflect a change to its purpose");
    const search = page.locator("[data-nav-search]");
    await search.fill("同じ経路の確認 受注を登録する");
    if (!await page.locator('[data-results] a[href$="/scenarios/same-route"]').count())
      throw new Error("The shared procedure was not indexed before editing");
    return true;
  }, purposeRevision);
  const task = path.join(model, "business/tasks/register-order.yaml");
  writeFileSync(task, readFileSync(task, "utf8").replace(/^name: .*$/m, "name: 受注を新規登録する"));
  run(async (page, revision, route) => {
    await page.waitForFunction(r => document.getElementById("app").dataset.revision === r, revision);
    const cards = page.locator('.view.is-active [data-case="happy-auto-approved"] table, .view.is-active [data-case="same-route"] table');
    const procedures = await cards.allTextContents();
    if (procedures.length !== 2 || !procedures.every(text => text.includes("受注を新規登録する")))
      throw new Error("A test case retained the old procedure");
    const search = page.locator("[data-nav-search]");
    if (await page.locator('[data-results] a[href$="/scenarios/same-route"]').count())
      throw new Error("Search still matches an obsolete procedure");
    await search.fill("同じ経路の確認 受注を新規登録する");
    const link = page.locator('[data-results] a[href="#' + route + '/scenarios/same-route"]');
    if (!await link.count()) throw new Error("The search index retained the old procedure");
    await link.click();
    const steps = page.locator('.view.is-active[data-route="' + route + '/scenarios/same-route"] [data-steps-ref] table');
    if (!(await steps.textContent()).includes("受注を新規登録する"))
      throw new Error("A previously visited scenario retained the old procedure");
    return true;
  }, await waitForRevision(base, purposeRevision), route);
  console.log("Reused unopened and displayed test cases on rename and refreshed changed content");
}, model => {
  const file = path.join(model, "business/use-cases/order-fulfillment.yaml");
  const source = readFileSync(file, "utf8");
  const copy = source.slice(source.indexOf("  - id: happy-auto-approved"), source.indexOf("  - id: happy-manual-approved"));
  writeFileSync(file, source.trimEnd() + "\n" + copy.replace("id: happy-auto-approved", "id: same-route")
    .replace(/    name: .*$/m, "    name: 同じ経路の確認"));
});
