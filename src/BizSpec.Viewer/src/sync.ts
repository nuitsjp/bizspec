import { app, current, indexPages, pageContent, pages, route } from "./pages";
import { applyRoute, setTreeOpen } from "./navigation";
import { captureDiagramToolsState } from "./diagrams";
import { invalidateSearch, search } from "./search";
import { DiagramCard, exitAllFullscreen } from "./viewport";

export const clientId = crypto.randomUUID();
export const editing = () => app.querySelector<HTMLElement>(".inline-editor,.is-layout-edit");
const badge = () => app.querySelector<HTMLElement>("[data-dev-status]")!;
const retry = () => app.querySelector<HTMLButtonElement>("[data-retry]")!;
const version = () => app.querySelector<HTMLElement>("[data-file-versions]")!;
let versions: Record<string, string> = JSON.parse(version().dataset.fileVersions!);
export const fileVersion = (file: string) => versions[file] ?? "missing";
let revision = app.dataset.revision!;
let pending = false;
let request = 0;
let failed = false;
let connected = false;
let invalid = false;
let loading = false;
let toastTimer: number;

export function showToast(text: string) {
  const el = document.getElementById("toast")!;
  el.textContent = text;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = window.setTimeout(() => el.hidden = true, 3200);
}

export function showStatus() {
  const draft = editing();
  const status = badge();
  const message = failed ? "更新失敗・以前の内容を表示中" : !connected ? "再接続中" :
    invalid ? "構造エラー・以前の内容を表示中" : loading ? "更新中" :
    draft ? (draft.getAttribute("aria-busy") === "true" ? "保存中" : pending ? "編集中・更新待ち" : "編集中") : "ライブ反映中";
  status.textContent = message;
  status.dataset.state = failed || !connected || invalid ? "stale" : loading || draft ? "busy" : "live";
  const tools = app.querySelector<HTMLButtonElement>("[data-tools]")!;
  tools.dataset.state = status.dataset.state;
  tools.setAttribute("aria-label", "操作メニュー　" + message);
  tools.title = message;
  retry().hidden = !failed;
  app.querySelector<HTMLButtonElement>("[data-resume]")!.hidden = !draft;
  for (const link of app.querySelectorAll<HTMLAnchorElement>(".export-btn")) {
    const disabled = failed || !connected || invalid || loading || !!draft;
    link.setAttribute("aria-disabled", String(disabled));
    link.title = disabled ? "編集を終えて最新の状態を確認すると書き出せます" : "";
  }
}

interface Diagnostic {
  filePath: string; element: string; message: string;
  route?: string; anchor?: string; label?: string;
}
interface Diagnostics { errors: Diagnostic[]; warnings: Diagnostic[]; infos: Diagnostic[]; }
interface Snapshot extends Diagnostics {
  ok: boolean;
  revision: string;
  appHtml: string;
  routes: string[] | null;
}

function showDiagnostics(data: Diagnostics) {
  invalid = data.errors.length > 0;
  function renderBanner(name: string, title: string, list: Diagnostic[]) {
    const banner = document.getElementById(name + "-banner")!;
    banner.hidden = !list.length;
    const details = document.createElement("details");
    details.open = name === "error" || !!banner.querySelector("details[open]");
    const head = document.createElement("summary");
    head.textContent = title + "（" + list.length + "件）";
    const entries = document.createElement("ul");
    for (const d of list) {
      const li = document.createElement("li");
      if (d.route && d.label) {
        const a = document.createElement("a");
        a.href = "#" + d.route + (d.anchor ? "?anchor=" + encodeURIComponent(d.anchor) : "");
        a.className = "diag-link";
        a.textContent = d.label;
        li.append(a, "　");
      }
      li.append(d.message);
      if (name === "error" && d.filePath) {
        const source = document.createElement("code");
        source.className = "diag-src";
        source.textContent = d.filePath + (d.element ? " (" + d.element + ")" : "");
        li.append(" ", source);
      }
      entries.append(li);
    }
    details.append(head, entries);
    banner.replaceChildren(details);
  }
  renderBanner("error", "構造エラーのため、前回の内容を表示しています", data.errors);
  renderBanner("warning", "警告", data.warnings);
  renderBanner("info", "情報", data.infos);
}

