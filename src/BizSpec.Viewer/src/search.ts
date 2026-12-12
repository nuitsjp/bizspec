import { app, fragments, pageContent, pages } from "./pages";

type Entry = { route: string; title: string; context: string; text: string; titleKey: string; bodyKey: string; contextKey: string };
let index: Entry[] | undefined;
const limit = 24;
const field = () => app.querySelector<HTMLInputElement>("[data-nav-search]")!;
const results = () => app.querySelector<HTMLElement>("[data-results]")!;
const normalize = (s: string) => s.normalize("NFKC").toLocaleLowerCase("ja");

export function invalidateSearch() { index = undefined; }

function buildIndex() {
  const titles = new Map(Array.from(pages, ([route, page]) => [route, readableText(pageContent(page).querySelector("h1")!)]));
  const entries: Entry[] = [];
  function add(route: string, title: string, context: string, root: Node) {
    const text = readableText(root);
    entries.push({ route, title, context, text, titleKey: normalize(title), bodyKey: normalize(text), contextKey: normalize(context) });
  }
  for (const [route, page] of pages) {
    const body = pageContent(page);
    const title = titles.get(route)!;
    // テストケースは個別に索引を作り、結果から該当する一件へ直接移動する。
    const cases = body.querySelectorAll<HTMLElement>("[data-case]");
    const content = cases.length ? body.querySelector("header")! : body;
    const context = titles.get(page.dataset.parentRoute || route.slice(0, route.lastIndexOf("/"))) || "";
    add(route, title, context, content);
    for (const card of cases) {
      add(route + "?case=" + encodeURIComponent(card.dataset.case!), card.querySelector(".tc-title")!.textContent!, "テスト / " + title, card);
    }
    for (const row of body.querySelectorAll<HTMLTableRowElement>("tr[data-anchor]")) {
      const anchor = row.dataset.anchor!;
      let label: string, name: string;
      if (anchor.startsWith("attribute-")) {
        label = "属性"; name = anchor.slice("attribute-".length);
      } else if (anchor.startsWith("item-")) {
        label = "画面項目";
        name = (row.cells[1].querySelector(".editable") ?? row.cells[1]).textContent!.trim();
      } else if (anchor.startsWith("rule-")) {
        label = "判断規則";
        name = Array.from(row.cells).slice(1, -2).map(c => c.textContent).join(" · ");
      } else continue;
      add(route + "?anchor=" + encodeURIComponent(anchor), name, label + " / " + title, row);
    }
  }
  return entries;
}

const stepText = new WeakMap<HTMLTemplateElement, string>();

function readableText(root: Node) {
  const parts: string[] = [];
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, node => {
    if (node.nodeType === Node.TEXT_NODE) return NodeFilter.FILTER_ACCEPT;
    // 展開済みの複製は古い場合がある。未表示のページと同じ共有元を検索する。
    const ref = (node as Element).getAttribute("data-steps-ref");
    if (ref) {
      const source = fragments.get(ref)!;
      if (!stepText.has(source)) stepText.set(source, readableText(source.content));
      parts.push(stepText.get(source)!);
      return NodeFilter.FILTER_REJECT;
    }
    if ((node as Element).matches("style,script,svg,button,[aria-hidden=true],.inline-editor,[data-flow-scenarios],[data-flow-related],.flow-index-item,[data-flow-tests],[data-flow-compare]"))
      return NodeFilter.FILTER_REJECT;
    return NodeFilter.FILTER_SKIP;
  });
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    const value = node.textContent?.trim();
    if (value) parts.push(value);
    if (node.parentElement?.tagName === "OPTION" && node.parentElement.dataset.flowPurpose)
      parts.push(node.parentElement.dataset.flowPurpose);
  }
  return parts.join(" ").replace(/\s+/gu, " ").normalize("NFKC");
}

export function closeSearch() {
  field().value = "";
  field().setAttribute("aria-expanded", "false");
  results().hidden = true;
  results().replaceChildren();
}

export function search() {
  const input = field();
  const q = normalize(input.value.trim());
  if (!q) return closeSearch();
  index ??= buildIndex();
  const box = results();
  const terms = q.split(/\s+/u);
  const selected = [];
  for (const entry of index) {
    const matches = terms.filter(term => entry.bodyKey.includes(term) || entry.titleKey.includes(term));
    if (!matches.length || !terms.every(term => matches.includes(term) || entry.contextKey.includes(term))) continue;
    const term = matches.find(t => entry.bodyKey.includes(t)) ?? matches[0];
    const rank = entry.titleKey === q ? 3 : matches.every(t => entry.titleKey.includes(t)) ? 2 :
      entry.route.includes("?") ? 1 : 0;
    selected.push({ entry, rank, term });
  }
  selected.sort((a, b) => b.rank - a.rank);
  const summary = document.createElement("p");
  summary.role = "status";
  summary.textContent = selected.length ? selected.length + "件" +
    (selected.length > limit ? "のうち先頭" + limit + "件を表示。語句を追加して絞り込めます。" : "の検索結果")
    : "一致する仕様はありません。別の語句を試してください。";
  box.replaceChildren(summary);
  for (const { entry: hit, term } of selected.slice(0, limit)) {
    const link = document.createElement("a");
    link.href = "#" + hit.route;
    const label = document.createElement("strong");
    label.textContent = hit.title;
    const owner = document.createElement("small");
    owner.textContent = hit.context;
    const snippet = document.createElement("span");
    const at = hit.bodyKey.indexOf(term);
    const mark = document.createElement("mark");
    if (at < 0) snippet.textContent = hit.text.slice(0, 84);
    else {
      mark.textContent = hit.text.slice(at, at + term.length);
      snippet.append((at > 26 ? "…" : "") + hit.text.slice(Math.max(0, at - 26), at),
        mark, hit.text.slice(at + term.length, at + term.length + 58) + (hit.text.length > at + term.length + 58 ? "…" : ""));
    }
    link.append(label, owner, snippet);
    box.append(link);
  }
  box.hidden = false;
  input.setAttribute("aria-expanded", "true");
}

export function bindSearch(closePanels: () => void) {
  app.addEventListener("focusin", ev => {
    if (ev.target === field()) closePanels();
  });
  app.addEventListener("input", ev => {
    if (ev.target === field()) search();
  });
  document.addEventListener("click", ev => {
    const target = ev.target as Element;
    if (target.closest("[data-results] a") || !target.closest(".nav-search-wrap")) closeSearch();
  });
  document.addEventListener("keydown", ev => {
    const input = field();
    if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "k") {
      ev.preventDefault();
      closePanels();
      input.focus();
      input.select();
      return;
    }
    const box = results();
    if (box.hidden || !(ev.target as Element).closest(".nav-search-wrap")) return;
    const links = [...box.querySelectorAll("a")];
    const pos = links.indexOf(document.activeElement as HTMLAnchorElement);
    if (ev.key === "Escape") { closeSearch(); input.focus(); }
    else if (ev.key === "Enter" && ev.target === input && !ev.isComposing) links[0]?.click();
    else if (ev.key === "ArrowDown") links[Math.min(pos + 1, links.length - 1)]?.focus();
    else if (ev.key === "ArrowUp") (links[pos - 1] || input).focus();
    else return;
    ev.preventDefault();
  });
  app.addEventListener("focusout", ev => {
    const wrap = (ev.target as Element).closest(".nav-search-wrap");
    if (wrap && ev.relatedTarget && !wrap.contains(ev.relatedTarget as Node)) closeSearch();
  });
}
