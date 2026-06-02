/* Glyph — runtime do produto (ponte UI <-> engine).
 *
 * Um script, duas paginas. A casca C# (MainWindow) empurra estado/comandos e a
 * UI manda comandos de volta via window.chrome.webview.postMessage. Fora do
 * WebView2 (abrir o HTML num navegador) o post() vira no-op e a pagina fica
 * como mock estatico — nada quebra.
 *
 *  - index.html  (.profile-list): lista de perfis + Ativar/Pausar + abrir editor.
 *  - editor.html (.editor):       editor de mapeamento (botoes -> botao/tecla/mouse).
 */
(function () {
  'use strict';

  // ---------------- compartilhado ----------------
  function post(m) { try { window.chrome.webview.postMessage(m); } catch (e) { /* navegador comum */ } }
  function $(sel, root) { return (root || document).querySelector(sel); }
  function setText(el, t) { if (el) el.textContent = t; }
  function mk(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function hint(text) { return mk('div', 'hint', text); }

  // Modal de confirmacao compartilhado (sair sem salvar / excluir). Em acao
  // destrutiva o foco vai pro Cancelar (evita Enter acidental).
  function confirmModal(opts) {
    var ov = mk('div', 'modal-ov');
    var card = mk('div', 'modal-card');
    card.appendChild(mk('div', 'modal-title', opts.title));
    card.appendChild(mk('div', 'modal-text', opts.text));
    var bar = mk('div', 'modal-bar');
    var cancel = mk('button', 'btn btn-ghost', opts.cancelLabel || 'Cancelar');
    var ok = mk('button', 'btn ' + (opts.danger ? 'btn-danger' : 'btn-primary'), opts.confirmLabel || 'Confirmar');
    bar.appendChild(cancel); bar.appendChild(ok); card.appendChild(bar);
    ov.appendChild(card); document.body.appendChild(ov);
    function close() { ov.remove(); document.removeEventListener('keydown', onKey, true); }
    function onKey(e) { if (e.key === 'Escape') { e.preventDefault(); close(); } }
    document.addEventListener('keydown', onKey, true);
    ov.addEventListener('mousedown', function (e) { if (e.target === ov) close(); });
    cancel.addEventListener('click', close);
    ok.addEventListener('click', function () { close(); opts.onConfirm(); });
    (opts.danger ? cancel : ok).focus();
  }

  function ready(fn) {
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fn);
    else fn();
  }

  // ==================================================================
  //  PAGINA: Perfis (index.html)
  // ==================================================================
  var ICON_PROFILE = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg>';
  var ICON_DOTS = '<svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor"><circle cx="12" cy="5" r="1.6"/><circle cx="12" cy="12" r="1.6"/><circle cx="12" cy="19" r="1.6"/></svg>';

  function profileRow(p) {
    var row = mk('div', 'profile');
    if (p.active) row.classList.add('is-active');
    else if (p.selected) row.classList.add('is-selected');
    row.setAttribute('data-id', p.id);

    var icon = mk('div', 'p-icon'); icon.innerHTML = ICON_PROFILE;

    var main = mk('div', 'p-main');
    main.appendChild(mk('div', 'p-name', p.name || p.id));
    main.appendChild(mk('div', 'p-sub', p.description || 'Sem descrição'));

    var tags = mk('div', 'p-tags');
    if (p.kbm) tags.appendChild(mk('span', 'tag kbm', 'Teclado + mouse'));
    var games = p.games || [];
    if (games.length) games.forEach(function (g) { tags.appendChild(mk('span', 'tag', g)); });
    else tags.appendChild(mk('span', 'tag', 'Qualquer jogo'));

    var menu = mk('div', 'p-menu'); menu.innerHTML = ICON_DOTS; menu.title = 'Editar';

    row.appendChild(icon); row.appendChild(main); row.appendChild(tags); row.appendChild(menu);
    return row;
  }

  // Reflete o estado empurrado pelo C#. Idempotente.
  function renderState(s) {
    s = s || {};

    var chip = $('.status-chip');
    if (chip) {
      setText($('.st-name', chip), s.controllerName || 'Nenhum controle');
      setText($('.st-sub', chip), s.controllerSub || 'Conecte um controle');
      var dot = $('.dot', chip);
      if (dot) dot.style.background = s.controllerConnected ? 'var(--success)' : 'var(--text-tertiary)';
    }

    var list = $('.profile-list');
    if (list && Array.isArray(s.profiles)) {
      list.innerHTML = '';
      s.profiles.forEach(function (p) { list.appendChild(profileRow(p)); });
    }

    var card = $('.active-now');
    if (!card) return;
    card.classList.remove('is-activating');   // o estado real chegou: para o loading
    var label = $('.an-label', card);
    var title = $('.an-title', card);
    var sub = $('.an-sub', card);
    var btn = $('#glyph-toggle', card);

    card.classList.toggle('is-error', !!s.error);
    card.classList.toggle('is-paused', !s.error && !s.running);

    if (s.error) {
      setText(label, 'Não deu pra ativar'); setText(title, 'Erro'); setText(sub, s.error);
    } else if (s.running) {
      setText(label, 'Ativo agora');
      setText(title, s.profileName || 'Perfil ativo');
      setText(sub, s.profileSub || ('Remapeando · ' + (s.controllerName || 'controle')));
    } else {
      setText(label, 'Pausado');
      setText(title, 'O Glyph está pausado');
      setText(sub, s.controllerConnected
        ? 'Ative para começar a remapear o controle.'
        : 'Conecte um controle e ative para começar.');
    }

    if (btn) {
      btn.textContent = s.running ? 'Pausar' : 'Ativar';
      btn.classList.toggle('btn-primary', !s.running);
      btn.classList.toggle('btn-ghost', !!s.running);
      btn.disabled = !s.running && !s.controllerConnected;
    }
  }

  // Loading otimista no card ao clicar "Ativar", ate o C# empurrar o estado real.
  function startActivating() {
    var card = $('.active-now');
    if (!card) return;
    card.classList.add('is-activating');
    card.classList.remove('is-paused', 'is-error');
    setText($('.an-label', card), 'Ativando');
    var sel = $('.profile.is-selected .p-name') || $('.profile.is-active .p-name');
    setText($('.an-title', card), sel ? sel.textContent : 'Preparando…');
    setText($('.an-sub', card), 'Conectando o controle e aplicando o perfil…');
    var btn = $('#glyph-toggle', card);
    if (btn) { btn.disabled = true; btn.textContent = 'Ativando…'; }
  }

  function initIndex() {
    // menu de contexto do item da lista (Editar / Duplicar / Excluir)
    var openMenuEl = null;
    function closeRowMenu() {
      if (!openMenuEl) return;
      openMenuEl.remove(); openMenuEl = null;
      document.removeEventListener('keydown', rowMenuKey, true);
    }
    function rowMenuKey(e) { if (e.key === 'Escape') closeRowMenu(); }
    function openRowMenu(btn, row) {
      closeRowMenu();
      var id = row.getAttribute('data-id');
      var nameEl = row.querySelector('.p-name');
      var name = nameEl ? nameEl.textContent : id;
      var m = mk('div', 'row-menu');
      function item(label, fn, danger) {
        var b = mk('button', danger ? 'danger' : null, label);
        b.addEventListener('click', function (ev) { ev.stopPropagation(); closeRowMenu(); fn(); });
        m.appendChild(b);
      }
      item('Editar', function () { post('editor:open:' + id); });
      item('Duplicar', function () { post('profile:duplicate:' + id); });
      if (id.toLowerCase() !== 'default') {
        item('Excluir', function () {
          confirmModal({
            title: 'Excluir perfil', text: 'Excluir "' + name + '"? Isso não pode ser desfeito.',
            confirmLabel: 'Excluir', danger: true,
            onConfirm: function () { post('profile:delete:' + id); }
          });
        }, true);
      }
      document.body.appendChild(m);
      var r = btn.getBoundingClientRect();
      m.style.top = Math.round(r.bottom + 4) + 'px';
      m.style.left = Math.round(Math.max(8, r.right - m.offsetWidth)) + 'px';
      openMenuEl = m;
      document.addEventListener('keydown', rowMenuKey, true);
    }

    document.addEventListener('click', function (e) {
      if (!e.target.closest) return;

      // clique fora de um menu aberto (e fora do botao que o abre) -> fecha
      if (openMenuEl && !e.target.closest('.row-menu') && !e.target.closest('.p-menu')) closeRowMenu();

      var toggle = e.target.closest('#glyph-toggle');
      if (toggle) {
        if (toggle.disabled) return;
        // se a acao e ATIVAR (nao "Pausar"), mostra o loading no card durante o
        // setup do engine (~1s: ocultar + abrir/calibrar o controle).
        if (!/pausar/i.test(toggle.textContent)) startActivating();
        post('remap-toggle');
        return;
      }

      if (e.target.closest('#glyph-new')) { post('editor:new'); return; }

      // tres-pontos do item -> abre o menu de contexto daquele perfil
      var menu = e.target.closest('.p-menu');
      if (menu) {
        var rm = menu.closest('.profile[data-id]');
        if (rm) openRowMenu(menu, rm);
        return;
      }

      // clique no corpo do item -> seleciona
      var row = e.target.closest('.profile[data-id]');
      if (row) post('profile:select:' + row.getAttribute('data-id'));
    });

    window.glyph = { render: renderState };
    ready(function () { post('ui-ready'); });
  }

  // ==================================================================
  //  PAGINA: Editor (editor.html)
  // ==================================================================
  function initEditor() {
    var work = { name: '', buttons: {} };
    var editId = null;
    var svg = null;
    var selectedCtrl = null;
    var viewMode = null;   // aba forcada enquanto nao ha valor (ex.: "Tecla" sem tecla)
    var dirty = false;     // ha alteracoes nao salvas (guarda a navegacao)

    // ctrl no SVG -> entrada DS4 que o engine remapeia hoje (so botoes)
    var CTRL_TO_DS4 = {
      a: 'Cross', b: 'Circle', x: 'Square', y: 'Triangle', l1: 'L1', r1: 'R1',
      share: 'Share', options: 'Options', ps: 'PS', l2: 'L2', r2: 'R2'
    };
    function ds4Of(ctrl) { return CTRL_TO_DS4[ctrl]; }

    // stick -> seus dois eixos no schema do perfil (X, Y) + o botao do clique (L3/R3)
    var STICK_AXES = { ls: ['LeftStickX', 'LeftStickY'], rs: ['RightStickX', 'RightStickY'] };
    var STICK_CLICK = { ls: 'L3', rs: 'R3' };
    // direcoes do D-pad (nome DS4 -> seta) — sao botoes no engine
    var DPAD_DIRS = [['DPadUp', '↑'], ['DPadRight', '→'], ['DPadDown', '↓'], ['DPadLeft', '←']];
    var dpadDir = 'DPadUp';  // direcao do D-pad em edicao

    // bit de PhysicalButtons (C#) -> ctrl no pad, pro highlight ao vivo. L3/R3
    // acendem o stick (ls/rs); qualquer direcao do D-pad acende o dpad.
    var LIVE_BTN = [[1, 'x'], [2, 'a'], [4, 'b'], [8, 'y'], [16, 'l1'], [32, 'r1'],
      [64, 'share'], [128, 'options'], [256, 'ls'], [512, 'rs'], [1024, 'ps'],
      [2048, 'dpad'], [4096, 'dpad'], [8192, 'dpad'], [16384, 'dpad']];

    var META = {
      a: { t: 'Botão A', s: 'Botão de ação' }, b: { t: 'Botão B', s: 'Botão de ação' },
      x: { t: 'Botão X', s: 'Botão de ação' }, y: { t: 'Botão Y', s: 'Botão de ação' },
      l1: { t: 'L1 — bumper esquerdo', s: 'Botão de ombro' }, r1: { t: 'R1 — bumper direito', s: 'Botão de ombro' },
      ls: { t: 'Stick esquerdo', s: 'Analógico · 2 eixos + clique' }, rs: { t: 'Stick direito', s: 'Analógico · 2 eixos + clique' },
      dpad: { t: 'Direcional (D-pad)', s: '4 direções' },
      l2: { t: 'L2 — gatilho', s: 'Gatilho analógico' }, r2: { t: 'R2 — gatilho', s: 'Gatilho analógico' },
      share: { t: 'Share / Create', s: 'Botão de sistema' }, options: { t: 'Options', s: 'Botão de sistema' },
      ps: { t: 'Botão PS', s: 'Botão de sistema (Guide)' }
    };

    // saidas de botao do pad virtual (X360): valor do schema -> rotulo
    var OUT = [['A', 'A'], ['B', 'B'], ['X', 'X'], ['Y', 'Y'], ['LB', 'LB'], ['RB', 'RB'],
      ['Back', 'Back'], ['Start', 'Start'], ['LeftThumb', 'L3'], ['RightThumb', 'R3'], ['Guide', 'Guide'],
      ['DPadUp', '↑'], ['DPadDown', '↓'], ['DPadLeft', '←'], ['DPadRight', '→']];

    // posicao no pad-hero.svg -> ctrl
    var SVG_MAP = [
      ['M401 526', 'ls'], ['M884 723', 'rs'], ['M545 490', 'dpad'], ['M1037 432', 'y'],
      ['M955 514', 'x'], ['M1114 515', 'b'], ['M1041 597', 'a'],
      ['M448 215H346', 'l1'], ['M1118 215H1016', 'r1'], ['M347 215L360', 'l2'], ['M1017 215L1030', 'r2'],
      ['M668 366', 'share'], ['M809 366', 'options'], ['M732 478', 'ps']
    ];

    function loadPad() {
      var mount = document.getElementById('padMount');
      return fetch('pad-hero.svg?v=3').then(function (r) { return r.text(); }).then(function (txt) {
        mount.innerHTML = txt; svg = mount.querySelector('svg');
        svg.classList.add('pad-svg'); svg.removeAttribute('width'); svg.removeAttribute('height');
        svg.querySelectorAll('path').forEach(function (p) {
          var d = p.getAttribute('d') || ''; var f = (p.getAttribute('fill') || '').toUpperCase();
          if (f === '#8AA2FF' || f === '#AAB2C4') { p.classList.add('pad-label'); return; }
          for (var i = 0; i < SVG_MAP.length; i++) {
            if (d.indexOf(SVG_MAP[i][0]) === 0) { p.classList.add('pad-ctrl'); p.setAttribute('data-ctrl', SVG_MAP[i][1]); break; }
          }
        });
        svg.querySelectorAll('.pad-ctrl').forEach(function (p) {
          var c = p.getAttribute('data-ctrl');
          var m = META[c];
          p.setAttribute('tabindex', '0');
          p.setAttribute('role', 'button');
          p.setAttribute('aria-label', m ? m.t : c);
          function activate() { selectCtrl(c); }
          p.addEventListener('click', activate);
          p.addEventListener('keydown', function (e) {
            if (e.key === 'Enter' || e.key === ' ' || e.key === 'Spacebar') { e.preventDefault(); activate(); }
          });
        });
      }).catch(function () { mount.textContent = '(controle indisponível)'; });
    }

    // operam sobre um nome DS4 ("Cross", "DPadUp", ...) -> reuso pros botoes e o D-pad
    function targetOf(d) { return (d && work.buttons && work.buttons[d]) || null; }

    function setTarget(d, target) {
      if (!d) return;
      if (!work.buttons) work.buttons = {};
      if (target == null) delete work.buttons[d]; else work.buttons[d] = target;
      viewMode = null;
      markDirty(); refreshPad(); renderInspector();
    }

    function ctrlMapped(c) {
      if (STICK_AXES[c]) return !!(axisOf(STICK_AXES[c][0]) || axisOf(STICK_AXES[c][1]) || targetOf(STICK_CLICK[c]));
      if (c === 'dpad') return DPAD_DIRS.some(function (dr) { return work.buttons && work.buttons[dr[0]] != null; });
      var d = ds4Of(c);
      return !!(d && work.buttons && work.buttons[d] != null);
    }
    function refreshPad() {
      if (!svg) return;
      svg.querySelectorAll('.pad-ctrl').forEach(function (p) {
        var c = p.getAttribute('data-ctrl');
        p.classList.toggle('c-mapped', ctrlMapped(c));
        p.classList.toggle('c-sel', c === selectedCtrl);
      });
    }

    // Highlight ao vivo: o C# empurra o estado fisico (so quando o remap roda e o
    // editor esta aberto). s=null limpa tudo (remap parou / saiu do editor).
    var liveBadge = document.getElementById('liveBadge');
    function applyLive(s) {
      if (liveBadge) liveBadge.hidden = !s;
      if (!svg) return;
      var lit = {};
      if (s) {
        var b = s.buttons || 0;
        LIVE_BTN.forEach(function (it) { if (b & it[0]) lit[it[1]] = true; });
        if (Math.abs(s.lx || 0) > 0.35 || Math.abs(s.ly || 0) > 0.35) lit.ls = true;
        if (Math.abs(s.rx || 0) > 0.35 || Math.abs(s.ry || 0) > 0.35) lit.rs = true;
        if ((s.lt || 0) > 0.2) lit.l2 = true;
        if ((s.rt || 0) > 0.2) lit.r2 = true;
      }
      svg.querySelectorAll('.pad-ctrl').forEach(function (p) {
        p.classList.toggle('c-live', !!lit[p.getAttribute('data-ctrl')]);
      });
    }

    var ICON_CROSSHAIR = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="3"/></svg>';

    // abas do inspector: 'details' (jogos/automacao) x 'mapping' (controle em edicao).
    var inspTab = 'details';
    function syncTabs() {
      document.querySelectorAll('.insp-tab').forEach(function (t) {
        var on = t.getAttribute('data-tab') === inspTab;
        t.classList.toggle('on', on);
        t.setAttribute('aria-selected', on ? 'true' : 'false');
      });
    }
    function setTab(tab) { inspTab = tab; renderInspector(); }
    document.querySelectorAll('.insp-tab').forEach(function (t) {
      t.addEventListener('click', function () { setTab(t.getAttribute('data-tab')); });
    });

    function selectCtrl(ctrl) {
      selectedCtrl = ctrl; viewMode = null;
      if (ctrl === 'dpad') dpadDir = 'DPadUp';
      inspTab = 'mapping';                 // escolher um controle leva pra aba de Mapeamento
      refreshPad(); renderInspector();
    }

    // ----- inspector -----
    function modeOf(target) {
      if (!target) return 'default';
      if (/^key:/i.test(target)) return 'key';
      if (/^mouse:/i.test(target)) return 'mouse';
      return 'button';
    }

    function switchTab(d, tab) {
      if (tab === 'default') return setTarget(d, null);
      if (tab === 'button') { var t = targetOf(d); return setTarget(d, modeOf(t) === 'button' ? t : 'A'); }
      if (tab === 'mouse') { var t2 = targetOf(d); return setTarget(d, modeOf(t2) === 'mouse' ? t2 : 'mouse:left'); }
      viewMode = 'key'; renderInspector();   // espera a captura da tecla
    }

    function optGrid(items, current, onPick) {
      var g = mk('div', 'opt-grid');
      items.forEach(function (it) {
        var b = mk('button', it[0] === current ? 'opt on' : 'opt', it[1]);
        b.addEventListener('click', function () { onPick(it[0]); });
        g.appendChild(b);
      });
      return g;
    }

    function keyPane(d, target) {
      var wrap = mk('div');
      var cur = (target && /^key:/i.test(target)) ? target.slice(4) : null;
      var cap = mk('button', 'keycap');
      if (cur) { cap.appendChild(document.createTextNode('Tecla: ')); cap.appendChild(mk('span', 'cur', cur)); cap.appendChild(document.createTextNode(' · clique pra trocar')); }
      else cap.textContent = 'Clique e pressione uma tecla…';
      cap.addEventListener('click', function () { startCapture(d, cap); });
      wrap.appendChild(cap);
      wrap.appendChild(hint('Letras, números, F1–F12, setas, Espaço, Enter, Shift, Ctrl, Alt…'));
      return wrap;
    }

    function startCapture(d, cap) {
      cap.classList.add('capturing'); cap.textContent = 'Pressione uma tecla…';
      function onKey(e) {
        e.preventDefault();
        e.stopImmediatePropagation();   // consome a tecla (nao dispara Ctrl+S etc.)
        document.removeEventListener('keydown', onKey, true);
        var name = keyName(e);
        if (name) setTarget(d, 'key:' + name);
        else { cap.classList.remove('capturing'); renderInspector(); }
      }
      document.addEventListener('keydown', onKey, true);
    }

    function keyName(e) {
      var k = e.key;
      if (k && k.length === 1) {
        var u = k.toUpperCase();
        if ((u >= 'A' && u <= 'Z') || (u >= '0' && u <= '9')) return u;
        if (k === ' ') return 'Space';
      }
      var MAP = {
        ' ': 'Space', 'Spacebar': 'Space', 'Enter': 'Enter', 'Tab': 'Tab', 'Escape': 'Escape',
        'Backspace': 'Backspace', 'Delete': 'Delete', 'Insert': 'Insert', 'Home': 'Home', 'End': 'End',
        'PageUp': 'PageUp', 'PageDown': 'PageDown', 'ArrowUp': 'Up', 'ArrowDown': 'Down',
        'ArrowLeft': 'Left', 'ArrowRight': 'Right', 'Shift': 'Shift', 'Control': 'Ctrl', 'Alt': 'Alt'
      };
      if (MAP[k]) return MAP[k];
      if (/^F([1-9]|1[0-2])$/.test(k)) return k;
      return null;
    }

    // ===== eixos (sticks) =====
    function axisOf(name) { return (work.axes && work.axes[name]) || null; }
    function isEmptyAxis(t) {
      return !t || (!t.invert && (t.scale == null || t.scale === 1) && !t.mouse && !t.keyNeg && !t.keyPos);
    }
    function writeAxis(name, t) {
      if (!work.axes) work.axes = {};
      if (isEmptyAxis(t)) delete work.axes[name]; else work.axes[name] = t;
    }
    function stickMode(ctrl) {
      if (viewMode === 'mouse' || viewMode === 'keys') return viewMode;  // aba forcada (ainda sem valor)
      var ax = STICK_AXES[ctrl], tX = axisOf(ax[0]) || {}, tY = axisOf(ax[1]) || {};
      if (tX.keyNeg || tX.keyPos || tY.keyNeg || tY.keyPos) return 'keys';
      if (tX.mouse || tY.mouse) return 'mouse';
      return 'stick';
    }
    function setStickMode(ctrl, mode) {
      var ax = STICK_AXES[ctrl], invY = (axisOf(ax[1]) || {}).invert || false;
      if (mode === 'stick') { viewMode = null; writeAxis(ax[0], {}); writeAxis(ax[1], invY ? { invert: true } : {}); }
      else if (mode === 'mouse') {
        viewMode = null;
        writeAxis(ax[0], { mouse: 'x', sensitivity: 1200 });
        writeAxis(ax[1], invY ? { mouse: 'y', sensitivity: 1200, invert: true } : { mouse: 'y', sensitivity: 1200 });
      } else {
        // Teclas: NAO preenche WASD. Entra no cluster vazio e o usuario adiciona
        // uma tecla por vez. So limpa mouse/keys antigos, preservando o invert.
        viewMode = 'keys';
        writeAxis(ax[0], {}); writeAxis(ax[1], invY ? { invert: true } : {});
      }
      markDirty(); refreshPad(); renderInspector();
    }
    function setAxisInvert(name, on) {
      var t = axisOf(name) || {}; if (on) t.invert = true; else delete t.invert;
      writeAxis(name, t); markDirty(); refreshPad(); renderInspector();
    }

    // builders sobre os componentes do editor.css (.toggle / .slider / .keycluster)
    function toggleRow(text, on, onChange) {
      var row = mk('div', 'tog-row'); row.appendChild(mk('span', null, text));
      var tog = mk('div', on ? 'toggle on' : 'toggle');
      tog.addEventListener('click', function () { onChange(!tog.classList.contains('on')); });
      row.appendChild(tog); return row;
    }
    function sliderField(label, min, max, value, fmt, onInput) {
      var fld = mk('div', 'field');
      var row = mk('div', 'slider-row');
      var lab = mk('label', null, label); lab.style.cssText = 'font-size:12px;font-weight:600;color:var(--text-secondary)';
      row.appendChild(lab); row.appendChild(mk('span', 'slider-val', fmt(value))); fld.appendChild(row);
      var val = row.lastChild;
      var hit = mk('div'); hit.style.cssText = 'padding:8px 0;cursor:pointer;touch-action:none';
      var sl = mk('div', 'slider'), fill = mk('div', 'fill'), knob = mk('div', 'knob');
      sl.appendChild(fill); sl.appendChild(knob); hit.appendChild(sl); fld.appendChild(hit);
      function paint(v) { var p = (v - min) / (max - min) * 100; fill.style.width = p + '%'; knob.style.left = p + '%'; val.textContent = fmt(v); }
      paint(value);
      function pick(e) { var r = sl.getBoundingClientRect(); var p = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)); var v = min + p * (max - min); paint(v); onInput(v); }
      hit.addEventListener('pointerdown', function (e) {
        hit.setPointerCapture(e.pointerId); pick(e);
        function mv(ev) { pick(ev); }
        function up() { hit.removeEventListener('pointermove', mv); hit.removeEventListener('pointerup', up); }
        hit.addEventListener('pointermove', mv); hit.addEventListener('pointerup', up);
      });
      return fld;
    }
    function keyBtn(up, cur, onSet) {
      var k = mk('div', 'key' + (up ? ' up' : ''), cur || '·');
      if (!cur) k.classList.add('empty');
      k.addEventListener('click', function () {
        k.textContent = '…'; k.classList.remove('empty');
        function onKey(e) { e.preventDefault(); e.stopImmediatePropagation(); document.removeEventListener('keydown', onKey, true); var n = keyName(e); if (n) onSet(n); else renderInspector(); }
        document.addEventListener('keydown', onKey, true);
      });
      return k;
    }
    function setAxisKey(name, field, k) { var t = axisOf(name) || {}; t[field] = k; writeAxis(name, t); markDirty(); renderInspector(); }

    function renderStickInspector(ctrl) {
      var body = $('#inspBody'), ax = STICK_AXES[ctrl], mode = stickMode(ctrl);

      var fld = mk('div', 'field'); fld.appendChild(mk('label', null, 'O que ele faz'));
      var seg = mk('div', 'segmented');
      [['stick', 'Stick'], ['mouse', 'Mouse'], ['keys', 'Teclas']].forEach(function (m) {
        var b = mk('button', m[0] === mode ? 'on' : null, m[1]);
        b.addEventListener('click', function () { setStickMode(ctrl, m[0]); });
        seg.appendChild(b);
      });
      fld.appendChild(seg); body.appendChild(fld);

      if (mode === 'stick') {
        var tY = axisOf(ax[1]) || {}, tX = axisOf(ax[0]) || {};
        var f = mk('div', 'field'); f.appendChild(mk('label', null, 'Ajustes'));
        f.appendChild(toggleRow('Inverter eixo Y (mira)', !!tY.invert, function (on) { setAxisInvert(ax[1], on); }));
        f.appendChild(toggleRow('Inverter eixo X', !!tX.invert, function (on) { setAxisInvert(ax[0], on); }));
        body.appendChild(f);
        var sc = tX.scale || tY.scale || 1;
        body.appendChild(sliderField('Sensibilidade', 0.5, 2, sc, function (v) { return v.toFixed(2) + '×'; }, function (v) {
          var sv = Math.round(v * 100) / 100;
          var nx = axisOf(ax[0]) || {}; nx.scale = sv; writeAxis(ax[0], nx);
          var ny = axisOf(ax[1]) || {}; ny.scale = sv; writeAxis(ax[1], ny);
          markDirty();
        }));
        body.appendChild(hint('O stick continua como stick no jogo. Inverter o Y é o clássico de mira; a sensibilidade acelera/suaviza a deflexão (1,00× = padrão).'));
      } else if (mode === 'mouse') {
        var ty = axisOf(ax[1]) || {}, tx = axisOf(ax[0]) || {};
        var sens = ty.sensitivity || tx.sensitivity || 1200;
        body.appendChild(sliderField('Sensibilidade', 200, 4000, sens, function (v) { return Math.round(v) + ' px/s'; }, function (v) {
          var sv = Math.round(v);
          var nx = axisOf(ax[0]) || {}; nx.mouse = 'x'; nx.sensitivity = sv; writeAxis(ax[0], nx);
          var ny = axisOf(ax[1]) || {}; ny.mouse = 'y'; ny.sensitivity = sv; writeAxis(ax[1], ny);
          markDirty();
        }));
        var f2 = mk('div', 'field');
        f2.appendChild(toggleRow('Inverter Y', !!ty.invert, function (on) {
          var t = axisOf(ax[1]) || {}; t.mouse = 'y'; if (on) t.invert = true; else delete t.invert; writeAxis(ax[1], t); markDirty(); renderInspector();
        }));
        body.appendChild(f2);
        body.appendChild(hint('O stick vira movimento do mouse — pra mirar com o controle em jogos de mouse/teclado.'));
      } else {
        var f3 = mk('div', 'field'); f3.appendChild(mk('label', null, 'Teclas (clique e pressione)'));
        var cl = mk('div', 'keycluster');
        var kx = axisOf(ax[0]) || {}, ky = axisOf(ax[1]) || {};
        cl.appendChild(keyBtn(true, ky.keyNeg, function (k) { setAxisKey(ax[1], 'keyNeg', k); }));
        cl.appendChild(keyBtn(false, kx.keyNeg, function (k) { setAxisKey(ax[0], 'keyNeg', k); }));
        cl.appendChild(keyBtn(false, ky.keyPos, function (k) { setAxisKey(ax[1], 'keyPos', k); }));
        cl.appendChild(keyBtn(false, kx.keyPos, function (k) { setAxisKey(ax[0], 'keyPos', k); }));
        f3.appendChild(cl); body.appendChild(f3);
        var thr = (axisOf(ax[0]) || {}).threshold || 0.5;
        body.appendChild(sliderField('Zona morta', 0.1, 0.9, thr, function (v) { return v.toFixed(2); }, function (v) {
          var tv = Math.round(v * 100) / 100;
          var nx = axisOf(ax[0]) || {}; nx.threshold = tv; writeAxis(ax[0], nx);
          var ny = axisOf(ax[1]) || {}; ny.threshold = tv; writeAxis(ax[1], ny);
          markDirty();
        }));
        body.appendChild(hint('Vira 4 teclas (estilo WASD). A zona morta é o quanto inclinar até acionar.'));
      }

      // clique do stick (L3/R3) — botao separado do eixo, reusa o inspector de botao
      var clickBtn = STICK_CLICK[ctrl];
      var sep = mk('div', 'field stick-click');
      sep.appendChild(mk('label', null, 'Clique do stick (' + clickBtn + ')'));
      body.appendChild(sep);
      renderButtonBody(clickBtn, body);
    }

    function renderInspector() {
      var body = $('#inspBody'); if (!body) return;
      body.innerHTML = '';
      syncTabs();

      if (inspTab === 'details') { renderProfileDetails(body); return; }

      // aba de Mapeamento
      var ctrl = selectedCtrl;
      if (!ctrl) { renderMappingEmpty(body); return; }
      body.appendChild(ctrlHeader(ctrl));
      if (STICK_AXES[ctrl]) { renderStickInspector(ctrl); return; }
      if (ctrl === 'l2' || ctrl === 'r2') { renderButtonBody(ds4Of(ctrl), body, true); return; }
      if (ctrl === 'dpad') { renderDpadInspector(body); return; }
      if (!ds4Of(ctrl)) { body.appendChild(hint('Esse controle ainda não é editável.')); return; }
      renderButtonBody(ds4Of(ctrl), body);
    }

    // cabecalho do controle em edicao (icone coral = foco + nome + tipo)
    function ctrlHeader(ctrl) {
      var m = META[ctrl] || { t: ctrl, s: '' };
      var wrap = mk('div');
      var head = mk('div', 'insp-head');
      var ic = mk('div', 'insp-icon'); ic.innerHTML = ICON_CROSSHAIR;
      var box = mk('div'); box.appendChild(mk('div', 'insp-title', m.t));
      head.appendChild(ic); head.appendChild(box);
      wrap.appendChild(head);
      wrap.appendChild(mk('div', 'insp-sub', m.s));
      return wrap;
    }

    // aba de Mapeamento sem controle escolhido
    function renderMappingEmpty(body) {
      var e = mk('div', 'insp-empty');
      var ic = mk('div'); ic.innerHTML = ICON_CROSSHAIR; e.appendChild(ic);
      e.appendChild(mk('p', null, 'Toque num botão do controle ao lado pra editar o que ele faz.'));
      body.appendChild(e);
    }

    // Estado padrao do inspector: jogos + automacao do perfil (com autocomplete).
    // Mora aqui (e nao no topo) pra o controle ser o foco vertical da tela.
    function renderProfileDetails(body) {
      var f1 = mk('div', 'field');
      f1.appendChild(mk('label', null, 'Jogos'));
      var g = mk('div', 'chip-field'); g.id = 'editorGames'; g.setAttribute('aria-label', 'Jogos do perfil');
      f1.appendChild(g);
      f1.appendChild(hint('Rótulos pra organizar — não disparam a troca sozinhos.'));
      body.appendChild(f1);

      var f2 = mk('div', 'field');
      f2.appendChild(mk('label', null, 'Abrir automaticamente ao iniciar'));
      var e = mk('div', 'chip-field'); e.id = 'editorExes'; e.setAttribute('aria-label', 'Programas que ativam este perfil');
      f2.appendChild(e);
      f2.appendChild(hint('Quando um destes abrir, o Glyph troca pra este perfil sozinho (precisa estar ativo).'));
      body.appendChild(f2);

      renderGames(); renderExes();
    }

    // inspector de botao parametrizado por nome DS4 (reuso: face + D-pad + clique do
    // stick + gatilhos). isTrigger ajusta os textos: gatilho vira "toque" por threshold,
    // e o "Padrão" dele mantem o gatilho analogico (L2->LT, R2->RT).
    function renderButtonBody(d, body, isTrigger) {
      var target = targetOf(d);
      // do viewMode, so 'key' (aba Tecla antes de capturar) se aplica a um botao;
      // 'keys'/'mouse' sao estados do stick e nao devem vazar pro inspector de botao
      // (importa pro clique L3/R3 renderizado dentro do inspector do stick).
      var mode = viewMode === 'key' ? 'key' : modeOf(target);

      var fld = mk('div', 'field');
      fld.appendChild(mk('label', null, 'O que ele faz'));
      var seg = mk('div', 'segmented');
      [['default', 'Padrão'], ['button', 'Controle'], ['key', 'Tecla'], ['mouse', 'Mouse']].forEach(function (m) {
        var b = mk('button', m[0] === mode ? 'on' : null, m[1]);
        b.addEventListener('click', function () { switchTab(d, m[0]); });
        seg.appendChild(b);
      });
      fld.appendChild(seg);
      body.appendChild(fld);

      var pane = mk('div', 'field');
      if (mode === 'default') pane.appendChild(hint(isTrigger
        ? 'Mantém o gatilho analógico do controle (L2→LT, R2→RT). Nada muda.'
        : 'Mantém o botão original (1:1). Nada muda.'));
      else if (mode === 'button') pane.appendChild(optGrid(OUT, target, function (v) { setTarget(d, v); }));
      else if (mode === 'mouse') {
        var cur = (target && /^mouse:/i.test(target)) ? target.slice(6).toLowerCase() : '';
        pane.appendChild(optGrid([['left', 'Esquerdo'], ['right', 'Direito'], ['middle', 'Meio']], cur,
          function (v) { setTarget(d, 'mouse:' + v); }));
      } else pane.appendChild(keyPane(d, target));
      body.appendChild(pane);

      // gatilho remapeado vira toque digital: explica o limiar de acionamento
      if (isTrigger && mode !== 'default') body.appendChild(hint('O gatilho conta como apertado ao passar da metade do curso.'));
    }

    // D-pad: 4 direcoes (cada uma e um botao). Escolhe a direcao e reusa o inspector.
    function renderDpadInspector(body) {
      var fld = mk('div', 'field');
      fld.appendChild(mk('label', null, 'Direção'));
      var grid = mk('div'); grid.style.cssText = 'display:grid;grid-template-columns:repeat(4,1fr);gap:6px';
      DPAD_DIRS.forEach(function (dr) {
        var cls = 'opt' + (dr[0] === dpadDir ? ' on' : '') + ((work.buttons && work.buttons[dr[0]] != null) ? ' mapped' : '');
        var b = mk('button', cls, dr[1]);
        b.addEventListener('click', function () { dpadDir = dr[0]; viewMode = null; renderInspector(); });
        grid.appendChild(b);
      });
      fld.appendChild(grid); body.appendChild(fld);
      renderButtonBody(dpadDir, body);
    }

    // ----- nome + salvar -----
    function setSaveState(text, ok) {
      var ss = document.getElementById('saveState'); if (!ss) return;
      ss.innerHTML = '';
      var dot = mk('span', 'dot'); dot.style.background = ok ? 'var(--success)' : 'var(--warning)';
      ss.appendChild(dot); ss.appendChild(document.createTextNode(' ' + text));
    }
    function markDirty() { dirty = true; setSaveState('Alterações não salvas', false); }
    function markSaved() { dirty = false; setSaveState('Salvo', true); }

    function serialize() {
      var out = { name: work.name || '' };
      if (work.description != null) out.description = work.description;
      if (work.games && work.games.length) out.games = work.games;
      if (work.matchExes && work.matchExes.length) out.matchExes = work.matchExes;
      if (work.buttons && Object.keys(work.buttons).length) out.buttons = work.buttons;
      if (work.axes && Object.keys(work.axes).length) out.axes = work.axes;
      return JSON.stringify(out);
    }

    var nameInput = document.getElementById('editorName');
    if (nameInput) nameInput.addEventListener('input', function () { work.name = nameInput.value; markDirty(); });

    var descInput = document.getElementById('editorDesc');
    if (descInput) descInput.addEventListener('input', function () { work.description = descInput.value; markDirty(); });

    // ----- jogos + programas (chips com autocomplete) -----
    // Sugestoes empurradas pelo C# via glyphEditor.suggest (jogos dos perfis +
    // programas abertos agora). Fora do WebView2, cai num mock estatico pra demonstrar.
    // Formato de cada item: { label, running? }.
    var suggestData = {
      games: [{ label: 'Hero Siege' }, { label: 'Counter-Strike 2' }, { label: 'Elden Ring' },
              { label: 'Hades' }, { label: 'Stardew Valley' }, { label: 'Dark Souls III' }],
      exes: [{ label: 'HeroSiege.exe', running: true }, { label: 'cs2.exe' },
             { label: 'eldenring.exe' }, { label: 'Hades.exe' }]
    };

    // Dropdown de autocomplete ancorado a um input. Aceita item sugerido OU texto
    // livre (vira opcao "Adicionar"). Teclado: ↑/↓ navega, Enter confirma, Esc fecha.
    function attachCombo(input, getItems, onPick) {
      var pop = null, opts = [], hl = -1;
      function close() { if (pop) { pop.remove(); pop = null; } hl = -1; document.removeEventListener('mousedown', outside, true); }
      function outside(e) { if (e.target !== input && (!pop || !pop.contains(e.target))) close(); }
      function pick(v) { close(); onPick(v); }
      function render() {
        var q = input.value.trim().toLowerCase();
        var matched = (getItems() || []).filter(function (s) { return s.label.toLowerCase().indexOf(q) >= 0; }).slice(0, 8);
        var exact = matched.some(function (s) { return s.label.toLowerCase() === q; });
        var freeAdd = (q && !exact) ? { label: input.value.trim(), isNew: true } : null;
        opts = freeAdd ? [freeAdd].concat(matched) : matched;
        if (!opts.length) { close(); return; }
        if (!pop) { pop = mk('div', 'combo-pop'); pop.setAttribute('role', 'listbox'); document.body.appendChild(pop); document.addEventListener('mousedown', outside, true); }
        pop.innerHTML = '';
        opts.forEach(function (s, i) {
          var o = mk('div', 'combo-opt' + (i === hl ? ' hl' : '')); o.setAttribute('role', 'option');
          o.appendChild(document.createTextNode(s.isNew ? ('Adicionar “' + s.label + '”') : s.label));
          if (s.running) { var rn = mk('span', 'co-run'); rn.appendChild(mk('span', 'dot')); rn.appendChild(document.createTextNode('aberto agora')); o.appendChild(rn); }
          else if (s.isNew) { o.appendChild(mk('span', 'co-new', 'novo')); }
          o.addEventListener('mousedown', function (ev) { ev.preventDefault(); pick(s.label); });
          pop.appendChild(o);
        });
        var r = input.getBoundingClientRect();
        pop.style.left = Math.round(r.left) + 'px'; pop.style.top = Math.round(r.bottom + 5) + 'px'; pop.style.minWidth = Math.round(r.width) + 'px';
      }
      input.addEventListener('focus', render);
      input.addEventListener('input', function () { hl = -1; render(); });
      input.addEventListener('keydown', function (e) {
        if (e.key === 'Enter') { e.preventDefault(); if (hl >= 0 && opts[hl]) pick(opts[hl].label); else if (input.value.trim()) pick(input.value.trim()); }
        else if (e.key === 'ArrowDown') { e.preventDefault(); if (!pop) return render(); if (opts.length) { hl = (hl + 1) % opts.length; render(); } }
        else if (e.key === 'ArrowUp') { e.preventDefault(); if (opts.length) { hl = (hl - 1 + opts.length) % opts.length; render(); } }
        else if (e.key === 'Escape') { if (pop) { e.stopPropagation(); close(); } }
      });
      input.addEventListener('blur', function () { setTimeout(close, 140); });
    }

    // Campo de chips generico (jogos OU programas). list = 'games' | 'matchExes'.
    // Re-renderiza a si mesmo a cada add/remove. Dedupe case-insensitive.
    function chipField(el, list, placeholder, items) {
      if (!el) return;
      function arr() { return work[list] || []; }
      function has(v) { return arr().some(function (g) { return g.toLowerCase() === v.toLowerCase(); }); }
      function add(v) { v = (v || '').trim(); if (!v || has(v)) return; (work[list] || (work[list] = [])).push(v); markDirty(); }
      function avail() { return (items() || []).filter(function (s) { return !has(s.label); }); }
      el.innerHTML = '';
      arr().forEach(function (g, i) {
        var chip = mk('span', 'game-chip', g);
        var x = mk('button', null, '×'); x.title = 'Remover'; x.setAttribute('aria-label', 'Remover ' + g);
        x.addEventListener('click', function () {
          work[list].splice(i, 1); if (!work[list].length) delete work[list];
          markDirty(); chipField(el, list, placeholder, items);
        });
        chip.appendChild(x); el.appendChild(chip);
      });
      var input = mk('input', 'chip-input'); input.id = el.id + 'Input';
      input.placeholder = placeholder; input.setAttribute('aria-label', placeholder);
      input.autocomplete = 'off'; input.spellcheck = false;
      attachCombo(input, avail, function (v) {
        add(v); chipField(el, list, placeholder, items);
        var ni = document.getElementById(el.id + 'Input'); if (ni) ni.focus();
      });
      el.appendChild(input);
      el.onclick = function (e) { if (e.target === el) input.focus(); };
    }

    // re-query a cada chamada: os containers vivem no inspector e sao recriados a cada render
    function renderGames() { chipField(document.getElementById('editorGames'), 'games', 'Adicionar jogo…', function () { return suggestData.games; }); }
    function renderExes() { chipField(document.getElementById('editorExes'), 'matchExes', 'Buscar programa…', function () { return suggestData.exes; }); }

    var saveBtn = document.getElementById('editorSave');
    if (saveBtn) saveBtn.addEventListener('click', function () { post('editor:save:' + serialize()); });

    // ----- guarda de navegacao (alteracoes nao salvas) + Ctrl+S -----
    // Intercepta navegacao por link (breadcrumb / sidebar) com alteracoes pendentes.
    document.addEventListener('click', function (e) {
      if (!dirty || !e.target.closest) return;
      var a = e.target.closest('a[href]');
      if (!a) return;
      var href = a.getAttribute('href');
      if (!href || href.charAt(0) === '#') return;  // ancora interna, nao navega
      e.preventDefault();
      confirmModal({
        title: 'Alterações não salvas',
        text: 'Você fez alterações que ainda não foram salvas. Sair mesmo assim?',
        cancelLabel: 'Continuar editando', confirmLabel: 'Sair sem salvar', danger: true,
        onConfirm: function () { dirty = false; window.location.href = href; }
      });
    }, true);

    // Ctrl+S (ou Cmd+S) salva.
    document.addEventListener('keydown', function (e) {
      if ((e.ctrlKey || e.metaKey) && (e.key === 's' || e.key === 'S')) {
        e.preventDefault();
        if (saveBtn) saveBtn.click();
      }
    });

    // C# empurra o perfil aqui e recebe ack de save/erro.
    window.glyphEditor = {
      load: function (profile, id) {
        editId = id;
        profile = profile || {};
        var nm = profile.name || '';
        // legado: perfil "default" sem nome amigavel aparece como "Padrão" (a lista ja faz isso)
        if ((nm === '' || nm.toLowerCase() === 'default') && (id || '').toLowerCase() === 'default') nm = 'Padrão';
        work = {
          name: nm,
          description: profile.description,
          games: profile.games,
          matchExes: profile.matchExes,
          buttons: profile.buttons || {},
          axes: profile.axes
        };
        if (nameInput) nameInput.value = work.name;
        if (descInput) descInput.value = work.description || '';
        selectedCtrl = null;
        inspTab = 'details';
        refreshPad(); renderInspector(); markSaved();   // renderInspector monta a aba ativa + chips
      },
      saved: function (warnings) {
        markSaved();
        if (warnings && warnings.length) {
          setSaveState('Salvo · ' + warnings.length + (warnings.length === 1 ? ' aviso' : ' avisos'), true);
          var ss = document.getElementById('saveState');
          if (ss) ss.title = warnings.join('\n');
        }
      },
      error: function (m) { setSaveState('Erro: ' + m, false); },
      live: applyLive,
      // C# empurra sugestoes de autocomplete (jogos dos perfis + programas abertos)
      suggest: function (s) {
        if (s && Array.isArray(s.games)) suggestData.games = s.games;
        if (s && Array.isArray(s.exes)) suggestData.exes = s.exes;
        renderGames(); renderExes();
      }
    };

    loadPad().then(function () {
      inspTab = 'details';
      renderInspector();
      post('editor:ready');  // agora o C# pode chamar load()
    });
  }

  // ---------------- dispatch por pagina ----------------
  if (document.querySelector('.editor')) initEditor();
  else initIndex();
})();
