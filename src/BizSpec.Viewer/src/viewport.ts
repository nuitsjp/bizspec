import { app, diagrams } from "./pages";

export type ViewState = {scale:number; tx:number; ty:number};
export interface DiagramCard extends HTMLElement {
  _exitFullscreen?: () => void;
  _getViewState?: () => ViewState;
  _setViewState?: (state: ViewState) => void;
}

export function exitAllFullscreen(){
  document.querySelectorAll<DiagramCard>('.diagram-card.is-fullscreen').forEach(function(c){
    if (typeof c._exitFullscreen === 'function'){
      c._exitFullscreen();
    } else {
      c.classList.remove('is-fullscreen');
      let btn = c.querySelector('[data-action="fullscreen"]');
      if (btn) btn.textContent = '全画面';
    }
  });
  document.body.style.overflow = '';
}

const mounted = new WeakMap<HTMLElement, HTMLTemplateElement>();

// 使うページを開いたときだけ、図を展開して操作を有効にする。
export function bindDiagrams(root: HTMLElement){
  root.querySelectorAll<HTMLElement>('[data-diagram-ref]').forEach(function(host){
    const source = diagrams.get(host.dataset.diagramRef!)!;
    if (mounted.get(host) === source) return;
    if (host.querySelector(".is-fullscreen")) exitAllFullscreen();
    host.replaceChildren(source.content.cloneNode(true));
    mounted.set(host, source);
  });
  root.querySelectorAll<DiagramCard>('[data-diagram]').forEach(function(card){
    if (card._getViewState) return;
    const vp = card.querySelector<HTMLElement>('[data-viewport]')!;
    const stage = card.querySelector<HTMLElement>('[data-stage]')!;
    const label = card.querySelector<HTMLElement>('[data-zoom-label]')!;
    const fsBtn = card.querySelector<HTMLElement>('[data-action="fullscreen"]')!;
    const svg = stage.querySelector<SVGSVGElement>('.diagram-svg')!;
    let width = svg ? svg.viewBox.baseVal.width : 0;
    let intrinsic = svg && parseFloat(svg.style.maxWidth);
    if (svg && svg.querySelector('[data-nav]')) svg.setAttribute('role', 'group');
    let scale = 1, dragging = false, sx = 0, sy = 0;
    // viewBox 上の 10px の文字が初期表示で 12px 以上になる幅を確保する。
    function apply(){
      if (intrinsic){
        svg.style.maxWidth = intrinsic * scale + 'px';
        stage.style.width = Math.ceil(intrinsic * scale + 24) + 'px';
      } else {
        stage.style.width = 'max(' + (100 * scale) + '%, ' + Math.ceil(width * scale * 1.2 + 24) + 'px)';
      }
      label.textContent = Math.round(scale * 100) + '%';
    }
    function zoomBy(factor: number, cx: number, cy: number){
      let next = Math.min(4, Math.max(0.1, scale * factor));
      let ratio = next / scale;
      let x = (vp.scrollLeft + cx) * ratio - cx;
      let y = (vp.scrollTop + cy) * ratio - cy;
      scale = next;
      apply();
      vp.scrollTo(x, y);
    }
    function reset(){ scale = 1; apply(); vp.scrollTo(0, 0); }
    card._getViewState = function(){ return { scale: scale, tx: vp.scrollLeft, ty: vp.scrollTop }; };
    card._setViewState = function(st){
      if (!st) return;
      scale = Math.min(4, Math.max(0.1, Number(st.scale) || 1));
      apply();
      vp.scrollTo(st.tx, st.ty);
    };
    function toggleFs(force?: boolean){
      let active = typeof force === 'boolean' ? force : !card.classList.contains('is-fullscreen');
      card.classList.toggle('is-fullscreen', active);
      fsBtn.textContent = active ? '通常表示' : '全画面';
      fsBtn.setAttribute('aria-pressed', String(active));
      document.body.style.overflow = active ? 'hidden' : '';
      for (let el: HTMLElement | null = card; el && el !== app; el = el.parentElement){
        Array.from(el.parentElement!.children).forEach(function(other){
          if (other !== el && other instanceof HTMLElement) other.inert = active;
        });
      }
      (active ? vp : fsBtn).focus({ preventScroll: true });
    }
    apply();
    const uncovered = card.querySelector<HTMLElement>('[data-action="uncovered"]')!;
    if (uncovered) uncovered.addEventListener('click', function(){
      let on = card.classList.toggle('show-uncovered');
      uncovered.setAttribute('aria-pressed', String(on));
    });
    card.querySelector('[data-action="fit"]')!.addEventListener('click', function(){
      if (!svg || !width) return;
      let baseWidth = intrinsic || Math.max(width * 1.2, vp.clientWidth - 24);
      let baseHeight = svg.viewBox.baseVal.height * baseWidth / width;
      const maxHeight = Math.min(window.innerHeight * 0.68, parseFloat(getComputedStyle(vp).maxHeight) || Infinity);
      scale = Math.min(1, (vp.clientWidth - 24) / baseWidth, (maxHeight - 18) / baseHeight);
      apply();
      vp.scrollTo(0, 0);
    });
    vp.addEventListener('keydown', function(e){
      if (e.target !== vp || e.ctrlKey || e.metaKey || e.altKey) return;
      const movement: Record<string, [number,number]> = { ArrowUp: [0,-64], ArrowDown: [0,64], ArrowLeft: [-64,0], ArrowRight: [64,0] };
      if (movement[e.key]) vp.scrollBy(...movement[e.key]);
      else if (e.key === '+' || e.key === '=' || e.key === '-')
        zoomBy(e.key === '-' ? 0.8 : 1.25, vp.clientWidth / 2, vp.clientHeight / 2);
      else if (e.key === '0') reset();
      else return;
      e.preventDefault();
    });
    card._exitFullscreen = function(){ toggleFs(false); };

    card.querySelector('[data-action="zoom-in"]')!.addEventListener('click', function(){
      let r = vp.getBoundingClientRect(); zoomBy(1.25, r.width / 2, r.height / 2);
    });
    card.querySelector('[data-action="zoom-out"]')!.addEventListener('click', function(){
      let r = vp.getBoundingClientRect(); zoomBy(0.8, r.width / 2, r.height / 2);
    });
    card.querySelector('[data-action="reset"]')!.addEventListener('click', reset);
    fsBtn.addEventListener('click', function(){ toggleFs(); });

    vp.addEventListener('wheel', function(e){
      if (!card.classList.contains('is-fullscreen') && !e.ctrlKey) return;
      e.preventDefault();
      let r = vp.getBoundingClientRect();
      zoomBy(e.deltaY < 0 ? 1.15 : 0.87, e.clientX - r.left, e.clientY - r.top);
    }, { passive: false });

    vp.addEventListener('pointerdown', function(e){
      if (e.button !== 0) return;
      if ((e.target as Element).closest('[data-nav],[data-flow-node]')) return;
      if (card.classList.contains('is-layout-edit') && (e.target as Element).closest('.cd-box[data-node-id]')) return;
      dragging = true; sx = vp.scrollLeft + e.clientX; sy = vp.scrollTop + e.clientY;
      vp.classList.add('is-dragging');
      vp.setPointerCapture(e.pointerId);
    });
    vp.addEventListener('pointermove', function(e){
      if (!dragging) return;
      vp.scrollTo(sx - e.clientX, sy - e.clientY);
    });
    vp.addEventListener('pointerup', function(){ dragging = false; vp.classList.remove('is-dragging'); });
    vp.addEventListener('pointercancel', function(){ dragging = false; vp.classList.remove('is-dragging'); });
  });
}
