export const app = document.getElementById("app")!;
export const pages = new Map<string, HTMLElement>();
export const fragments = new Map<string, HTMLTemplateElement>();
const mounted = new WeakMap<HTMLElement, HTMLTemplateElement>();
export const route = () => (location.hash.slice(1) || "/").split("?")[0];
export const params = () => new URLSearchParams(location.hash.split("?")[1]);
export const current = () => app.querySelector<HTMLElement>(".view.is-active")!;

export function pageContent(page: HTMLElement) {
  return page.querySelector<HTMLTemplateElement>(":scope > template[data-body]")?.content ?? page;
}

export function indexPages() {
  pages.clear();
  fragments.clear();
  for (const page of app.querySelectorAll<HTMLElement>(".view")) {
    pages.set(page.dataset.route!, page);
    for (const template of pageContent(page).querySelectorAll<HTMLTemplateElement>("template[id]"))
      fragments.set(template.id, template);
  }
}

// 別のページにある共有元がライブ更新された場合も、表示時に最新版を展開する。
export function mountFragments(page: HTMLElement, exitFullscreen: () => void) {
  for (const host of page.querySelectorAll<HTMLElement>("[data-diagram-ref],[data-steps-ref]")) {
    const source = fragments.get(host.dataset.diagramRef ?? host.dataset.stepsRef!)!;
    if (mounted.get(host) === source) continue;
    if (host.querySelector(".is-fullscreen")) exitFullscreen();
    host.replaceChildren(source.content.cloneNode(true));
    mounted.set(host, source);
  }
}

export function reveal(target: HTMLElement) {
  for (let el: HTMLElement | null = target; el; el = el.parentElement) {
    if (el instanceof HTMLDetailsElement) el.open = true;
    if (el.hidden && el.hasAttribute("data-tab-panel"))
      el.closest("[data-tab-group]")?.querySelector<HTMLElement>('[aria-controls="' + CSS.escape(el.id) + '"]')?.click();
  }
  if (target.tabIndex < 0) target.tabIndex = -1;
  target.focus({ preventScroll: true });
  function scrollToTarget() {
    target.scrollIntoView({ block: "center" });
    // 表の末尾でも固定した列見出しを画面内に残す。
    const container = target.closest(".screen-items")?.parentElement;
    const heading = container?.querySelector("th");
    if (container && heading && getComputedStyle(heading).position === "sticky")
      container.scrollIntoView({ block: "center", inline: "nearest" });
  }
  scrollToTarget();
  const image = target.closest(".view")?.querySelector<HTMLImageElement>(".screen-image img");
  if (image && !image.complete) {
    image.addEventListener("load", () => {
      if (document.activeElement === target) scrollToTarget();
    }, { once: true });
  }
  target.classList.add("is-focus-flash");
  setTimeout(() => target.classList.remove("is-focus-flash"), 2200);
}
