import "./spec-viewer.css";
import "../../Drawing/Diagram.css";
import "./shell.css";
import "./diagrams.css";
import "./screens.css";
import { bindScreenItems } from "./screens";
import { app, current, indexPages, mountFragments, pageContent, pages, params, reveal, route } from "./pages";
import { bindSearch } from "./search";
import { bindDiagrams, exitAllFullscreen } from "./viewport";
import { bindDiagramTools } from "./diagrams";

let onDisplay: ((page: HTMLElement) => void) | undefined;

function setPanel(panel?: "menu" | "tools") {
  for (const type of ["menu", "tools"]) {
    app.classList.toggle(type + "-open", type === panel);
    app.querySelector("[data-" + type + "]")?.setAttribute("aria-expanded", String(type === panel));
  }
}

export function setTreeOpen(tree: HTMLElement, open: boolean) {
  tree.classList.toggle("is-open", open);
  tree.querySelector(":scope > .nav-row > [data-nav-toggle]")?.setAttribute("aria-expanded", String(open));
}

export function applyRoute(preserve = false) {
  const page = pages.get(route()) ?? pages.get("/")!;
  const previous = current();
  if (previous !== page || !preserve) exitAllFullscreen();
  previous?.classList.remove("is-active");
  const template = page.querySelector<HTMLTemplateElement>(":scope > template[data-body]");
  if (template) template.replaceWith(template.content);
  page.classList.add("is-active");
  mountFragments(page, exitAllFullscreen);
  bindDiagrams(page);
  bindDiagramTools(page, preserve);
  bindScreenItems(page);
  onDisplay?.(page);

  const nav = (id?: string) => id && app.querySelector<HTMLElement>('[data-nav-route="' + CSS.escape(id) + '"]');
  const selected = nav(page.dataset.route) || nav(page.dataset.parentRoute);
  app.querySelectorAll(".nav-link.is-active").forEach(el => {
    el.classList.remove("is-active");
    el.removeAttribute("aria-current");
  });
  if (selected) {
    selected.classList.add("is-active");
    selected.setAttribute("aria-current", "page");
    for (let branch = selected.closest(".nav-branch"); branch; branch = branch.parentElement?.closest(".nav-branch") ?? null)
      setTreeOpen(branch.parentElement!, true);
  }
  const heading = page.querySelector("h1")!;
  const title = app.querySelector(".brand-name")!.textContent + " — bizspec";
  const parentName = page.querySelector("[data-parent-name]");
  if (parentName) {
    const parent = pageContent(pages.get(page.dataset.parentRoute!)!);
    const parentHeading = parent.querySelector("h1")!;
    parentName.textContent = parentHeading.querySelector<HTMLElement>(".inline-editor")?.dataset.savedValue ?? parentHeading.textContent;
  }
  document.title = page.dataset.route === "/" ? title : heading.textContent + " — " + title;
  if (preserve) return;
  setPanel();
  const query = params();
  const anchor = query.get("anchor");
  const test = query.get("case");
  const target = anchor ? page.querySelector<HTMLElement>('[data-anchor="' + CSS.escape(anchor) + '"]')
    : test ? page.querySelector<HTMLElement>('[data-case="' + CSS.escape(test) + '"]') : null;
  if (target) reveal(target);
  else if (!query.has("transition") && !query.has("path") && !query.has("scenario")) {
    window.scrollTo(0, 0);
    heading.tabIndex = -1;
    heading.focus({ preventScroll: true });
  }
}

function selectTab(tab: HTMLElement) {
  const group = tab.closest("[data-tab-group]")!;
  for (const button of group.querySelectorAll<HTMLElement>("[data-tab-target]")) {
    if (button.closest("[data-tab-group]") !== group) continue;
    const on = button === tab;
    button.classList.toggle("is-active", on);
    button.tabIndex = on ? 0 : -1;
    button.setAttribute("aria-selected", String(on));
  }
  for (const panel of group.querySelectorAll<HTMLElement>("[data-tab-panel]")) {
    if (panel.closest("[data-tab-group]") !== group) continue;
    panel.hidden = panel.dataset.tabPanel !== tab.dataset.tabTarget;
    panel.classList.toggle("is-active", !panel.hidden);
  }
}

