import type { DiagramCard } from "./viewport";
import { pageContent, pages } from "./pages";

interface ReviewState {
  showUncovered: boolean;
  uncovered?: string;
  focusNext: boolean;
}

interface DiagramTools {
  transitionCount(keys: Set<string>): number;
  focusTransitions(keys: Set<string>, navigate: boolean, isPath: boolean): void;
  capture(): ReviewState;
  restore(state: ReviewState): void;
}

interface FlowFocus {
  selector: string;
  scope?: string;
  occurrence?: number;
}

interface ScrollPosition {
  left: number;
  top: number;
}

interface FlowState {
  primary: string;
  secondary: string;
  selected?: string;
  occurrence: number;
  tableScroll?: ScrollPosition;
  hiddenDiagramScroll?: ScrollPosition;
  focus?: FlowFocus;
}

interface FlowTools {
  openScenario(scenario: string): void;
  refreshSummaries(): void;
  capture(): FlowState;
  restore(state: FlowState): void;
}

const diagramTools = new WeakMap<HTMLElement, DiagramTools>();
const flowTools = new WeakMap<HTMLElement, FlowTools>();
const svgNamespace = "http://www.w3.org/2000/svg";
let mapId = 0;

function transitionKeys(element: SVGElement): string[] {
  if (element.dataset.flowKeys) return JSON.parse(element.dataset.flowKeys) as string[];
  return element.dataset.tid ? [element.dataset.tid] : [];
}

function diagramButton(label: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = label;
  return button;
}

function centerOn(view: HTMLElement, element: SVGGraphicsElement): void {
  let x: number;
  let y: number;
  const path = element instanceof SVGPathElement ? element : element.querySelector("path.fl");
  if (path instanceof SVGPathElement) {
    const matrix = path.getScreenCTM();
    if (!matrix) return;
    const point = path.getPointAtLength(path.getTotalLength() / 2).matrixTransform(matrix);
    x = point.x;
    y = point.y;
  } else {
    const rect = element.getBoundingClientRect();
    x = rect.left + rect.width / 2;
    y = rect.top + rect.height / 2;
  }
  const rect = view.getBoundingClientRect();
  view.scrollBy(x - rect.left - view.clientWidth / 2, y - rect.top - view.clientHeight / 2);
}

function frameTransitions(card: DiagramCard, view: HTMLElement, elements: SVGGraphicsElement[]): void {
  function bounds() {
    const rects = elements.map(element => element.getBoundingClientRect());
    return {
      left: Math.min(...rects.map(rect => rect.left)),
      top: Math.min(...rects.map(rect => rect.top)),
      right: Math.max(...rects.map(rect => rect.right)),
      bottom: Math.max(...rects.map(rect => rect.bottom)),
    };
  }

  let region = bounds();
  const state = card._getViewState?.();
  if (state) {
    const padding = 24;
    const ratio = Math.min(1,
      (view.clientWidth - padding) / Math.max(1, region.right - region.left),
      (view.clientHeight - padding) / Math.max(1, region.bottom - region.top));
    if (ratio < 1) {
      card._setViewState?.({ ...state, scale: Math.max(0.1, state.scale * ratio) });
      region = bounds();
    }
  }
  const viewport = view.getBoundingClientRect();
  view.scrollBy(
    (region.left + region.right) / 2 - viewport.left - view.clientWidth / 2,
    (region.top + region.bottom) / 2 - viewport.top - view.clientHeight / 2,
  );
}

function revealDiagram(card: HTMLElement): void {
  for (let panel = card.closest<HTMLElement>('[role="tabpanel"][hidden]'); panel; panel = panel.parentElement?.closest<HTMLElement>('[role="tabpanel"][hidden]') ?? null) {
    document.getElementById(panel.getAttribute("aria-labelledby") ?? "")?.click();
  }
}

