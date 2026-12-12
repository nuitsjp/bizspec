import "./spec-dev.css";
import { app, pageContent, reveal } from "./pages";
import { applyRoute, start } from "./navigation";
import { bindLayoutEditing } from "./layout";
import { clientId, connect, editing, fileVersion, flushPendingReload, getSnapshot, parseMarkup, refreshSnapshot, showStatus, showToast } from "./sync";

let isEditMode = false;

function resume() {
  const editor = editing()!;
  const page = editor.closest<HTMLElement>(".view")!;
  if (!page.classList.contains("is-active")) {
    history.pushState(null, "", "#" + page.dataset.route);
    applyRoute();
  }
  const scenario = editor.closest<HTMLElement>("[data-flow-path]");
  if (scenario?.hidden) {
    const primary = page.querySelector<HTMLSelectElement>("[data-flow-scenario]")!;
    primary.value = scenario.dataset.flowPath!;
    primary.dispatchEvent(new Event("change", {bubbles:true}));
  }
  const detail = editor.closest<HTMLElement>("[data-flow-detail]");
  if (detail?.hidden)
    page.querySelector<SVGGElement>('[data-flow-node="' + CSS.escape(detail.dataset.flowDetail!) + '"]')
      ?.dispatchEvent(new MouseEvent("click", {bubbles:true}));
  const control = editor.querySelector<HTMLElement>("input,textarea,[data-layout-save]")!;
  reveal(control);
  control.removeAttribute("tabindex");
  showToast("編集中の内容を保持しています");
}

function syncEditModeUI() {
  document.body.classList.toggle("is-edit-mode", isEditMode);
  for (const el of app.querySelectorAll<HTMLElement>(".editable")) {
    if (isEditMode && !el.querySelector(".inline-editor")) {
      el.tabIndex = 0;
      el.role = "button";
      if (el.dataset.empty) el.setAttribute("aria-label", "未入力の文言を編集");
    } else {
      el.removeAttribute("tabindex");
      el.removeAttribute("role");
      el.removeAttribute("aria-label");
    }
  }
  const button = app.querySelector<HTMLButtonElement>("[data-edit-toggle]")!;
  button.textContent = isEditMode ? "編集を終了" : "文言を編集";
  button.classList.toggle("is-on", isEditMode);
  button.setAttribute("aria-pressed", String(isEditMode));
}

