// bizspec Studio の画面。仕様書の表示、実行、伴走モードの判定、実行履歴を扱う。
// データは api.js の api(path, body) で取得・変更する。要求には C#（Studio.cs）が応える。
const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];
const esc = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
const button = (action, label, symbol, style = "secondary", attributes = "") =>
  `<button class="${style}" data-action="${action}" ${attributes}>${symbol ? icon(symbol, 16) : ""}${label}</button>`;
const iconButton = (action, name, label, attributes = "") =>
  `<button class="icon" data-action="${action}" title="${label}" aria-label="${label}" ${attributes}>${icon(name)}</button>`;
const dateText = value => value ? new Date(value).toLocaleString("ja-JP", {
  year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false
}) : "";
const modeLabel = { guided: "伴走モード", auto: "自動モード" };
const statusKey = { 合格: "ok", 不合格: "ng", エラー: "ng", 中断: "stopped" };
const statusText = { ok: "合格", ng: "不合格", stopped: "中断" };
const kindName = { prepare: "準備", initialize: "DB初期化", account: "アカウント切り替え", given: "前提条件", then: "事後条件", cleanup: "事後処理" };
const flowLabels = { ok: "完了", ng: "不合格", skip: "省略", idle: "未実行", stopped: "中断", auto: "自動実行" };
const modal = $("#modal");
const folderState = new Map();
const running = r => r?.status === "実行中";
const matched = o => o.expected === o.actual;
const automated = item => !item.error && (item.observations ?? []).every(matched);
const differences = comparison => comparison.tables.reduce((n, t) => n + t.differences, 0);

// selected は選択中の行（"step-3"、"database"、"c0-before-1" など）、view は after・before・database・failure。
const state = {
  project: null, history: [], live: null, following: false, tab: "spec", scenario: null, opened: null,
  mode: "auto", selected: null, view: "after", rendered: "", tableFilter: "all", differencesOnly: false, rowFilter: ""
};
let record;
let phase = "read"; // read / running / paused / waiting / review
const busy = () => ["running", "paused", "waiting"].includes(phase);
let toastTimer;

function notify(message) {
  clearTimeout(toastTimer);
  $("#toast").textContent = message;
  $("#toast").hidden = false;
  toastTimer = setTimeout(() => { $("#toast").hidden = true; }, 2800);
}

// 表の行の並び。判定の対象は "step-<番号>" と "database"。
function rows(r) {
  const list = [];
  r.calls.forEach((call, c) => {
    call.setups.forEach((item, i) => list.push({ key: `c${c}-setup-${i}`, item, c }));
    call.before.forEach((item, i) => list.push({ key: `c${c}-before-${i}`, item, c }));
    for (const step of call.steps) {
      list.push({ key: "step-" + step.number, item: step, c, step: true });
      if (call.database?.afterStep === step.number) list.push({ key: "database", item: call.database, c, db: true });
    }
    call.after.forEach((item, i) => list.push({ key: `c${c}-after-${i}`, item, c }));
  });
  return list;
}
const rowOf = key => rows(record).find(r => r.key === key);
const activeKey = r => rows(r).find(row => !row.item.status && row.item.enabled !== false)?.key;
const followKey = r => r.waiting ?? rows(r).filter(row => row.item.status).at(-1)?.key ?? "step-1";
const failedProcedure = r => rows(r).find(row => row.item.status === "ng" && !row.step && !row.db);

function pathOf(id) {
  const { levels, paths } = state.project;
  return levels.map((name, i) => ({ name, value: paths[id][i] })).filter(f => f.value);
}

// 開いた記録の最初の選択。結果では停止した処理の停止理由、DB 照合の差分か不合格、最初の不合格の手順、最後に実行した手順の順。
function initialSelection(r) {
  Object.assign(state, { tableFilter: "all", rowFilter: "", view: "after" });
  const judged = rows(r).filter(row => row.step || row.db);
  const db = judged.find(row => row.db)?.item;
  const failed = db && (db.status === "ng" || (db.comparison && differences(db.comparison))) ? judged.find(row => row.db) : judged.find(row => row.item.status === "ng");
  if (r.status && r.status !== "中断" && failedProcedure(r)) {
    state.selected = failedProcedure(r).key;
    state.view = "failure";
    return;
  }
  state.selected = (r.status ? failed ?? judged.filter(row => row.item.status).at(-1) : null)?.key ?? "step-1";
  if (state.selected === "database") {
    state.view = "database";
    const { comparison } = judged.find(row => row.db).item;
    state.differencesOnly = Boolean(comparison && differences(comparison));
  }
}

function shown() {
  if (state.opened) return state.opened;
  if (state.live?.scenario === state.scenario && (running(state.live) || state.following)) return state.live;
  return state.project.scenarios.find(s => s.scenario === state.scenario);
}

function draw(force = true, scroll = force) {
  const page = state.tab === "history" && !state.opened;
  $("#workspace").hidden = page;
  $("#history").hidden = !page;
  if (page) {
    phase = "read";
    state.rendered = "";
    renderTabs(true);
    renderTree();
    return historyPage();
  }
  record = shown();
  phase = running(record) ? (record.waiting ? "waiting" : record.paused ? "paused" : "running") : record.status ? "review" : "read";
  if (busy()) {
    const key = followKey(record);
    if (key !== state.selected) {
      state.selected = key;
      state.view = key === "database" ? "database" : "after";
      scroll = true;
    }
  }
  const text = JSON.stringify([record, state.selected, state.view, state.mode, state.tab]);
  if (!force && text === state.rendered) return;
  state.rendered = text;
  renderTabs(phase === "review");
  renderTree();
  renderHeading();
  renderGate();
  renderSteps(scroll);
  renderPlayer();
}

function renderTabs(history) {
  $(history ? "#historyTab" : "#specTab").setAttribute("aria-current", "page");
  $(history ? "#specTab" : "#historyTab").removeAttribute("aria-current");
  $("#specTab").disabled = $("#historyTab").disabled = busy();
  $("#historyCount").textContent = state.history.length || "";
}

function buildTree(term) {
  const root = { folders: [], scenarios: [] };
  for (const s of state.project.scenarios) {
    const path = pathOf(s.scenario);
    const text = [s.scenario, s.title, s.goal, ...path.flatMap(f => [f.name, f.value])].join(" ").toLowerCase();
    if (term && !text.includes(term.toLowerCase())) continue;
    let branch = root;
    for (const { name, value } of path) {
      let folder = branch.folders.find(f => f.name === name && f.value === value);
      if (!folder) branch.folders.push(folder = { name, value, folders: [], scenarios: [] });
      branch = folder;
    }
    branch.scenarios.push(s);
  }
  return root;
}

function renderTree() {
  const term = $("#search").value.trim();
  let count = 0;
  const activePath = pathOf(state.scenario);
  function branch(node, parent, depth = 0, onPath = true) {
    const items = node.scenarios.map(s => {
      count++;
      const last = state.history.find(h => h.scenario === s.scenario && statusKey[h.status]);
      const status = last && statusKey[last.status];
      return `<button class="leaf" data-scenario="${esc(s.scenario)}" ${s.scenario === state.scenario ? 'aria-current="true"' : ""} title="${esc(s.scenario)}　${esc(s.title)}">
        ${icon("doc", 16)}<span>${esc(s.title)}</span>
        ${last ? `<i class="dot ${status}" title="前回の結果　${statusText[status]}" aria-label="前回の結果　${statusText[status]}"></i>` : ""}
      </button>`;
    }).join("");
    const folders = node.folders.map((f, i) => {
      const key = parent + "-" + i;
      const active = onPath && activePath[depth]?.value === f.value && activePath[depth].name === f.name;
      const open = term || (folderState.get(key) ?? active);
      return `<div class="folder">
        <button data-folder="${key}" aria-expanded="${Boolean(open)}" title="${esc(f.name)}">
          ${icon(open ? "down" : "right", 14)}${icon("folder", 17)}<span>${esc(f.value)}</span>
        </button>
        <div class="children" ${open ? "" : "hidden"}>${branch(f, key, depth + 1, active)}</div>
      </div>`;
    }).join("");
    return items + folders;
  }
  const html = branch(buildTree(term), "");
  $("#tree").innerHTML = html || `<div class="empty">一致するシナリオがありません。${button("clear", "検索をクリア", "", "quiet")}</div>`;
  $("#total").textContent = count;
  $("#catalog").inert = busy();
}

function renderHeading() {
  $("#scenarioId").textContent = record.scenario;
  $("#title").textContent = record.title;
  document.title = record.scenario + " " + record.title + " ｜ bizspec";
  $(".show-catalog").disabled = busy();
  const other = running(state.live) ? "disabled" : "";
  let controls;
  if (busy()) {
    controls = `<span class="mode-text" title="${modeLabel[record.mode]}">${icon(record.mode === "guided" ? "people" : "auto")}</span>` +
      (phase === "waiting" ? `<span class="checking">${icon("eye")}判定待ち</span>` :
        phase === "paused" ? button("resume", "再開", "play", "primary") :
        record.mode === "guided" ? button("pause", "一時停止", "pause", "primary") : '<span class="live">実行中</span>') +
      iconButton("stop", "stop", "実行を中断");
  } else if (phase === "review") {
    controls = iconButton("export", "download", "結果を保存") + button("rerun", "再実行", "reset", "primary", other);
  } else {
    controls = `<label class="mode-select">${icon(state.mode === "guided" ? "people" : "auto")}
      <select id="mode" aria-label="実行モード">
        <option value="guided" ${state.mode === "guided" ? "selected" : ""}>${modeLabel.guided}</option>
        <option value="auto" ${state.mode === "auto" ? "selected" : ""}>${modeLabel.auto}</option>
      </select>${icon("down", 14)}</label>` + button("start", "実行", "play", "primary", other);
  }
  $("#actions").innerHTML = controls;
  $("#result").innerHTML = phase === "review" ? runBanner() : "";
  $("#workspace").dataset.phase = phase;
  $("#editGroups").hidden = phase !== "read";
}

// DB 照合の差分で、後続の手順に進まずに終わったか。
const dbStopped = r => rows(r).some(row => row.step && !row.item.status) && rows(r).some(row => row.db && row.item.comparison && differences(row.item.comparison));

