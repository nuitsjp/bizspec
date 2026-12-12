var isEditMode = false;
var pendingReload = false;
var snapshotSeq = 0;
var cachedFileVersions = {};
var clientId = (window.crypto && crypto.randomUUID) ? crypto.randomUUID() : ('c-' + Math.random().toString(36).slice(2) + '-' + Date.now());

function showToast(msg){
  var el = document.getElementById('toast');
  if (!el) return;
  el.textContent = msg;
  el.hidden = false;
  clearTimeout(el._timer);
  el._timer = setTimeout(function(){ el.hidden = true; }, 2400);
}

function findEditableSpan(root, file, path){
  var candidates = (root || document).querySelectorAll('.editable[data-edit-file]');
  var expectedPath = JSON.stringify(path || []);
  for (var i = 0; i < candidates.length; i++){
    var candidate = candidates[i];
    if (candidate.getAttribute('data-edit-file') !== file) continue;
    var rawPath = candidate.getAttribute('data-edit-path') || '[]';
    try {
      if (JSON.stringify(JSON.parse(rawPath)) === expectedPath) return candidate;
    } catch (_err) {}
  }
  return null;
}

function updateConflictNotice(wrap, latestValue, modelIsInvalid){
  if (!wrap) return;
  var notice = wrap.querySelector('.conflict-note');
  if (!notice){
    notice = document.createElement('span');
    notice.className = 'conflict-note';
    notice.setAttribute('role', 'status');
    wrap.insertBefore(notice, wrap.firstChild);
  }
  notice.textContent = modelIsInvalid
    ? '保存先の仕様に構造エラーがあります。入力は保持しています。エラーを直してから保存してください。'
    : '保存先の最新値: ' + (latestValue || '（空）') + '。入力内容を確認して保存してください。';
}

function refreshConflictState(file, path, wrap){
  var reqSeq = ++snapshotSeq;
  var saveButton = wrap ? wrap.querySelector('.save-btn') : null;
  if (saveButton) saveButton.disabled = true;
  if (wrap) wrap.setAttribute('aria-busy', 'true');
  fetch('/api/snapshot').then(function(r){ return r.json(); }).then(function(data){
    if (reqSeq !== snapshotSeq) return;
    if (saveButton) saveButton.disabled = false;
    if (wrap) wrap.setAttribute('aria-busy', 'false');
    renderErrors(data.errors || []);
    renderWarnings(data.warnings || []);
    renderInfos(data.infos || []);
    pendingReload = true;
    if (!data.ok || !data.appHtml){
      updateConflictNotice(wrap, '', true);
      showToast('競合しました。入力を保持しています。構造エラーを直してから保存してください');
      return;
    }

    var holder = document.createElement('div');
    holder.innerHTML = data.appHtml;
    var versions = JSON.parse(holder.querySelector('[data-file-versions]').dataset.fileVersions);
    var latest = findEditableSpan(holder, file, path);
    var latestValue = latest && latest.getAttribute('data-empty') !== '1' ? latest.textContent : '';
    if (latest) wrap._setServerValue(latestValue, versions[file]);
    updateConflictNotice(wrap, latestValue, !latest);
    showToast('競合しました。入力を保持しています。最新値を確認して保存してください');
  }).catch(function(){
    if (reqSeq !== snapshotSeq) return;
    if (saveButton) saveButton.disabled = false;
    if (wrap) wrap.setAttribute('aria-busy', 'false');
    pendingReload = true;
    updateConflictNotice(wrap, '', true);
    showToast('最新状態を取得できませんでした。入力は保持しています');
  });
}

function isEditingActive(){
  return !!document.querySelector('.inline-editor, .is-layout-edit');
}

window.addEventListener('beforeunload', function(e){
  if (!isEditingActive()) return;
  e.preventDefault();
  e.returnValue = true;
});

function syncFileVersionsFromDom(root){
  var holder = (root || document).querySelector('[data-file-versions]');
  if (!holder){ cachedFileVersions = {}; return; }
  try {
    cachedFileVersions = JSON.parse(holder.getAttribute('data-file-versions') || '{}');
  } catch (_err) {
    cachedFileVersions = {};
  }
}

