import { spawnSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { dll, withViewer } from "./viewer-session.mjs";

const source = "examples/order-management";
const route = "/business/use-cases/order-fulfillment";

async function checkBusinessDiagram(page, base, route) {
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  const check = (test, message) => { if (!test) throw new Error(message); };
  await page.goto(base + "#" + route);
  const workspace = page.locator(".view.is-active [data-business-flow]");
  const diagram = workspace.locator("[data-diagram]");
  const viewport = diagram.locator("[data-viewport]");
  const main = workspace.locator("[data-flow-scenario]");
  const compare = workspace.locator("[data-flow-compare]");
  const panel = workspace.locator('[data-tab-panel="0"]');
  const scenarioCount = await main.locator("option").count() - 1;
  check(await compare.isDisabled() && await compare.locator("option").count() === 1,
    "Unused comparison choices were created on initial display");
  check(await workspace.locator(".flow-index-item,[data-flow-tests] li").count() === 0,
    "Inactive tab lists were created on initial display");
  const search = page.locator("[data-nav-search]");
  await search.fill("既存顧客の100万円未満");
  check(await page.locator('[data-results] a[href="#' + route + '"]').isVisible(),
    "The scenario purpose was not searchable before the first visit to its tab");
  await search.fill("受注を登録する");
  check(await page.locator('[data-results] a[href="#/tests/business/order-fulfillment?case=happy-auto-approved"]').count() === 1,
    "An unopened test could not be found by a task in its procedure");
  await search.press("Escape");

  await diagram.locator("[data-action=fit]").click();
  check(await viewport.evaluate(view => view.scrollHeight <= view.clientHeight + 2 && view.scrollWidth <= view.clientWidth + 2),
    "The complete diagram does not fit its viewport");
  await diagram.locator("[data-action=reset]").click();
  await viewport.focus();
  await page.keyboard.press("=");
  await page.keyboard.press("ArrowRight");
  const viewState = () => viewport.evaluate(element => ({
    left: element.scrollLeft,
    top: element.scrollTop,
    zoom: element.parentElement.querySelector("[data-zoom-label]").textContent,
  }));
  const zoomed = await viewState();
  check(zoomed.left > 0 && zoomed.zoom !== "100%", "Keyboard pan or zoom failed");
  const map = diagram.locator(".diagram-minimap");
  try {
    await map.waitFor({ timeout: 2500 });
  } catch (error) {
    const observed = await diagram.evaluate(card => {
      const view = card.querySelector("[data-viewport]");
      const layout = [];
      for (let el = view; el; el = el.parentElement) {
        const css = getComputedStyle(el);
        layout.push([el.tagName, el.className, el.clientWidth, css.display, css.width, css.gridTemplateColumns]);
      }
      return { hidden: card.querySelector(".diagram-overview")?.hidden, layout };
    });
    throw new Error("The large figure has no minimap " + JSON.stringify({ observed, errors }), { cause: error });
  }
  const frameX = await map.locator(".diagram-minimap-frame").getAttribute("x");
  await map.focus();
  await page.keyboard.press("ArrowRight");
  await page.waitForFunction(old => document.querySelector(".view.is-active .diagram-minimap-frame").getAttribute("x") !== old, frameX);
  const positioned = await viewState();

  await main.selectOption("happy-auto-approved");
  await compare.selectOption("happy-manual-approved");
  check(JSON.stringify(await viewState()) === JSON.stringify(positioned), "Comparing scenarios moved or resized the diagram");
  const statuses = await diagram.locator("g[data-path-group] path[data-tid]").evaluateAll(paths =>
    Object.fromEntries(paths.map(line => [line.dataset.tid, line.parentElement.dataset.pathGroup])));
  check(statuses["t-registered"] === "shared" && statuses["t-credit-approved"] === "primary" &&
    statuses["t-credit-approval"] === "secondary" && statuses["t-cancelled"] === "outside", "Wrong comparison paths");
  const styles = await diagram.locator('path[data-tid="t-registered"], path[data-tid="t-credit-approved"], path[data-tid="t-credit-approval"]')
    .evaluateAll(paths => paths.map(line => [getComputedStyle(line).stroke, getComputedStyle(line).strokeDasharray]));
  check(new Set(styles.map(([color]) => color)).size === 3 && styles.some(([, dash]) => dash !== "none"),
    "The diagram does not visually distinguish the three highlighted paths");
  check(await panel.locator("[data-flow-path]:visible").count() === 2, "Scenario details are missing from comparison");
  check(await panel.locator("[data-flow-table]:visible").count() === 2, "Scenario steps are missing from comparison");
  check(await panel.locator('[data-flow-table="happy-auto-approved"] [data-flow-step="fork-prepare"]').count() === 2,
    "Parallel branches are missing");

  const row = panel.locator('[data-flow-table="happy-auto-approved"] [data-flow-step="n-register"]');
  await row.click();
  const node = diagram.locator('[data-flow-node="n-register"]');
  check(await node.getAttribute("aria-pressed") === "true", "A selected step did not select its figure node");
  check(await panel.locator('[data-flow-detail="n-register"]').isVisible(), "The selected task has no details");
  check(await panel.locator('[data-flow-detail="n-register"] a[href$="?case=happy-auto-approved"]').count() === 1,
    "The selected task is missing its test link");
  const creditNode = diagram.locator('[data-flow-node="n-credit"]');
  await creditNode.focus();
  await page.keyboard.press("Enter");
  check(await creditNode.evaluate(node => {
    const view = node.closest("[data-viewport]").getBoundingClientRect();
    const box = node.getBoundingClientRect();
    return Math.abs((view.left + view.right - box.left - box.right) / 2) < 15;
  }), "Keyboard selection did not center the task");
  check(await panel.locator('[data-flow-table="happy-auto-approved"] [data-flow-step="n-credit"]').getAttribute("aria-pressed") === "true",
    "A selected figure node did not select its table row");
  await panel.locator('[data-flow-move="-1"]').click();
  check(await node.getAttribute("aria-pressed") === "true", "Previous work did not move to the prior selected-scenario task");
  await panel.locator('[data-flow-move="1"]').click();
  check(await creditNode.getAttribute("aria-pressed") === "true", "Next work did not move to the next selected-scenario task");
  await creditNode.click();
  check(await panel.locator('[data-flow-detail="n-credit"]').isVisible(), "Pointer selection failed");

  const simple = workspace.locator("[data-flow-simple]");
  const beforeSimple = await viewState();
  await simple.click();
  check(!await diagram.isVisible() && await row.isVisible(), "Simplified mode did not show the procedure");
  await simple.click();
  check(JSON.stringify(await viewState()) === JSON.stringify(beforeSimple), "Simplified mode did not restore the viewport");

  const tabs = workspace.getByRole("tab");
  await tabs.first().focus();
  await page.keyboard.press("ArrowRight");
  check(await tabs.nth(1).getAttribute("aria-selected") === "true", "Scenario tab is not keyboard accessible");
  const entry = workspace.locator(".flow-index-item").first();
  check((await entry.locator("p").textContent()).includes("100万円未満") &&
    await entry.locator('a[href$="/scenarios/happy-auto-approved"]').count() === 1,
    "The scenario list lost its purpose or detail link");
  await tabs.nth(4).click();
  check(await workspace.locator('[data-flow-tests] a[href="#/tests/business/order-fulfillment?case=happy-auto-approved"]').count() === 1,
    "Missing test case link");
  await tabs.nth(1).click();
  check(await workspace.locator(".flow-index-item").count() === scenarioCount, "Duplicate or missing scenarios after switching tabs");
  await workspace.locator('a[href$="?scenario=happy-auto-approved"]:visible').first().click();
  await workspace.locator('[data-tab-panel="0"]').waitFor();
  check(await main.inputValue() === "happy-auto-approved", "Scenario direct link did not select the scenario");

  const next = diagram.locator("[data-next-uncovered]");
  if (base.startsWith("http")) {
    await next.click();
    check(await diagram.locator("path.diagram-current-target").count() === 1, "Next uncovered arrow was not selected");
  }

  await page.goto(base + "#" + route + "?path=t-registered,t-credit-approval");
  await diagram.locator("path[data-tid=t-credit-approval].diagram-linked-transition").waitFor();
  check(await diagram.locator("path[data-tid=t-registered].diagram-linked-transition").count() === 1,
    "Direct path link did not highlight both arrows");
  check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), "The workspace has page-level horizontal overflow");
  const keptSearch = await page.evaluate(route => new Promise(resolve => {
    window.addEventListener("hashchange", () => {
      const search = document.querySelector("[data-nav-search]");
      search.focus();
      search.value = "受注を登録する";
      search.dispatchEvent(new Event("input", { bubbles: true }));
      requestAnimationFrame(() => resolve(document.activeElement === search
        && search.value === "受注を登録する" && document.querySelector("[data-results] a") !== null));
    }, { once: true });
    location.hash = "#" + route + "?transition=t-registered";
  }), route);
  check(keptSearch, "A pending diagram update interrupted search");
  await page.goto(base + "#/tests/business/order-fulfillment?case=happy-auto-approved");
  const testSteps = page.locator('.view.is-active [data-case="happy-auto-approved"] table');
  await testSteps.waitFor();
  const procedure = await testSteps.textContent();
  check(procedure.includes("受注を登録する"), "A test case is missing its procedure");
  await page.goto(base + "#" + route + "/scenarios/happy-auto-approved");
  const scenarioSteps = page.locator('.view.is-active[data-route="' + route + '/scenarios/happy-auto-approved"] [data-steps-ref] table');
  check(await scenarioSteps.textContent() === procedure, "The test and its scenario show different procedures");
  check(errors.length === 0, errors.join("\n"));
  return { pathModes: Object.values(statuses).filter((value, index, values) => values.indexOf(value) === index).length };
}