function stopReason(r) {
  const stopped = failedProcedure(r);
  return stopped ? `${r.calls[stopped.c].scenario}　${kindName[stopped.item.kind]}で停止` : "停止理由";
}

function runBanner() {
  const status = statusKey[record.status] ?? "ng";
  const db = record.calls.find(c => c.database?.comparison)?.database;
  const count = db && differences(db.comparison);
  return `<div class="run-banner">
    <strong class="badge ${status}" title="${dateText(record.startedAt)}　${modeLabel[record.mode]}">${esc(record.status)}</strong>
    ${db ? `<button data-action="database" class="db-jump ${count || db.status === "ng" ? "ng" : ""}">${icon("database", 14)}DB照合${count && dbStopped(record) ? "で停止" : ""}　${count ? "差分 " + count + "件" : "全件一致"}${icon("right", 13)}</button>` : ""}
    ${failedProcedure(record) ? `<button type="button" class="flow-error" data-flow="${failedProcedure(record).key}">${esc(stopReason(record))}${icon("right", 13)}</button>` : ""}
  </div>`;
}

function verdictSummary(r) {
  const judged = rows(r).filter(row => row.step || row.db);
  const ok = judged.filter(row => row.item.judgment?.passed === true).length;
  const ng = judged.filter(row => row.item.judgment?.passed === false).length;
  const skipped = judged.filter(row => !row.item.judgment).length;
  return [[ok, "合格", "green"], [ng, "不合格", "red"], [skipped, "未判定", "amber"]]
    .filter(([number]) => number).map(([number, text, style]) => `<span class="breakdown ${style}">${text} ${number}</span>`).join("") || "—";
}

function checkChoices() {
  return `<div class="choices" role="group" aria-label="判定">
    <button type="button" class="green" data-verdict="ok">合格</button><button type="button" class="red" data-verdict="ng">不合格</button>
  </div>`;
}

function badge(status, compact) {
  const label = status === "ok" ? "合格" : "不合格";
  return `<span class="state ${status}${compact ? " compact" : ""}" title="${label}">${icon(status === "ok" ? "check" : "close", 15)}<span${compact ? ' class="sr-only"' : ""}>${label}</span></span>`;
}

function resultCell(key, item, selected, detail) {
  if (!detail && record.waiting === key) return checkChoices();
  if (!item.status) {
    if ((phase === "running" || phase === "paused") && activeKey(record) === key)
      return `<span class="state active">${icon("play", 14)}${phase === "paused" ? "一時停止" : "実行中"}</span>`;
    return '<span class="idle-mark" title="未実行" aria-label="未実行">—</span>';
  }
  const compact = item.status === "ok" && !detail && !selected;
  const mismatch = (item.observations ?? []).find(o => !matched(o));
  const first = item.observations?.[0];
  const actual = item.error ?? (mismatch ? `${mismatch.name}　${mismatch.actual}` : first ? `${first.name}　${first.actual}` : "");
  const label = item.status === "ok" ? "合格" : "不合格";
  const link = phase === "review" && !detail
    ? `<button class="result-link" data-record="${key}" title="結果の詳細" aria-label="手順 ${item.number}　${label}の詳細">${badge(item.status, compact)}${icon("right", 13)}</button>`
    : badge(item.status, compact);
  return `${link}
    ${!compact && actual ? `<p class="actual">${esc(actual)}</p>` : ""}
    ${!automated(item) ? '<p class="failed">自動確認失敗</p>' : ""}
    ${detail && item.judgment?.comment ? `<p>判定コメント　${esc(item.judgment.comment)}</p>` : ""}`;
}

function procedureState(item) {
  const status = item.status ?? (item.enabled === false ? "skip" : record.status || busy() ? "idle" : "auto");
  const symbol = { ok: "tick", skip: "skip", auto: "play", idle: "time", ng: "close" }[status];
  return `<span class="setup-state ${status}" title="${flowLabels[status]}">${icon(symbol, 14)}${["skip", "ng"].includes(status) ? flowLabels[status] : `<span class="sr-only">${flowLabels[status]}</span>`}</span>`;
}

// 事前・事後・準備の行。選べるのは画面を記録する呼び出しの間のアカウント切り替えだけで、準備の行は実行設定・処理記録を開く。
function lifecycleRows(items, c, part, label, detail) {
  if (!items.length) return "";
  return `<tbody class="lifecycle">${items.map((item, i) => {
    const key = `c${c}-${part}-${i}`;
    const title = detail || busy() && part === "setup" ? esc(item.title) :
      part === "setup" ? `<button type="button" data-flow="${key}">${esc(item.title)} ${icon("right", 12)}</button>` :
      item.kind === "account" && c > 0 ? `<button type="button" data-key="${key}" ${busy() ? "disabled" : ""}>${esc(item.title)}</button>` : esc(item.title);
    return `<tr class="${!detail && state.selected === key ? "current-prep" : ""}">
      ${i === 0 ? `<th class="phase-label" rowspan="${items.length}">${label}</th>` : ""}
      <th colspan="2">${title}</th><td>${procedureState(item)}</td></tr>`;
  }).join("")}</tbody>`;
}

function verificationRow(db, detail) {
  const selected = !detail && state.view === "database";
  const comparison = db.comparison;
  const count = comparison && differences(comparison);
  const asking = !detail && record.waiting === "database";
  // 照合していない記録では DB の行を選べない。伴走モードで判定前に止まったときは中断と示す。
  const disabled = busy() || (record.status && !comparison);
  const status = !comparison || asking ? "" : count || db.status === "ng" ? partBadge("ng") :
    !db.status ? partBadge("stopped") : '<span class="procedure-status ok">合格</span>';
  return `<tbody class="verification-row${selected ? " selected" : ""}"><tr>
    <th scope="row" class="step-number">${icon("database", 17)}<span class="sr-only">DB</span></th>
    <th scope="row" class="operation">
      ${detail ? esc(db.title) : `<button class="step-title" data-action="database" ${disabled ? "disabled" : ""} ${selected ? 'aria-current="step"' : ""}>${esc(db.title)}${icon("right", 14)}</button>`}
    </th>
    <td>${esc(db.expected)}</td>
    <td>${status}${comparison ? `<p>${count ? "差分 " + count + "件" : "全件一致"}</p>` : ""}
    ${asking ? checkChoices() : db.judgment ? `<p>目視　${db.judgment.passed ? "合格" : "不合格"}</p>` : ""}
    ${!detail && !selected && phase === "read" && referenceOf(record.scenario) ? `<button class="values-link" data-action="database">比較例を見る${icon("right", 12)}</button>` : ""}</td>
  </tr>
  ${db.judgment?.comment && (detail || selected) ? `<tr class="comment-row"><td colspan="4">判定コメント　${esc(db.judgment.comment)}</td></tr>` : ""}
  </tbody>`;
}

function stepTable(detail = false) {
  const business = record.calls.length > 1;
  const body = record.calls.map((call, c) => {
    const category = call.path.filter(Boolean).at(-1);
    const flowLabel = `${esc(call.scenario)} の${record.status ? "処理記録" : "実行設定"}`;
    let html = business ? `<tbody class="feature-heading"><tr>
      <th colspan="4"><div>${category ? `${icon("folder", 16)}<span>${esc(category)}</span>${icon("right", 13)}` : ""}<small>${esc(call.scenario)}</small>${esc(call.title)}
        ${busy() || detail ? "" : `<button type="button" class="prep-summary icon" data-flow="c${c}-call" title="${flowLabel}" aria-label="${flowLabel}">${icon(record.status ? "history" : "tune", 15)}</button>`}</div></th>
    </tr></tbody>` : "";
    html += lifecycleRows(call.setups, c, "setup", "準備", detail) + lifecycleRows(call.before, c, "before", "事前", detail);
    let group = null;
    for (const step of call.steps) {
      if (step.group && step.group !== group) {
        html += `<tbody class="step-group"><tr><th colspan="4"><div>${icon("layers", 16)}<span>${esc(step.group)}</span></div></th></tr></tbody>`;
      }
      group = step.group;
      const key = "step-" + step.number;
      const selected = !detail && state.view !== "database" && state.view !== "failure" && state.selected === key;
      const heading = detail
        ? `<div class="step-title">${esc(step.title)}</div><p>${esc(step.action)}</p>`
        : `<button class="step-title" data-key="${key}" ${busy() ? "disabled" : ""} ${selected ? 'aria-current="step"' : ""}>${esc(step.title)}</button><p>${esc(step.action)}</p>`;
      html += `<tbody class="step${business ? " feature-step" : ""}${selected ? " selected" : ""}">
        <tr>
          <th scope="rowgroup" class="step-number"><span class="num">${step.number}</span></th>
          <th scope="rowgroup" class="operation">${heading}</th>
          <td class="expected">${esc(step.expected)}</td>
          <td class="outcome">${resultCell(key, step, selected, detail)}</td>
        </tr>
      </tbody>`;
      if (call.database?.afterStep === step.number) html += verificationRow(call.database, detail);
    }
    return html + lifecycleRows(call.after, c, "after", "事後", detail);
  }).join("");
  return `<table class="procedure" aria-label="テスト手順">
    <colgroup><col class="number-col"><col class="action-col"><col><col class="result-col"></colgroup>
    <thead><tr><th scope="col">番号</th><th scope="col">操作</th><th scope="col">期待値</th><th scope="col">結果</th></tr></thead>
    ${body}
  </table>`;
}

function renderSteps(scroll) {
  const total = record.calls.reduce((n, c) => n + c.steps.length, 0);
  const row = rowOf(state.selected);
  const part = state.selected?.split("-")[1];
  $("#stepCount").textContent = state.view === "failure" ? "" : state.view === "database" ? "DB" :
    row?.step ? row.item.number + " / " + total : { setup: "準備", before: "事前準備", after: "事後処理" }[part] ?? "";
  $("#workspace").classList.toggle("failure-view", state.view === "failure");
  const bar = $("#flowBar");
  bar.hidden = busy();
  bar.title = phase === "review" ? "処理記録" : "実行設定・事前準備と事後処理";
  bar.innerHTML = phase === "review" ? icon("history") + "処理記録" : icon("tune") + "実行設定";
  const area = $("#steps");
  const top = area.scrollTop;
  area.innerHTML = stepTable();
  area.scrollTop = top;
  if (scroll) area.querySelector(".step.selected, .verification-row.selected, .current-prep")?.scrollIntoView({ block: "nearest" });
}

