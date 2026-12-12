import { editing as draft, getSnapshot, parseMarkup, fileVersion, flushPendingReload, clientId, showStatus, showToast, refreshSnapshot } from "./sync";
import { pageContent } from "./pages";

const bound = new WeakSet<HTMLElement>();
export function bindLayoutEditing(root: HTMLElement){
  root.querySelectorAll<HTMLElement>('[data-layout-view]').forEach(function(card){
    const viewKey = card.dataset.layoutView!;
    let viewLabel = card.getAttribute('data-layout-label') || viewKey;
    const toggleBtn = card.querySelector<HTMLButtonElement>('[data-layout-toggle]')!;
    let saveBtn = card.querySelector<HTMLButtonElement>('[data-layout-save]');
    let resetBtn = card.querySelector<HTMLButtonElement>('[data-layout-reset]');
    const svg = card.querySelector<SVGSVGElement>('svg[data-cd-view]')!;
    if (!toggleBtn || !svg || bound.has(card)) return;
    bound.add(card);
    let editing = false;
    let busy = false;
    let offsets: Record<string,{dx:number;dy:number}> = {};
    let layoutVersion: string;
    async function compareLayout(){

      setBusy(true);
      try {
        const snapshot = await getSnapshot();
        if (!snapshot.ok) throw new Error();
        const holder = parseMarkup(snapshot);
        const page = pageContent(holder.querySelector<HTMLElement>('[data-route="/business/objects"]')!);
        const fresh = [...page.querySelectorAll<HTMLElement>('[data-layout-view]')].find(c => c.dataset.layoutView === viewKey);
        const latest = fresh?.querySelector<SVGSVGElement>('svg[data-cd-view]');
        if (!latest) throw new Error();
        let versions = JSON.parse(holder.querySelector<HTMLElement>('[data-file-versions]')!.dataset.fileVersions!);
        layoutVersion = versions['layouts/class-diagram.yaml'] || 'missing';
        let preview = card.querySelector<HTMLDetailsElement>('.layout-conflict') || document.createElement('details');
        preview.className = 'layout-conflict';
        let summary = document.createElement('summary');
        summary.textContent = '別の編集者が保存した配置です。編集中の配置と比較し、上書きする場合だけ再度保存してください。';
        latest.setAttribute("inert","");
        preview.replaceChildren(summary, latest);
        preview.open = true;
        card.querySelector('.diagram-frame-bar')!.after(preview);
        showToast('配置が競合しました。編集中の位置を保持しています');
      } catch (error) {
        showToast('最新の配置を取得できませんでした。編集中の位置を保持しています');
      } finally {
        setBusy(false);
      }
    }
    let reusablePt = svg.createSVGPoint();

    function syncLayoutUI(){
      card.classList.toggle('is-layout-edit', editing);
      toggleBtn.textContent = editing ? 'レイアウト編集：ON' : 'レイアウト編集：OFF';
      toggleBtn.classList.toggle('is-on', editing);
      toggleBtn.setAttribute('aria-pressed', editing ? 'true' : 'false');
      if (saveBtn) saveBtn.hidden = !editing;
      if (resetBtn) resetBtn.hidden = !editing;
    }
    function setBusy(flag: boolean){
      busy = flag;
      if (saveBtn) saveBtn.disabled = flag;
      if (resetBtn) resetBtn.disabled = flag;
      toggleBtn.disabled = flag;
      card.setAttribute('aria-busy', flag ? 'true' : 'false');
      showStatus();
    }
    function resetOffsets(){
      offsets = {};
      svg.querySelectorAll<SVGGElement>('.cd-box[data-node-id]').forEach(function(box){
        box.removeAttribute('transform');
      });
    }

    toggleBtn.addEventListener('click', function(){
      if (busy) return;
      if (!editing && draft()){
        showToast('編集中の内容を保存または取り消してから配置を変更してください');
        return;
      }
      if (editing && Object.keys(offsets).length && !confirm('保存していない配置を破棄しますか？')) return;
      editing = !editing;
      if (editing) layoutVersion = fileVersion('layouts/class-diagram.yaml');
      if (!editing){
        resetOffsets();
        card.querySelector('.layout-conflict')?.remove();
      }
      syncLayoutUI();
      showStatus();
      showToast(editing ? 'レイアウト編集 ON：クラスをドラッグして配置し「配置を保存」を押してください' : 'レイアウト編集 OFF');
      if (!editing) flushPendingReload();
    });

    svg.querySelectorAll<SVGGElement>('.cd-box[data-node-id]').forEach(function(box){
      let nodeId = box.dataset.nodeId!;
      let baseX = parseFloat(box.getAttribute('data-x') || '0');
      let baseY = parseFloat(box.getAttribute('data-y') || '0');
      let dragState: {startSvgX:number;startSvgY:number;origDx:number;origDy:number;inv:DOMMatrix} | null = null;

      box.addEventListener('keydown', e => {
        if (!editing || busy) return;
        const move: Record<string, [number, number]> = {ArrowLeft:[-10,0], ArrowRight:[10,0], ArrowUp:[0,-10], ArrowDown:[0,10]};
        const delta = move[e.key];
        if (!delta) return;
        e.preventDefault();
        e.stopPropagation();
        const old = offsets[nodeId] ?? {dx:0,dy:0};
        const dx = Math.max(20-baseX, old.dx + delta[0]);
        const dy = Math.max(50-baseY, old.dy + delta[1]);
        offsets[nodeId] = { dx, dy };
        box.setAttribute("transform", "translate(" + dx + "," + dy + ")");
      });
      box.addEventListener('pointerdown', function(e){
        if (!editing || busy || e.button !== 0) return;
        e.stopPropagation();
        let ctm = svg.getScreenCTM();
        if (!ctm) return;
        let inv;
        try { inv = ctm.inverse(); } catch (_err) { return; }
        reusablePt.x = e.clientX; reusablePt.y = e.clientY;
        let svgPt = reusablePt.matrixTransform(inv);
        let cur = offsets[nodeId] || { dx: 0, dy: 0 };
        dragState = { startSvgX: svgPt.x, startSvgY: svgPt.y, origDx: cur.dx, origDy: cur.dy, inv: inv };
        box.classList.add('is-dragging-box');
        box.setPointerCapture(e.pointerId);
      });

      box.addEventListener('pointermove', function(e){
        if (!dragState) return;
        e.stopPropagation();
        reusablePt.x = e.clientX; reusablePt.y = e.clientY;
        let svgPt = reusablePt.matrixTransform(dragState.inv);
        let rawDx = dragState.origDx + (svgPt.x - dragState.startSvgX);
        let rawDy = dragState.origDy + (svgPt.y - dragState.startSvgY);
        let snapX = Math.max(20, Math.round((baseX + rawDx) / 10) * 10);
        let snapY = Math.max(50, Math.round((baseY + rawDy) / 10) * 10);
        let dx = snapX - baseX;
        let dy = snapY - baseY;
        let prev = offsets[nodeId];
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
        const nodes: Record<string, {x:number;y:number}> = {};
        svg.querySelectorAll<SVGGElement>('.cd-box[data-node-id]').forEach(function(box){
          let id = box.dataset.nodeId!;
          let bx = parseFloat(box.getAttribute('data-x') || '0');
          let by = parseFloat(box.getAttribute('data-y') || '0');
          let off = offsets[id] || { dx: 0, dy: 0 };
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
            card.querySelector('.layout-conflict')?.remove();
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
            card.querySelector('.layout-conflict')?.remove();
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