function showEvidence(button: HTMLElement) {
  const source = document.getElementById(button.dataset.evidence!) as HTMLTemplateElement;
  const dialog = document.createElement("dialog");
  dialog.className = "evidence-dialog";
  dialog.setAttribute("aria-label", "テストの証跡");
  const close = document.createElement("button");
  close.textContent = "閉じる";
  close.onclick = () => dialog.close();
  dialog.append(close, source.content.cloneNode(true));
  const video = dialog.querySelector("video");
  if (video && button.dataset.start) {
    video.onloadedmetadata = () => { video.currentTime = Number(button.dataset.start); };
  }
  dialog.onclose = () => {
    video?.pause();
    dialog.remove();
    button.focus();
  };
  document.body.append(dialog);
  dialog.showModal();
}

export function start(display?: (page: HTMLElement) => void) {
  onDisplay = display;
  app.addEventListener("click", ev => {
    const target = ev.target as Element;
    if (target.closest("[data-menu],[data-tools]")) {
      const type = target.closest("[data-menu]") ? "menu" : "tools";
      setPanel(app.classList.contains(type + "-open") ? undefined : type);
      if (app.classList.contains("menu-open"))
        app.querySelector<HTMLElement>('.nav-link[aria-current="page"]')?.focus({preventScroll:true});
      return;
    }
    if (!target.closest(".sidebar") || target.closest("a")) setPanel();
    if (ev.defaultPrevented || ev.ctrlKey || ev.metaKey || ev.shiftKey || ev.altKey) return;
    const evidence = target.closest<HTMLElement>("[data-evidence]");
    if (evidence) return showEvidence(evidence);
    const toggle = target.closest("[data-nav-toggle]");
    const nav = target.closest<HTMLElement>("[data-nav-route]");
    const tab = target.closest<HTMLElement>("[data-tab-target]");
    const item = target.closest<HTMLElement>("[data-nav]");
    if (toggle || (nav?.dataset.navRoute === route() && !location.hash.includes("?") && nav.closest(".nav-row")?.parentElement?.matches("[data-nav-tree]"))) {
      const tree = (toggle ?? nav)!.closest<HTMLElement>("[data-nav-tree]")!;
      ev.preventDefault();
      setTreeOpen(tree, !tree.classList.contains("is-open"));
    } else if (tab) {
      selectTab(tab);
    } else if (item && !item.closest(".is-layout-edit")) {
      exitAllFullscreen();
      location.hash = item.dataset.nav!;
    } else if (target.closest("a")?.getAttribute("href") === location.hash) {
      ev.preventDefault();
      applyRoute();
    }
  });
  document.addEventListener("keydown", ev => {
    if (ev.defaultPrevented) return;
    if (ev.key === "Escape") {
      const panel = app.querySelector<HTMLElement>('[data-menu][aria-expanded="true"],[data-tools][aria-expanded="true"]');
      if (panel) { setPanel(); panel.focus(); return; }
      return exitAllFullscreen();
    }
    const element = ev.target as HTMLElement;
    const tab = element.closest("[data-tab-target]");
    if (tab && ["ArrowLeft", "ArrowRight", "Home", "End"].includes(ev.key)) {
      ev.preventDefault();
      const tabs = [...tab.closest('[role="tablist"]')!.querySelectorAll<HTMLElement>('[role="tab"]')];
      const index = tabs.indexOf(tab as HTMLElement);
      const next = ev.key === "Home" ? 0 : ev.key === "End" ? tabs.length - 1 :
        (index + (ev.key === "ArrowLeft" ? -1 : 1) + tabs.length) % tabs.length;
      tabs[next].click();
      tabs[next].focus();
    } else if (["Enter", " "].includes(ev.key)) {
      const target = element.closest<HTMLElement>("[data-nav]");
      if (!target || target.closest(".is-layout-edit")) return;
      ev.preventDefault();
      exitAllFullscreen();
      location.hash = target.dataset.nav!;
    }
  });
  window.addEventListener("hashchange", () => applyRoute());
  bindSearch(() => setPanel());
  indexPages();
  applyRoute();
}