// 判定のコメント欄。判定の対象が変わるときだけ作り直し、入力中の内容を残す。
function renderGate() {
  const panel = $("#decision");
  const target = phase === "waiting" ? record.waiting : "";
  if (panel.dataset.target === target) return;
  panel.dataset.target = target;
  const db = target === "database" && rowOf("database").item;
  panel.innerHTML = target ? `<div id="gate">
    ${db && differences(db.comparison) ? "<h3>DB差分のため判定後に不合格で終了します</h3>" : ""}
    <input id="comment" type="text" placeholder="コメント（任意）" aria-label="判定コメント" maxlength="240">
  </div>` : "";
  if (target) $("#announce").textContent = (target === "database" ? "DB照合結果" : "手順 " + target.slice(5) + " ") + "の確認をお願いします。";
}

const fileOf = (r, file) => `${state.project.runs}${encodeURIComponent(r.id)}/${file}`;
const runFile = file => fileOf(record, file);
// 参照記録。仕様書のプレビューに使う、そのシナリオの直近の記録のうち、実行全体の動画を残したもの（run <ID> --keep-evidence）。
const referenceOf = id => state.history.find(r => r.scenario === id && r.movie);
const movie = $("#movie");
const timeText = value => {
  const total = Math.max(0, Math.floor(value || 0));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
};
// 動画の区切り。手順と呼び出しの間のアカウント切り替えごとに、その開始から次の区切りの開始まで。最初の区切りより前は事前処理。
const chaptersOf = r => rows(r).filter(row => row.item.start != null)
  .map((row, i, list) => ({ key: row.key, start: row.item.start, end: list[i + 1]?.item.start ?? Infinity }));

function renderPlayer() {
  const viewer = $("#viewer");
  const review = phase === "review";
  const comparing = state.view === "database";
  viewer.classList.toggle("recording", review);
  viewer.classList.toggle("comparing", comparing);
  $("#database").hidden = !comparing;
  $("#evidence").hidden = !review || comparing;
  if (comparing || review) movie.pause();
  if (comparing) return renderDatabase();
  if (review) return renderEvidence($("#evidence"));
  const reference = phase === "read" ? referenceOf(record.scenario) : null;
  const source = reference ?? record;
  const item = rows(source).find(r => r.key === state.selected)?.item ?? {};
  const moving = state.view === "movie" && Boolean(reference);
  const shownView = moving ? "movie" : item[state.view] ? state.view : item.after ? "after" : "before";
  const file = moving ? null : item[shownView];
  // 現在の実行設定では省略するアカウント切り替えも、参照記録の画面を参考に表示する。
  const skipped = reference && rowOf(state.selected)?.item.enabled === false && (item.before || item.after);
  $("#viewTitle").textContent = busy() ? "実行画面" : skipped ? "参考画面（省略）" : "画面プレビュー";
  $("#viewModes").hidden = !busy() && !reference;
  for (const tab of $$("[data-view]")) {
    tab.hidden = tab.dataset.view === "movie" && !reference;
    tab.setAttribute("aria-pressed", (moving || Boolean(file)) && tab.dataset.view === shownView);
    tab.disabled = tab.dataset.view === "movie" ? !reference : !item[tab.dataset.view];
  }
  const still = $("#still");
  still.hidden = !file;
  if (file) {
    still.src = fileOf(source, file);
    still.alt = (item.title ?? "") + (shownView === "before" ? "の操作前" : "の操作後");
  } else still.removeAttribute("src");
  movie.hidden = !moving;
  $("#placeholder").hidden = Boolean(file) || moving;
  $("#placeholder").innerHTML = `${icon("monitor", 32)}<p>${busy() ? "この行の画面はまだ記録していません。" : reference ?
    "この行の画面は参照記録にありません。" : "実行すると、操作した画面をここに表示します。<br>証跡を残して実行した記録（run &lt;ID&gt; --keep-evidence）があれば、実行前にも手順ごとの画面と動画を表示します。"}</p>`;
  renderTransport(reference);
}

// 参照記録の動画の操作部。再生中は再生位置の手順を選ぶ。
function renderTransport(reference) {
  $("#transport").hidden = !reference;
  if (!reference) {
    movie.pause();
    movie.removeAttribute("src");
    delete movie.dataset.src;
    return;
  }
  const src = fileOf(reference, reference.movie);
  if (movie.dataset.src !== src) {
    movie.dataset.src = movie.src = src;
    $("#download").href = src;
    $("#download").download = reference.scenario + ".webm";
  }
  const length = movie.duration || 0;
  const chapters = chaptersOf(reference);
  const first = chapters[0]?.start ?? length;
  $("#chapters").innerHTML = `<i style="flex:${first}"></i>` +
    chapters.map(c => `<i style="flex:${Math.min(c.end, length || c.end) - c.start}"></i>`).join("");
  const keys = stepKeys();
  const i = keys.indexOf(state.selected);
  $('[data-action="prev"]').disabled = i <= 0;
  $('[data-action="next"]').disabled = i < 0 || i === keys.length - 1;
  $("#seek").max = length;
  $("#duration").textContent = timeText(length);
  updatePlay();
  position();
}

function updatePlay() {
  const play = $("#play");
  play.title = play.ariaLabel = movie.paused ? "再生" : "一時停止";
  play.innerHTML = icon(movie.paused ? "play" : "pause", 16);
}

function position() {
  const now = movie.currentTime || 0;
  $("#time").textContent = timeText(now);
  $("#seek").value = now;
  $("#timeline").style.setProperty("--played", (movie.duration ? now / movie.duration * 100 : 0) + "%");
}

// 再生位置の手順を選ぶ。選んだ手順が変わったときだけ手順表を描き直す。
function syncPlayer() {
  const reference = referenceOf(record.scenario);
  const chapter = reference && chaptersOf(reference).find(c => movie.currentTime >= c.start && movie.currentTime < c.end);
  if (chapter && chapter.key !== state.selected) {
    state.selected = chapter.key;
    renderSteps(true);
    renderTransport(reference);
  }
  position();
}

function seekTo(key) {
  const reference = referenceOf(record.scenario);
  const start = reference && rows(reference).find(r => r.key === key)?.item.start;
  if (start != null) movie.currentTime = start;
}

movie.onplay = movie.onpause = updatePlay;
movie.ontimeupdate = () => { if (!movie.hidden) syncPlayer(); };
movie.onloadedmetadata = () => { if (phase === "read") renderTransport(referenceOf(record.scenario)); };
$("#speed").onchange = event => { movie.playbackRate = Number(event.target.value); };
$("#seek").oninput = event => {
  if (state.view !== "movie") {
    state.view = "movie";
    renderPlayer();
  }
  movie.currentTime = Number(event.target.value);
  syncPlayer();
};

// 手順の結果の詳細。期待値と異なる値、取得した値、自動確認と目視判定の結果と日時を示す。
function resultDetail(key) {
  const step = rowOf(key).item;
  const mismatches = (step.observations ?? []).filter(o => !matched(o));
  const finding = step.error
    ? `<div class="finding"><h3>${icon("flag", 16)}操作または確認ができませんでした</h3><p>${esc(step.error)}</p></div>`
    : mismatches.length ? `<div class="finding"><h3>${icon("flag", 16)}${esc(step.expected)}</h3>
        <dl>${mismatches.map(o => `<dt>期待値</dt><dd>${esc(o.name)}　${esc(o.expected)}</dd><dt>実際</dt><dd>${esc(o.name)}　${esc(o.actual)}</dd>`).join("")}</dl></div>` : "";
  const judgment = step.judgment;
  openDialog(`手順 ${step.number}　${esc(step.title)}`, `<div class="dialog-body result-detail">
    ${finding}
    ${step.observations?.length ? `<h3>取得した値</h3>${observationList(step)}` : ""}
    <p>自動確認　${automated(step) ? "合格" : "不合格"}　${dateText(step.time)}</p>
    ${judgment ? `<h3>目視確認</h3><p><span class="verdict ${judgment.passed ? "green" : "red"}">${judgment.passed ? "合格" : "不合格"}</span>${esc(step.expected)}</p>` : ""}
    ${judgment?.comment ? `<p>コメント　${esc(judgment.comment)}</p>` : ""}
    ${judgment?.time ? `<p>判定日時　${dateText(judgment.time)}</p>` : ""}
  </div>`);
}

function observationList(item) {
  return `<dl>${item.observations.map(o => `<dt>${esc(o.name)}</dt><dd>${esc(o.actual)}${matched(o) ? "" : `<small>期待値　${esc(o.expected)}</small>`}</dd>`).join("")}</dl>`;
}

