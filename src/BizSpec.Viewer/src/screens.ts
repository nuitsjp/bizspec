import { params, reveal } from "./pages";

const bound = new WeakSet<HTMLElement>();

export function bindScreenItems(page: HTMLElement): void {
  if (!page.querySelector("[data-screen-item-detail]")) return;

  function select(anchor: string | null) {
    const details = Array.from(page.querySelectorAll<HTMLElement>("[data-screen-item-detail]"));
    const detail = details.find(item => item.dataset.screenItemDetail === anchor);
    for (const item of details)
      item.hidden = item !== detail;
    page.querySelector<HTMLElement>("[data-screen-item-placeholder]")!.hidden = !!detail;
    for (const link of page.querySelectorAll<HTMLElement>("[data-screen-item]")) {
      const selected = link.dataset.screenItem === anchor && !!detail;
      link.classList.toggle("is-selected", selected);
      if (selected) link.setAttribute("aria-current", "true");
      else link.removeAttribute("aria-current");
      link.closest("tr")?.classList.toggle("is-screen-item-selected", selected);
    }
    return detail;
  }

  select(params().get("anchor"));
  if (bound.has(page)) return;
  bound.add(page);
  const items = page.querySelector(".screen-item-row-link")?.closest("table");
  if (items) {
    items.classList.add("screen-items");
    const headers = items.tHead!.rows[0].cells;
    for (const row of items.tBodies[0].rows) {
      for (const cell of row.cells) {
        cell.dataset.label = headers[cell.cellIndex].textContent!;
        if (cell.textContent === "—" && !cell.querySelector(".editable")) cell.classList.add("item-empty");
      }
    }
  }
  page.addEventListener("click", event => {
    if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const link = (event.target as Element).closest<HTMLAnchorElement>("a[data-screen-item]");
    if (!link) return;
    const anchor = link.dataset.screenItem!;
    const detail = select(anchor);
    if (!detail) return;

    event.preventDefault();
    history.pushState(null, "", link.href);

    const key = CSS.escape(anchor);
    if (link.classList.contains("screen-item-marker")) {
      const row = page.querySelector<HTMLElement>('tr[data-anchor="' + key + '"]');
      if (row) reveal(row);
    } else {
      const marker = page.querySelector<HTMLElement>('.screen-item-marker[data-screen-item="' + key + '"]');
      reveal(marker ?? detail);
    }
  });
}
