// mise run spec:screens で、仕様書に載せる画面を 1600×900 で撮影する。
import { withViewer } from "./viewer-session.mjs";

const outDir = "spec/systems/bizspec-tool/ui/bizspec-cli-viewer";
// 画面 ID（画面仕様の image のファイル名）と、その画面を表示するライブ UI のルート
const routes = {
  "overview": "/",
  "review": "/review",
  "business-top": "/business",
  "business-objects": "/business/objects",
  "business-object": "/business/objects/business-object",
  "business-uc": "/business/use-cases/specification-agreement",
  "business-scenario": "/business/use-cases/specification-agreement/scenarios/happy-path",
  "systems-top": "/systems",
  "system-detail": "/systems/bizspec-tool",
  "ui-transitions": "/systems/bizspec-tool/ui/bizspec-cli-viewer",
  "screen-spec": "/systems/bizspec-tool/ui/bizspec-cli-viewer/screens/business-objects",
  "system-uc": "/systems/bizspec-tool/use-cases/refine-system-layer",
  "system-scenario": "/systems/bizspec-tool/use-cases/refine-system-layer/scenarios/refine-system-happy",
  "tests-top": "/tests",
  "tests-detail": "/tests/business/specification-agreement",
};

async function capture(page, base, routes, outDir) {
  for (const [screen, route] of Object.entries(routes)) {
    // メニューの開閉状態を引き継がないよう、画面ごとに読み込み直す。
    await page.goto(base + "/?screen=" + screen + "#" + route);
    await page.waitForFunction(route => document.querySelector(".view.is-active")?.dataset.route === route, route);
    await page.waitForSelector('[data-dev-status][data-state="live"]');
    await page.evaluate(async () => {
      await document.fonts.ready;
      await Promise.all(Array.from(document.querySelectorAll(".view.is-active img"), image => image.decode()));
    });
    await page.screenshot({ path: outDir + "/" + screen + ".png" });
  }
  return Object.keys(routes);
}

// 画面仕様には、先に撮影したビジネスオブジェクト一覧の画像を埋め込む。
const { "screen-spec": screenSpec, ...others } = routes;
for (const batch of [others, { "screen-spec": screenSpec }]) {
  await withViewer("spec", ({ run, base }) => {
    for (const screen of run(capture, base, batch, outDir)) console.log(outDir + "/" + screen + ".png");
  });
}
