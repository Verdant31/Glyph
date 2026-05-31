/* Glyph — runtime do produto (ponte UI <-> engine).
 *
 * A casca C# (MainWindow) empurra o estado real do app chamando
 * window.glyph.render(estado); este script reflete esse estado no DOM e manda
 * comandos de volta pro host via window.chrome.webview.postMessage.
 *
 * Fora do WebView2 (abrir o HTML num navegador comum) o post() vira no-op e a
 * pagina fica como mock estatico — nada quebra.
 */
(function () {
  'use strict';

  function post(m) {
    try { window.chrome.webview.postMessage(m); } catch (e) { /* navegador comum */ }
  }

  function $(sel, root) { return (root || document).querySelector(sel); }
  function setText(el, t) { if (el) el.textContent = t; }
  function mk(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  // sliders (perfil) e tres-pontos (menu) — line-art consistente com o resto da UI
  var ICON_PROFILE = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg>';
  var ICON_DOTS = '<svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor"><circle cx="12" cy="5" r="1.6"/><circle cx="12" cy="12" r="1.6"/><circle cx="12" cy="19" r="1.6"/></svg>';

  // Monta uma linha de perfil a partir do dado empurrado pelo C#.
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

    var menu = mk('div', 'p-menu'); menu.innerHTML = ICON_DOTS;

    row.appendChild(icon); row.appendChild(main); row.appendChild(tags); row.appendChild(menu);
    return row;
  }

  // Reflete o estado empurrado pelo C#. Idempotente — chamavel a cada mudanca.
  function render(s) {
    s = s || {};

    // chip de controle (sidebar)
    var chip = $('.status-chip');
    if (chip) {
      setText($('.st-name', chip), s.controllerName || 'Nenhum controle');
      setText($('.st-sub', chip), s.controllerSub || 'Conecte um controle');
      var dot = $('.dot', chip);
      if (dot) dot.style.background = s.controllerConnected
        ? 'var(--success)' : 'var(--text-tertiary)';
    }

    // lista de perfis (data-driven; substitui os itens estaticos do mock)
    var list = $('.profile-list');
    if (list && Array.isArray(s.profiles)) {
      list.innerHTML = '';
      s.profiles.forEach(function (p) { list.appendChild(profileRow(p)); });
    }

    // card "ativo agora" = centro de controle (status + botao Ativar/Pausar)
    var card = $('.active-now');
    if (!card) return;
    var label = $('.an-label', card);
    var title = $('.an-title', card);
    var sub   = $('.an-sub', card);
    var btn   = $('#glyph-toggle', card);

    card.classList.toggle('is-error', !!s.error);
    card.classList.toggle('is-paused', !s.error && !s.running);

    if (s.error) {
      setText(label, 'Não deu pra ativar');
      setText(title, 'Erro');
      setText(sub, s.error);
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

  // Cliques da UI -> host. Delegacao no document: sobrevive ao re-render da lista.
  document.addEventListener('click', function (e) {
    if (!e.target.closest) return;

    var toggle = e.target.closest('#glyph-toggle');
    if (toggle) { if (!toggle.disabled) post('remap-toggle'); return; }

    // Clique num perfil seleciona ele (o menu de tres-pontos fica pra depois).
    var row = e.target.closest('.profile[data-id]');
    if (row && !e.target.closest('.p-menu')) post('profile:select:' + row.getAttribute('data-id'));
  });

  window.glyph = { render: render };

  // Avisa o host que a UI montou e pode receber o primeiro estado.
  if (document.readyState === 'loading')
    document.addEventListener('DOMContentLoaded', function () { post('ui-ready'); });
  else
    post('ui-ready');
})();
