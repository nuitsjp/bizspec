import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { dll, withViewer } from "./viewer-session.mjs";

const source = "examples/order-management";

async function searchFromMenu(page, url) {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(url + "#/");
  await page.locator("[data-menu]").click();
  await page.keyboard.press("Control+k");
  await page.keyboard.insertText("受注");
  await page.keyboard.press("ArrowDown");
  const first = page.locator("[data-results] a").first();
  return first.evaluate(a => {
    const rect = a.getBoundingClientRect();
    return a === document.activeElement && document.querySelector("[data-menu]").ariaExpanded === "false" &&
      a.contains(document.elementFromPoint(rect.left + 12, rect.top + 16));
  });
}

async function primePaths(page, base, offline) {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(base + "/#/");
  await page.locator('.view.is-active .coverage-strip a', { hasText: "未評価" }).click();
  const tab = page.context().waitForEvent("page");
  await page.locator(".view.is-active .review-action").click();
  const live = await tab;
  try {
    await live.locator('[data-dev-status][data-state=live]').waitFor({ state: "attached" });
    const link = await live.locator(".export-btn.primary").getAttribute("href");
    if (!link.includes("prime-paths=1")) throw new Error("Export would lose the selected path analysis");
    await page.goto(offline + "#/review?anchor=prime-paths");
    for (const view of [live, page]) {
      const active = view.locator(".view.is-active");
      await active.locator('[data-anchor="prime-paths"]:focus').waitFor();
      if (!(await active.innerText()).includes("19 / 20")) throw new Error("Expected one missing prime path");
      await active.locator(".prime-gap summary").click();
      if (await view.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1))
        throw new Error("Prime path overflow");
      await active.locator(".prime-gap a").click();
      for (const id of ["t-approval-approved", "t-stock-shortage"])
        await active.locator('[data-tid="' + id + '"].diagram-linked-transition').first().waitFor({ state: "attached" });
    }
  } finally {
    await live.close();
  }
  return true;
}

async function mobile(page, base) {
  const check = (ok, message) => { if (!ok) throw new Error(message); };
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(base + "/#/");
  await page.locator("[data-dev-status][data-state=live]").waitFor({ state: "attached" });
  check(await page.locator(".metric").count() === 5, "Dashboard metrics");
  const concrete = page.locator('.metric.attention[href="#/review?anchor=concrete"]');
  const missing = await concrete.locator("small").innerText();
  check(/未作成・確認漏れ [1-9][0-9]* 件/.test(missing), "Missing concrete specifications on the dashboard");
  const tools = page.locator("[data-tools]");
  await tools.click();
  check(await page.locator(".dev-tools").isVisible(), "Mobile edit and export controls");
  await page.keyboard.press("Escape");
  check(await tools.evaluate(b => b === document.activeElement && b.ariaExpanded === "false"), "Controls did not close");
  await page.locator("[data-menu]").click();
  await page.locator('.sidebar [data-nav-route="/review"]').click();
  const main = page.locator(".view.is-active");
  await main.locator(".suggestion").first().waitFor();
  const link = main.locator('.review-links a[href="#/review?anchor=concrete"]');
  check((await link.innerText()).includes(missing), "Concrete specification counts disagree");
  await link.click();
  await main.locator('[data-anchor="concrete"]').waitFor();
  check(await main.locator(".suggestion pre").first().textContent().then(v => v.includes("t-cancelled")),
    "Suggested path does not address the missing transition");
  await main.locator(".suggestion a").first().click();
  await main.locator('[data-tid="t-cancelled"].diagram-linked-transition').first().waitFor({ state: "attached" });
  check(!await page.locator(".sidebar").isVisible(), "Mobile menu did not close");
  await page.goto(base + "/#/systems/order-sys/use-cases/register-order/scenarios/register-happy");
  await main.locator("h1:focus").filter({ hasText: "受注" }).waitFor();
  check((await main.innerText()).includes("営業担当が受注ポータルにログインしている"), "Missing shared precondition");
  check(await main.locator(".step-table").first().evaluate(table => {
    const inputs = table.querySelector("tbody tr:nth-child(2) td:nth-child(3)");
    return table.scrollWidth <= table.clientWidth + 1 && inputs.clientWidth > 200
      && getComputedStyle(inputs, "::before").content.includes("入力値");
  }), "Order entry steps are not readable on a narrow screen");
  const bad = await page.evaluate(async () => {
    const broken = [];
    for (const view of document.querySelectorAll(".view")) {
      const route = view.dataset.route;
      if (location.hash !== "#" + route) {
        const changed = new Promise(resolve => window.addEventListener("hashchange", resolve, {once:true}));
        location.hash = "#" + route;
        await changed;
      }
      if (document.documentElement.scrollWidth > innerWidth + 1) broken.push(route);
      for (const node of view.querySelectorAll(".diagram-status,.diagram-frame-bar")) {
        if (node.clientWidth && node.clientWidth + 1 < node.scrollWidth) broken.push(route + " " + node.className);
      }
    }
    return broken;
  });
  check(bad.length === 0, "Mobile overflow " + JSON.stringify(bad.slice(0, 10)));
  return true;
}

