import assert from "node:assert/strict";
import { readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { withViewer } from "./viewer-session.mjs";

async function desktop(page, base, model, width, height) {
  const errors = [];
  page.on("pageerror", e => errors.push(e.message));
  await page.setViewportSize({ width, height });
  await page.goto(base);
  const check = (value, message) => { if (!value) throw new Error(message); };
  const visit = async route => {
    await page.evaluate(r => { location.hash = "#" + r; }, route);
    await page.waitForFunction(r => document.querySelector(".view.is-active")?.dataset.route === r, route);
  };

  const routes = await page.evaluate(() => Array.from(document.querySelectorAll(".view"), el => el.dataset.route));
  check(routes.length > 0 && new Set(routes).size === routes.length, "Missing or duplicate view");
  const broken = await page.evaluate(() => {
    const targets = new Map(Array.from(document.querySelectorAll(".view"), el =>
      ["#" + el.dataset.route, el.querySelector("template[data-body]")?.content ?? el]));
    const roots = [document, ...[...document.querySelectorAll("template[data-body]")].map(t => t.content)];
    const links = new Set(roots.flatMap(root => [...root.querySelectorAll('[href^="#/"],[data-nav]')])
      .map(el => el.getAttribute("href") || el.dataset.nav));
    const broken = [];
    for (const link of links) {
      const [route, query] = link.split("?");
      const page = targets.get(route);
      if (!page) { broken.push(link); continue; }
      const params = new URLSearchParams(query);
      for (const name of ["anchor", "case"]) {
        const value = params.get(name);
        if (value && !page.querySelector('[data-' + name + '="' + CSS.escape(value) + '"]')) broken.push(link);
      }
    }
    return broken;
  });
  check(!broken.length, "Broken links: " + broken.join(", "));

  const home = page.locator(".view.is-active [data-diagram]").first();
  const drawing = home.locator(".diagram-svg");
  const original = await drawing.evaluate(svg => svg.clientWidth);
  await home.locator("[data-action=zoom-in]").click();
  check(await drawing.evaluate(svg => svg.clientWidth) > original, "Use case diagram did not zoom");
  await home.locator("[data-action=reset]").click();
  check(await drawing.evaluate(svg => svg.clientWidth) === original, "Use case diagram did not reset");

  if (model === "spec") {
    const search = page.locator("[data-nav-search]");
    await search.fill("仕様の作成と合意");
    const link = page.locator('[data-results] a[href="#/business/use-cases/specification-agreement"]');
    check(await link.isVisible(), "Matching item hidden");
    check(!await page.locator('[data-results] a[href="#/systems"]').count(), "Unrelated search result");
    await link.click();
    await page.waitForFunction(() => document.activeElement?.matches(".view.is-active h1"));
    await search.clear();

    await visit("/business/objects");
    const tabs = page.locator('.view.is-active [role="tab"]');
    check(await tabs.count() > 1, "No class diagram groups");
    await tabs.first().focus();
    for (const key of ["ArrowRight", "End", "Home", "ArrowLeft", "Home"]) {
      await page.keyboard.press(key);
      const valid = await page.evaluate(() => {
        const tab = document.activeElement;
        const panel = document.getElementById(tab.getAttribute("aria-controls"));
        return tab.getAttribute("aria-selected") === "true" && !panel.hidden &&
          panel.getAttribute("aria-labelledby") === tab.id && tab.tabIndex === 0;
      });
      check(valid, "Inactive tab or panel after " + key);
    }
    const vp = page.locator(".view.is-active [role=tabpanel]:visible [data-viewport]");
    await vp.focus();
    await page.keyboard.press("=");
    await page.keyboard.press("ArrowRight");
    check(await vp.evaluate(el => el.scrollLeft > 0), "Diagram cannot be panned");
    await page.keyboard.press("0");
    check(await vp.evaluate(el => el.scrollLeft === 0), "Reset failed");
    await page.locator(".view.is-active [data-action=fit]:visible").click();
    check(await vp.evaluate(el => el.scrollWidth <= el.clientWidth + 1 && el.scrollHeight <= el.clientHeight + 1),
      "Class diagram does not fit");
    await page.locator(".view.is-active [data-action=reset]:visible").click();
    await page.locator(".view.is-active [data-action=fullscreen]:visible").click();
    await page.keyboard.press("Escape");
    check(!await page.locator(".is-fullscreen").count(), "Escape did not exit full screen");
  }

  const all = await page.evaluate(async routes => {
    const issues = [];
    let diagrams = 0;
    let minSize = Infinity;
    await document.fonts.ready;
    for (const route of routes) {
      if (location.hash !== "#" + route) {
        const changed = new Promise(resolve => addEventListener("hashchange", resolve, { once: true }));
        location.hash = "#" + route;
        await changed;
      }
      const view = document.querySelector(".view.is-active");
      if (view?.dataset.route !== route || !view.querySelector("h1")) issues.push([route, "heading"]);
      if (document.documentElement.scrollWidth > innerWidth + 1) issues.push([route, "page overflow"]);
      for (const card of view.querySelectorAll("[data-diagram]")) {
        if (!card.offsetWidth) continue;
        diagrams++;
        const bar = card.querySelector(".diagram-frame-bar");
        const stage = card.querySelector("[data-viewport]");
        const controls = bar.querySelector(".diagram-controls");
        const title = bar.querySelector(".diagram-frame-tab");
        const a = title.getBoundingClientRect(), b = controls.getBoundingClientRect();
        if (bar.scrollWidth > bar.clientWidth + 1 || stage.getBoundingClientRect().top + 1 < b.bottom ||
            (a.bottom > b.top && a.right > b.left && a.top < b.bottom)) issues.push([route, "overlapping toolbar"]);
        const svg = stage.querySelector(".diagram-svg");
        if (!svg) { issues.push([route, "missing diagram"]); continue; }
        if (svg.hasAttribute("data-bpmn")) {
          for (const line of svg.querySelectorAll("path.fl"))
            if (getComputedStyle(line).strokeDasharray !== "none") issues.push([route, "dashed BPMN sequence flow"]);
        }
        const scale = svg.getScreenCTM().a;
        for (const t of svg.querySelectorAll("text")) {
          const size = parseFloat(getComputedStyle(t).fontSize) * scale;
          if (size > 0) minSize = Math.min(minSize, size);
        }
      }
      for (const host of view.querySelectorAll("[data-diagram-ref]"))
        if (!host.querySelector(".diagram-svg")) issues.push([route, "unresolved diagram template"]);
      for (const host of view.querySelectorAll("[data-steps-ref]"))
        if (!host.firstElementChild) issues.push([route, "unresolved procedure template"]);
    }
    return { issues, diagrams, minSize };
  }, routes);
  check(!all.issues.length, JSON.stringify(all.issues.slice(0, 10)));
  check(all.diagrams > 0 && all.minSize >= 11.95, "Smallest diagram text: " + all.minSize);
  check(!errors.length, errors.join("\n"));
  return { model, width, height, pages: routes.length, diagrams: all.diagrams, minFont: all.minSize };
}

async function cancel(page, base) {
  for (const route of ["/", "/systems"]) {
    await page.goto(base + "/?cancel=" + encodeURIComponent(route) + "#" + route);
    const toggle = page.locator("[data-edit-toggle]");
    if (!await page.locator(".is-edit-mode").count()) await toggle.click();
    const summary = page.locator('.view.is-active .editable[data-edit-path=\'["summary"]\']').first();
    const previous = await summary.textContent();
    await summary.click();
    await summary.locator("input, textarea").fill("保存しない変更");
    await summary.getByRole("button", { name: "取消" }).click();
    if (await summary.textContent() !== previous) throw new Error("Cancel failed at " + route);
    await toggle.click();
  }
  return true;
}

async function conflict(page, base, preview) {
  const route = "/#/business/use-cases/specification-agreement";
  await page.goto(base + route + (preview ? "?scenario=happy-path" : ""));
  if (!await page.locator("body.is-edit-mode").count()) await page.locator("[data-edit-toggle]").click();
  const field = page.locator(preview ? '.view.is-active [data-flow-path="happy-path"] .editable' : ".view.is-active h1 .editable").first();
  await field.click();
  const input = field.locator("input,textarea");
  const draft = preview ? "編集途中の目的" : "編集途中の見出し";
  const external = preview ? "別の編集者が書いた目的" : "別の編集者が付けた見出し";
  await input.fill(draft);
  await field.evaluate(async (element, value) => {
    const file = element.dataset.editFile;
    const revision = JSON.parse(document.querySelector("[data-file-versions]").dataset.fileVersions)[file];
    const saved = await fetch("/api/edit", {
      method: "POST", headers: { "Content-Type": "application/json", "X-BizSpec-Client": "second" },
      body: JSON.stringify({ file, path: JSON.parse(element.dataset.editPath), value, expectedVersion: revision }),
    });
    if (!saved.ok) throw new Error(await saved.text());
  }, external);
  await page.waitForFunction(() => document.querySelector("#toast")?.textContent.includes("保持"));
  await field.locator(".save-btn").click();
  const notice = field.locator('.inline-editor[aria-busy="false"] .conflict-note[role="status"]');
  await notice.waitFor();
  const message = await notice.textContent();
  if (!message.includes(external) || await input.inputValue() !== draft)
    throw new Error("Could not compare the draft with the saved text: " + message);
  await field.locator(".save-btn").click();
  await page.locator('[data-dev-status][data-state="live"]').waitFor();
  if (await field.textContent() !== draft) throw new Error("Conflict retry did not save the draft");
  return page.locator("#toast").getAttribute("role");
}

async function layoutConflict(page, base) {
  await page.goto(base + "/#/business/objects");
  const card = page.locator(".view.is-active [data-layout-view=all]");
  await card.locator("[data-layout-toggle]").click();
  const box = card.locator(".cd-box[data-node-id]").first();
  await box.scrollIntoViewIfNeeded();
  const rect = await box.boundingBox();
  await page.mouse.move(rect.x + 10, rect.y + 10);
  await page.mouse.down();
  await page.mouse.move(rect.x + 38, rect.y + 36, { steps: 5 });
  await page.mouse.up();
  const position = await box.getAttribute("transform");
  if (!position) throw new Error("Class box did not move");
  await card.evaluate(async card => {
    const file = "layouts/class-diagram.yaml";
    const revision = JSON.parse(document.querySelector("[data-file-versions]").dataset.fileVersions)[file] || "missing";
    const id = card.querySelector(".cd-box[data-node-id]").dataset.nodeId;
    const saved = await fetch("/api/layout/class-diagram", {
      method: "POST", headers: { "Content-Type": "application/json", "X-BizSpec-Client": "second" },
      body: JSON.stringify({ view: "all", nodes: { [id]: { x: 130, y: 180 } }, reset: false, expectedVersion: revision }),
    });
    if (!saved.ok) throw new Error(await saved.text());
  });
  await card.locator("[data-layout-save]").click();
  await card.locator(".layout-conflict svg").waitFor();
  if (position !== await card.locator("[data-stage] .cd-box[data-node-id]").first().getAttribute("transform"))
    throw new Error("Unsaved position was lost");
  await card.locator("[data-layout-save]").click();
  await page.waitForFunction(() => !document.querySelector(".is-layout-edit"));
  return true;
}

async function offline(page, base) {
  const response = await page.request.get(base + "/api/export");
  if (!response.ok()) throw new Error("Could not export the document");
  const html = await response.text();
  const requests = [];
  await page.route("**/*", route => {
    if (route.request().resourceType() === "document") return route.fulfill({ contentType: "text/html", body: html });
    requests.push(route.request().url());
    return route.abort();
  });
  try {
    await page.goto(base + "/offline.html#/business/use-cases/specification-agreement/scenarios/happy-path");
    await page.locator(".view.is-active .diagram-svg").first().waitFor();
    const drawn = await page.locator(".view.is-active path.is-highlighted").first()
      .evaluate(line => line.getTotalLength() > 0 && parseFloat(getComputedStyle(line).strokeWidth) > 0);
    if (!drawn) throw new Error("Highlighted route is missing");
    if (await page.locator("[data-edit-toggle], .editable, [data-file-versions]").count())
      throw new Error("Export contains development controls");
    await page.locator('[data-nav-route="/tests"]').click();
    await page.locator('.view.is-active[data-route="/tests"]').waitFor();
    return requests;
  } finally {
    await page.unrouteAll();
  }
}

function checkDesktop(run, base, model) {
  for (const [width, height] of [[1600, 900], [1920, 1080]])
    console.log(run(desktop, base, model, width, height));
}

await withViewer("spec", ({ run, base, model }) => {
  checkDesktop(run, base, "spec");
  assert.deepEqual(run(offline, base), []);
  console.log("Offline export, deep links and diagram highlights passed.");
  assert.equal(run(cancel, base), true);
  console.log("Cancelling unsaved business and system summaries passed.");
  assert.equal(run(conflict, base, false), "status");
  assert.equal(run(conflict, base, true), "status");
  const saved = readFileSync(path.join(model, "business/use-cases/specification-agreement.yaml"), "utf8");
  assert.match(saved, /編集途中の見出し/);
  assert.match(saved, /編集途中の目的/);
  assert.equal(run(layoutConflict, base), true);
  console.log("Concurrent edits, draft and layout preservation, conflict notification and retry passed.");
});

await withViewer("examples/order-management", ({ run, base, model }) => {
  checkDesktop(run, base, "examples/order-management");
  const view = run(async (page, url) => {
    await page.goto(url + "/#/business/bpmn/shipping");
    const svg = page.locator(".view.is-active svg[data-bpmn]");
    const x = await svg.locator('[data-bpmn-id="send"] rect.fb').getAttribute("x");
    const message = await svg.locator('[data-bpmn-id="outbound"] path').first()
      .evaluate(p => getComputedStyle(p).strokeDasharray !== "none");
    return { x, message };
  }, base);
  assert.deepEqual(view, { x: "165", message: true });
  const layout = path.join(model, "layouts/bpmn.yaml");
  writeFileSync(layout, readFileSync(layout, "utf8").replace("x: 165, y: 180", "x: 146, y: 180"));
  assert.equal(run(async page => {
    await page.waitForFunction(() =>
      document.querySelector('.view.is-active [data-bpmn-id="send"] rect.fb')?.getAttribute("x") === "146");
    return page.evaluate(() => location.hash);
  }), "#/business/bpmn/shipping");
  console.log("BPMN message and sequence flows, pinned coordinates and live reload passed.");
});

await withViewer("examples/order-management", ({ run, base }) => {
  const state = run(async (page, base) => {
    await page.goto(base + "/#/systems/inventory-sys/use-cases/allocate-stock");
    const card = page.locator(".view.is-active [data-diagram]").first();
    const button = card.locator("[data-action=uncovered]");
    const missing = card.locator('path[data-coverage="uncovered"]');
    const covered = card.locator('path[data-coverage="covered"]').first();
    const dashed = await missing.evaluateAll(paths => paths.filter(p => getComputedStyle(p).strokeDasharray !== "none").length);
    await button.click();
    const active = await button.getAttribute("aria-pressed");
    const faded = await covered.evaluate(el => Number(getComputedStyle(el).opacity) < 1);
    await button.click();
    const restored = await covered.evaluate(el => Number(getComputedStyle(el).opacity) === 1);
    return { dashed, active, faded, restored };
  }, base);
  assert.deepEqual(state, { dashed: 2, active: "true", faded: true, restored: true });
  console.log("Dashed uncovered transitions and the highlight toggle passed.");
  const bpmn = run(async (page, base) => {
    await page.goto(base + "/#/business/use-cases/order-fulfillment");
    const card = page.locator(".view.is-active [data-diagram]").first();
    const path = card.locator('svg[data-bpmn] path[data-tid="t-cancelled"][data-coverage="uncovered"]');
    const dash = await path.evaluate(el => getComputedStyle(el).strokeDasharray);
    const uncovered = card.locator('svg[data-bpmn] g[data-coverage="uncovered"]');
    const badge = await uncovered.locator('circle + text').textContent();
    const label = await uncovered.locator('rect + text').textContent();
    const covered = card.locator('path[data-tid="t-start"]');
    const button = card.locator("[data-action=uncovered]");
    await button.click();
    const faded = await covered.evaluate(el => Number(getComputedStyle(el).opacity) < 1);
    await button.click();
    const restored = await covered.evaluate(el => Number(getComputedStyle(el).opacity) === 1);
    return { dash, badge, label, faded, restored };
  }, base);
  assert.deepEqual(bpmn, { dash: "none", badge: "!", label: "登録中止", faded: true, restored: true });
  console.log("Solid BPMN sequence flow with an uncovered marker and the highlight toggle passed.");
}, model => {
  const file = path.join(model, "systems/inventory-sys/use-cases/allocate-stock.yaml");
  const yaml = readFileSync(file, "utf8");
  const index = yaml.indexOf("  - id: allocate-shortage");
  assert.ok(index > 0);
  writeFileSync(file, yaml.slice(0, index));
  const business = path.join(model, "business/use-cases/order-fulfillment.yaml");
  const flow = readFileSync(business, "utf8");
  const cancel = flow.indexOf("  - id: register-cancelled");
  assert.ok(cancel > 0);
  writeFileSync(business, flow.slice(0, cancel));
});