function fileVersion(file){
  return Object.prototype.hasOwnProperty.call(cachedFileVersions, file) ? cachedFileVersions[file] : 'missing';
}

function setFileVersion(file, version){
  if (!version) return;
  cachedFileVersions[file] = version;
}

function escapeHtml(s){
  return String(s || '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function syncEditModeUI(){
  document.body.classList.toggle('is-edit-mode', isEditMode);
  document.querySelectorAll('.editable').forEach(function(el){
    if (isEditMode){
      el.tabIndex = 0;
      el.setAttribute('role', 'button');
      if (el.hasAttribute('data-empty')) el.setAttribute('aria-label', '未入力の文言を編集');
    } else {
      el.removeAttribute('tabindex');
      el.removeAttribute('role');
      el.removeAttribute('aria-label');
    }
  });
  document.querySelectorAll('[data-edit-toggle]').forEach(function(btn){
    btn.textContent = isEditMode ? '文言編集モード：ON' : '文言編集モード：OFF';
    btn.classList.toggle('is-on', isEditMode);
    btn.setAttribute('aria-pressed', isEditMode ? 'true' : 'false');
  });
}

function escapeAttr(s){
  return escapeHtml(s).replace(/"/g, '&quot;');
}

function focusAnchor(anchor){
  if (!anchor || !activeViewEl) return;
  var targets = activeViewEl.querySelectorAll('[data-anchor]');
  var target = null;
  for (var i = 0; i < targets.length; i++){
    if (targets[i].getAttribute('data-anchor') === anchor){ target = targets[i]; break; }
  }
  if (!target) return;
  var details = target.tagName === 'DETAILS' ? target : target.closest('details');
  while (details){
    details.open = true;
    details = details.parentElement ? details.parentElement.closest('details') : null;
  }
  target.scrollIntoView({ behavior: 'smooth', block: 'center' });
  target.classList.remove('is-focus-flash');
  void target.offsetWidth;
  target.classList.add('is-focus-flash');
  clearTimeout(target._flashTimer);
  target._flashTimer = setTimeout(function(){ target.classList.remove('is-focus-flash'); }, 2200);
}

function formatDiagnosticItems(list, showSource){
  return list.map(function(e){
    var head = '';
    if (e.route){
      var label = e.label || e.route;
      var anchorAttr = e.anchor ? (' data-diag-anchor="' + escapeAttr(e.anchor) + '"') : '';
      head = '<a class="diag-link" href="#' + escapeAttr(e.route) + '"' + anchorAttr + '>' + escapeHtml(label) + '</a>';
    } else if (e.label){
      head = '<b>' + escapeHtml(e.label) + '</b>';
    } else if (showSource && e.filePath){
      var loc = e.element ? (e.filePath + ' (' + e.element + ')') : e.filePath;
      head = '<b>' + escapeHtml(loc) + '</b>';
    }
    var src = '';
    if (showSource && e.filePath && (e.route || e.label)){
      var srcText = e.element ? (e.filePath + ' (' + e.element + ')') : e.filePath;
      src = ' <code class="diag-src">' + escapeHtml(srcText) + '</code>';
    }
    var sep = head ? '：' : '';
    return '<li>' + head + sep + escapeHtml(e.message) + src + '</li>';
  }).join('');
}

function renderErrors(errors){
  var banner = document.getElementById('error-banner');
  if (!banner) return;
  if (!errors || errors.length === 0){ banner.hidden = true; banner.innerHTML = ''; return; }
  banner.innerHTML = '<h4>構造エラーが検出されました（直前の図を表示しています）</h4><ul>' + formatDiagnosticItems(errors, true) + '</ul>';
  banner.hidden = false;
}

function renderWarnings(warnings){
  var banner = document.getElementById('warning-banner');
  if (!banner) return;
  if (!warnings || warnings.length === 0){ banner.hidden = true; banner.innerHTML = ''; return; }
  banner.innerHTML = '<h4>警告（' + warnings.length + '件）</h4><ul>' + formatDiagnosticItems(warnings, false) + '</ul>';
  banner.hidden = false;
}

function renderInfos(infos){
  var banner = document.getElementById('info-banner');
  if (!banner) return;
  if (!infos || infos.length === 0){ banner.hidden = true; banner.innerHTML = ''; return; }
  var prevDetails = banner.querySelector('details');
  var openAttr = prevDetails && prevDetails.open ? ' open' : '';
  banner.innerHTML = '<details' + openAttr + '><summary>情報（' + infos.length + '件）</summary><ul>' + formatDiagnosticItems(infos, false) + '</ul></details>';
  banner.hidden = false;
}

(function bindBannerNavigation(){
  var stack = document.querySelector('.banner-stack');
  if (!stack) return;
  stack.addEventListener('click', function(e){
    var link = e.target.closest('a.diag-link');
    if (!link) return;
    var href = link.getAttribute('href') || '';
    var anchor = link.getAttribute('data-diag-anchor') || '';
    if (!href.startsWith('#')) return;
    e.preventDefault();
    var targetRoute = href.slice(1);
    if (currentRoute() !== targetRoute){
      location.hash = href;
    } else {
      applyRoute(true);
    }
    if (anchor){
      requestAnimationFrame(function(){ focusAnchor(anchor); });
    }
  });
})();

function flushPendingReload(){
  if (pendingReload && !isEditingActive()){
    refreshSnapshot(function(){ showToast('仕様の変更を反映しました'); });
  }
}

function refreshSnapshot(onUpdated){
  if (isEditingActive()){ pendingReload = true; return false; }
  var reqSeq = ++snapshotSeq;
  var activeTabBtn = document.querySelector('.view.is-active [data-tab-group] .tab-btn.is-active');
  var activeTabKey = activeTabBtn ? activeTabBtn.getAttribute('data-tab-key') : null;
  var activeTabTarget = activeTabBtn ? activeTabBtn.getAttribute('data-tab-target') : null;
  var allTrees = document.querySelectorAll('[data-nav-tree]');
  var hadNavTrees = allTrees.length > 0;
  var openTrees = new Set();
  allTrees.forEach(function(t){
    if (t.classList.contains('is-open')) openTrees.add(t.getAttribute('data-nav-tree'));
  });
  var searchEl = document.querySelector('[data-nav-search]');
  var searchValue = searchEl ? searchEl.value : '';
  var openDetails = new Set();
  document.querySelectorAll('.view.is-active details.ref-fold').forEach(function(d, idx){
    if (d.open) openDetails.add(idx);
  });
  var diagramStates = [];
  document.querySelectorAll('.view.is-active [data-diagram]').forEach(function(card, idx){
    if (typeof card._getViewState === 'function'){
      var st = card._getViewState();
      if (st && (st.scale !== 1 || st.tx !== 0 || st.ty !== 0)){
        diagramStates.push({ idx: idx, viewKey: card.getAttribute('data-layout-view') || '', state: st });
      }
    }
  });
  fetch('/api/snapshot').then(function(r){ return r.json(); }).then(function(data){
    if (reqSeq !== snapshotSeq) return;
    if (isEditingActive()){ pendingReload = true; return; }
    pendingReload = false;
    renderErrors(data.errors || []);
    renderWarnings(data.warnings || []);
    renderInfos(data.infos || []);
    if (data.ok && data.appHtml){
      var scrollY = window.scrollY;
      exitAllFullscreen();
      appRoot.innerHTML = data.appHtml;
      if (hadNavTrees){
        appRoot.querySelectorAll('[data-nav-tree]').forEach(function(t){
          var isOpen = openTrees.has(t.getAttribute('data-nav-tree'));
          t.classList.toggle('is-open', isOpen);
          var btn = t.querySelector(':scope > .nav-row > [data-nav-toggle]');
          if (btn) btn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');
        });
      }
      bindInteractions(appRoot);
      applyRoute(true);
      var restoredTab = null;
      if (activeTabKey){
        appRoot.querySelectorAll('.view.is-active [data-tab-group] [data-tab-key]').forEach(function(b){
          if (!restoredTab && b.getAttribute('data-tab-key') === activeTabKey) restoredTab = b;
        });
      }
      if (!restoredTab && activeTabTarget){
        appRoot.querySelectorAll('.view.is-active [data-tab-group] [data-tab-target]').forEach(function(b){
          if (!restoredTab && b.getAttribute('data-tab-target') === activeTabTarget) restoredTab = b;
        });
      }
      if (restoredTab) restoredTab.click();
      if (searchValue){
        var newSearch = appRoot.querySelector('[data-nav-search]');
        if (newSearch){
          newSearch.value = searchValue;
          newSearch.dispatchEvent(new Event('input'));
        }
      }
      if (openDetails.size > 0){
        appRoot.querySelectorAll('.view.is-active details.ref-fold').forEach(function(d, idx){
          if (openDetails.has(idx)) d.open = true;
        });
      }
      if (diagramStates.length > 0){
        var newCards = appRoot.querySelectorAll('.view.is-active [data-diagram]');
        diagramStates.forEach(function(entry){
          var targetCard = null;
          if (entry.viewKey){
            newCards.forEach(function(c){
              if (!targetCard && c.getAttribute('data-layout-view') === entry.viewKey) targetCard = c;
            });
          }
          if (!targetCard && entry.idx < newCards.length) targetCard = newCards[entry.idx];
          if (targetCard && typeof targetCard._setViewState === 'function'){
            targetCard._setViewState(entry.state);
          }
        });
      }
      syncEditModeUI();
      window.scrollTo(0, scrollY);
      if (typeof onUpdated === 'function') onUpdated();
    }
  }).catch(function(){});
  return true;
}

function bindLayoutEditing(root){
  root.querySelectorAll('[data-layout-view]').forEach(function(card){
    var viewKey = card.getAttribute('data-layout-view');
    var viewLabel = card.getAttribute('data-layout-label') || viewKey;
    var toggleBtn = card.querySelector('[data-layout-toggle]');
    var saveBtn = card.querySelector('[data-layout-save]');
    var resetBtn = card.querySelector('[data-layout-reset]');
    var svg = card.querySelector('svg[data-cd-view]');
    if (!toggleBtn || !svg) return;
    var editing = false;
    var busy = false;
    var offsets = {};
    var layoutVersion = fileVersion('layouts/class-diagram.yaml');
    async function compareLayout(){
      pendingReload = true;
      setBusy(true);
      try {
        var snapshot = await (await fetch('/api/snapshot')).json();
        if (!snapshot.ok) throw new Error();
        var holder = document.createElement('div');
        holder.innerHTML = snapshot.appHtml;
        var fresh = Array.from(holder.querySelectorAll('[data-layout-view]')).find(function(c){
          return c.dataset.layoutView === viewKey;
        });
        var latest = fresh && fresh.querySelector('svg[data-cd-view]');
        if (!latest) throw new Error();
        var versions = JSON.parse(holder.querySelector('[data-file-versions]').dataset.fileVersions);
        layoutVersion = versions['layouts/class-diagram.yaml'] || 'missing';
        var preview = card.querySelector('.layout-conflict') || document.createElement('details');
        preview.className = 'layout-conflict';
        var summary = document.createElement('summary');
        summary.textContent = '別の編集者が保存した配置です。編集中の配置と比較し、上書きする場合だけ再度保存してください。';
        latest.inert = true;
        preview.replaceChildren(summary, latest);
        preview.open = true;
        card.querySelector('.diagram-frame-bar').after(preview);
        showToast('配置が競合しました。編集中の位置を保持しています');
      } catch (error) {
        showToast('最新の配置を取得できませんでした。編集中の位置を保持しています');
      } finally {
        setBusy(false);
      }
    }
    var reusablePt = svg.createSVGPoint();

    function syncLayoutUI(){
      card.classList.toggle('is-layout-edit', editing);
      toggleBtn.textContent = editing ? 'レイアウト編集：ON' : 'レイアウト編集：OFF';
      toggleBtn.classList.toggle('is-on', editing);
      toggleBtn.setAttribute('aria-pressed', editing ? 'true' : 'false');
      if (saveBtn) saveBtn.hidden = !editing;
      if (resetBtn) resetBtn.hidden = !editing;
    }
    function setBusy(flag){
      busy = flag;
      if (saveBtn) saveBtn.disabled = flag;
      if (resetBtn) resetBtn.disabled = flag;
      toggleBtn.disabled = flag;
      card.setAttribute('aria-busy', flag ? 'true' : 'false');
    }
    function resetOffsets(){
      offsets = {};
      svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
        box.removeAttribute('transform');
      });
    }

    toggleBtn.addEventListener('click', function(){
      if (busy) return;
      if (!editing && isEditingActive()){
        showToast('編集中の内容を保存または取り消してから配置を変更してください');
        return;
      }
      if (editing && Object.keys(offsets).length && !confirm('保存していない配置を破棄しますか？')) return;
      editing = !editing;
      if (!editing){
        resetOffsets();
        card.querySelector('.layout-conflict')?.remove();
      }
      syncLayoutUI();
      showToast(editing ? 'レイアウト編集 ON：クラスをドラッグして配置し「配置を保存」を押してください' : 'レイアウト編集 OFF');
      if (!editing) flushPendingReload();
    });

    svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
      var nodeId = box.getAttribute('data-node-id');
      var baseX = parseFloat(box.getAttribute('data-x') || '0');
      var baseY = parseFloat(box.getAttribute('data-y') || '0');
      var dragState = null;

      box.addEventListener('pointerdown', function(e){
        if (!editing || busy || e.button !== 0) return;
        e.stopPropagation();
        var ctm = svg.getScreenCTM();
        if (!ctm) return;
        var inv;
        try { inv = ctm.inverse(); } catch (_err) { return; }
        reusablePt.x = e.clientX; reusablePt.y = e.clientY;
        var svgPt = reusablePt.matrixTransform(inv);
        var cur = offsets[nodeId] || { dx: 0, dy: 0 };
        dragState = { startSvgX: svgPt.x, startSvgY: svgPt.y, origDx: cur.dx, origDy: cur.dy, inv: inv };
        box.classList.add('is-dragging-box');
        box.setPointerCapture(e.pointerId);
      });

      box.addEventListener('pointermove', function(e){
        if (!dragState) return;
        e.stopPropagation();
        reusablePt.x = e.clientX; reusablePt.y = e.clientY;
        var svgPt = reusablePt.matrixTransform(dragState.inv);
        var rawDx = dragState.origDx + (svgPt.x - dragState.startSvgX);
        var rawDy = dragState.origDy + (svgPt.y - dragState.startSvgY);
        var snapX = Math.max(20, Math.round((baseX + rawDx) / 10) * 10);
        var snapY = Math.max(50, Math.round((baseY + rawDy) / 10) * 10);
        var dx = snapX - baseX;
        var dy = snapY - baseY;
        var prev = offsets[nodeId];
        if (prev && prev.dx === dx && prev.dy === dy) return;
        offsets[nodeId] = { dx: dx, dy: dy };
        box.setAttribute('transform', 'translate(' + dx + ',' + dy + ')');
      });

      function endDrag(){
        if (!dragState) return;
        dragState = null;
        box.classList.remove('is-dragging-box');
      }
      box.addEventListener('pointerup', endDrag);
      box.addEventListener('pointercancel', endDrag);
    });

    if (saveBtn){
      saveBtn.addEventListener('click', function(){
        if (busy) return;
        var nodes = {};
        svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
          var id = box.getAttribute('data-node-id');
          var bx = parseFloat(box.getAttribute('data-x') || '0');
          var by = parseFloat(box.getAttribute('data-y') || '0');
          var off = offsets[id] || { dx: 0, dy: 0 };
          nodes[id] = { x: Math.round(bx + off.dx), y: Math.round(by + off.dy) };
        });
        setBusy(true);
        showToast('クラス図の配置を保存中です');
        fetch('/api/layout/class-diagram', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
          body: JSON.stringify({ view: viewKey, nodes: nodes, reset: false, expectedVersion: layoutVersion })
        }).then(function(r){ return r.json(); }).then(function(res){
          setBusy(false);
          if (!res.ok){
            showToast(res.conflict ? '配置の競合です。最新の配置を確認してください' : 'クラス図の配置を保存できませんでした');
            if (res.conflict) compareLayout();
            else alert('レイアウト保存エラー: ' + (res.error || '不明なエラー'));
          } else {
            setFileVersion('layouts/class-diagram.yaml', res.version);
            editing = false;
            resetOffsets();
            syncLayoutUI();
            showToast('クラス図の配置を保存しました');
            refreshSnapshot();
          }
        }).catch(function(err){
          setBusy(false);
          showToast('クラス図の配置を保存できませんでした');
          alert('通信エラー: ' + err);
        });
      });
    }

    if (resetBtn){
      resetBtn.addEventListener('click', function(){
        if (busy) return;
        if (!confirm('「' + viewLabel + '」の手動配置を削除して自動レイアウトへ戻しますか？')) return;
        setBusy(true);
        showToast('クラス図の配置を保存中です');
        fetch('/api/layout/class-diagram', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
          body: JSON.stringify({ view: viewKey, nodes: {}, reset: true, expectedVersion: layoutVersion })
        }).then(function(r){ return r.json(); }).then(function(res){
          setBusy(false);
          if (!res.ok){
            showToast(res.conflict ? '配置の競合です。最新の配置を確認してください' : 'クラス図の配置を保存できませんでした');
            if (res.conflict) compareLayout();
            else alert('リセットエラー: ' + (res.error || '不明なエラー'));
          } else {
            setFileVersion('layouts/class-diagram.yaml', res.version);
            editing = false;
            resetOffsets();
            syncLayoutUI();
            showToast('自動レイアウトへ戻しました');
            refreshSnapshot();
          }
        }).catch(function(err){
          setBusy(false);
          showToast('クラス図の配置を保存できませんでした');
          alert('通信エラー: ' + err);
        });
      });
    }
  });
}