async function distribution(page, url) {
  const network = [], errors = [];
  const check = (ok, message) => { if (!ok) throw new Error(message); };
  page.on("pageerror", err => errors.push(err.message));
  page.on("request", req => { if (/^https?:/.test(req.url())) network.push(req.url()); });
  await page.setViewportSize({ width: 1440, height: 950 });
  await page.goto(url + "#/");
  const view = page.locator(".view.is-active");
  const opened = suffix => page.locator('.view.is-active[data-route$="' + suffix + '"] h1:focus').waitFor();
  await view.locator(".change-link").click();
  await view.locator('[data-anchor="changes"]:focus').waitFor();
  const impact = view.locator(".spec-change").filter({ hasText: "入力項目" }).first();
  check((await impact.innerText()).includes("必須") && (await impact.innerText()).includes("任意"), "Required input change");
  check(await impact.locator('a[href*="/scenarios/"]').count() === 3, "Only the three submissions need another run");
  await page.setViewportSize({ width: 390, height: 844 });
  check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "The comparison overflows the phone");
  await impact.locator('a[href$="?anchor=item-customer-code"]').click();
  await view.locator('[data-anchor="item-customer-code"]:focus').waitFor();
  await page.goBack();
  await view.locator('[data-anchor="changes"]:focus').waitFor();
  await impact.locator('a[href$="/scenarios/register-happy"]').click();
  await opened("/scenarios/register-happy");
  await page.goBack();
  await view.locator('[data-anchor="changes"]:focus').waitFor();
  await page.setViewportSize({ width: 1440, height: 950 });
  const change = view.locator(".rule-change").first();
  check(await change.locator("td:first-child mark").innerText() === "合計金額=90万円未満", "Previous condition");
  check(await change.locator("td:last-child mark").innerText() === "合計金額=100万円未満", "Current condition");
  check((await view.innerText()).includes("対象外・省略理由の変更"), "Missing change to the exclusion reason");
  check((await view.innerText()).includes("未実行"), "Execution status missing");
  await change.locator('a[href*="?anchor=rule-"]').first().click();
  await view.locator('[data-anchor="rule-credit-check/r1"]:focus').waitFor();

  await page.keyboard.press("Control+k");
  const input = page.locator("[data-nav-search]");
  await input.fill("次のシナリオ");
  check(!await page.locator("[data-results] a").count(), "Scenario navigation was indexed as specification text");
  await input.fill("Ｐ－１００２");
  const result = page.locator('[data-results] [href="#/systems/order-sys/use-cases/register-order/scenarios/register-validation-recovery"]');
  check(await result.locator("mark").textContent() === "P-1002", "Input value not highlighted");
  await result.click();
  await opened("/scenarios/register-validation-recovery");
  check(!await page.locator("[data-results]").isVisible(), "Results did not close after navigation");

  await page.keyboard.press("Control+k");
  await input.fill("受注登録　配送先住所");
  const item = page.locator('[data-results] a[href$="?anchor=item-shipping-address"]');
  check((await item.locator("small").textContent()).includes("画面項目 / 受注登録"), "Screen item context");
  await item.click();
  await view.locator('[data-anchor="item-shipping-address"]:focus').waitFor();
  await view.locator(".screen-image img").evaluate(image => image.decode());
  check(await view.locator(".screen-items").evaluate(table => {
    const title = table.querySelector("th").getBoundingClientRect();
    const row = table.querySelector(".is-screen-item-selected").getBoundingClientRect();
    return title.top >= document.querySelector(".topbar").getBoundingClientRect().bottom &&
      title.bottom <= row.top && row.bottom <= innerHeight;
  }), "Opening a screen item obscured the column headings or the selected row");

  await page.goto(url + "#/business/objects/order");
  await view.locator('a[href$="?anchor=item-shipping-address"]').first().click();
  await view.locator('[data-anchor="item-shipping-address"]:focus').waitFor();
  await view.locator('[data-anchor="item-shipping-address"] a[href*="anchor=attribute-"]').first().click();
  await view.locator('[data-anchor="attribute-配送先住所"]:focus').waitFor();
  await page.goto(url + "#/tests?anchor=executions");
  await view.locator('[data-anchor="executions"]:focus').waitFor();
  check(await view.locator(".tc-id").count() === 20, "The test list does not contain each case once");
  await view.locator('a[href$="/scenarios/stock-shortage-terminate"]').click();
  await opened("/scenarios/stock-shortage-terminate");
  check(await view.locator(".hero .execution.bad").count() === 1 && await view.locator(".concrete-test").count() === 0,
    "The scenario does not show its test result, or shows an empty test specification");
  check(!await view.locator(".editable").count(), "Offline view contains editing controls");
  check(!errors.length && !network.length, JSON.stringify({ errors, network }));
  return true;
}