function renderEvidence(panel) {
  panel.scrollTop = 0;
  const heading = $("#viewTitle");
  if (state.view === "failure") {
    heading.textContent = "停止理由";
    const stopped = failedProcedure(record);
    panel.innerHTML = `<div class="finding"><h3>${icon("flag", 16)}${esc(stopReason(record))}</h3>
      <p>${esc(record.failure)}</p></div>
      ${stopped?.item.observations?.length ? `<details open><summary>取得値</summary>${observationList(stopped.item)}</details>` : ""}
      <button class="values-link" data-flow="${stopped?.key ?? "step-1"}">処理記録を開く${icon("right", 14)}</button>`;
    return;
  }
  const row = rowOf(state.selected);
  heading.textContent = "実行記録";
  if (!row) {
    panel.innerHTML = '<p class="no-proof">行を選ぶと、取得値と判定を表示します。</p>';
    return;
  }
  const { item } = row;
  const call = record.calls[row.c];
  heading.textContent = `${call.scenario}　${row.step ? "手順 " + item.number : kindName[item.kind]}`;
  if (!item.status) {
    panel.innerHTML = `<p class="no-proof">${item.enabled === false ? "実行設定で省略しました。" : "この行は実行されていません。"}</p>`;
    return;
  }
  const auto = automated(item) ? "ok" : "ng";
  const verdicts = `<span class="state ${auto}">${icon(auto === "ok" ? "check" : "close", 14)}自動確認　${auto === "ok" ? "合格" : "不合格"}</span>
    ${item.judgment ? `<span class="state ${item.judgment.passed ? "ok" : "ng"}">${icon("eye", 14)}目視判定　${item.judgment.passed ? "合格" : "不合格"}</span>` :
      row.step && record.mode === "guided" ? `<span class="state pending">${icon("eye", 14)}目視判定　未判定</span>` : ""}`;
  const mismatch = (item.observations ?? []).find(o => !matched(o));
  const finding = item.error ? `<div class="finding"><h3>${icon("flag", 16)}エラー</h3><p>${esc(item.error)}</p></div>` :
    mismatch ? `<div class="finding"><h3>${icon("flag", 16)}${esc(mismatch.name)}が期待値と異なります</h3>
      <dl><dt>期待値</dt><dd>${esc(mismatch.expected)}</dd><dt>実際</dt><dd>${esc(mismatch.actual)}</dd></dl></div>` : "";
  const comment = item.judgment?.comment ? `<p class="review-note${item.judgment.passed ? "" : " rejected"}"><b>判定コメント</b>${esc(item.judgment.comment)}</p>` : "";
  const proofs = [["before", "操作前"], ["after", "操作後"]].filter(([k]) => item[k]);
  if ((row.step || item.start != null) && call.movie) proofs.push(["movie", icon("film", 14) + "動画"]);
  const media = proofs.length ? `<div class="evidence-tools">
      <div class="switch" role="group" aria-label="証跡の表示">${proofs.map(([k, label]) => `<button data-proof="${k}">${label}</button>`).join("")}</div>
      <button class="zoom-proof" title="拡大" aria-label="拡大">${icon("expand", 16)}</button>
    </div><div class="proof-frame"></div>` :
    `<p class="no-proof">画像・動画なし${row.step && call.status === "ok" ? "（合格した呼び出しの画像と動画は残しません）" : ""}</p>`;
  panel.innerHTML = `<div class="review-verdicts">${verdicts}</div>${finding}${comment}${media}
    ${item.observations?.length ? `<details ${proofs.length ? "" : "open"}><summary>取得値</summary>${observationList(item)}</details>` : ""}`;
  if (!proofs.length) return;
  const frame = panel.querySelector(".proof-frame");
  const zoom = panel.querySelector(".zoom-proof");
  function display(type) {
    for (const tab of panel.querySelectorAll("[data-proof]")) tab.setAttribute("aria-pressed", tab.dataset.proof === type);
    zoom.hidden = type === "movie";
    if (type === "movie") {
      // 動画は呼び出しの区間を切り出したもの。手順の秒数は録画全体の秒数なので、呼び出しの開始を引く。
      // 期待値と異なる手順は区間の8割の位置から再生し、動画の終わり（呼び出しで最後に実行した処理の終わり）まで見られるようにする。
      const offset = call.start ?? 0;
      const from = item.start + (finding && item.end != null ? (item.end - item.start) * 0.8 : 0);
      const range = item.start != null ? `#t=${Math.max(0, from - offset)}` : "";
      frame.innerHTML = `<video controls muted playsinline preload="auto" aria-label="操作動画" src="${runFile(call.movie)}${range}"></video>`;
      return;
    }
    const label = type === "after" ? "操作後" : "操作前";
    const picture = `<div class="proof-image"><img alt="${esc(item.title)}・${label}" src="${runFile(item[type])}"></div>`;
    frame.innerHTML = picture;
    zoom.onclick = () => openDialog(esc(item.title) + "　" + label, `<div class="dialog-body">${picture}</div>`, "proof-dialog");
  }
  for (const tab of panel.querySelectorAll("[data-proof]")) tab.onclick = () => display(tab.dataset.proof);
  display(item.after ? "after" : proofs[0][0]);
}

// DB照合。値の相違は列ごと、不足行と余分な行は行ごとに数える。
function databaseValue(row, column) {
  if (!row) return '<span class="absent">行なし</span>';
  const value = row[column];
  if (value == null) return '<span class="null-value">NULL</span>';
  return esc(value);
}

function differenceOverview(comparison) {
  const groups = comparison.tables.map(table => table.rows.map(row => {
    if (row.kind === "matched" && !row.changed.length) return "";
    const heading = `<tr class="record-key"><th scope="rowgroup" colspan="4">
      <button data-jump="${esc(table.id)}" data-row="${esc(row.key)}">
        <strong>${esc(table.name)}</strong><span>${esc(table.keyName)} ${esc(row.key)}</span>
        <small>行の詳細 ${icon("right", 13)}</small>
      </button></th></tr>`;
    let cells;
    if (row.kind === "matched") {
      cells = row.changed.map(column => `<tr class="changed">
        <th scope="row" title="${esc(column)}">${esc(table.columns[column])}</th>
        <td>${databaseValue(row.expected, column)}</td><td>${databaseValue(row.actual, column)}</td>
        <td><span class="cell-state">${icon("close", 13)}不一致</span></td></tr>`).join("");
    } else {
      const missing = row.kind === "missing";
      const description = esc(Object.values(row.actual ?? row.expected).slice(0, 2).join("・"));
      cells = `<tr class="changed"><th scope="row">行全体</th>
        <td>${missing ? description : "行なし"}</td><td>${missing ? "行なし" : description}</td>
        <td><span class="cell-state">${icon(missing ? "close" : "plus", 13)}${missing ? "不足行" : "余分な行"}</span></td></tr>`;
    }
    return `<tbody>${heading}${cells}</tbody>`;
  }).join("")).join("");
  return `<section class="table-detail diff-overview"><table aria-label="全テーブルの差分">
    <colgroup><col class="db-label"><col><col><col class="db-status"></colgroup>
    <thead><tr><th>列名</th><th>期待値</th><th>実際の値</th><th>判定</th></tr></thead>
    ${groups}</table></section>`;
}

function tableDetail(table, onlyChanges) {
  const missing = table.rows.filter(r => !r.actual).length;
  const extra = table.rows.filter(r => !r.expected).length;
  const available = table.rows.filter(row => !onlyChanges || row.changed.length || row.kind !== "matched");
  const list = state.rowFilter ? available.filter(r => r.key === state.rowFilter) : available;
  const picker = state.tableFilter === "all" || available.length <= 1 ? "" : `<select id="dbRow" aria-label="表示する行">
    <option value="">すべての行</option>
    ${available.map(r => `<option value="${esc(r.key)}" ${state.rowFilter === r.key ? "selected" : ""}>${esc(table.keyName)} ${esc(r.key)}${r.kind !== "matched" || r.changed.length ? "（差分）" : ""}</option>`).join("")}
  </select>`;
  if (!list.length) return "";
  const details = list.map(row => {
    const whole = row.kind !== "matched";
    const columns = Object.entries(table.columns).filter(([key]) => !onlyChanges || whole || row.changed.includes(key));
    const status = row.kind === "missing" ? "不足行" : row.kind === "extra" ? "余分な行" : "";
    const cells = columns.map(([key, name]) => {
      const different = row.changed.includes(key);
      return `<tr class="${whole || different ? "changed" : ""}">
        <th scope="row" title="${esc(key)}">${esc(name)}</th>
        <td>${databaseValue(row.expected, key)}</td>
        <td>${databaseValue(row.actual, key)}</td>
        <td><span class="cell-state">${icon(whole ? (row.kind === "extra" ? "plus" : "close") : different ? "close" : "tick", 13)}${different ? "不一致" : status || "一致"}</span></td>
      </tr>`;
    }).join("");
    return `<tbody><tr class="record-key"><th scope="rowgroup" colspan="4">
      <span>${esc(table.keyName)}</span> <b>${esc(row.key)}</b>
      ${whole ? `<em>${row.kind === "missing" ? "期待した行がありません" : "想定外の行です"}</em>` : ""}
    </th></tr>${cells}</tbody>`;
  }).join("");
  return `<section class="table-detail">
    <h3>${icon("list", 16)}${esc(table.name)}<small>${esc(table.id)}</small>${picker}
      <span>期待 ${table.rows.length - extra}行　実際 ${table.rows.length - missing}行</span></h3>
    <table aria-label="${esc(table.name)}の比較">
      <colgroup><col class="db-label"><col><col><col class="db-status"></colgroup>
      <thead><tr><th>列名</th><th>期待値</th><th>実際の値</th><th>判定</th></tr></thead>
      ${details}
    </table>
  </section>`;
}

// 表示する DB 照合。実行前は参照記録の照合結果をプレビューとして示す。
function databaseOf() {
  const reference = phase === "read" ? referenceOf(record.scenario) : null;
  return (reference && rows(reference).find(row => row.db)?.item) ?? rowOf("database").item;
}