function openInlineEditor(span){
  if (isEditingActive()){
    showToast('編集中の内容を保存または取り消してから、次の項目を編集してください');
    return;
  }
  var isEmpty = span.getAttribute('data-empty') === '1';
  var original = isEmpty ? '' : span.textContent;
  var file = span.getAttribute('data-edit-file');
  var editPath = JSON.parse(span.getAttribute('data-edit-path'));
  var expectedVersion = fileVersion(file);
  var isLong = original.length > 48 || original.includes('\n');
  var wrap = document.createElement('span');
  wrap.className = 'inline-editor';
  wrap.setAttribute('aria-busy', 'false');
  var input = document.createElement(isLong ? 'textarea' : 'input');
  if (!isLong) input.type = 'text';
  else input.rows = Math.max(3, Math.min(8, original.split('\n').length + 1));
  input.value = original;
  input.setAttribute('aria-label', '文言を編集');
  var save = document.createElement('button');
  save.type = 'button'; save.className = 'save-btn'; save.textContent = '保存';
  var cancel = document.createElement('button');
  cancel.type = 'button'; cancel.textContent = '取消';
  wrap.append(input, save, cancel);
  wrap.addEventListener('click', function(ev){ ev.stopPropagation(); });
  span.textContent = '';
  span.classList.remove('is-empty');
  span.appendChild(wrap);
  input.focus();
  function restore(val, skipFlush){
    span.textContent = val;
    span.setAttribute('role', 'button');
    span.tabIndex = 0;
    span.focus({ preventScroll: true });
    if (!val){ span.classList.add('is-empty'); span.setAttribute('data-empty', '1'); }
    else { span.classList.remove('is-empty'); span.removeAttribute('data-empty'); }
    if (!skipFlush) flushPendingReload();
  }
  wrap._setServerValue = function(value, version){ original = value; expectedVersion = version; };
  function commit(ev){
    if (ev) ev.stopPropagation();
    if (save.disabled) return;
    var next = input.value;
    if (next === original){ restore(original, false); return; }
    input.readOnly = cancel.disabled = save.disabled = true;
    wrap.setAttribute('aria-busy', 'true');
    showToast('文言を保存中です');
    fetch('/api/edit', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
      body: JSON.stringify({ file: file, path: editPath, value: next, expectedVersion: expectedVersion })
    }).then(function(r){ return r.json(); }).then(function(res){
      if (!res.ok){
        input.readOnly = cancel.disabled = save.disabled = false;
        wrap.setAttribute('aria-busy', 'false');
        showToast(res.conflict ? '競合しました。入力を保持しています。最新値を確認してください' : '文言を保存できませんでした');
        if (!res.conflict) alert('文言を保存できませんでした: ' + (res.error || '不明なエラー'));
        if (res.conflict){
          refreshConflictState(file, editPath, wrap);
        } else {
          input.focus();
        }
      } else {
        setFileVersion(file, res.version);
        wrap.setAttribute('aria-busy', 'false');
        restore(next, true);
        showToast('文言を保存しました');
        if (isEditingActive()){
          pendingReload = true;
        } else {
          refreshSnapshot();
        }
      }
    }).catch(function(err){
      input.readOnly = cancel.disabled = save.disabled = false;
      wrap.setAttribute('aria-busy', 'false');
      showToast('文言を保存できませんでした');
      alert('通信エラー: ' + err);
      input.focus();
    });
  }
  save.addEventListener('click', commit);
  cancel.addEventListener('click', function(ev){ ev.stopPropagation(); restore(original, false); });
  input.addEventListener('keydown', function(ev){
    if (cancel.disabled || ev.isComposing || ev.keyCode === 229) return;
    if (ev.key === 'Escape'){ ev.stopPropagation(); restore(original, false); }
    else if (ev.key === 'Enter' && (!isLong || ev.ctrlKey)){ ev.preventDefault(); ev.stopPropagation(); commit(); }
  });
}