await withViewer(source, ({ base, run, work }) => {
  assert.equal(run(mobile, base), true);
  console.log("Mobile navigation, review suggestions, linked paths and all narrow pages passed.");
  const out = path.join(work, "offline.html");
  execFileSync("dotnet", [dll, "export", source, "--baseline", path.join(work, "model"),
    "--results", "examples/results/order-management-mixed.csv", "-o", out], { windowsHide: true });
  assert.equal(run(distribution, pathToFileURL(out).href), true);
  for (const url of [base, pathToFileURL(out).href]) assert.equal(run(searchFromMenu, url), true);
  console.log("Offline comparison, linked rules, full-text search, test results and object references passed.");
}, model => {
  const flow = path.join(model, "business/use-cases/order-fulfillment.yaml");
  const text = readFileSync(flow, "utf8");
  const index = text.indexOf("  - id: register-cancelled");
  assert.ok(index > 0);
  writeFileSync(flow, text.slice(0, index));
  const rules = path.join(model, "business/tasks/credit-check.yaml");
  const form = path.join(model, "systems/order-sys/ui/order-portal/order-form.yaml");
  writeFileSync(form, readFileSync(form, "utf8").replace("name: 顧客コード", "name: 顧客コード\n    required: true"));
  writeFileSync(rules, readFileSync(rules, "utf8").replace("100万円未満", "90万円未満")
    .replace("この受注は自動与信審査に進まない。", "審査前に受付を終了する。"));
});

await withViewer(source, ({ base, run, work, model }) => {
  const out = path.join(work, "extended.html");
  execFileSync("dotnet", [dll, "export", model, "--prime-paths", "-o", out], { windowsHide: true });
  assert.equal(run(primePaths, base, pathToFileURL(out).href), true);
  console.log("Live and offline prime paths and keyboard search from the mobile menu passed.");
}, model => {
  const flow = path.join(model, "business/use-cases/order-fulfillment.yaml");
  const text = readFileSync(flow, "utf8");
  writeFileSync(flow, text.replace(/  - id: shortage-after-approval[\s\S]*?(?=  - id: register-cancelled)/, ""));
});