export async function getSnapshot(since?: string): Promise<Snapshot> {
  const url = new URL("/api/snapshot", location.origin);
  if (since) url.searchParams.set("since", since);
  if (new URLSearchParams(location.search).get("prime-paths") === "1") url.searchParams.set("prime-paths", "1");
  const response = await fetch(url, {cache: "no-store"});
  if (!response.ok) throw new Error("更新データを取得できませんでした");
  return response.json();
}

export function parseMarkup(snapshot: Snapshot) {
  const holder = document.createElement("div");
  holder.innerHTML = snapshot.appHtml;
  return holder;
}

function saveDisplayState(page: HTMLElement) {
  // 通信中の操作を反映するため、差し替え直前に記録する。
  const scrollY = window.scrollY;
  const restoreTools = captureDiagramToolsState(page);
  const tabs = [...page.querySelectorAll<HTMLElement>('[role=tab][aria-selected=true]')].map(t => t.dataset.tabKey || t.dataset.tabTarget);
  const opened = [...page.querySelectorAll("details")].map(d => d.open);
  const diagrams = [...page.querySelectorAll<DiagramCard>("[data-diagram]")].map(card => card._getViewState?.());
  const focus = document.activeElement as HTMLElement | null;
  const path = focus?.dataset.editPath;
  const file = focus?.dataset.editFile;
  const focusKey = ["data-action", "data-tab-target", "data-layout-toggle", "data-viewport"].find(key => focus?.hasAttribute(key));
  const focusIndex = focusKey ? [...page.querySelectorAll("[" + focusKey + "]")].indexOf(focus!) : -1;
  return (next: HTMLElement) => {
    for (const t of next.querySelectorAll<HTMLElement>("[role=tab]"))
      if (tabs.includes(t.dataset.tabKey || t.dataset.tabTarget) && t.getAttribute("aria-selected") !== "true") t.click();
    next.querySelectorAll("details").forEach((d,i) => { if (opened[i] !== undefined) d.open = opened[i]; });
    next.querySelectorAll<DiagramCard>("[data-diagram]").forEach((c,i) => { if (diagrams[i]) c._setViewState?.(diagrams[i]); });
    restoreTools(next);
    if (focus && !focus.isConnected) {
      const target = path ? [...next.querySelectorAll<HTMLElement>("[data-edit-path]")].find(e =>
        e.dataset.editFile === file && e.dataset.editPath === path) :
        focusKey ? next.querySelectorAll<HTMLElement>("[" + focusKey + "]")[focusIndex] : null;
      target?.focus({preventScroll:true});
    }
    window.scrollTo(0, scrollY);
  };
}