async function checkSystemTransitions(page, base) {
  const visit = async (route, tid) => {
    await page.goto(base + "#" + route + "?transition=" + tid);
    await page.locator(`.view.is-active [data-tid="${tid}"].diagram-linked-transition`).first().waitFor();
  };
  await visit("/systems/order-sys/use-cases/credit-check", "t-existing-approved");
  await visit("/systems/order-sys/ui/order-portal", "tr-submit-err");
  return true;
}

async function checkReviewLinks(page, base) {
  const workflow = "/business/use-cases/order-fulfillment";
  const manual = "/business/tasks/manual-approval";
  const service = "/systems/order-sys/use-cases/credit-check";
  const userFlow = "/systems/order-sys/use-cases/register-order";
  const ui = "/systems/order-sys/ui/order-portal";
  const cases = [
    { route: workflow, kind: "suggestion", includes: "t-cancelled" },
    { route: workflow, kind: "連続2遷移", path: ["t-start", "t-cancelled"] },
    { route: manual, kind: "suggestion", includes: "manual-reject" },
    { route: manual, kind: "単一遷移", transition: "manual-reject" },
    { route: manual, kind: "連続2遷移", path: ["manual-start", "manual-reject"] },
    { route: manual, kind: "作業結果", anchor: "outcome-rejected" },
    { route: service, kind: "suggestion", includes: "t-new-rejected" },
    { route: service, kind: "作業結果", anchor: "outcome-rejected" },
    { route: ui, kind: "単一遷移", transition: "tr-submit-err" },
    { route: ui, kind: "連続2遷移", path: ["tr-open-form", "tr-cancel-form"] },
    { route: ui, kind: "連続2遷移", path: ["tr-submit-ok", "tr-open-form"] },
    { route: userFlow, kind: "suggestion", includes: "tr-submit-err" },
  ];

  for (const expected of cases) {
    await page.goto(base + "#/review");
    const review = page.locator('.view.is-active[data-route="/review"]');
    await review.waitFor();
    const links = expected.kind === "suggestion" ? review.locator(".suggestion a") :
      review.locator("tr").filter({ has: page.getByRole("cell", { name: expected.kind, exact: true }) }).locator("a");
    const candidates = await links.evaluateAll(elements => elements.map(link => {
      const href = link.getAttribute("href");
      const [route, search] = href.slice(1).split("?");
      const params = new URLSearchParams(search);
      return { href, route, path: params.get("path")?.split(",") ?? [], anchor: params.get("anchor"), transition: params.get("transition") };
    }));
    const link = candidates.find(candidate => {
      if (candidate.route !== expected.route) return false;
      if (expected.path) return candidate.path.join(",") === expected.path.join(",");
      if (expected.includes) return candidate.path.includes(expected.includes);
      if (expected.anchor) return candidate.anchor === expected.anchor;
      return candidate.transition === expected.transition;
    });
    if (!link) throw new Error("Missing review link " + JSON.stringify(expected) + " from " + JSON.stringify(candidates));
    const { href } = link;

    await links.and(review.locator(`a[href="${href}"]`)).first().click();
    await page.waitForFunction(route => document.querySelector(".view.is-active").dataset.route === route, expected.route);
    if (expected.anchor) {
      await page.waitForFunction(anchor => document.activeElement.dataset.anchor === anchor, expected.anchor);
      continue;
    }
    const keys = link.path.length > 0 ? link.path : [link.transition];
    await page.waitForFunction(() => document.activeElement.hasAttribute("data-viewport"));
    const result = await page.evaluate(async keys => {
      await new Promise(requestAnimationFrame);
      const viewport = document.activeElement;
      const limits = viewport.getBoundingClientRect();
      const drawn = Array.from(viewport.querySelectorAll(".diagram-linked-transition[data-tid]"));
      const actual = new Set(drawn.map(element => element.dataset.tid));
      return {
        exact: actual.size === new Set(keys).size && keys.every(key => actual.has(key)),
        visible: drawn.every(element => {
          const rect = element.getBoundingClientRect();
          return rect.left >= limits.left - 2 && rect.right <= limits.right + 2 &&
            rect.top >= limits.top - 2 && rect.bottom <= limits.bottom + 2;
        }),
      };
    }, keys);
    if (!result.exact || !result.visible)
      throw new Error("Incorrectly framed review route " + href + " " + JSON.stringify(result));
  }

  await page.goto(base + "#" + workflow + "?path=t-credit-approved");
  await page.waitForFunction(() => document.activeElement.hasAttribute("data-viewport"));
  const bridgeCount = await page.locator('.view.is-active [data-bpmn-id*="_bridge_"].diagram-linked-transition').count();
  if (bridgeCount < 2) throw new Error("A projected BPMN transition did not highlight both gateway bridges");

  await page.goto(base + "#" + ui + "?path=tr-submit-err%2Ctr-submit-err");
  await page.waitForFunction(() => document.activeElement.hasAttribute("data-viewport"));
  if (!await page.locator('.view.is-active [data-tid="tr-submit-err"].diagram-linked-transition').count() ||
      !(await page.locator(".view.is-active .diagram-position").textContent()).includes("経路"))
    throw new Error("The repeated UI loop was not highlighted as a path");
  return cases.length + 2;
}

