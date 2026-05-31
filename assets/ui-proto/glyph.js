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
    document.addEventListener('click', function (e) {
      if (!e.target.closest) return;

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

      // tres-pontos do item -> abre o editor daquele perfil
      var menu = e.target.closest('.p-menu');
      if (menu) {
        var rm = menu.closest('.profile[data-id]');
        if (rm) post('editor:open:' + rm.getAttribute('data-id'));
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

    // ctrl no SVG -> entrada DS4 que o engine remapeia hoje (so botoes)
    var CTRL_TO_DS4 = { a: 'Cross', b: 'Circle', x: 'Square', y: 'Triangle', l1: 'L1', r1: 'R1' };
    function ds4Of(ctrl) { return CTRL_TO_DS4[ctrl]; }

    var META = {
      a: { t: 'Botão A', s: 'Botão de ação' }, b: { t: 'Botão B', s: 'Botão de ação' },
      x: { t: 'Botão X', s: 'Botão de ação' }, y: { t: 'Botão Y', s: 'Botão de ação' },
      l1: { t: 'L1 — bumper esquerdo', s: 'Botão de ombro' }, r1: { t: 'R1 — bumper direito', s: 'Botão de ombro' },
      ls: { t: 'Stick esquerdo', s: 'Analógico · 2 eixos' }, rs: { t: 'Stick direito', s: 'Analógico · 2 eixos' },
      dpad: { t: 'Direcional (D-pad)', s: '4 direções' },
      l2: { t: 'L2 — gatilho', s: 'Gatilho analógico' }, r2: { t: 'R2 — gatilho', s: 'Gatilho analógico' }
    };

    // saidas de botao do pad virtual (X360): valor do schema -> rotulo
    var OUT = [['A', 'A'], ['B', 'B'], ['X', 'X'], ['Y', 'Y'], ['LB', 'LB'], ['RB', 'RB'],
      ['Back', 'Back'], ['Start', 'Start'], ['LeftThumb', 'L3'], ['RightThumb', 'R3'], ['Guide', 'Guide'],
      ['DPadUp', '↑'], ['DPadDown', '↓'], ['DPadLeft', '←'], ['DPadRight', '→']];

    // posicao no pad-hero.svg -> ctrl
    var SVG_MAP = [
      ['M401 526', 'ls'], ['M884 723', 'rs'], ['M545 490', 'dpad'], ['M1037 432', 'y'],
      ['M955 514', 'x'], ['M1114 515', 'b'], ['M1041 597', 'a'],
      ['M448 215H346', 'l1'], ['M1118 215H1016', 'r1'], ['M347 215L360', 'l2'], ['M1017 215L1030', 'r2']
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
          p.addEventListener('click', function () { selectCtrl(p.getAttribute('data-ctrl')); });
        });
      }).catch(function () { mount.textContent = '(controle indisponível)'; });
    }

    function targetOf(ctrl) { var d = ds4Of(ctrl); return (d && work.buttons && work.buttons[d]) || null; }

    function setTarget(ctrl, target) {
      var d = ds4Of(ctrl); if (!d) return;
      if (!work.buttons) work.buttons = {};
      if (target == null) delete work.buttons[d]; else work.buttons[d] = target;
      viewMode = null;
      markDirty(); refreshPad(); renderInspector();
    }

    function refreshPad() {
      if (!svg) return;
      svg.querySelectorAll('.pad-ctrl').forEach(function (p) {
        var c = p.getAttribute('data-ctrl'); var d = ds4Of(c);
        p.classList.toggle('c-mapped', !!(d && work.buttons && work.buttons[d] != null));
        p.classList.toggle('c-sel', c === selectedCtrl);
      });
    }

    function selectCtrl(ctrl) {
      selectedCtrl = ctrl; viewMode = null;
      var m = META[ctrl] || { t: ctrl, s: '' };
      setText($('.insp-title'), m.t); setText($('#inspSub'), m.s);
      refreshPad(); renderInspector();
    }

    // ----- inspector -----
    function modeOf(target) {
      if (!target) return 'default';
      if (/^key:/i.test(target)) return 'key';
      if (/^mouse:/i.test(target)) return 'mouse';
      return 'button';
    }

    function switchTab(ctrl, tab) {
      if (tab === 'default') return setTarget(ctrl, null);
      if (tab === 'button') { var t = targetOf(ctrl); return setTarget(ctrl, modeOf(t) === 'button' ? t : 'A'); }
      if (tab === 'mouse') { var t2 = targetOf(ctrl); return setTarget(ctrl, modeOf(t2) === 'mouse' ? t2 : 'mouse:left'); }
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

    function keyPane(ctrl, target) {
      var wrap = mk('div');
      var cur = (target && /^key:/i.test(target)) ? target.slice(4) : null;
      var cap = mk('button', 'keycap');
      if (cur) { cap.appendChild(document.createTextNode('Tecla: ')); cap.appendChild(mk('span', 'cur', cur)); cap.appendChild(document.createTextNode(' · clique pra trocar')); }
      else cap.textContent = 'Clique e pressione uma tecla…';
      cap.addEventListener('click', function () { startCapture(ctrl, cap); });
      wrap.appendChild(cap);
      wrap.appendChild(hint('Letras, números, F1–F12, setas, Espaço, Enter, Shift, Ctrl, Alt…'));
      return wrap;
    }

    function startCapture(ctrl, cap) {
      cap.classList.add('capturing'); cap.textContent = 'Pressione uma tecla…';
      function onKey(e) {
        e.preventDefault();
        document.removeEventListener('keydown', onKey, true);
        var name = keyName(e);
        if (name) setTarget(ctrl, 'key:' + name);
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

    function renderInspector() {
      var body = $('#inspBody'); if (!body) return;
      body.innerHTML = '';

      var ctrl = selectedCtrl;
      if (!ctrl) { body.appendChild(hint('Toque num botão do controle pra mapear.')); return; }
      if (!ds4Of(ctrl)) {
        body.appendChild(hint('Edição de stick, gatilho e D-pad vem a seguir. Por enquanto dá pra mapear os botões A, B, X, Y, L1 e R1.'));
        return;
      }

      var target = targetOf(ctrl);
      var mode = viewMode || modeOf(target);

      var fld = mk('div', 'field');
      fld.appendChild(mk('label', null, 'O que ele faz'));
      var seg = mk('div', 'segmented');
      [['default', 'Padrão'], ['button', 'Controle'], ['key', 'Tecla'], ['mouse', 'Mouse']].forEach(function (m) {
        var b = mk('button', m[0] === mode ? 'on' : null, m[1]);
        b.addEventListener('click', function () { switchTab(ctrl, m[0]); });
        seg.appendChild(b);
      });
      fld.appendChild(seg);
      body.appendChild(fld);

      var pane = mk('div', 'field');
      if (mode === 'default') pane.appendChild(hint('Mantém o botão original (1:1). Nada muda.'));
      else if (mode === 'button') pane.appendChild(optGrid(OUT, target, function (v) { setTarget(ctrl, v); }));
      else if (mode === 'mouse') {
        var cur = (target && /^mouse:/i.test(target)) ? target.slice(6).toLowerCase() : '';
        pane.appendChild(optGrid([['left', 'Esquerdo'], ['right', 'Direito'], ['middle', 'Meio']], cur,
          function (v) { setTarget(ctrl, 'mouse:' + v); }));
      } else pane.appendChild(keyPane(ctrl, target));
      body.appendChild(pane);
    }

    // ----- nome + salvar -----
    function setSaveState(text, ok) {
      var ss = document.getElementById('saveState'); if (!ss) return;
      ss.innerHTML = '';
      var dot = mk('span', 'dot'); dot.style.background = ok ? 'var(--success)' : 'var(--warning)';
      ss.appendChild(dot); ss.appendChild(document.createTextNode(' ' + text));
    }
    function markDirty() { setSaveState('Alterações não salvas', false); }
    function markSaved() { setSaveState('Salvo', true); }

    function serialize() {
      var out = { name: work.name || '' };
      if (work.description != null) out.description = work.description;
      if (work.games) out.games = work.games;
      if (work.buttons && Object.keys(work.buttons).length) out.buttons = work.buttons;
      if (work.axes && Object.keys(work.axes).length) out.axes = work.axes;
      return JSON.stringify(out);
    }

    var nameInput = document.getElementById('editorName');
    if (nameInput) nameInput.addEventListener('input', function () { work.name = nameInput.value; markDirty(); });

    var saveBtn = document.getElementById('editorSave');
    if (saveBtn) saveBtn.addEventListener('click', function () { post('editor:save:' + serialize()); });

    // C# empurra o perfil aqui e recebe ack de save/erro.
    window.glyphEditor = {
      load: function (profile, id) {
        editId = id;
        profile = profile || {};
        work = {
          name: profile.name || '',
          description: profile.description,
          games: profile.games,
          buttons: profile.buttons || {},
          axes: profile.axes
        };
        if (nameInput) nameInput.value = work.name;
        selectedCtrl = null;
        setText($('.insp-title'), 'Editar mapeamento');
        setText($('#inspSub'), 'Toque num botão do controle');
        refreshPad(); renderInspector(); markSaved();
      },
      saved: function () { markSaved(); },
      error: function (m) { setSaveState('Erro: ' + m, false); }
    };

    loadPad().then(function () {
      renderInspector();
      post('editor:ready');  // agora o C# pode chamar load()
    });
  }

  // ---------------- dispatch por pagina ----------------
  if (document.querySelector('.editor')) initEditor();
  else initIndex();
})();
