var appRoot = document.getElementById('app');
var viewByRoute = new Map();
var navLinkByRoute = new Map();
var firstViewEl = null;
var activeViewEl = null;
var activeNavLinkEl = null;

function currentRoute(){
  var h = location.hash || '#/';
  return h.startsWith('#') ? h.slice(1) : '/';
}

function exitAllFullscreen(){
  document.querySelectorAll('.diagram-card.is-fullscreen').forEach(function(c){
    if (typeof c._exitFullscreen === 'function'){
      c._exitFullscreen();
    } else {
      c.classList.remove('is-fullscreen');
      var btn = c.querySelector('[data-action="fullscreen"]');
      if (btn) btn.textContent = '全画面';
    }
  });
  document.body.style.overflow = '';
}

function setTreeOpen(tree, open){
  if (!tree) return;
  tree.classList.toggle('is-open', open);
  var btn = tree.querySelector(':scope > .nav-row > [data-nav-toggle]');
  if (btn) btn.setAttribute('aria-expanded', open ? 'true' : 'false');
}

// 選んだ項目が見えるように外側の階層だけを開く。項目自身の下の階層は開閉ボタンでだけ開く
function expandAncestors(el){
  var cur = el ? el.parentElement : null;
  while (cur){
    if (cur.matches && cur.matches('[data-nav-tree]')){
      var ownRow = cur.querySelector(':scope > .nav-row');
      if (!(ownRow && ownRow.contains(el))) setTreeOpen(cur, true);
    }
    cur = cur.parentElement;
  }
}

function indexDom(root){
  viewByRoute.clear();
  navLinkByRoute.clear();
  firstViewEl = null;
  activeViewEl = null;
  activeNavLinkEl = null;
  var views = root.querySelectorAll('.view');
  for (var i = 0; i < views.length; i++){
    var v = views[i];
    if (i === 0) firstViewEl = v;
    var r = v.getAttribute('data-route');
    if (r !== null) viewByRoute.set(r, v);
  }
  var links = root.querySelectorAll('[data-nav-route]');
  for (var j = 0; j < links.length; j++){
    var a = links[j];
    var nr = a.getAttribute('data-nav-route');
    if (nr !== null) navLinkByRoute.set(nr, a);
  }
}

function applyRoute(preserveScroll){
  exitAllFullscreen();
  var route = currentRoute();
  var nextView = viewByRoute.get(route) || firstViewEl;
  if (activeViewEl && activeViewEl !== nextView){
    activeViewEl.classList.remove('is-active');
  }
  if (nextView){
    nextView.classList.add('is-active');
  }
  activeViewEl = nextView;

  var targetRoute = nextView ? nextView.getAttribute('data-route') : '/';
  var nextLink = (targetRoute !== null && navLinkByRoute.get(targetRoute)) || null;
  if (!nextLink && nextView){
    var fallbackRoute = nextView.getAttribute('data-parent-route');
    if (fallbackRoute) nextLink = navLinkByRoute.get(fallbackRoute) || null;
  }
  if (activeNavLinkEl && activeNavLinkEl !== nextLink){
    activeNavLinkEl.classList.remove('is-active');
  }
  if (nextLink){
    nextLink.classList.add('is-active');
    expandAncestors(nextLink);
  }
  activeNavLinkEl = nextLink;
  if (!preserveScroll) window.scrollTo(0, 0);
}

// 静的なイベント委譲（DOM 差し替えのたびに要素ごとのリスナーを張り直さない）
appRoot.addEventListener('click', function(e){
  var toggleBtn = e.target.closest('[data-nav-toggle]');
  if (toggleBtn){
    e.preventDefault();
    e.stopPropagation();
    var tree = toggleBtn.closest('[data-nav-tree]');
    if (tree) setTreeOpen(tree, !tree.classList.contains('is-open'));
    return;
  }

  // 表示中のページの項目をもう一度選ぶと、その下の階層を開閉する
  var navLink = e.target.closest('[data-nav-tree] > .nav-row > .nav-link');
  if (navLink && navLink.getAttribute('data-nav-route') === currentRoute()){
    e.preventDefault();
    var navTree = navLink.closest('[data-nav-tree]');
    if (navTree) setTreeOpen(navTree, !navTree.classList.contains('is-open'));
    return;
  }

  var tabBtn = e.target.closest('[data-tab-target]');
  if (tabBtn){
    var tg = tabBtn.closest('[data-tab-group]');
    if (tg){
      var target = tabBtn.getAttribute('data-tab-target');
      tg.querySelectorAll('[data-tab-target]').forEach(function(b){
        var on = b === tabBtn;
        b.classList.toggle('is-active', on);
        b.setAttribute('aria-selected', on ? 'true' : 'false');
      });
      tg.querySelectorAll('[data-tab-panel]').forEach(function(p){
        var on = p.getAttribute('data-tab-panel') === target;
        p.classList.toggle('is-active', on);
        p.hidden = !on;
      });
    }
    return;
  }

  var navEl = e.target.closest('[data-nav]');
  if (navEl){
    e.stopPropagation();
    exitAllFullscreen();
    location.hash = navEl.getAttribute('data-nav');
  }
});

appRoot.addEventListener('keydown', function(e){
  if (e.key !== 'Enter' && e.key !== ' ') return;
  var navEl = e.target.closest('[data-nav]');
  if (!navEl) return;
  e.preventDefault();
  e.stopPropagation();
  exitAllFullscreen();
  location.hash = navEl.getAttribute('data-nav');
});