function renderDatabase() {
  const panel = $("#database");
  const db = databaseOf();
  const comparison = db.comparison;
  const enlarged = $("#viewer").classList.contains("enlarged");
  const head = `<div class="panel-heading">
    <h2>${icon("database", 18)}${phase === "read" ? "DB照合プレビュー" : comparison ? "DB照合結果" : "DB照合"}</h2>
    <div class="spacer"></div>
    ${busy() ? "" : button("screen", "画面に戻る", "monitor", "quiet")}
    ${iconButton("expand", "expand", enlarged ? "元の大きさに戻す" : "画面を拡大")}
  </div>`;
  const source = `<div class="db-source"><strong>${esc(db.title)}</strong><span>手順 ${db.afterStep} の後</span></div>`;
  if (!comparison) {
    panel.innerHTML = `${head}<div class="db-summary">${source}<div class="db-total"><span>${esc(db.expected)}</span></div><div class="db-filter"></div></div>
      <div class="db-scroll"><p class="no-diff">実行すると、期待値と実際の値をテーブルの行と列ごとに比べます。</p></div>`;
    return;
  }
  const total = differences(comparison);
  const rowCount = comparison.tables.reduce((n, t) => n + t.rows.filter(r => r.actual).length, 0);
  const tableButtons = [{ id: "all", name: "すべて", differences: total }, ...comparison.tables].map(t =>
    `<button data-table="${esc(t.id)}" aria-pressed="${t.id === state.tableFilter}">${esc(t.name)}${t.differences ? `<b>${t.differences}</b>` : icon("tick", 14)}</button>`).join("");
  const all = comparison.tables.flatMap(t => t.rows);
  const breakdown = `値の相違 ${all.reduce((n, r) => n + r.changed.length, 0)}件　不足 ${all.filter(r => r.kind === "missing").length}行　余分 ${all.filter(r => r.kind === "extra").length}行`;
  const details = state.differencesOnly && state.tableFilter === "all" ? differenceOverview(comparison) :
    comparison.tables.filter(t => state.tableFilter === "all" || state.tableFilter === t.id).map(t => tableDetail(t, state.differencesOnly)).join("");
  panel.innerHTML = `${head}
  <div class="db-summary">
    ${source}
    <div class="db-total ${total ? "failed" : ""}">
      <strong>${icon(total ? "flag" : "check", 17)}${total ? "差分 " + total + "件" : "全件一致"}</strong>
      <span>${total ? breakdown : comparison.tables.length + "テーブル・" + rowCount + "行を照合"}</span>
    </div>
    <div class="db-filter">
      <nav aria-label="テーブル一覧">${tableButtons}</nav>
      <label><input type="checkbox" id="onlyDiff" ${state.differencesOnly ? "checked" : ""} ${total ? "" : "disabled"}>差分のみ</label>
    </div>
  </div>
  <div class="db-scroll" tabindex="0" aria-label="行と列の照合結果">${details || '<p class="no-diff">このテーブルに差分はありません。</p>'}</div>
  ${total && (state.tableFilter !== "all" || !state.differencesOnly) ? `<footer><button id="showAllDiff">${icon("back", 14)}差分一覧に戻る</button></footer>` : ""}`;
  const redraw = focus => {
    renderDatabase();
    panel.querySelector(focus)?.focus({ preventScroll: true });
  };
  if ($("#showAllDiff")) $("#showAllDiff").onclick = () => {
    Object.assign(state, { tableFilter: "all", rowFilter: "", differencesOnly: true });
    redraw("[data-table=all]");
  };
  for (const control of panel.querySelectorAll("[data-table]")) control.onclick = () => {
    Object.assign(state, { tableFilter: control.dataset.table, rowFilter: "" });
    redraw('[data-table][aria-pressed="true"]');
  };
  for (const control of panel.querySelectorAll("[data-jump]")) control.onclick = () => {
    Object.assign(state, { tableFilter: control.dataset.jump, rowFilter: control.dataset.row, differencesOnly: false });
    redraw(".db-scroll");
  };
  if ($("#dbRow")) $("#dbRow").onchange = e => {
    state.rowFilter = e.target.value;
    redraw("#dbRow");
  };
  $("#onlyDiff").onchange = e => {
    Object.assign(state, { rowFilter: "", differencesOnly: e.target.checked });
    redraw("#onlyDiff");
  };
}

function openDialog(title, content, style = "") {
  modal.className = style;
  modal.innerHTML = `<div class="dialog-head"><h2 id="dialogTitle">${title}</h2>
    ${iconButton("close", "close", "閉じる")}</div>${content}`;
  if (!modal.open) modal.showModal();
}

// 設定を保存した後は、設定を反映した仕様書を読み直して描き直す。
async function saved(message) {
  state.project = await api("project");
  modal.close();
  draw(true);
  notify(message);
}

function info() {
  const path = record.status ? record.path.map(value => ({ name: "", value })) : pathOf(record.scenario);
  const given = record.given ?? record.calls[0].before.find(p => p.kind === "given")?.title;
  const then = record.then ?? record.calls.at(-1).after.find(p => p.kind === "then")?.title;
  openDialog(esc(record.scenario) + "　" + esc(record.title), `<div class="dialog-body spec-sheet">
    ${path.length ? `<p>${path.map(f => (f.name ? esc(f.name) + "　" : "") + esc(f.value)).join(" ／ ")}</p>` : ""}
    <dl><dt>目的</dt><dd>${esc(record.goal)}</dd><dt>前提</dt><dd>${esc(given)}</dd>
    <dt>終了時</dt><dd>${esc(then)}</dd></dl>
    <h3>テスト手順</h3>
    <div class="sheet-table">${stepTable(true)}</div>
  </div>`, "wide");
}

function help() {
  openDialog("Studio の使い方", `<div class="dialog-body guide">
    <p>C# で定義したテストシナリオを WPF アプリに対して実行します。設定はテストプロジェクトの bizspec.testing.json に保存し、コマンドラインの実行にも使います。</p>
    <h3>${icon("book")}仕様とプレビュー</h3>
    <p>手順を選ぶと操作前後の画面と動画を確認できます（証跡を残して実行した記録がある場合）。再生だけでは履歴は残りません。タイトル横の情報アイコンで目的や前提条件を開けます。</p>
    <h3>${icon("play")}実行と判定</h3>
    <p>自動モードでは画面の値と実行条件を照合します。伴走モードでは各手順とDB照合で止まります。コメントは判定前に入力します。合格か不合格を選ぶと次へ進みます。</p>
    <h3>${icon("route")}実行設定</h3>
    <p>業務では、機能ごとにDB初期化、アカウント切り替え、データ削除を選べます。準備と後処理は判定を待ちません。前提・事後条件が合わない場合は後続の処理を止めます。</p>
    <h3>${icon("database")}DB照合</h3>
    <p>登録を伴う機能の単独実行では、期待するテーブルの行と列を実際の値と比べます。値の相違は列ごと、過不足は行ごとに数えます。差分があれば目視判定にかかわらず不合格で終了します。業務では後続の画面で登録結果を確認します。</p>
    <h3>${icon("history")}実行履歴</h3>
    <p>結果欄から取得値と判定を確認できます。画像と動画を残すのは不合格になった呼び出しだけです。再実行には記録したモードと実行設定を使います。目視判定は改めて行います。</p>
    <h3>${icon("layers")}分類とグループ</h3>
    <p>分類設定で階層を変更できます。手順表のグループ編集で同じ機能の連続した手順をまとめられます。業務で個別に編集するまでは機能側のグループを使います。</p>
  </div>`);
}

// 手順のグループ。画面では範囲で編集し、保存時に手順ごとのグループ名にする。
const stepList = () => record.calls.flatMap((call, c) => call.steps.map(step => ({ step, c })));
function rangesOf(names) {
  const steps = stepList();
  const ranges = [];
  names.forEach((name, i) => {
    if (!name) return;
    const last = ranges.at(-1);
    if (last && last.name === name && last.last === i && steps[i - 1].c === steps[i].c) last.last = i + 1;
    else ranges.push({ name, first: i + 1, last: i + 1 });
  });
  return ranges;
}

function editGroups(groups) {
  const steps = stepList();
  const options = selected => steps.map(({ step }, i) =>
    `<option value="${i + 1}" ${i + 1 === selected ? "selected" : ""}>${step.number}　${esc(step.title)}</option>`).join("");
  openDialog("手順のグループ編集", `<form id="groupForm">
    <div class="dialog-body">
      <h3>${esc(record.scenario)}　${esc(record.title)}</h3>
      <p>${record.calls.length > 1 ? "同じ機能内の手順をまとめます。初期設定では各機能のグループを使います。" : "連続する手順を重複なくまとめます。"}</p>
      ${groups.map((group, i) => `<div class="group-fields">
        <label>グループ名<input name="name" required maxlength="48" value="${esc(group.name)}" placeholder="例　申請内容を入力する"></label>
        <label>開始番号<select name="first">${options(group.first)}</select></label>
        <label>終了番号<select name="last">${options(group.last)}</select></label>
        <button type="button" class="quiet" data-remove="${i}">${icon("close", 14)}解除</button>
      </div>`).join("")}
      <button type="button" class="quiet" id="addGroup">${icon("plus", 16)}グループを追加</button>
    </div>
    <div class="dialog-actions">
      <button type="button" class="quiet" id="resetGroups">${icon("reset", 16)}初期設定に戻す</button><div class="spacer"></div>
      ${button("close", "キャンセル", "", "secondary", 'type="button"')}<button class="primary" type="submit">保存</button>
    </div>
  </form>`, "group-editor");
  const form = $("#groupForm");
  const fields = $$(".group-fields");
  const read = () => fields.map(row => ({
    name: row.querySelector("input").value.trim(),
    first: Number(row.querySelector("[name=first]").value),
    last: Number(row.querySelector("[name=last]").value)
  }));
  let free;
  form.oninput = () => {
    const entries = read();
    free = steps.findIndex((_, i) => !entries.some(g => g.first <= i + 1 && i + 1 <= g.last)) + 1;
    $("#addGroup").disabled = !free;
    fields.forEach((row, i) => {
      const { name, first, last } = entries[i];
      const overlap = entries.slice(0, i).some(g => g.first <= last && first <= g.last);
      const crosses = steps[first - 1].c !== steps[last - 1].c;
      row.querySelector("input").setCustomValidity(name ? "" : "グループ名を入力してください。");
      row.querySelector("[name=last]").setCustomValidity(first > last ? "開始番号以降の手順を選んでください。" :
        crosses ? "同じ機能内で終了番号を選んでください。" :
        overlap ? "他のグループと重ならない範囲を選んでください。" : "");
    });
  };
  form.oninput();
  $("#addGroup").onclick = () => {
    editGroups([...read(), { name: "", first: free, last: free }]);
    $$(".group-fields input").at(-1).focus();
  };
  for (const control of $$("[data-remove]")) {
    control.onclick = () => editGroups(read().filter((_, i) => i !== Number(control.dataset.remove)));
  }
  $("#resetGroups").onclick = () => editGroups(rangesOf(state.project.defaults.groups[record.scenario]));
  form.onsubmit = async event => {
    event.preventDefault();
    const names = steps.map(() => null);
    for (const g of read()) for (let i = g.first; i <= g.last; i++) names[i - 1] = g.name;
    try { await api("groups", { scenario: record.scenario, groups: names }); } catch (error) { return notify(error.message); }
    saved("手順のグループを保存しました");
  };
}

