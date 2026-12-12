export const app = document.getElementById("app")!;
export const pages = new Map<string, HTMLElement>();
export const diagrams = new Map<string, HTMLTemplateElement>();
export const route = () => (location.hash.slice(1) || "/").split("?")[0];
export const params = () => new URLSearchParams(location.hash.split("?")[1]);
export const current = () => app.querySelector<HTMLElement>(".view.is-active")!;

export function pageContent(page: HTMLElement) {
  return page.querySelector<HTMLTemplateElement>(":scope > template[data-body]")?.content ?? page;
}

export function indexPages() {
  pages.clear();
  diagrams.clear();
  for (const page of app.querySelectorAll<HTMLElement>(".view")) {
    pages.set(page.dataset.route!, page);
    for (const template of pageContent(page).querySelectorAll<HTMLTemplateElement>("template[id^=diagram-]"))
      diagrams.set(template.id, template);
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