function incompleteModel(model) {
  function omitFrom(relative, scenario) {
    const file = path.join(model, relative);
    const yaml = readFileSync(file, "utf8");
    const omitted = yaml.indexOf("  - id: " + scenario);
    if (omitted < 0) throw new Error("Browser fixture scenario not found: " + scenario);
    writeFileSync(file, yaml.slice(0, omitted));
  }
  omitFrom("business/use-cases/order-fulfillment.yaml", "register-cancelled");
  omitFrom("systems/order-sys/use-cases/credit-check.yaml", "new-over-1m");
  omitFrom("systems/order-sys/use-cases/register-order.yaml", "register-cancel");

  const manual = path.join(model, "business", "tasks", "manual-approval.yaml");
  writeFileSync(manual, readFileSync(manual, "utf8").trimEnd() + `
process:
  nodes:
    - { id: start, kind: start }
    - { id: judge, kind: decision, name: 承認可否を決める }
    - { id: approved, kind: end, outcome: approved }
    - { id: rejected, kind: end, outcome: rejected }
  transitions:
    - { id: manual-start, from: start, to: judge }
    - { id: manual-approve, from: judge, guard: 承認する, to: approved }
    - { id: manual-reject, from: judge, guard: 却下する, to: rejected }
  scenarios:
    - id: approves
      name: 承認する
      purpose: 条件を満たす取引を承認する
      path: [manual-start, manual-approve]
      outcome: approved
      expected: 取引が承認される
`);
}

