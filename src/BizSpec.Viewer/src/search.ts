import { app, fragments, pageContent, pages } from "./pages";

type Entry = { route: string; title: string; context: string; text: string; titleKey: string; bodyKey: string; contextKey: string };
let index: Entry[] | undefined;
const limit = 24;
const field = () => app.querySelector<HTMLInputElement>("[data-nav-search]")!;
const results = () => app.querySelector<HTMLElement>("[data-results]")!;
const normalize = (s: string) => s.normalize("NFKC").toLowerCase();

export function invalidateSearch() { index = undefined; }

// 親の名前だけ変わっても手順のテンプレートは作り直されるため、検索に使う文字列で比較する。
type StepText = { id: string; text: string };
const stepText = new WeakMap<HTMLTemplateElement, StepText>();

function sharedSteps(id: string) {
  const source = fragments.get(id)!;
  const saved = stepText.get(source);
  if (saved) return saved;
  const value = { id, text: readableText(source.content, []) };
  stepText.set(source, value);
  return value;
}

type IndexedText = { text: string; key: string; steps: StepText[] };
const indexedText = new WeakMap<Node, IndexedText>();

function bodyText(root: Node) {
  const saved = indexedText.get(root);
  if (saved && saved.steps.every(step => sharedSteps(step.id).text === step.text)) return saved;
  const steps: StepText[] = [];
  const text = readableText(root, steps);
  const result = { text, key: text.toLowerCase(), steps };
  indexedText.set(root, result);
  return result;
}

function buildIndex() {
  const titles = new Map<string, IndexedText>();
  const bodies = new Map<string, HTMLElement | DocumentFragment>();
  for (const [route, page] of pages) {
    const body = pageContent(page);
    bodies.set(route, body);
    titles.set(route, bodyText(body.querySelector("h1")!));
  }
  const entries: Entry[] = [];
  function add(route: string, title: string, context: string, root: Node, titleKey = normalize(title), contextKey = normalize(context)) {
    const { text, key } = bodyText(root);
    entries.push({ route, title, context, text, titleKey, bodyKey: key, contextKey });
  }
  for (const [route, page] of pages) {
    const body = bodies.get(route)!;
    const { text: title, key: titleKey } = titles.get(route)!;
    // テストケースは個別に索引を作り、結果から該当する一件へ直接移動する。
    const cases = body.querySelectorAll<HTMLElement>("[data-case]");
    const content = cases.length ? body.querySelector("header")! : body;
    const parent = titles.get(page.dataset.parentRoute || route.slice(0, route.lastIndexOf("/")));
    add(route, title, parent?.text ?? "", content, titleKey, parent?.key ?? "");
    for (const card of cases) {
      const name = card.querySelector(".tc-title")!.textContent!;
      add(route + "?case=" + encodeURIComponent(card.dataset.case!), name, "テスト / " + title, card, normalize(name), "テスト / " + titleKey);
    }
    for (const row of body.querySelectorAll<HTMLTableRowElement>("tr[data-anchor]")) {
      const anchor = row.dataset.anchor!;
      let label: string, name: string;
      if (anchor.startsWith("attribute-")) {
        label = "属性"; name = anchor.slice("attribute-".length);
      } else if (anchor.startsWith("item-")) {
        label = "画面項目";
        name = bodyText(row.cells[1].querySelector(".editable") ?? row.cells[1]).text;
      } else if (anchor.startsWith("rule-")) {
        label = "判断規則";
        name = Array.from(row.cells).slice(1, -2).map(c => c.textContent).join(" · ");
      } else continue;
      add(route + "?anchor=" + encodeURIComponent(anchor), name, label + " / " + title, row);
    }
  }
  return entries;
}

function readableText(root: Node, steps: StepText[]) {
  const parts: string[] = [];
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, node => {
    if (node.nodeType === Node.TEXT_NODE) return NodeFilter.FILTER_ACCEPT;
    const element = node as Element;
    switch (element.localName) {
      case "style": case "script": case "svg": case "button": return NodeFilter.FILTER_REJECT;
    }
    if (!element.hasAttributes()) return NodeFilter.FILTER_SKIP;
    // 展開済みの複製は古い場合がある。未表示のページと同じ共有元を検索する。
    const ref = element.getAttribute("data-steps-ref");
    if (ref) {
      const value = sharedSteps(ref);
      steps.push(value);
      parts.push(value.text);
      return NodeFilter.FILTER_REJECT;
    }
    const savedValue = element.getAttribute("data-saved-value");
    if (savedValue !== null) {
      parts.push(savedValue);
      return NodeFilter.FILTER_REJECT;
    }
    if (element.matches("[aria-hidden=true],[data-parent-name],[data-flow-scenarios],[data-flow-related],.flow-index-item,[data-flow-tests],[data-flow-compare]"))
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
  // 同順位では掲載順を保つ。表示上限を超えた分は件数だけ数える。
  const ranked: { entry: Entry; term: string }[][] = [[], [], [], []];
  let count = 0;
  entries: for (const entry of index) {
    let firstTitle = "", firstBody = "";
    let titleMatch = true;
    for (const term of terms) {
      const title = entry.titleKey.includes(term);
      if (title) firstTitle ||= term;
      if (entry.bodyKey.includes(term)) {
        firstBody ||= term;
        if (!title) titleMatch = false;
      } else if (!title && !entry.contextKey.includes(term)) continue entries;
    }
    const term = firstBody || firstTitle;
    if (!term) continue;
    count++;
    const group = ranked[entry.titleKey === q ? 0 : titleMatch ? 1 : entry.route.includes("?") ? 2 : 3];
    if (group.length < limit) group.push({ entry, term });
  }
  const summary = document.createElement("p");
  summary.role = "status";
  summary.textContent = count ? count + "件" +
    (count > limit ? "のうち先頭" + limit + "件を表示。語句を追加して絞り込めます。" : "の検索結果")
    : "一致する仕様はありません。別の語句を試してください。";
  box.replaceChildren(summary);
  for (const { entry: hit, term } of ranked.flat().slice(0, limit)) {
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