function openInlineEditor(span: HTMLElement){
  if (editing()){
    showToast('編集中の内容を保存または取り消してから、次の項目を編集してください');
    return;
  }
  let isEmpty = span.getAttribute('data-empty') === '1';
  let original = isEmpty ? '' : span.textContent!;
  let file = span.dataset.editFile!;
  let editPath = JSON.parse(span.dataset.editPath!);
  let expectedVersion = fileVersion(file);
  let isLong = original.length > 48 || original.includes('\n');
  let wrap = document.createElement('span');
  wrap.className = 'inline-editor';
  wrap.dataset.savedValue = original;
  span.removeAttribute("role");
  span.removeAttribute("tabindex");
  wrap.setAttribute('aria-busy', 'false');
  const input = isLong ? document.createElement('textarea') : document.createElement('input');
  if (input instanceof HTMLInputElement) input.type = 'text';
  else input.rows = Math.max(3, Math.min(8, original.split('\n').length + 1));
  input.value = original;
  input.setAttribute('aria-label', '文言を編集');
  let save = document.createElement('button');
  save.type = 'button'; save.className = 'save-btn'; save.textContent = '保存';
  let cancel = document.createElement('button');
  cancel.type = 'button'; cancel.textContent = '取消';
  wrap.append(input, save, cancel);
  wrap.addEventListener('click', function(ev){ ev.stopPropagation(); });
  span.textContent = '';
  span.classList.remove('is-empty');
  span.appendChild(wrap);
  input.focus();
  showStatus();
  function restore(val: string, skipFlush: boolean){
    span.textContent = val;
    span.setAttribute('role', 'button');
    span.tabIndex = 0;
    span.focus({ preventScroll: true });
    if (!val){ span.classList.add('is-empty'); span.setAttribute('data-empty', '1'); }
    else { span.classList.remove('is-empty'); span.removeAttribute('data-empty'); }
    if (!skipFlush) flushPendingReload();
  }
  async function compare() {
    save.disabled = true;
    wrap.setAttribute("aria-busy", "true");
    const notice = wrap.querySelector(".conflict-note") ?? document.createElement("span");
    notice.className = "conflict-note";
    notice.setAttribute("role", "status");
    notice.textContent = "競合した文言の最新値を取得しています";
    wrap.prepend(notice);
    try {
      const snapshot = await getSnapshot();
      if (!snapshot.ok) throw new Error();
      const holder = parseMarkup(snapshot);
      // 業務フローに複製した文言は、シナリオ詳細の元の項目と比較する。
      const route = span.closest<HTMLElement>("[data-edit-route]")?.dataset.editRoute
        ?? span.closest<HTMLElement>(".view")!.dataset.route!;
      const fresh = holder.querySelector<HTMLElement>('[data-route="' + CSS.escape(route) + '"]');
      if (!fresh) throw new Error();
      const latest = [...pageContent(fresh).querySelectorAll<HTMLElement>("[data-edit-file]")].find(el =>
        el.dataset.editFile === file && el.dataset.editPath === span.dataset.editPath);
      if (!latest) throw new Error();
      original = latest.dataset.empty ? "" : latest.textContent!;
      expectedVersion = JSON.parse(holder.querySelector<HTMLElement>("[data-file-versions]")!.dataset.fileVersions!)[file];
      notice.textContent = "現在は「" + (original || "（空）") + "」です。入力内容を確認し、上書きする場合はもう一度保存してください。";
      showToast("競合しました。最新の内容と比較してから保存してください");
    } catch {
      notice.textContent = "最新の内容を取得できません。通信と仕様の状態を確認してください。";
    } finally {
      save.disabled = false;
      wrap.setAttribute("aria-busy", "false");
      showStatus();
    }
  }
  function commit(ev?: Event){
    if (ev) ev.stopPropagation();
    if (save.disabled) return;
    let next = input.value;
    if (next === original){ restore(original, false); return; }
    input.readOnly = cancel.disabled = save.disabled = true;
    wrap.setAttribute('aria-busy', 'true');
    showStatus();
    showToast('文言を保存中です');
    fetch('/api/edit', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
      body: JSON.stringify({ file: file, path: editPath, value: next, expectedVersion: expectedVersion })
    }).then(function(r){ return r.json(); }).then(function(res){
      if (!res.ok){
        input.readOnly = cancel.disabled = save.disabled = false;
        wrap.setAttribute('aria-busy', 'false');
        showStatus();
        showToast(res.conflict ? '競合しました。入力を保持しています。最新値を確認してください' : '文言を保存できませんでした');
        if (!res.conflict) alert('文言を保存できませんでした: ' + (res.error || '不明なエラー'));
        if (res.conflict){
          compare();
        } else {
          input.focus();
        }
      } else {

        wrap.setAttribute('aria-busy', 'false');
        restore(next, true);
        showToast('文言を保存しました');
        refreshSnapshot();
      }
    }).catch(function(err){
      input.readOnly = cancel.disabled = save.disabled = false;
      wrap.setAttribute('aria-busy', 'false');
      showStatus();
      showToast('文言を保存できませんでした');
      alert('通信エラー: ' + err);
      input.focus();
    });
  }
  save.addEventListener('click', commit);
  cancel.addEventListener('click', function(ev){ ev.stopPropagation(); restore(original, false); });
  input.addEventListener('keydown', function(event){
    const ev = event as KeyboardEvent;
    if (cancel.disabled || ev.isComposing || ev.keyCode === 229) return;
    if (ev.key === 'Escape'){ ev.stopPropagation(); restore(original, false); }
    else if (ev.key === 'Enter' && (!isLong || ev.ctrlKey)){ ev.preventDefault(); ev.stopPropagation(); commit(); }
  });
}

// 開発モード用イベント委譲（大量の .editable ごとにリスナーを張らない）
app.addEventListener('click', function(e){
  const target = e.target as HTMLElement;
  if (target.closest("[data-resume]")) { resume(); return; }
  const toggleBtn = target.closest('[data-edit-toggle]');
  if (toggleBtn){
    if (editing()) { resume(); return; }
    isEditMode = !isEditMode;
    syncEditModeUI();
    showToast(isEditMode ? '文言編集モード ON：点線下線の文言をクリックして編集できます' : '文言編集モード OFF（閲覧モード）');
    return;
  }
  if (!isEditMode) return;
  if (target.closest<HTMLElement>('.inline-editor')) return;
  let span = target.closest<HTMLElement>('.editable');
  if (!span) return;
  e.preventDefault();
  e.stopPropagation();
  openInlineEditor(span);
});

app.addEventListener("change", event => {
  if (isEditMode && (event.target as HTMLElement).matches("[data-flow-scenario],[data-flow-compare]")) syncEditModeUI();
});

app.addEventListener('keydown', function(e){
  if (!isEditMode || !(e.target as HTMLElement).matches('.editable') || !['Enter', ' '].includes(e.key)) return;
  e.preventDefault();
  openInlineEditor(e.target as HTMLElement);
});

start(page => {
  bindLayoutEditing(page);
  syncEditModeUI();
});
connect();