function bindMiniMap(card: HTMLElement, view: HTMLElement, svg: SVGSVGElement): void {
  const box = svg.viewBox.baseVal;
  if (!box.width || !box.height) return;

  const footer = document.createElement("div");
  footer.className = "diagram-overview";
  footer.hidden = true;
  const label = document.createElement("span");
  label.textContent = "図の現在位置";
  const map = document.createElementNS(svgNamespace, "svg");
  map.classList.add("diagram-minimap");
  map.setAttribute("viewBox", [box.x, box.y, box.width, box.height].join(" "));
  map.setAttribute("tabindex", "0");
  map.setAttribute("role", "group");
  map.setAttribute("aria-label", "図の現在位置。矢印キーで移動");
  if (!svg.id) svg.id = "diagram-minimap-source-" + ++mapId;
  const preview = document.createElementNS(svgNamespace, "use");
  preview.setAttribute("href", "#" + svg.id);
  preview.setAttribute("x", String(box.x));
  preview.setAttribute("y", String(box.y));
  preview.setAttribute("width", String(box.width));
  preview.setAttribute("height", String(box.height));
  preview.setAttribute("aria-hidden", "true");
  const frame = document.createElementNS(svgNamespace, "rect");
  frame.classList.add("diagram-minimap-frame");
  frame.setAttribute("vector-effect", "non-scaling-stroke");
  frame.setAttribute("aria-hidden", "true");
  map.append(preview, frame);
  footer.append(label, map);
  card.append(footer);

  function update(): void {
    if (!view.clientWidth) return;
    footer.hidden = view.scrollWidth <= view.clientWidth + 4 && view.scrollHeight <= view.clientHeight + 4;
    if (footer.hidden) return;
    const rect = svg.getBoundingClientRect();
    const viewport = view.getBoundingClientRect();
    const xScale = box.width / rect.width;
    const yScale = box.height / rect.height;
    const x = Math.max(0, (viewport.left - rect.left) * xScale);
    const y = Math.max(0, (viewport.top - rect.top) * yScale);
    frame.setAttribute("x", String(box.x + x));
    frame.setAttribute("y", String(box.y + y));
    frame.setAttribute("width", String(Math.max(0, Math.min(box.width - x, view.clientWidth * xScale))));
    frame.setAttribute("height", String(Math.max(0, Math.min(box.height - y, view.clientHeight * yScale))));
  }

  view.addEventListener("scroll", update, { passive: true });
  const observer = new ResizeObserver(update);
  observer.observe(view);
  observer.observe(svg);

  map.addEventListener("click", event => {
    const matrix = map.getScreenCTM();
    if (!matrix) return;
    const point = new DOMPoint(event.clientX, event.clientY).matrixTransform(matrix.inverse());
    const rect = svg.getBoundingClientRect();
    const viewport = view.getBoundingClientRect();
    view.scrollBy(
      rect.left + (point.x - box.x) * rect.width / box.width - viewport.left - view.clientWidth / 2,
      rect.top + (point.y - box.y) * rect.height / box.height - viewport.top - view.clientHeight / 2,
    );
  });
  map.addEventListener("keydown", event => {
    const movement: Record<string, [number, number]> = {
      ArrowUp: [0, -64], ArrowDown: [0, 64], ArrowLeft: [-64, 0], ArrowRight: [64, 0],
    };
    const direction = movement[event.key];
    if (!direction || event.altKey || event.ctrlKey || event.metaKey) return;
    event.preventDefault();
    view.scrollBy(...direction);
  });
}

