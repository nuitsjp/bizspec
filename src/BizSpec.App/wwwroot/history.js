// 実行履歴の一覧、削除、2件の比較。record などの共通の処理は run.js にある。
const filter = { scenario: "", status: "" };
let selected = new Set();
let compared = null;

const recordOf = id => api("records/" + encodeURIComponent(id));
const listed = () => state.history.filter(r => (!filter.scenario || r.scenario === filter.scenario) && (!filter.status || r.status === filter.status));

async function openHistory() {
  Object.assign(state, { tab: "history", opened: null, following: false });
  window.history.replaceState(null, "", "#history");
  compared = null;
  selected.clear();
  try { await loadHistory(); } catch (error) { notify(error.message); }
  draw(true);
}

async function openRecord(id) {
  let opened;
  try { opened = await recordOf(id); } catch (error) { return notify(error.message); }
  Object.assign(state, { tab: "history", opened, scenario: opened.scenario, following: false });
  initialSelection(opened);
  draw(true);
}

const statusBadge = status => `<strong class="badge ${statusKey[status] ?? ""}">${esc(status)}</strong>`;
const commitText = (commit, modified) => commit ? `<code title="${esc(commit)}">${esc(commit.slice(0, 7))}</code>${modified ? "（変更あり）" : ""}` : "—";

function historyPage() {
  const page = $("#history");
  if (compared) return comparePage(page);
  const list = listed();
  selected = new Set(list.map(r => r.id).filter(id => selected.has(id)));
  const options = (values, current) => values.map(([value, label]) => `<option value="${esc(value)}" ${value === current ? "selected" : ""}>${esc(label)}</option>`).join("");
  const tests = [...new Map(state.history.map(r => [r.scenario, r.title]))].sort(([a], [b]) => a < b ? -1 : 1);
  page.innerHTML = `<div class="history-inner">
    <div class="history-title"><h1>実行履歴</h1><span class="count">${list.length}件</span></div>
    <div class="history-tools">
      <label>テスト<select id="filterScenario">${options([["", "すべて"], ...tests.map(([id, title]) => [id, id + "　" + title])], filter.scenario)}</select></label>
      <label>結果<select id="filterStatus">${options([["", "すべて"], ...["合格", "不合格", "エラー", "中断"].map(s => [s, s])], filter.status)}</select></label>
      <div class="spacer"></div>
      <span id="selection"></span>
      ${button("compare", "2件を比較", "layers", "secondary")}${button("delete-selected", "削除", "trash", "secondary")}
    </div>
    ${list.length ? `<table class="records"><thead><tr>
      <th><input type="checkbox" id="selectAll" aria-label="表示中の記録をすべて選択"></th>
      <th>結果</th><th>テスト</th><th>終了日時</th><th>モード</th><th>実行者</th><th>コミット</th><th>停止した理由・不合格の手順</th></tr></thead><tbody>
      ${list.map(r => `<tr>
        <td><input type="checkbox" data-select="${esc(r.id)}" aria-label="${esc(r.scenario)} ${dateText(r.finishedAt)} を選択" ${selected.has(r.id) ? "checked" : ""}></td>
        <td>${statusBadge(r.status)}</td>
        <td><button class="record-link" data-run="${esc(r.id)}"><small>${esc(r.scenario)}</small>${esc(r.title)}</button></td>
        <td>${dateText(r.finishedAt)}</td><td>${r.mode === "guided" ? "伴走" : "自動"}</td><td>${esc(r.user ?? "—")}</td>
        <td>${commitText(r.commit, r.modified)}</td><td class="reason">${esc(r.reason ?? "")}</td></tr>`).join("")}
      </tbody></table>` : `<p class="empty">${state.history.length ? "条件に一致する記録はありません。" : "実行履歴はありません。"}</p>`}
  </div>`;
  showSelection();
}

function showSelection() {
  const list = listed();
  const chosen = list.filter(r => selected.has(r.id));
  $("#selection").textContent = chosen.length ? chosen.length + "件を選択中" : "";
  const compare = $('[data-action="compare"]');
  compare.disabled = chosen.length !== 2 || chosen[0].scenario !== chosen[1].scenario;
  compare.title = compare.disabled ? "同じテストの記録を2件選んでください。" : "";
  $('[data-action="delete-selected"]').disabled = !chosen.length;
  const all = $("#selectAll");
  if (!all) return;
  all.checked = chosen.length === list.length;
  all.indeterminate = chosen.length > 0 && !all.checked;
}

$("#history").onchange = event => {
  const { id, value, checked, dataset } = event.target;
  if (id === "filterScenario" || id === "filterStatus") {
    filter[id === "filterScenario" ? "scenario" : "status"] = value;
    historyPage();
    $("#" + id).focus();
  } else if (id === "selectAll" || dataset.select) {
    for (const box of id ? $$("[data-select]") : [event.target]) {
      box.checked = checked;
      if (checked) selected.add(box.dataset.select); else selected.delete(box.dataset.select);
    }
    showSelection();
  } else if (id === "onlyChanges") $("#history table.compare").classList.toggle("only-changes", checked);
};

