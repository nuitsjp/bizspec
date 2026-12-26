import { execFile, execFileSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { once } from "node:events";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { promisify } from "node:util";
import { dll } from "./viewer-session.mjs";

let html;
const cli = createRequire(import.meta.url).resolve("@playwright/cli/playwright-cli.js");
const directory = await mkdtemp(join(tmpdir(), "bizspec-screens-"));
const session = "bizspec-screens-" + randomUUID();
const exec = promisify(execFile);
const server = createServer((_request, response) => {
  response.setHeader("Content-Type", "text/html; charset=utf-8");
  response.end(html);
});
async function playwright(...args) {
  const { stdout } = await exec(process.execPath, [cli, "-s=" + session, ...args], { cwd: directory });
  if (stdout.includes("### Error")) throw new Error(stdout);
  return stdout;
}

try {
  let htmlPath = process.argv[2];
  if (!htmlPath) {
    htmlPath = join(directory, "order-management.html");
    execFileSync("dotnet", [dll, "export", "examples/order-management", "-o", htmlPath], {
      stdio: "inherit", windowsHide: true,
    });
  }
  html = await readFile(htmlPath);
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const url = "http://127.0.0.1:" + server.address().port;
  await writeFile(join(directory, "check.js"), String(async page => {
    page.setDefaultTimeout(6000);
    const route = "#/systems/order-sys/ui/order-portal/screens/order-form";
    await page.goto(page.url().split("#")[0] + route);
    const marker = id => page.locator('.screen-item-marker[data-screen-item="item-' + id + '"]');
    const row = id => page.locator('tr[data-anchor="item-' + id + '"]');
    const detail = id => page.locator('[data-screen-item-detail="item-' + id + '"]');
    await marker("customer-code").click();
    await detail("customer-code").waitFor({ state: "visible" });
    if (!/is-screen-item-selected/.test(await row("customer-code").getAttribute("class"))) throw Error("Marker did not select its row");
    if (!(await detail("customer-code").innerText()).includes("メッセージ")) throw Error("Input validation message is missing");
    const testCase = detail("customer-code").locator('a[href*="/scenarios/"]').first();
    await testCase.waitFor({ state: "visible" });
    await row("submit-button").locator("[data-screen-item]").click();
    await detail("submit-button").waitFor({ state: "visible" });
    if (await marker("submit-button").getAttribute("aria-current") !== "true") throw Error("Row did not select its marker");
    if (await marker("submit-button").evaluate(link => link.tabIndex) !== 0) throw Error("Marker left the tab order");
    await detail("submit-button").locator('a[href*="?anchor=op-"]').first().waitFor({ state: "visible" });

    for (const width of [1280, 640, 390]) {
      await page.setViewportSize({ width, height: 800 });
      if (width <= 740 && !await row("customer-code").evaluate(r => {
        const box = r.closest(".tbl");
        return box.scrollWidth <= box.clientWidth + 1 && getComputedStyle(r.cells[1], "::before").content.includes("項目名");
      })) throw Error("Screen item labels or layout broken at " + width);
      const overlay = await marker("customer-code").boundingBox();
      const image = await page.locator(".screen-image-map img").boundingBox();
      if (!image || !overlay) throw Error("The image or marker is missing at " + width);
      const x = (overlay.x + overlay.width / 2 - image.x) / image.width;
      const y = (overlay.y + overlay.height / 2 - image.y) / image.height;
      if (Math.abs(x - 0.8311) > 0.02 || Math.abs(y - 0.3606) > 0.02)
        throw Error("Marker moved off its image coordinates at " + width);
    }

    await page.goto(page.url().split("#")[0] + route + "?anchor=item-customer-code");
    await detail("customer-code").waitFor({ state: "visible" });
    await detail("customer-code").locator('a[href*="/scenarios/"]').first().click();
    await page.waitForURL(/#\/systems\/order-sys\/use-cases\/.+\/scenarios\//);
    return "Screen item interactions passed";
  }));
  await playwright("open", url);
  const output = await playwright("run-code", "--filename=check.js");
  if (!output.includes("Screen item interactions passed")) throw new Error(output);
  console.log("画面イメージと項目表のブラウザーテストに合格しました。");
} finally {
  await playwright("close").catch(() => {});
  server.close();
  await rm(directory, { recursive: true, force: true, maxRetries: 6 });
}