// 分類設定。列が分類の階層で、すべてのシナリオの分類を保存する。空欄の階層は飛ばす。
let draft;
function config() {
  const cols = draft.levels.map((level, i) => `<th scope="col">
    <div class="config-tools">
      <span>第${i + 1}階層</span>
      ${iconButton("earlier", "back", "左に移動", `data-col="${i}" ${i ? "" : "disabled"}`)}
      ${iconButton("later", "arrow", "右に移動", `data-col="${i}" ${i === draft.levels.length - 1 ? "disabled" : ""}`)}
      ${iconButton("remove", "trash", "この階層を削除", `data-col="${i}" ${draft.levels.length > 1 ? "" : "disabled"}`)}
    </div>
    <input required maxlength="24" aria-label="第${i + 1}階層の分類名" data-level="${i}" value="${esc(level)}" placeholder="分類名">
  </th>`).join("");
  const body = state.project.scenarios.map(s => `<tr><th scope="row"><small>${esc(s.scenario)}</small>${esc(s.title)}</th>
    ${draft.paths[s.scenario].map((value, i) => `<td><input maxlength="36" data-path="${esc(s.scenario)}" data-level="${i}"
      aria-label="${esc(s.scenario)} 第${i + 1}階層" value="${esc(value)}" placeholder="指定なし"></td>`).join("")}</tr>`).join("");
  openDialog("分類設定", `<form id="configForm">
    <div class="config-note"><p>列が分類の階層になります。空欄の階層は飛ばします。<br>階層を削除してもシナリオと過去の結果は残ります。</p>
    ${button("add", "階層を追加", "plus", "secondary", 'type="button"')}</div>
    <div class="table-scroll"><table><thead><tr><th scope="col">シナリオ</th>${cols}</tr></thead><tbody>${body}</tbody></table></div>
    <div class="dialog-actions">
      ${button("defaults", "初期設定に戻す", "reset", "quiet", 'type="button"')}<div class="spacer"></div>
      ${button("close", "キャンセル", "", "secondary", 'type="button"')}<button class="primary" type="submit">設定を保存</button>
    </div>
  </form>`, "config");
  $("#configForm").oninput = event => {
    const { level, path } = event.target.dataset;
    (path ? draft.paths[path] : draft.levels)[Number(level)] = event.target.value;
    for (const head of $$("th input[data-level]")) head.setCustomValidity("");
  };
  $("#configForm").onsubmit = async event => {
    event.preventDefault();
    const levels = draft.levels.map(v => v.trim());
    const invalid = levels.findIndex((value, i) => !value || levels.indexOf(value) !== i);
    if (invalid >= 0) {
      const input = $(`th input[data-level="${invalid}"]`);
      input.setCustomValidity("空白や同じ分類名は使えません。");
      input.reportValidity();
      return;
    }
    const paths = Object.fromEntries(Object.entries(draft.paths).map(([id, values]) => [id, values.map(v => v.trim())]));
    try { await api("layout", { levels, paths }); } catch (error) { return notify(error.message); }
    folderState.clear();
    $("#search").value = "";
    saved("分類設定を保存しました");
  };
}

function editColumns(action, i) {
  for (const row of [draft.levels, ...Object.values(draft.paths)]) {
    if (action === "add") row.push("");
    else if (action === "remove") row.splice(i, 1);
    else {
      const target = i + (action === "earlier" ? -1 : 1);
      [row[i], row[target]] = [row[target], row[i]];
    }
  }
  config();
  if (action === "add") $$("th input[data-level]").at(-1).focus();
}

// 実行設定と処理記録。処理を実行順のノードに並べる。業務では呼び出しごとに DB 初期化・アカウント切り替え・データ削除を選ぶ。
const has = (call, kind) => [...call.before, ...call.after].some(p => p.kind === kind);
const partBadge = status => status ? `<span class="procedure-status ${status}">${flowLabels[status]}</span>` : "";
const flowFacts = entries => `<dl class="flow-facts">${entries.map(([key, value]) => `<dt>${key}</dt><dd>${value}</dd>`).join("")}</dl>`;
const valueText = value => value == null ? "なし" : `<code>${esc(JSON.stringify(value))}</code>`;
const flowIcons = { setup: "database", pre: "check", call: "route", db: "database", ui: "monitor", verify: "database", post: "check", cleanup: "reset" };
const personOf = call => call.before.find(p => p.kind === "account")?.person;
const shortName = call => call.short ?? call.title;
const itemStatus = item => item.status ?? (item.enabled === false ? "skip" : "idle");

// 処理のノード。items は処理記録に並べる事前処理・事後処理、step と db は手順と DB 照合。
function flowNodes(r) {
  const first = r.calls[0], last = r.calls.at(-1);
  const prepares = call => call.before.filter(p => p.kind !== "given");
  const cleanups = call => call.after.filter(p => p.kind !== "then");
  if (r.calls.length > 1) {
    return [
      { kind: "setup", title: r.status ? "業務開始時の状態" : "事前準備・事後処理", owner: r.scenario, items: prepares(first) },
      { kind: "pre", title: "前提条件", owner: r.scenario, text: r.given, items: first.before.filter(p => p.kind === "given") },
      ...r.calls.flatMap((call, c) => [
        ...(call.setups.length ? [{ kind: "db", title: call.setups[0].title.split("　")[0], label: "準備", owner: "DB", c, items: call.setups }] : []),
        { kind: "call", title: call.title, label: call.scenario, owner: call.scenario, c, call }
      ]),
      { kind: "post", title: "事後条件", owner: r.scenario, text: r.then, items: last.after.filter(p => p.kind === "then") },
      { kind: "cleanup", title: "実行終了", owner: r.scenario, items: cleanups(last) }
    ];
  }
  return [
    { kind: "setup", title: "事前準備", owner: r.scenario, c: 0, items: prepares(first) },
    { kind: "pre", title: "前提条件", owner: r.scenario, c: 0, text: first.before.at(-1).title, items: [first.before.at(-1)] },
    ...first.steps.flatMap(step => [
      { kind: "ui", title: step.title, owner: r.scenario, c: 0, step },
      ...(first.database?.afterStep === step.number ? [{ kind: "verify", title: first.database.title, owner: r.scenario, c: 0, db: first.database }] : [])
    ]),
    { kind: "post", title: "事後条件", owner: r.scenario, c: 0, text: first.after[0].title, items: [first.after[0]] },
    { kind: "cleanup", title: "事後処理", owner: r.scenario, c: 0, items: cleanups(first) }
  ];
}

// 表の行（"step-3"、"database"、"c1-before-0"）または呼び出し（"c1-call"）に対応するノードの位置。空なら先頭。
// 業務では準備の行を準備のノードに、それ以外を呼び出しのノードに対応させる。
function nodeOf(nodes, key) {
  if (!key) return 0;
  const call = key.match(/^c(\d+)-call$/);
  const row = call ? null : rowOf(key);
  const c = call ? Number(call[1]) : row?.c ?? 0;
  const found = record.calls.length > 1
    ? nodes.findIndex(node => node.c === c && (key.includes("-setup-") ? node.kind === "db" : node.kind === "call"))
    : nodes.findIndex(node => node.step ? "step-" + node.step.number === key : node.db ? key === "database" : node.items?.includes(row?.item));
  return Math.max(found, 0);
}

function nodeStatus(node) {
  if (!record.status) return "";
  const statuses = node.call ? [node.call.status ?? "idle"] : node.step ? [node.step.status ?? "idle"] : node.db ? [node.db.status ?? "idle"] : node.items.map(itemStatus);
  if (statuses.includes("ng")) return "ng";
  if (statuses.every(s => s === "skip")) return statuses.length ? "skip" : "idle";
  return statuses.includes("idle") ? "idle" : "ok";
}

function preparationWarnings(calls, settings) {
  const total = record.calls.length;
  return calls.flatMap(({ call, c }) => [
    settings[c].initialize && c > 0 && `${call.scenario} で直前のデータを単独実行用のデータに置き換えます。`,
    settings[c].cleanup && c < total - 1 && `${call.scenario} の終了時にデータを削除するため、後続の処理に引き継げません。`,
    !settings[c].account && c > 0 && personOf(call) !== personOf(record.calls[c - 1]) &&
      `${call.scenario} は${personOf(call)}への切り替えが必要です。省略すると前提条件の確認で停止します。`
  ]).filter(Boolean).map(message => `<p class="flow-tip warn">${esc(message)}</p>`).join("");
}

function preparationGrid(calls, settings) {
  const lines = calls.map(({ call, c }) => {
    const cells = ["initialize", "account", "cleanup"].map(kind => {
      if (!has(call, kind)) return '<span class="prep-option none"><span class="idle-mark">—</span></span>';
      const label = kind === "account" ? esc(personOf(call)) : "実行";
      return `<label class="prep-option">
          <input type="checkbox" data-call="${c}" name="${kind}" ${settings[c][kind] ? "checked" : ""} aria-label="${esc(call.scenario)} ${kindName[kind]}　${label}">
          <span><strong>${label}</strong><small>${kind === "account" ? "切替なし" : "省略"}</small></span>
        </label>`;
    }).join("");
    return `<div class="prep-line"><div><b>${esc(call.scenario)}</b>${esc(shortName(call))}</div>${cells}</div>`;
  }).join("");
  return `<div class="prep-grid">
    <div class="prep-line prep-labels"><span>機能シナリオ</span><span>DB初期化</span><span>アカウント切替</span><span>事後処理<br>データ削除</span></div>
    ${lines}</div>
    <p class="flow-tip">事前準備と事後処理は判定を待たずに実行します。データ削除を省略すると、登録したデータを後続の機能に引き継げます。</p>
    <div class="prep-warnings" aria-live="polite">${preparationWarnings(calls, settings)}</div>`;
}

const clockTag = value => value ? `<time>${dateText(value).slice(-8)}</time>` : "";
const observed = item => (item.observations ?? []).map(o => `${o.name} ${o.actual}`).join("　");

// 処理記録の1行。省略・実行・失敗の内容を文で示す。
function eventText(item) {
  if (item.enabled === false) return kindName[item.kind] + "を省略しました。";
  if (item.error) return item.error;
  const mismatch = (item.observations ?? []).filter(o => !matched(o)).map(o => `${o.name}　期待値 ${o.expected}　実際 ${o.actual}`);
  if (mismatch.length) return mismatch.join("　");
  if (item.observations?.length) return observed(item);
  if (item.kind === "account" && item.status) return item.person + "に切り替えました。";
  return item.status ? item.title.replace(/する$/, "しました。").replace("する　", "しました　") : item.title;
}