function bindCard(card: DiagramCard): DiagramTools {
  const view = card.querySelector<HTMLElement>("[data-viewport]")!;
  const svg = view.querySelector<SVGSVGElement>(".diagram-svg")!;
  const viewportStatus = document.createElement("span");
  viewportStatus.className = "diagram-position";
  viewportStatus.setAttribute("role", "status");
  const controls = card.querySelector<HTMLElement>(".diagram-controls")!;
  controls.setAttribute("role", "group");
  controls.setAttribute("aria-label", "図の操作");
  controls.append(viewportStatus);
  bindMiniMap(card, view, svg);

  const uncovered = Array.from(new Map(Array.from(
    svg.querySelectorAll<SVGGraphicsElement>('path[data-coverage="uncovered"][data-tid], text[data-coverage="uncovered"][data-tid]'),
    element => [element.dataset.tid, element],
  )).values());
  const uncoverToggle = controls.querySelector('[data-action="uncovered"]');
  const next = uncovered.length > 0 ? diagramButton("次の未確認") : null;
  let index = -1;
  function selectUncovered(target: number, scroll: boolean): void {
    uncovered[index]?.classList.remove("diagram-current-target");
    index = target;
    const current = uncovered[index];
    current.classList.add("diagram-current-target");
    if (scroll) centerOn(view, current);
    delete viewportStatus.dataset.linkStatus;
    viewportStatus.textContent = `未確認 ${index + 1} / ${uncovered.length}`;
  }
  if (next) {
    next.setAttribute("data-next-uncovered", "");
    uncoverToggle?.after(next);
    next.addEventListener("click", () => selectUncovered((index + 1) % uncovered.length, true));
  }

  const transitions = Array.from(svg.querySelectorAll<SVGGraphicsElement>("[data-flow-keys], [data-tid]"))
    .map(element => ({ element, keys: transitionKeys(element) }));
  const keysInDiagram = new Set(transitions.flatMap(transition => transition.keys));
  return {
    transitionCount(keys) {
      return [...keys].filter(key => keysInDiagram.has(key)).length;
    },
    focusTransitions(keys, navigate, isPath) {
      const graphics = new Set<SVGGraphicsElement>();
      for (const { element, keys: edgeKeys } of transitions) {
        const hit = edgeKeys.some(key => keys.has(key));
        element.classList.toggle("diagram-linked-transition", hit);
        if (!hit) continue;
        // BPMN can represent one transition with its own arrow and a shared gateway bridge.
        const geometry = element.hasAttribute("data-tid") ? element : element.querySelector<SVGPathElement>("path.fl");
        if (geometry) graphics.add(geometry);
      }
      if (!graphics.size) {
        if (viewportStatus.dataset.linkStatus !== undefined) {
          viewportStatus.textContent = "";
          delete viewportStatus.dataset.linkStatus;
        }
        return;
      }
      viewportStatus.dataset.linkStatus = "";
      viewportStatus.textContent = isPath ? "リンクの経路" : "リンクの遷移";
      if (!navigate) return;
      revealDiagram(card);
      if (card.hidden) card.closest("[data-business-flow]")?.querySelector<HTMLButtonElement>("[data-flow-simple]")?.click();
      view.focus({ preventScroll: true });
      requestAnimationFrame(() => {
        if (!card.getClientRects().length) return;
        if (document.activeElement === view) card.scrollIntoView({ block: "nearest" });
        frameTransitions(card, view, [...graphics]);
      });
    },
    capture() {
      return {
        showUncovered: uncoverToggle?.getAttribute("aria-pressed") === "true",
        uncovered: uncovered[index]?.dataset.tid,
        focusNext: next !== null && document.activeElement === next,
      };
    },
    restore(state) {
      if (uncoverToggle) {
        card.classList.toggle("show-uncovered", state.showUncovered);
        uncoverToggle.setAttribute("aria-pressed", String(state.showUncovered));
      }
      const target = uncovered.findIndex(element => element.dataset.tid === state.uncovered);
      if (target !== -1) selectUncovered(target, false);
      if (state.focusNext && card.getClientRects().length) next?.focus({ preventScroll: true });
    },
  };
}