function bindNavSearch(root){
  var searchInput = root.querySelector('[data-nav-search]');
  var nav = root.querySelector('[data-nav-list]');
  if (!searchInput || !nav) return;

  var subheadings = Array.prototype.slice.call(nav.querySelectorAll('.nav-subheading'));
  var leafNodes = Array.prototype.slice.call(nav.querySelectorAll('.nav-row, .nav-item-scenario'));
  var searchEntries = [];
  for (var i = 0; i < leafNodes.length; i++){
    var el = leafNodes[i];
    var link = el.matches('.nav-link') ? el : el.querySelector('.nav-link');
    if (link) searchEntries.push({ el: el, text: link.textContent.toLowerCase() });
  }
  var treesBottomUp = Array.prototype.slice.call(nav.querySelectorAll('[data-nav-tree]')).reverse().map(function(tree){
    return {
      tree: tree,
      ownRow: tree.querySelector(':scope > .nav-row'),
      branch: tree.querySelector(':scope > .nav-branch')
    };
  });

  searchInput.addEventListener('input', function(){
    var q = searchInput.value.trim().toLowerCase();
    if (!q){
      for (var i = 0; i < subheadings.length; i++) subheadings[i].hidden = false;
      for (var j = 0; j < searchEntries.length; j++) searchEntries[j].el.hidden = false;
      for (var k = 0; k < treesBottomUp.length; k++){
        treesBottomUp[k].tree.hidden = false;
        treesBottomUp[k].tree.classList.remove('is-search-open');
      }
      return;
    }
    for (var s = 0; s < subheadings.length; s++) subheadings[s].hidden = true;
    for (var e = 0; e < searchEntries.length; e++){
      var entry = searchEntries[e];
      entry.el.hidden = entry.text.indexOf(q) === -1;
    }
    for (var t = 0; t < treesBottomUp.length; t++){
      var item = treesBottomUp[t];
      var ownMatch = item.ownRow && !item.ownRow.hidden;
      var childMatch = false;
      if (item.branch){
        var children = item.branch.children;
        for (var c = 0; c < children.length; c++){
          if (!children[c].hidden){ childMatch = true; break; }
        }
      }
      if (childMatch && item.ownRow) item.ownRow.hidden = false;
      item.tree.hidden = !(ownMatch || childMatch);
      item.tree.classList.toggle('is-search-open', childMatch);
    }
  });
}

function bindInteractions(root){
  indexDom(root);
  bindNavSearch(root);

  root.querySelectorAll('[data-diagram]').forEach(function(card){
    var vp = card.querySelector('[data-viewport]');
    var stage = card.querySelector('[data-stage]');
    var label = card.querySelector('[data-zoom-label]');
    var fsBtn = card.querySelector('[data-action="fullscreen"]');
    var scale = 1, tx = 0, ty = 0, dragging = false, sx = 0, sy = 0;

    function apply(scaleChanged){
      stage.style.transform = 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')';
      if (scaleChanged) label.textContent = Math.round(scale * 100) + '%';
    }
    function zoomBy(factor, cx, cy){
      var next = Math.min(4, Math.max(0.3, scale * factor));
      var ratio = next / scale;
      tx = cx - (cx - tx) * ratio;
      ty = cy - (cy - ty) * ratio;
      scale = next;
      apply(true);
    }
    function reset(){ scale = 1; tx = 0; ty = 0; apply(true); }
    card._getViewState = function(){ return { scale: scale, tx: tx, ty: ty }; };
    card._setViewState = function(st){
      if (!st) return;
      scale = Math.min(4, Math.max(0.3, Number(st.scale) || 1));
      tx = Number(st.tx) || 0;
      ty = Number(st.ty) || 0;
      apply(true);
    };
    function toggleFs(force){
      var active = typeof force === 'boolean' ? force : !card.classList.contains('is-fullscreen');
      card.classList.toggle('is-fullscreen', active);
      fsBtn.textContent = active ? '通常表示' : '全画面';
      document.body.style.overflow = active ? 'hidden' : '';
      if (!active) reset();
    }
    card._exitFullscreen = function(){ toggleFs(false); };

    card.querySelector('[data-action="zoom-in"]').addEventListener('click', function(){
      var r = vp.getBoundingClientRect(); zoomBy(1.25, r.width / 2, r.height / 2);
    });
    card.querySelector('[data-action="zoom-out"]').addEventListener('click', function(){
      var r = vp.getBoundingClientRect(); zoomBy(0.8, r.width / 2, r.height / 2);
    });
    card.querySelector('[data-action="reset"]').addEventListener('click', reset);
    fsBtn.addEventListener('click', function(){ toggleFs(); });

    vp.addEventListener('wheel', function(e){
      if (!card.classList.contains('is-fullscreen') && !e.ctrlKey) return;
      e.preventDefault();
      var r = vp.getBoundingClientRect();
      zoomBy(e.deltaY < 0 ? 1.15 : 0.87, e.clientX - r.left, e.clientY - r.top);
    }, { passive: false });

    vp.addEventListener('pointerdown', function(e){
      if (e.button !== 0) return;
      if (e.target.closest('[data-nav]')) return;
      if (card.classList.contains('is-layout-edit') && e.target.closest('.cd-box[data-node-id]')) return;
      dragging = true; sx = e.clientX - tx; sy = e.clientY - ty;
      vp.classList.add('is-dragging');
      vp.setPointerCapture(e.pointerId);
    });
    vp.addEventListener('pointermove', function(e){
      if (!dragging) return;
      tx = e.clientX - sx; ty = e.clientY - sy; apply(false);
    });
    vp.addEventListener('pointerup', function(){ dragging = false; vp.classList.remove('is-dragging'); });
    vp.addEventListener('pointercancel', function(){ dragging = false; vp.classList.remove('is-dragging'); });
  });

  bindDevEditing(root);
}