function procedureLog(items) {
  const reached = items.filter(item => item.status || item.time);
  if (!reached.length) return '<p class="flow-tip">この処理には到達していません。</p>';
  return `<div class="event-log">${reached.map(item => `<div class="event-row ${itemStatus(item)}">
      <div><strong>${kindName[item.kind]}</strong>${partBadge(itemStatus(item))}${clockTag(item.time)}</div>
      <p>${esc(eventText(item))}</p></div>`).join("")}</div>`;
}

// 処理記録（実行後）のノードの内容。
function nodeLog(node) {
  if (node.call) {
    const call = node.call;
    return flowFacts([
      ...(call.inputText ? [["引き継ぐ値", esc(call.inputText)]] : []),
      ["入力", valueText(call.input)], ["出力", valueText(call.output)]
    ]) + procedureLog([...call.before, ...call.after]);
  }
  if (node.step) {
    if (!node.step.status) return '<p class="flow-tip">この処理には到達していません。</p>';
    return flowFacts([["実行日時", dateText(node.step.time)], ["取得した状態", esc(observed(node.step) || node.step.error || "なし")]]);
  }
  if (node.db) {
    const db = node.db;
    if (!db.comparison) return '<p class="flow-tip">この処理には到達していません。</p>';
    const count = differences(db.comparison);
    return flowFacts([["自動照合", count ? "差分 " + count + "件" : "全件一致"],
      ["目視判定", db.judgment ? (db.judgment.passed ? "合格" : "不合格") : "未判定"],
      ...(db.judgment?.time ? [["判定日時", dateText(db.judgment.time)]] : []),
      ...(db.judgment?.comment ? [["コメント", esc(db.judgment.comment)]] : [])]);
  }
  return procedureLog(node.items);
}

// 実行設定（実行前）のノードの内容。業務の設定欄だけを入力にする。
function nodeSetting(node, settings, calls) {
  const business = record.calls.length > 1;
  switch (node.kind) {
    case "setup":
      if (business) return `<p>この業務で実行する事前準備と事後処理を、機能の呼び出しごとに選びます。</p>${preparationGrid(calls, settings)}`;
      return node.items.map((item, i) => `<h4 class="prep-subtitle">${i + 1}　${kindName[item.kind]}</h4>
        <p>${esc(item.kind === "account" ? item.person + "に切り替えます。" : item.title.replace(/する$/, "します。"))}</p>`).join("");
    case "pre":
    case "post":
      return `<p>${esc(node.text)}</p>
        <p class="flow-tip">${business ? "業務の" + node.title + "は、" + (node.kind === "pre" ? "最初" : "最後") + "の機能の" + node.title + "で検証します。" : "単独実行でも呼び出し時でも必ず検証します。不一致のときは後続の操作に進みません。"}</p>`;
    case "db":
      return `<p>${esc(node.items[0].expected)}後続の操作に必要なデータを自動で準備します。</p>
        ${flowFacts(node.items.map(item => ["登録内容", esc(item.title)]))}`;
    case "call": {
      const call = node.call;
      return `${preparationGrid([{ call, c: node.c }], settings)}
        ${flowFacts([
          ...(call.inputText ? [["引き継ぐ値", esc(call.inputText)]] : []),
          ["前提条件", esc(call.before.at(-1).title)], ["事後条件", esc(call.after[0].title)]
        ])}`;
    }
    case "ui":
      return flowFacts([["操作", esc(node.step.action)], ["期待値", esc(node.step.expected)]]);
    case "verify":
      return `<p>手順 ${node.db.afterStep} の直後に、${esc(node.db.expected.replace(/。$/, ""))}ことを自動照合します。行の不足や余分な行、値が異なる列を記録します。</p>
        <p class="flow-tip">業務シナリオから呼び出された場合は、後続の画面で結果を確認するため、この照合は行いません。</p>`;
    case "cleanup":
      if (business) return "<p>事後処理は機能ごとに設定します。最後の機能では業務の事後条件を確認した後に実行します。</p>";
      return `<p>${node.items.map(item => esc(item.title.replace(/する$/, "します。"))).join("")}条件の不一致や中断で終了した場合にも実行します。</p>
        <p class="flow-tip">実行履歴には結果と処理記録が残ります。</p>`;
  }
}

function openFlow(key) {
  const readonly = Boolean(record.status);
  const business = record.calls.length > 1;
  const editable = !readonly && business;
  const settings = record.calls.map(c => ({ ...c.settings }));
  const calls = record.calls.map((call, c) => ({ call, c }));
  const nodes = flowNodes(record);
  const items = nodes.map((node, n) => `<button type="button" data-node="${n}" class="${node.kind}">
      <i>${icon(flowIcons[node.kind], 16)}</i>
      <span>${node.label ? `<b>${esc(node.label)}</b>` : ""}${esc(node.title)}</span>${partBadge(nodeStatus(node))}</button>`).join("");
  openDialog((readonly ? "処理記録" : "実行設定") + "　" + esc(record.scenario) + "　" + esc(record.title), `<form id="flowForm">
    <div class="flow-body">
      <nav class="flow-list" aria-label="処理の順序">${items}</nav>
      <div class="flow-pane"></div>
    </div>
    <div class="dialog-actions">
      ${editable ? `<button type="button" class="quiet" id="defaultFlow">${icon("reset", 15)}初期設定に戻す</button>` : ""}
      <div class="spacer"></div>
      ${button("close", editable ? "キャンセル" : "閉じる", "", "secondary", 'type="button"')}
      ${editable ? '<button type="submit" class="primary">設定を保存</button>' : ""}
    </div>
  </form>`, "flow-dialog");
  const form = $("#flowForm");
  const pane = form.querySelector(".flow-pane");
  let current = nodeOf(nodes, key);
  function show(n) {
    current = n;
    const node = nodes[n];
    const steps = node.call?.steps ?? (node.step ? [node.step] : []);
    const first = steps[0]?.number ?? node.db?.afterStep;
    for (const item of $$(".flow-list button")) item.setAttribute("aria-current", Number(item.dataset.node) === n ? "step" : "false");
    pane.innerHTML = `<div class="node-caption">${esc(node.owner)}${steps.length ? "　手順 " + first + (steps.length > 1 ? "〜" + steps.at(-1).number : "") : ""}</div>
      <h3>${esc(node.title)}</h3>
      ${readonly ? nodeLog(node) : `<fieldset>${nodeSetting(node, settings, calls)}</fieldset>`}
      <div class="node-actions">
        ${node.kind === "verify" && (!readonly || node.db.comparison) ? '<button type="button" data-action="database">照合内容を開く</button>' : ""}
        ${node.call ? `<button type="button" id="openChild">${esc(node.call.scenario)} の仕様書を開く${icon("launch", 14)}</button>` : ""}
        ${steps.length ? `<button type="button" id="showStep">手順 ${first} を表示${icon("right", 13)}</button>` : ""}
      </div>`;
    pane.scrollTop = 0;
    const list = $(".flow-list");
    const active = list.querySelector('[aria-current="step"]');
    list.scrollTop = active.offsetTop - (list.clientHeight - active.offsetHeight) / 2;
    if ($("#openChild")) $("#openChild").onclick = () => { modal.close(); openScenario(node.call.scenario); };
    if ($("#showStep")) $("#showStep").onclick = () => { modal.close(); select("step-" + first); };
  }
  for (const item of $$(".flow-list button")) item.onclick = () => show(Number(item.dataset.node));
  show(current);
  if (!editable) return;
  pane.oninput = event => {
    const field = event.target;
    if (!field.dataset.call) return;
    settings[field.dataset.call][field.name] = field.checked;
    pane.querySelector(".prep-warnings").innerHTML = preparationWarnings(nodes[current].call ? [calls[nodes[current].c]] : calls, settings);
  };
  $("#defaultFlow").onclick = () => {
    state.project.defaults.calls[record.scenario].forEach((value, c) => Object.assign(settings[c], value));
    show(current);
  };
  form.onsubmit = async event => {
    event.preventDefault();
    try { await api("settings", { scenario: record.scenario, calls: settings }); } catch (error) { return notify(error.message); }
    saved("実行設定を保存しました");
  };
}

function historyPage() {
  const items = state.history.map(h => {
    const status = statusKey[h.status] ?? "pending";
    const steps = h.calls.flatMap(c => c.steps);
    const db = h.calls.find(c => c.database)?.database;
    const total = steps.length + (db ? 1 : 0);
    const auto = steps.filter(s => s.status && automated(s)).length + (db?.comparison && !differences(db.comparison) ? 1 : 0);
    const stopped = failedProcedure(h);
    const failed = rows(h).find(row => row.step && row.item.status === "ng");
    const issue = stopped ? (h.calls[stopped.c].scenario === h.scenario ? "" : h.calls[stopped.c].scenario + "　") + kindName[stopped.item.kind] + "で停止" :
      db?.comparison && differences(db.comparison) && dbStopped(h) ? "DB照合で停止" :
      failed ? `手順 ${failed.item.number}　${failed.item.title}` : db?.judgment?.passed === false ? "DB照合の目視判定" : "";
    const media = h.calls.filter(c => c.movie).map(c => c.scenario);
    return `<button class="run-row" data-run="${esc(h.id)}">
      <span><strong class="badge ${status}">${esc(h.status)}</strong></span>
      <span><small>${esc(h.scenario)}</small>${esc(h.title)}
        ${media.length ? `<small class="history-media" title="画像・動画">${icon("film", 14)}${media.filter(id => id !== h.scenario).join("、")}</small>` : ""}
        ${issue ? `<span class="history-issue">${esc(issue)}</span>` : ""}</span><span>${dateText(h.startedAt)}</span>
      <span>${modeLabel[h.mode]}</span><span>${auto} / ${total}${db?.comparison ? `<small>DB　${differences(db.comparison) ? "差分 " + differences(db.comparison) + "件" : "一致"}</small>` : ""}</span>
      <span>${h.mode === "guided" ? verdictSummary(h) : '<span class="idle-mark">—</span>'}</span>${icon("right", 15)}
    </button>`;
  }).join("");
  $("#history").innerHTML = `<div class="history-inner">
    <div class="history-title"><h1>実行履歴</h1><span class="count">${state.history.length}</span></div>
    ${items ? `<div class="records"><div class="run-row"><span>結果</span><span>シナリオ</span><span>開始日時</span><span>実行モード</span>
      <span>自動合格</span><span>目視判定</span></div>${items}</div>` :
      `<div class="empty-history">${icon("history", 32)}<h2>まだ実行履歴はありません</h2>
      <p>テストを実行すると、結果がテストプロジェクトの runs フォルダーに保存されます。</p>${button("spec", "仕様書を開く", "book", "primary")}</div>`}
  </div>`;
}