// 初回のタブ表示まで、シナリオ名と目的は経路選択の option から参照する。
function bindFlowLists(workspace: HTMLElement, options: HTMLOptionElement[], base: string, tests: string) {
  const link = (href: string, label: string) => {
    const a = document.createElement("a");
    a.href = href;
    a.textContent = label;
    return a;
  };
  workspace.querySelector('[data-tab-target="1"]')!.addEventListener("click", () => {
    const panel = workspace.querySelector('[data-tab-panel="1"]')!;
    for (const option of options) {
      const section = document.createElement("section");
      section.className = "flow-index-item";
      const heading = document.createElement("h2");
      heading.textContent = option.textContent;
      section.append(heading);
      if (option.dataset.flowPurpose) {
        const purpose = document.createElement("p");
        purpose.textContent = option.dataset.flowPurpose;
        section.append(purpose);
      }
      section.append(link("#" + base + "?scenario=" + encodeURIComponent(option.value), "図で経路を見る"), " ",
        link("#" + base + "/scenarios/" + option.value, "詳細仕様を開く"));
      panel.append(section);
    }
  }, { once: true });
  workspace.querySelector('[data-tab-target="4"]')!.addEventListener("click", () => {
    const list = workspace.querySelector("[data-flow-tests]")!;
    for (const option of options) {
      const li = document.createElement("li");
      li.append(link(tests + "?case=" + encodeURIComponent(option.value), option.textContent!));
      list.append(li);
    }
  }, { once: true });
}