function deleteDialog(ids) {
  openDialog("記録の削除", `<div class="dialog-body">
    <p>選択した ${ids.length}件の記録を、画像と動画を含めて削除します。結果の保存先を共有している場合は、ほかの利用者の履歴からも消えます。元に戻せません。</p>
    <p>仕様書には、残った記録のうち最新の結果を表示します。</p></div>
    <div class="dialog-actions">${button("close", "キャンセル", "")}<button class="danger" id="confirmDelete">${icon("trash", 16)}${ids.length}件を削除</button></div>`);
  $("#confirmDelete").onclick = async () => {
    $("#confirmDelete").disabled = true;
    let message = ids.length + "件の記録を削除しました";
    try { await api("records/delete", { ids }); } catch (error) { message = error.message; }
    modal.close();
    if (ids.includes(state.live?.id)) state.live = null;
    await openHistory();
    notify(message);
  };
}

// 比較する行。準備、手順、DB 照合、後処理を、位置と名前が同じもの同士で並べる。
function comparePage(page) {
  const [before, after] = compared;
  const line = (r, row) => ({
    key: row.key + row.item.title,
    name: row.step ? `手順 ${row.item.number}` : row.db ? "DB照合" : kindName[row.item.kind],
    title: row.item.title, call: r.calls[row.c],
    status: row.item.status === "ok" ? "合格" : row.item.status === "ng" ? "不合格" : row.item.enabled === false ? "省略" : "未実行",
    values: [
      ...(row.item.observations ?? []).map(o => `${o.name}　${o.actual}${matched(o) ? "" : `（期待値 ${o.expected}）`}`),
      ...(row.item.comparison ? row.item.comparison.tables.flatMap(t => t.rows.filter(d => d.kind !== "matched" || d.changed.length).map(d =>
        `${t.name} ${d.key}　${d.kind === "missing" ? "不足行" : d.kind === "extra" ? "余分な行" :
          d.changed.map(c => `${t.columns[c]} ${d.actual[c] ?? "NULL"}（期待値 ${d.expected[c] ?? "NULL"}）`).join("、")}`)) : []),
      ...(row.item.judgment ? [`目視判定　${row.item.judgment.passed ? "合格" : "不合格"}${row.item.judgment.comment ? "　" + row.item.judgment.comment : ""}`] : []),
      ...(row.item.error ? [row.item.error] : [])
    ]
  });
  const left = rows(before).map(row => line(before, row)), right = rows(after).map(row => line(after, row));
  const lines = right.map(b => [left.find(a => a.key === b.key), b]);
  left.forEach((a, i) => {
    if (right.some(b => b.key === a.key)) return;
    const previous = lines.findIndex(([x]) => x && x === left[i - 1]);
    lines.splice(previous + 1, 0, [a, undefined]);
  });
  const differs = ([a, b]) => !a || !b || a.status !== b.status || a.values.join("\n") !== b.values.join("\n");
  const changes = lines.filter(differs).length;
  const cell = item => !item ? '<td class="none">該当する手順なし</td>' :
    `<td><span class="${item.status === "不合格" ? "state ng" : item.status === "合格" ? "state ok" : "state"}">${item.status}</span>${item.values.map(v => `<p>${esc(v)}</p>`).join("")}</td>`;
  const fact = (name, value) => `<tr><th colspan="2">${name}</th><td>${value(before)}</td><td>${value(after)}</td></tr>`;
  page.innerHTML = `<div class="history-inner">
    <div class="history-title">${button("history-list", "実行履歴", "back")}<h1>${esc(after.scenario)}　${esc(after.title)}</h1></div>
    <div class="history-tools"><strong>相違 ${changes}件</strong><label class="check"><input type="checkbox" id="onlyChanges" ${changes ? "checked" : "disabled"}>相違のある行だけを表示</label></div>
    <table class="records compare ${changes ? "only-changes" : ""}">
      <thead><tr><th>区分</th><th>内容</th><th>${dateText(before.finishedAt)}</th><th>${dateText(after.finishedAt)}</th></tr></thead>
      <tbody class="facts">
        ${fact("結果", r => statusBadge(r.status) + (r.failure ? `<p>${esc(r.failure)}</p>` : ""))}
        ${fact("モード", r => modeLabel[r.mode])}
        ${fact("実行者", r => esc(r.environment?.user ?? "—"))}
        ${fact("コミット", r => commitText(r.environment?.commit, r.environment?.modified))}
        ${fact("テスト仕様", r => before.definitionFingerprint === after.definitionFingerprint ? "同じ" : r === before ? "変更前" : "変更後")}
      </tbody>
      <tbody>${lines.map(pair => {
        const item = pair[1] ?? pair[0];
        return `<tr class="${differs(pair) ? "differs" : "same"}"><th>${item.name}</th><th>${esc(item.title)}</th>${cell(pair[0])}${cell(pair[1])}</tr>`;
      }).join("")}</tbody>
    </table></div>`;
}

const historyCommands = {
  compare: async () => {
    try { compared = await Promise.all([...selected].map(recordOf)); } catch (error) { return notify(error.message); }
    compared.sort((a, b) => new Date(a.finishedAt) - new Date(b.finishedAt));
    historyPage();
  },
  "delete-selected": () => deleteDialog([...selected]),
  "history-list": () => { compared = null; historyPage(); }
};