async function loadHistory() {
  state.history = await api("runs");
}

// 実行中は記録を取り直し、変化があったときだけ描き直す。
async function poll() {
  state.live = await api("runs/current");
  if (running(state.live)) {
    draw(false);
    setTimeout(poll, 400);
    return;
  }
  await loadHistory();
  if (state.following && state.live?.scenario === state.scenario && !state.opened) {
    record = state.live;
    initialSelection(state.live);
  }
  draw(true);
  $("#announce").textContent = "実行結果　" + (state.live?.status ?? "");
}

async function startRun(scenario, mode, settings, groups) {
  try { await api("runs", { scenario, mode, settings, groups }); } catch (error) { return notify(error.message); }
  Object.assign(state, { tab: "spec", scenario, opened: null, following: true, selected: null, view: "after" });
  history.replaceState(null, "", "#" + scenario);
  $("#workspace").classList.remove("drawer");
  poll();
}

function openScenario(id) {
  if (id !== state.scenario) folderState.clear();
  Object.assign(state, { tab: "spec", scenario: id, opened: null, following: false });
  history.replaceState(null, "", "#" + id);
  $("#workspace").classList.remove("drawer");
  record = shown();
  initialSelection(record);
  draw(true);
}

function select(key) {
  if (busy()) return;
  const moving = state.view === "movie" && key !== "database";
  state.selected = key;
  state.view = key === "database" ? "database" : moving ? "movie" : "after";
  if (moving) seekTo(key);
  if (state.view === "database") {
    const comparison = databaseOf().comparison;
    Object.assign(state, { tableFilter: "all", rowFilter: "", differencesOnly: Boolean(comparison && differences(comparison)) });
  }
  draw(true);
}

// 中断を確かめている間は実行を止め、キャンセルしたら続ける。
function stopDialog() {
  const pausing = phase === "running";
  if (pausing) commands.pause();
  modal.addEventListener("close", () => { if (pausing && !stopping) commands.resume(); stopping = false; }, { once: true });
  openDialog("テストを中断しますか？", `<div class="dialog-body">
    <p>ここまでの結果を「中断」として履歴に残します。${phase === "waiting" ? "記録前の判定とコメントは保存されません。" : ""}</p></div>
    <div class="dialog-actions">${button("close", "キャンセル", "")}${button("end", "中断する", "stop", "danger")}</div>`);
}

function judge(verdict) {
  if (phase !== "waiting") return;
  const comment = $("#comment")?.value.trim() ?? "";
  api("runs/current/judgment", { target: record.waiting, passed: verdict === "ok", comment }).catch(error => notify(error.message));
}

let stopping = false;
const pauseToRead = () => { if (phase === "running" && record.mode === "guided") commands.pause(); };

const commands = {
  show: () => {
    $("#workspace").classList.remove("collapsed");
    $("#workspace").classList.add("drawer");
    $("#search").focus();
  },
  hide: () => {
    $("#workspace").classList.add("collapsed");
    $("#workspace").classList.remove("drawer");
    $(".show-catalog").focus();
  },
  clear: () => { $("#search").value = ""; renderTree(); $("#search").focus(); },
  spec: () => openScenario(state.scenario),
  history: async () => {
    Object.assign(state, { tab: "history", opened: null, following: false });
    history.replaceState(null, "", "#history");
    await loadHistory();
    draw(true);
  },
  groups: () => editGroups(rangesOf(record.calls.flatMap(c => c.steps.map(s => s.group)))),
  config: () => {
    draft = { levels: [...state.project.levels], paths: structuredClone(state.project.paths) };
    config();
  },
  defaults: () => {
    draft = { levels: [...state.project.defaults.levels], paths: structuredClone(state.project.defaults.paths) };
    config();
  },
  flow: () => openFlow(record.status ? state.selected : ""),
  close: () => modal.close(),
  // 伴走モードで使い方や仕様の詳細を開いたら、読んでいる間は実行を止める。
  detail: () => { pauseToRead(); info(); },
  help: () => { pauseToRead(); help(); },
  start: () => startRun(state.scenario, state.mode),
  // 再実行では記録時のモードと実行設定を使う。
  // 再実行は記録時のモード、実行設定、グループを使う（分類は現在の設定）。
  rerun: () => startRun(record.scenario, record.mode, record.calls.map(c => c.settings), record.calls.flatMap(c => c.steps.map(s => s.group))),
  stop: stopDialog,
  end: () => { stopping = true; modal.close(); api("runs/current/stop", {}); },
  pause: () => api("runs/current/pause", {}).catch(error => notify(error.message)),
  resume: () => api("runs/current/resume", {}).catch(error => notify(error.message)),
  export: () => {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([JSON.stringify(record, null, 2)], { type: "application/json" }));
    link.download = record.scenario + "-" + record.startedAt + ".json";
    link.click();
    URL.revokeObjectURL(link.href);
  },
  database: () => select("database"),
  failure: () => { state.view = "failure"; draw(true); },
  screen: () => {
    if ($("#viewer").classList.contains("enlarged")) commands.expand();
    select("step-" + rowOf("database").item.afterStep);
  },
  play: () => {
    if (state.view !== "movie") {
      state.view = "movie";
      seekTo(state.selected);
      renderPlayer();
    }
    if (movie.paused) movie.play(); else movie.pause();
  },
  prev: () => stepBy(-1),
  next: () => stepBy(1),
  expand: () => {
    const on = $("#viewer").classList.toggle("enlarged");
    const control = $(state.view === "database" ? '#database [data-action="expand"]' : '#transport [data-action="expand"]');
    control.title = control.ariaLabel = on ? "元の大きさに戻す" : "画面を拡大";
    control.innerHTML = icon(on ? "close" : "expand");
    $(".appbar").inert = $(".scenario-top").inert = $(".steps").inert = on;
    $("#catalog").inert = on || busy();
    if (on) control.focus();
  }
};

document.addEventListener("click", event => {
  const target = event.target.closest("button") ?? event.target.closest("#steps .step")?.querySelector("[data-key]") ??
    event.target.closest("#steps .verification-row")?.querySelector("[data-action=database]");
  if (!target || target.disabled) return;
  const data = target.dataset;
  if (data.verdict) return judge(data.verdict);
  if (data.record) {
    select(data.record);
    return resultDetail(data.record);
  }
  if (data.flow !== undefined) {
    if (modal.open) modal.close();
    return openFlow(data.flow);
  }
  if (data.action) {
    event.preventDefault();
    if (data.action === "database" && modal.open) modal.close();
    if (["add", "remove", "earlier", "later"].includes(data.action)) return editColumns(data.action, Number(data.col));
    return commands[data.action]();
  }
  if (data.folder) {
    if (!$("#search").value.trim()) {
      folderState.set(data.folder, target.getAttribute("aria-expanded") !== "true");
      renderTree();
      $(`[data-folder="${data.folder}"]`).focus();
    }
  } else if (data.scenario) {
    openScenario(data.scenario);
  } else if (data.run) {
    const opened = state.history.find(h => h.id === data.run);
    Object.assign(state, { tab: "history", opened, scenario: opened.scenario, following: false });
    record = opened;
    initialSelection(opened);
    draw(true);
  } else if (data.key) {
    select(data.key);
  } else if (data.view) {
    movie.pause();
    state.view = data.view;
    if (data.view === "movie") seekTo(state.selected);
    renderPlayer();
  }
});

$("#search").oninput = renderTree;
$("#actions").onchange = event => {
  if (event.target.id === "mode") {
    state.mode = event.target.value;
    draw(true);
    $("#mode").focus();
  }
};

document.addEventListener("keydown", event => {
  if (modal.open || event.ctrlKey || event.altKey || event.metaKey || $("#workspace").hidden) return;
  if (event.key === "Escape" && $("#viewer").classList.contains("enlarged")) return commands.expand();
  if (event.key === "Escape" && $("#workspace").classList.contains("drawer")) return commands.hide();
  if (event.target.closest("input, select, textarea")) return;
  if (event.key === "/" && !busy()) {
    event.preventDefault();
    commands.show();
  }
  if (event.target.closest("button, a") || busy() || state.view === "database") return;
  if (event.key === " " && phase === "read" && referenceOf(record.scenario)) {
    event.preventDefault();
    commands.play();
  }
  if (event.key === "ArrowRight") stepBy(1);
  if (event.key === "ArrowLeft") stepBy(-1);
});

// 番号の付いた手順を前後に移る。
// 前後の手順で移る行。番号の付いた手順と、画面を記録した呼び出しの間のアカウント切り替え。
function stepKeys() {
  const source = phase === "read" ? referenceOf(record.scenario) ?? record : record;
  return rows(source).filter(row => row.step || row.item.start != null).map(row => row.key);
}

function stepBy(delta) {
  const keys = stepKeys();
  const i = keys.indexOf(state.selected);
  if (i >= 0 && keys[i + delta]) select(keys[i + delta]);
}

async function start() {
  for (const mark of $$("[data-icon]")) mark.outerHTML = icon(mark.dataset.icon);
  state.project = await api("project");
  $("#projectTitle").textContent = state.project.title;
  const ids = state.project.scenarios.map(s => s.scenario);
  state.scenario = ids.includes(location.hash.slice(1)) ? location.hash.slice(1) : ids[0];
  state.live = await api("runs/current");
  await loadHistory();
  state.following = running(state.live) && state.live.scenario === state.scenario;
  record = shown();
  initialSelection(record);
  if (location.hash === "#history") return commands.history();
  draw(true);
  if (running(state.live)) poll();
}

start();