function bindBusinessFlow(workspace: HTMLElement): FlowTools {
  const card = workspace.querySelector<HTMLElement>("[data-diagram]")!;
  const view = card.querySelector<HTMLElement>("[data-viewport]")!;
  const svg = view.querySelector<SVGSVGElement>(".diagram-svg")!;
  const primary = workspace.querySelector<HTMLSelectElement>("[data-flow-scenario]");
  const secondary = workspace.querySelector<HTMLSelectElement>("[data-flow-compare]");
  const details = Array.from(workspace.querySelectorAll<HTMLElement>("[data-flow-detail]"));
  const svgElements = new Map(Array.from(svg.querySelectorAll<SVGGElement>("[data-bpmn-id]"),
    element => [element.dataset.bpmnId, element]));
  const elements = new Map<string, SVGGElement>();
  const empty = workspace.querySelector<HTMLElement>("[data-flow-empty]");
  const tasks = new Set(details.filter(item => item.dataset.flowKind === "task").map(item => item.dataset.flowDetail));
  const allRows = workspace.querySelector<HTMLTableSectionElement>("[data-flow-table]");
  const byTransition = new Map<string, HTMLTableRowElement>();
  const byEnd = new Map<string, HTMLTableRowElement>();
  for (const row of allRows?.rows ?? []) {
    if (row.dataset.flowTransition) byTransition.set(row.dataset.flowTransition, row);
    else byEnd.set(row.dataset.flowRow!, row);
  }
  let steps = Array.from(workspace.querySelectorAll<HTMLButtonElement>("[data-flow-step]"));
  const moves = Array.from(workspace.querySelectorAll<HTMLButtonElement>("[data-flow-move]"));
  const summary = workspace.querySelector<HTMLElement>("[data-flow-scenarios]")!;
  const base = workspace.closest<HTMLElement>(".view")!.dataset.route!;
  const options = Array.from(primary?.options ?? []).slice(1);
  const scenarios = new Map(options.map(option => [option.value, {
    transitions: option.dataset.flowTransitions!.split(" "),
    ends: option.dataset.flowEnds!.split(" "),
    name: option.text,
  }]));
  if (options.length) bindFlowLists(workspace, options, base, summary.dataset.testRoute!);
  const summaries = new Map<string, { source: HTMLElement; section: HTMLElement }>();
  const edges = Array.from(svg.querySelectorAll<SVGElement>("[data-flow-keys]"))
    .map(element => ({ element, keys: transitionKeys(element) }));
  const tableView = workspace.querySelector<HTMLElement>(".flow-steps .tbl");
  let selected: string | undefined;
  let position = -1;

  function refreshSummaries() {
    const first = primary?.value;
    const second = secondary?.value;
    summary.hidden = !first;
    for (const [id, entry] of summaries) entry.section.hidden = id !== first && id !== second;
    for (const id of [first, second]) {
      if (!id) continue;
      const href = base + "/scenarios/" + id;
      const source = pages.get(href)!;
      let entry = summaries.get(id);
      if (entry?.source !== source) {
        const section = document.createElement("section");
        section.className = "flow-scenario";
        section.dataset.flowPath = id;
        section.dataset.editRoute = href;
        const title = document.createElement("h2");
        const link = document.createElement("a");
        link.href = "#" + href;
        link.textContent = scenarios.get(id)!.name;
        title.append(link);
        section.append(title);
        for (const facts of pageContent(source).querySelectorAll("dl.facts")) {
          const copy = facts.cloneNode(true) as HTMLElement;
          copy.className = "flow-facts";
          // 別ページに残した入力欄ごと複製しない。
          for (const edit of copy.querySelectorAll<HTMLElement>(".inline-editor"))
            edit.replaceWith(edit.dataset.savedValue!);
          section.append(copy);
        }
        entry?.section.remove();
        summary.append(section);
        entry = { source, section };
        summaries.set(id, entry);
      }
      entry.section.dataset.pathGroup = id === first ? "primary" : "secondary";
    }
  }

  // 表の行は遷移ごとに一度だけ配布する。経路内の繰り返しと実行順はここで復元する。
  function showRows(first: string, second: string) {
    if (!allRows) return;
    for (const current of workspace.querySelectorAll("tbody[data-path-group]")) current.remove();
    allRows.hidden = !!first;
    for (const id of [first, second]) {
      const scenario = scenarios.get(id);
      if (!scenario) continue;
      const table = document.createElement("tbody");
      table.dataset.flowTable = id;
      table.dataset.pathGroup = id === first ? "primary" : "secondary";
      const header = table.insertRow();
      header.className = "flow-table-title";
      const cell = document.createElement("th");
      cell.colSpan = 4;
      cell.scope = "rowgroup";
      cell.textContent = scenario.name;
      header.append(cell);
      for (const key of scenario.transitions) table.append(byTransition.get(key)!.cloneNode(true));
      for (const key of scenario.ends) table.append(byEnd.get(key)!.cloneNode(true));
      allRows.parentElement!.append(table);
    }
    steps = Array.from(workspace.querySelectorAll<HTMLButtonElement>("[data-flow-step]"));
  }

  function showRelated(detail: HTMLElement, node: string) {
    const related = detail.querySelector<HTMLElement>("[data-flow-related]")!;
    const list = related.querySelector("ul")!;
    if (list.childElementCount) return;
    for (const [id, scenario] of scenarios) {
      const includes = scenario.transitions.some(key => {
        const row = byTransition.get(key)!;
        return row.dataset.flowRow === node || row.dataset.flowTo === node;
      });
      if (!includes) continue;
      const item = document.createElement("li");
      const link = document.createElement("a");
      link.href = "#" + base + "?scenario=" + encodeURIComponent(id);
      link.textContent = scenario.name;
      const test = document.createElement("a");
      test.href = summary.dataset.testRoute + "?case=" + encodeURIComponent(id);
      test.textContent = "テスト";
      test.setAttribute("aria-label", scenario.name + "のテスト");
      item.append(link, " · ", test);
      list.append(item);
    }
    related.hidden = !list.childElementCount;
  }

  function orderedSteps(): HTMLButtonElement[] {
    const table = workspace.querySelector<HTMLTableSectionElement>("tbody[data-flow-table]:not([hidden])");
    const ordered = table ? Array.from(table.querySelectorAll<HTMLButtonElement>("[data-flow-step]")) : [];
    return ordered.filter(button => tasks.has(button.dataset.flowStep))
      .filter((button, index, list) => index === 0 || list[index - 1].dataset.flowStep !== button.dataset.flowStep);
  }

  function updateSelection(): void {
    if (empty) empty.hidden = selected !== undefined;
    for (const detail of details) {
      detail.hidden = detail.dataset.flowDetail !== selected;
      if (!detail.hidden && selected) showRelated(detail, selected);
    }
    for (const [id, element] of elements) element.setAttribute("aria-pressed", String(id === selected));
    for (const step of steps) step.setAttribute("aria-pressed", String(step.dataset.flowStep === selected));
    const last = orderedSteps().length - 1;
    for (const move of moves)
      move.disabled = move.dataset.flowMove === "-1" ? position <= 0 : position >= last;
  }

  function select(id: string, source: "diagram" | "keyboard" | "steps", button?: HTMLButtonElement): void {
    selected = id;
    const ordered = orderedSteps();
    position = button ? ordered.indexOf(button) : -1;
    if (position === -1) position = ordered.findIndex(step => step.dataset.flowStep === id);
    updateSelection();
    if (source !== "diagram") {
      const element = elements.get(id);
      if (element && !card.hidden) centerOn(view, element);
    }
    const row = (button ?? steps.find(step => step.dataset.flowStep === id && !step.closest("tbody")?.hidden))?.closest("tr");
    if (row && tableView) {
      const rect = row.getBoundingClientRect();
      const bounds = tableView.getBoundingClientRect();
      if (rect.top < bounds.top) tableView.scrollBy(0, rect.top - bounds.top);
      if (rect.bottom > bounds.bottom) tableView.scrollBy(0, rect.bottom - bounds.bottom);
    }
  }

  if (details.length) svg.setAttribute("role", "group");
  if (edges.length) {
    const id = svg.id + "-comparison-arrow";
    const marker = document.createElementNS(svgNamespace, "marker");
    marker.setAttribute("id", id);
    marker.setAttribute("viewBox", "0 0 10 10");
    marker.setAttribute("markerWidth", "3");
    marker.setAttribute("markerHeight", "3");
    marker.setAttribute("refX", "9");
    marker.setAttribute("refY", "5");
    marker.setAttribute("orient", "auto");
    const arrow = document.createElementNS(svgNamespace, "path");
    arrow.setAttribute("d", "M 0 0 L 10 5 L 0 10 Z");
    arrow.setAttribute("fill", "context-stroke");
    marker.append(arrow);
    const defs = document.createElementNS(svgNamespace, "defs");
    defs.append(marker);
    svg.prepend(defs);
    svg.style.setProperty("--flow-arrow", `url(#${id})`);
  }
  for (const detail of details) {
    const id = detail.dataset.flowDetail!;
    const element = svgElements.get(detail.dataset.flowDiagramId);
    if (!element) continue;
    elements.set(id, element);
    element.setAttribute("data-flow-node", id);
    element.setAttribute("role", "button");
    element.setAttribute("aria-label", detail.dataset.flowLabel!);
    element.setAttribute("tabindex", "0");
    const link = element.querySelector("[data-nav]");
    link?.removeAttribute("data-nav");
    link?.removeAttribute("role");
    link?.removeAttribute("tabindex");
    link?.querySelector(":scope > title")?.remove();
    const indicator = link?.querySelector(".link-ind");
    if (indicator) indicator.textContent = "詳細";
    element.addEventListener("click", () => select(id, "diagram"));
    element.addEventListener("keydown", event => {
      if (event.key !== "Enter" && event.key !== " ") return;
      event.preventDefault();
      select(id, "keyboard");
    });
  }
  tableView?.addEventListener("click", event => {
    const step = (event.target as Element).closest<HTMLButtonElement>("[data-flow-step]");
    if (step) select(step.dataset.flowStep!, "steps", step);
  });
  for (const move of moves) {
    move.addEventListener("click", () => {
      const next = orderedSteps()[position + Number(move.dataset.flowMove)];
      if (next) select(next.dataset.flowStep!, "steps", next);
    });
  }

  const simple = tableView ? diagramButton("簡易表示") : null;
  let hiddenDiagramScroll: ScrollPosition | undefined;
  function setSimpleMode(hide: boolean, scroll?: ScrollPosition): void {
    if (!simple || hide === card.hidden) return;
    if (hide) hiddenDiagramScroll = scroll ?? { left: view.scrollLeft, top: view.scrollTop };
    card.hidden = hide;
    simple.setAttribute("aria-pressed", String(hide));
    if (!hide && hiddenDiagramScroll) view.scrollTo(hiddenDiagramScroll.left, hiddenDiagramScroll.top);
  }
  if (simple) {
    simple.dataset.flowSimple = "";
    simple.setAttribute("aria-pressed", "false");
    const legend = workspace.querySelector("[data-flow-legend]");
    if (legend) legend.before(simple);
    else card.before(simple);
    simple.addEventListener("click", () => setSimpleMode(!card.hidden));
  }

  function populateComparison() {
    if (secondary && secondary.options.length === 1)
      secondary.append(...options.map(option => new Option(option.text, option.value)));
  }

  function updatePaths(): void {
    const first = primary?.value ?? "";
    if (secondary) {
      secondary.disabled = first.length === 0;
      if (first) populateComparison();
      for (const option of secondary.options)
        option.disabled = option.value.length > 0 && option.value === first;
      if (!first || secondary.value === first) secondary.value = "";
    }
    const second = secondary?.value ?? "";
    const pathSets = [first, second].map(id => new Set(scenarios.get(id)?.transitions));
    for (const { element, keys } of edges) {
      const inFirst = keys.some(key => pathSets[0].has(key));
      const inSecond = keys.some(key => pathSets[1].has(key));
      if (!first) delete element.dataset.pathGroup;
      else element.dataset.pathGroup = inFirst && inSecond ? "shared" : inFirst ? "primary" : inSecond ? "secondary" : "outside";
    }
    refreshSummaries();
    showRows(first, second);
    const legend = workspace.querySelector<HTMLElement>("[data-flow-legend]");
    if (legend) {
      legend.hidden = !first;
      legend.querySelector<HTMLElement>('[data-path-group="primary"]')!.textContent = second ? "シナリオのみ" : "シナリオの経路";
      for (const item of legend.querySelectorAll<HTMLElement>('[data-path-group="shared"], [data-path-group="secondary"]'))
        item.hidden = !second;
    }
    position = orderedSteps().findIndex(step => step.dataset.flowStep === selected);
    updateSelection();
  }

  primary?.addEventListener("change", updatePaths);
  secondary?.addEventListener("change", updatePaths);
  updatePaths();
  function captureFocus(): FlowFocus | undefined {
    const focus = document.activeElement;
    if (!focus || !workspace.contains(focus)) return;
    if (focus.matches("[data-flow-step]")) {
      const scope = `tbody[data-flow-table="${CSS.escape(focus.closest("tbody")!.dataset.flowTable!)}"]`;
      const selector = `[data-flow-step="${CSS.escape(focus.getAttribute("data-flow-step")!)}"]`;
      const occurrence = [...workspace.querySelectorAll(`${scope} ${selector}`)].indexOf(focus);
      return { scope, selector, occurrence };
    }
    for (const key of ["data-flow-node", "data-flow-move", "data-flow-scenario", "data-flow-compare", "data-flow-simple"]) {
      const value = focus.getAttribute(key);
      if (value !== null) return { selector: `[${key}="${CSS.escape(value)}"]` };
    }
  }

  return {
    refreshSummaries,
    openScenario(scenario) {
      if (!primary || !scenarios.has(scenario)) return;
      workspace.querySelector<HTMLButtonElement>('[data-tab-target="0"]')?.click();
      primary.value = scenario;
      if (secondary) secondary.value = "";
      updatePaths();
      primary.scrollIntoView({ block: "nearest" });
      primary.focus({ preventScroll: true });
    },
    capture() {
      const occurrence = position < 0 ? 0 :
        orderedSteps().slice(0, position).filter(step => step.dataset.flowStep === selected).length;
      return {
        primary: primary?.value ?? "",
        secondary: secondary?.value ?? "",
        selected,
        occurrence,
        tableScroll: tableView ? { left: tableView.scrollLeft, top: tableView.scrollTop } : undefined,
        hiddenDiagramScroll: card.hidden ? hiddenDiagramScroll : undefined,
        focus: captureFocus(),
      };
    },
    restore(state) {
      if (primary) {
        primary.value = scenarios.has(state.primary) ? state.primary :
          scenarios.has(state.secondary) ? state.secondary : "";
      }
      if (secondary && scenarios.has(state.secondary)) {
        populateComparison();
        secondary.value = state.secondary;
      }
      selected = state.selected !== undefined && elements.has(state.selected) ? state.selected : undefined;
      updatePaths();
      const positions = orderedSteps().flatMap((step, index) => step.dataset.flowStep === selected ? [index] : []);
      position = positions[state.occurrence] ?? positions[0] ?? -1;
      updateSelection();
      if (state.hiddenDiagramScroll) setSimpleMode(true, state.hiddenDiagramScroll);
      if (state.tableScroll) tableView?.scrollTo(state.tableScroll.left, state.tableScroll.top);
      if (state.focus) {
        const { scope, selector, occurrence = 0 } = state.focus;
        const host = scope ? workspace.querySelector(scope) : workspace;
        const target = host?.querySelectorAll<HTMLElement | SVGElement>(selector)[occurrence];
        if (target?.getClientRects().length) target.focus({ preventScroll: true });
      }
    },
  };
}