function updatePages(snapshot: Snapshot) {
  const incoming = parseMarkup(snapshot);
  const fresh = incoming.querySelector<HTMLElement>("[data-file-versions]")!;
  versions = JSON.parse(fresh.dataset.fileVersions!);
  version().replaceWith(fresh);
  const library = incoming.querySelector("[data-evidence-library]");
  if (library) {
    app.querySelector("[data-evidence-library]")?.remove();
    app.append(library);
  }
  const sidebar = incoming.querySelector<HTMLElement>(".sidebar");
  if (sidebar) {
    const old = app.querySelector<HTMLElement>(".sidebar")!;
    const trees = new Map([...old.querySelectorAll<HTMLElement>("[data-nav-tree]")].map(t => [t.dataset.navTree, t.classList.contains("is-open")]));
    for (const tree of sidebar.querySelectorAll<HTMLElement>("[data-nav-tree]"))
      if (trees.has(tree.dataset.navTree)) setTreeOpen(tree, trees.get(tree.dataset.navTree)!);
    const scroll = old.scrollTop;
    const focused = (document.activeElement as HTMLElement)?.dataset.navRoute;
    old.replaceWith(sidebar);
    sidebar.scrollTop = scroll;
    if (focused) sidebar.querySelector<HTMLElement>('[data-nav-route="' + CSS.escape(focused) + '"]')?.focus({preventScroll:true});
  }
  const main = app.querySelector("main")!;
  const changed = [...incoming.querySelectorAll<HTMLElement>(".view")];
  const active = current();
  const previousDiagram = active.querySelector("[data-diagram-ref] [data-diagram]");
  const restore = saveDisplayState(active);
  const order = snapshot.routes && new Set(snapshot.routes);
  if ((order && !order.has(route())) || changed.some(p => p.dataset.route === route())) exitAllFullscreen();
  if (order) {
    for (const [key, page] of pages) if (!order.has(key)) page.remove();
  }
  for (const next of changed) {
    const old = pages.get(next.dataset.route!);
    if (next.hasAttribute("data-keep-section")) {
      pageContent(next).append(pageContent(old!).querySelector("section")!);
      next.removeAttribute("data-keep-section");
    }
    if (old) old.replaceWith(next);
    else main.append(next);
    pages.set(next.dataset.route!, next);
  }
  if (order) {
    let cursor = main.firstElementChild;
    for (const key of order) {
      const page = pages.get(key)!;
      if (page !== cursor) main.insertBefore(page, cursor);
      cursor = page.nextElementSibling;
    }
  }
  indexPages();
  invalidateSearch();
  if (!pages.has(route())) history.replaceState(null, "", "#/");
  applyRoute(true);
  if (active.dataset.route === route() && (active !== current() || (previousDiagram && !previousDiagram.isConnected)))
    restore(current());
  if (app.querySelector<HTMLInputElement>("[data-nav-search]")!.value) search();
}

export function flushPendingReload() {
  if (pending && !editing()) refreshSnapshot();
  else showStatus();
}

export async function refreshSnapshot() {
  if (editing()) {
    pending = true;
    showStatus();
    showToast("仕様が変更されました。編集中の入力を保持し、編集後に反映します");
    return;
  }
  const seq = ++request;
  loading = true;
  showStatus();
  try {
    const data = await getSnapshot(revision);
    if (seq !== request) return;
    if (editing()) { pending = true; return; }
    showDiagnostics(data);
    if (data.ok) {
      updatePages(data);
      revision = data.revision;
      app.dataset.revision = revision;
    }
    pending = failed = false;
  } catch (error) {
    if (seq !== request) return;
    failed = true;
    showToast("更新に失敗しました。通信を確認して再取得してください");
    console.error(error);
  } finally {
    if (seq === request) { loading = false; showStatus(); }
  }
}

export function connect() {
  const initial = document.querySelector<HTMLElement>("[data-initial-diagnostics]");
  if (initial) showDiagnostics(JSON.parse(initial.dataset.initialDiagnostics!));
  const source = new EventSource("/events?clientId=" + encodeURIComponent(clientId));
  source.addEventListener("ready", event => {
    connected = true;
    if (event.data !== revision || failed || invalid) refreshSnapshot();
    else showStatus();
  });
  source.onerror = () => { connected = false; showStatus(); };
  source.addEventListener("reload", () => refreshSnapshot());
  window.addEventListener("online", () => refreshSnapshot());
  window.addEventListener("offline", () => { failed = true; showStatus(); });
  retry().addEventListener("click", () => refreshSnapshot());
  app.addEventListener("click", e => {
    if ((e.target as Element).closest('.export-btn[aria-disabled=true]')) e.preventDefault();
  });
  window.addEventListener("beforeunload", e => {
    if (editing()) e.preventDefault();
  });
  showStatus();
}