// 開発モード用イベント委譲（大量の .editable ごとにリスナーを張らない）
appRoot.addEventListener('click', function(e){
  var toggleBtn = e.target.closest('[data-edit-toggle]');
  if (toggleBtn){
    var editor = document.querySelector('.inline-editor');
    if (editor){
      var route = editor.closest('[data-route]');
      if (route) location.hash = '#' + route.dataset.route;
      editor.querySelector('input,textarea').focus();
      showToast('入力を保持しています。保存または取消を選んでください');
      return;
    }
    isEditMode = !isEditMode;
    syncEditModeUI();
    showToast(isEditMode ? '文言編集モード ON：点線下線の文言をクリックして編集できます' : '文言編集モード OFF（閲覧モード）');
    return;
  }
  if (!isEditMode) return;
  if (e.target.closest('.inline-editor')) return;
  var span = e.target.closest('.editable');
  if (!span) return;
  e.preventDefault();
  e.stopPropagation();
  openInlineEditor(span);
});

appRoot.addEventListener('keydown', function(e){
  if (!isEditMode || !e.target.matches('.editable') || !['Enter', ' '].includes(e.key)) return;
  e.preventDefault();
  openInlineEditor(e.target);
});

function bindDevEditing(root){
  syncFileVersionsFromDom(root);
  bindLayoutEditing(root);
  syncEditModeUI();
}