function exportUml(folder, work) {
  function execute(...args) {
    const command = spawnSync("dotnet", [dll, ...args], { encoding: "utf8", windowsHide: true });
    if (command.status !== 0) throw new Error(command.stderr || command.stdout || command.error);
    return command.stdout;
  }
  const stem = path.basename(folder);
  const file = path.join(work, stem + ".xmi");
  const output = execute("export-uml", folder, "-o", file);
  const ids = Array.from(output.matchAll(/^  (\S+)  /gm), match => match[1]);
  if (!ids.includes("business") || !ids.includes("classes")) throw new Error(output);
  return ids.map((id, index) => {
    const svg = path.join(work, stem + index + ".svg");
    execute("render-uml", file, "--diagram", id, "-o", svg);
    return { id, url: pathToFileURL(svg).href };
  });
}

async function checkUmlDiagrams(page, files) {
  for (const { id, url } of files) {
    await page.goto(url);
    const source = await page.evaluate(() => document.documentElement.outerHTML);
    await page.goto("about:blank");
    await page.setContent("<body style='margin:0'>" + source + "</body>");
    const issues = await page.evaluate(async id => {
      const svg = document.querySelector("svg");
      if (svg?.localName !== "svg" || !svg.querySelector("style") || !svg.getAttribute("aria-label"))
        return ["Missing standalone SVG name or stylesheet"];
      await document.fonts.ready;
      const view = svg.viewBox.baseVal;
      const issues = [];
      const toDiagram = svg.getScreenCTM().inverse();
      for (const text of svg.querySelectorAll("text")) {
        const r = text.getBoundingClientRect();
        const a = new DOMPoint(r.left, r.top).matrixTransform(toDiagram);
        const b = new DOMPoint(r.right, r.bottom).matrixTransform(toDiagram);
        if (a.x < view.x - 1 || a.y < view.y - 1 ||
            b.x > view.x + view.width + 1 || b.y > view.y + view.height + 1)
          issues.push("Clipped label " + text.textContent);
      }
      for (const edge of svg.querySelectorAll("[marker-end], [marker-start]")) {
        for (const attr of ["marker-end", "marker-start"]) {
          const marker = edge.getAttribute(attr)?.match(/^url\(#(.+)\)$/)?.[1];
          if (marker && !document.getElementById(marker)) issues.push("Missing marker " + marker);
        }
      }
      if (id.includes("/activities/")) {
        const paths = Array.from(svg.querySelectorAll("path[data-tid]"), edge => edge.getAttribute("d"));
        if (!paths.length || paths.length !== new Set(paths).size) issues.push("Missing or overlapping activity paths");
      }
      return issues;
    }, id);
    if (issues.length) throw new Error(id + "\n" + issues.join("\n"));
  }
  return files.length;
}

await withViewer(source, async ({ base, model, run, work }) => {
  console.log("Live:", run(checkBusinessDiagram, base, route));
  console.log("Service and UI transitions:", run(checkSystemTransitions, base));
  console.log("Review links:", run(checkReviewLinks, base));
  const file = path.join(work, "spec.html");
  const exported = spawnSync("dotnet", [dll, "export", model, "-o", file], { encoding: "utf8" });
  if (exported.status !== 0) throw new Error(exported.stderr || exported.stdout);
  const url = pathToFileURL(file).href;
  console.log("Single HTML:", run(checkBusinessDiagram, url, route));
  console.log("Single HTML review links:", run(checkReviewLinks, url));
  const diagrams = [source, "spec"].flatMap(folder => exportUml(folder, work));
  console.log("Standalone UML diagrams:", run(checkUmlDiagrams, diagrams));
}, incompleteModel);