function diagramCards(root: HTMLElement): Map<string, HTMLElement> {
  return new Map(Array.from(root.querySelectorAll<HTMLElement>("[data-diagram]"), (card, index) => {
    const key = card.dataset.layoutView ?? card.querySelector<SVGElement>("[data-bpmn]")?.dataset.bpmn ?? String(index);
    return [key, card];
  }));
}

export function captureDiagramToolsState(root: HTMLElement): (next: HTMLElement) => void {
  const currentHash = location.hash;
  const workspace = root.querySelector<HTMLElement>("[data-business-flow]");
  const flow = workspace ? flowTools.get(workspace)?.capture() : undefined;
  const reviews = new Map(Array.from(diagramCards(root), ([key, card]) => [key, diagramTools.get(card)?.capture()]));
  return next => {
    if (next.dataset.route !== root.dataset.route || location.hash !== currentHash) return;
    const nextWorkspace = next.querySelector<HTMLElement>("[data-business-flow]");
    if (nextWorkspace && flow) flowTools.get(nextWorkspace)?.restore(flow);
    for (const [key, card] of diagramCards(next)) {
      const review = reviews.get(key);
      if (review) diagramTools.get(card)?.restore(review);
    }
  };
}

export function bindDiagramTools(root: HTMLElement, preserve = false): void {
  const params = new URLSearchParams(location.hash.split("?")[1]);
  const cards = Array.from(root.querySelectorAll<HTMLElement>("[data-diagram]"), card => {
    let tools = diagramTools.get(card);
    if (!tools) {
      tools = bindCard(card);
      diagramTools.set(card, tools);
    }
    return tools;
  });

  const workspace = root.querySelector<HTMLElement>("[data-business-flow]");
  if (workspace) {
    let flow = flowTools.get(workspace);
    if (!flow) {
      flow = bindBusinessFlow(workspace);
      flowTools.set(workspace, flow);
    } else flow.refreshSummaries();
    const scenario = params.get("scenario");
    if (scenario && !preserve) flow.openScenario(scenario);
  }

  const path = params.get("path");
  const routeKeys = new Set([
    ...(path?.split(",") ?? []),
    params.get("transition") ?? "",
  ].map(key => key.trim()).filter(Boolean));
  let target: DiagramTools | undefined;
  let count = 0;
  for (const card of cards) {
    const matched = card.transitionCount(routeKeys);
    if (matched > count) {
      target = card;
      count = matched;
    }
  }
  const empty = new Set<string>();
  for (const card of cards) card.focusTransitions(card === target ? routeKeys : empty, card === target && !preserve, path !== null);
}