// 初期表示時のエラー・警告は HTML に埋め込んだデータから即座に表示する（追加の /api/snapshot を省略）
(function initDiagnostics(){
  var holder = document.querySelector('[data-initial-diagnostics]');
  if (!holder) return;
  try {
    var data = JSON.parse(holder.getAttribute('data-initial-diagnostics') || '{}');
    renderErrors(data.errors || []);
    renderWarnings(data.warnings || []);
    renderInfos(data.infos || []);
  } catch (_err) {}
})();

var es = new EventSource('/events?clientId=' + encodeURIComponent(clientId));
es.onopen = function(){
  document.querySelectorAll('[data-dev-status]').forEach(function(el){ el.textContent = '● ライブ反映中'; });
};
es.onerror = function(){
  document.querySelectorAll('[data-dev-status]').forEach(function(el){ el.textContent = '● 再接続中...'; });
};
es.addEventListener('reload', function(ev){
  try {
    var payload = ev && ev.data ? JSON.parse(ev.data) : null;
    if (payload && payload.sourceClient === clientId) return;
  } catch (_err) {}
  if (isEditingActive()){
    pendingReload = true;
    showToast('仕様が変更されました。編集中・保存中の入力は保持しています。編集を終えると反映します');
    return;
  }
  refreshSnapshot(function(){ showToast('仕様の変更を反映しました'); });
});
