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

  // Botao Ativar/Pausar -> host. Delegacao no document: o no e fixo, sobrevive ao render.
  document.addEventListener('click', function (e) {
    var t = e.target.closest ? e.target.closest('#glyph-toggle') : null;
    if (t && !t.disabled) post('remap-toggle');
  });

  window.glyph = { render: render };

  // Avisa o host que a UI montou e pode receber o primeiro estado.
  if (document.readyState === 'loading')
    document.addEventListener('DOMContentLoaded', function () { post('ui-ready'); });
  else
    post('ui-ready');
})();
