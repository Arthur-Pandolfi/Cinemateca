/* Cinemateca web — mesmo layout do app. ES5 puro (TVs antigas Tizen/webOS), mouse, toque e controle remoto. */
(function () {
  'use strict';

  // ---------------- utilidades ----------------
  function $(id) { return document.getElementById(id); }
  function has(arr, v) { for (var i = 0; i < arr.length; i++) if (arr[i] === v) return true; return false; }
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
  function cls(el, name, on) {
    var c = ' ' + el.className + ' ', n = ' ' + name + ' ';
    if (on && c.indexOf(n) < 0) el.className = (el.className + ' ' + name).replace(/^\s+/, '');
    else if (!on && c.indexOf(n) >= 0) el.className = c.replace(n, ' ').replace(/^\s+|\s+$/g, '');
  }
  function time(s) {
    s = Math.max(0, Math.floor(s || 0));
    var h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), x = s % 60;
    return (h > 0 ? h + ':' + (m < 10 ? '0' : '') : '') + m + ':' + (x < 10 ? '0' : '') + x;
  }
  function duration(s) {
    if (!s || s <= 0) return '';
    var h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60);
    return h >= 1 ? h + 'h ' + (m < 10 ? '0' : '') + m + 'min' : m >= 1 ? m + 'min' : Math.floor(s) + 's';
  }
  function norm(s) {
    s = String(s || '').toLowerCase();
    var from = 'áàâãäéèêëíìîïóòôõöúùûüçñ', to = 'aaaaaeeeeiiiiooooouuuucn', out = '';
    for (var i = 0; i < s.length; i++) { var k = from.indexOf(s.charAt(i)); out += k >= 0 ? to.charAt(k) : s.charAt(i); }
    return out;
  }
  function byTitle(a, b) { var x = norm(a.title || a.name), y = norm(b.title || b.name); return x < y ? -1 : x > y ? 1 : 0; }
  function get(url, ok, fail) {
    var x = new XMLHttpRequest();
    x.open('GET', url, true);
    x.onreadystatechange = function () {
      if (x.readyState !== 4) return;
      if (x.status === 200) { var d; try { d = JSON.parse(x.responseText); } catch (e) { if (fail) fail(); return; } ok(d); }
      else if (fail) fail();
    };
    x.send();
  }
  function store(k, v) { try { if (v == null) localStorage.removeItem(k); else localStorage.setItem(k, v); } catch (e) { } }
  function load(k) { try { return localStorage.getItem(k); } catch (e) { return null; } }

  var ICON = {
    play: '<svg viewBox="0 0 24 24"><path d="M8 5.1v13.8c0 .8.9 1.3 1.6.9l11-6.9a1 1 0 0 0 0-1.8l-11-6.9C8.9 3.8 8 4.3 8 5.1z"/></svg>',
    restart: '<svg viewBox="0 0 24 24"><path d="M12 4a8 8 0 1 1-7.7 10.1 1 1 0 0 1 1.9-.5A6 6 0 1 0 7.8 7.7H10a1 1 0 1 1 0 2H5a1 1 0 0 1-1-1v-5a1 1 0 1 1 2 0v2.2A8 8 0 0 1 12 4z"/></svg>',
    stack: '<svg viewBox="0 0 24 24"><path d="M6 3h12a1 1 0 0 1 0 2H6a1 1 0 0 1 0-2zM4 7h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z"/></svg>',
    info: '<svg viewBox="0 0 24 24"><path d="M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20zm0 8a1 1 0 0 0-1 1v5a1 1 0 0 0 2 0v-5a1 1 0 0 0-1-1zm0-3.5a1.2 1.2 0 1 0 0 2.4 1.2 1.2 0 0 0 0-2.4z"/></svg>'
  };

  // ---------------- dados ----------------
  var DB = { movies: [], cols: [], byId: {}, colById: {} };

  function refresh(done) {
    get('/api/collections', function (cols) {
      get('/api/movies', function (movies) {
        DB.cols = cols; DB.movies = movies; DB.byId = {}; DB.colById = {};
        for (var i = 0; i < movies.length; i++) { applyLocal(movies[i]); DB.byId[movies[i].id] = movies[i]; }
        for (var j = 0; j < cols.length; j++) DB.colById[cols[j].id] = cols[j];
        var unk = movies.filter(function (m) { return m.unidentified || m.needsReview; }).length;
        cls($('nav-unknown'), 'hidden', unk === 0);
        $('nav-unknown-text').innerHTML = 'Não identificados' + (unk ? ' (' + unk + ')' : '');
        done();
      }, failLoad);
    }, failLoad);
  }
  function failLoad() { $('content').innerHTML = '<div class="empty">Não foi possível falar com o Cinemateca. Ele está aberto no computador?</div>'; }

  /** A posição assistida neste aparelho (localStorage) vale se for mais recente que a do app. */
  function applyLocal(m) {
    var raw = load('pos_' + m.id);
    if (!raw) return;
    var p = raw.split('|'), pos = parseFloat(p[0]) || 0, when = p[1] || '';
    if (!m.lastPlayed || when > m.lastPlayed) {
      m.positionSeconds = pos; m.lastPlayed = when;
      m.canResume = pos > 15 && (!m.durationSeconds || pos < m.durationSeconds * 0.95);
      m.progress = m.durationSeconds ? Math.min(1, pos / m.durationSeconds) : 0;
    }
  }

  // ---------------- cards (mesmos templates do App.xaml) ----------------
  function pic(url, title, extra) {
    return '<div class="pic"><div class="ph">' + esc(title) + '</div>' + (url ? '<div class="img" style="background-image:url(\'' + url + '\')"></div>' : '') + (extra || '') + '</div>';
  }
  function movieCard(m) {
    var extra = (m.canResume ? '<div class="prog"><div style="width:' + Math.round(m.progress * 100) + '%"></div></div>' : '') +
      (m.watched ? '<div class="seen">✓ Visto</div>' : '');
    return '<a class="card focusable" href="#/filme/' + m.id + '">' + pic(m.posterUrl, m.title, extra) +
      '<div class="t">' + esc(m.title) + '</div><div class="s">' + (m.year || '&nbsp;') + '</div></a>';
  }
  function resumeCard(m) {
    var left = m.durationSeconds ? 'Faltam ' + duration(Math.max(0, m.durationSeconds - m.positionSeconds)) : '';
    var extra = '<div class="play-dot">' + ICON.play + '</div><div class="prog"><div style="width:' + Math.round(m.progress * 100) + '%"></div></div>';
    return '<a class="card wide focusable" href="#/assistir/' + m.id + '/r">' + pic(m.backdropUrl || m.posterUrl, '', extra) +
      '<div class="t">' + esc(m.title) + '</div><div class="s">' + left + '</div></a>';
  }
  function colCard(c) {
    var extra = '<div class="shade"></div><div class="count">' + ICON.stack + (c.count === 1 ? '1 filme' : c.count + ' filmes') + '</div>';
    return '<a class="card col focusable" href="#/colecao/' + c.id + '"><div class="stack"><div class="l1"></div><div class="l2"></div>' +
      pic(c.posterUrl, c.name, extra) + '</div><div class="t">' + esc(c.name) + '</div><div class="s">' + esc(c.years || '') + '&nbsp;</div></a>';
  }
  function list(items, fn) { var h = ''; for (var i = 0; i < items.length; i++) h += fn(items[i]); return h; }
  function section(title, html, link) {
    return '<div class="section-title">' + title + (link ? '<a class="link focusable" href="' + link + '">Ver todas</a>' : '') + '</div>' + html;
  }
  function stars(n) {
    if (!n) return '';
    var s = '';
    for (var i = 1; i <= 5; i++) s += i <= n ? '★' : '<span class="off">★</span>';
    return s;
  }
  function resumeOf(m) { return m.canResume ? m.positionSeconds : 0; }

  // ---------------- telas ----------------
  function viewHome() {
    var movies = DB.movies;
    if (!movies.length) return '<div class="empty">Nenhum filme na biblioteca ainda. Adicione uma pasta de filmes no Cinemateca do computador.</div>';
    var resume = movies.filter(function (m) { return m.canResume; }).sort(function (a, b) { return (b.lastPlayed || '') > (a.lastPlayed || '') ? 1 : -1; });
    var cols = DB.cols.slice().sort(function (a, b) { var x = a.lastPlayed || '', y = b.lastPlayed || ''; return x === y ? byTitle(a, b) : (y > x ? 1 : -1); });
    var recent = movies.slice().sort(function (a, b) { return b.addedAt > a.addedAt ? 1 : -1; }).slice(0, 20);
    var all = movies.filter(function (m) { return !m.unidentified; }).sort(byTitle);
    var hero = resume[0] || recent.filter(function (m) { return !m.unidentified && m.backdropUrl; })[0] || movies[0];
    var col = hero.collectionId && DB.colById[hero.collectionId];

    var h = '<div class="hero">' + (hero.backdropUrl ? '<div class="img" style="background-image:url(\'' + hero.backdropUrl + '\')"></div>' : '') +
      '<div class="grad"></div><div class="body">' +
      '<div class="kicker">' + (hero.canResume ? 'CONTINUE DE ONDE PAROU' : 'ADICIONADO RECENTEMENTE') + '</div>' +
      '<h1>' + esc(hero.title) + '</h1><div class="sub">' + esc(infoLine(hero)) + '</div>' +
      '<div class="syn" id="hero-syn">' + (col ? 'Parte da coleção ' + esc(col.name) : '') + '</div>' +
      '<div class="buttons"><a class="btn primary focusable" href="#/assistir/' + hero.id + '/' + (hero.canResume ? 'r' : '0') + '">' + ICON.play +
      (hero.canResume ? 'Continuar de ' + time(hero.positionSeconds) : 'Assistir') + '</a>' +
      '<a class="btn focusable" href="#/filme/' + hero.id + '">' + ICON.info + 'Detalhes</a></div></div></div>';
    // sinopse do destaque vem dos detalhes
    get('/api/movies/' + hero.id, function (d) { var e = $('hero-syn'); if (e && d.synopsis) e.innerHTML = esc(d.synopsis); });

    if (resume.length) h += section('Continuar assistindo', '<div class="row">' + list(resume, resumeCard) + '</div>');
    if (cols.length) h += section('Coleções', '<div class="row">' + list(cols, colCard) + '</div>', '#/colecoes');
    h += section('Adicionados recentemente', '<div class="row">' + list(recent, movieCard) + '</div>');
    h += section('Todos os filmes (' + all.length + ')', '<div class="wrap">' + list(all, movieCard) + '</div>');
    return h;
  }

  function infoLine(m) {
    var p = [];
    if (m.year) p.push(m.year);
    if (m.durationSeconds > 0) p.push(duration(m.durationSeconds));
    return p.join('  •  ');
  }

  function viewCollections() {
    var cols = DB.cols.slice().sort(byTitle);
    return '<div class="page-title">Coleções</div><div class="sub" style="margin-bottom:12px">' + cols.length + ' coleções</div>' +
      (cols.length ? '<div class="wrap">' + list(cols, colCard) + '</div>' : '<div class="empty">Nenhuma coleção.</div>');
  }

  function viewMovies(kind) {
    var ms = DB.movies.filter(function (m) { return kind === 'unknown' ? (m.unidentified || m.needsReview) : !m.unidentified; }).sort(byTitle);
    return '<div class="page-title">' + (kind === 'unknown' ? 'Não identificados' : 'Todos os filmes') + '</div>' +
      '<div class="sub" style="margin-bottom:12px">' + (ms.length === 1 ? '1 filme' : ms.length + ' filmes') + '</div>' +
      (ms.length ? '<div class="wrap">' + list(ms, movieCard) + '</div>' : '<div class="empty">Nenhum filme.</div>');
  }

  function viewSearch(q) {
    var n = norm(q);
    function match(s) { return s != null && norm(s).indexOf(n) >= 0; }
    var ms = DB.movies.filter(function (m) { return match(m.title) || match(m.originalTitle) || match(m.year); }).sort(byTitle);
    var cs = DB.cols.filter(function (c) { return match(c.name); }).sort(byTitle);
    var h = '<div class="page-title">Resultados para “' + esc(q) + '”</div>';
    if (cs.length) h += section('Coleções', '<div class="wrap">' + list(cs, colCard) + '</div>');
    h += section('Filmes (' + ms.length + ')', ms.length ? '<div class="wrap">' + list(ms, movieCard) + '</div>' : '<div class="empty">Nada encontrado.</div>');
    return h;
  }

  function viewMovie(id, done) {
    get('/api/movies/' + encodeURIComponent(id), function (d) {
      var m = DB.byId[id] || d;
      d.positionSeconds = m.positionSeconds; d.canResume = m.canResume; d.progress = m.progress;
      var col = d.collectionId && DB.colById[d.collectionId];
      var resume = resumeOf(d);
      var warn = '';
      var probe = document.createElement('video');
      if (probe.canPlayType && d.mimeType && probe.canPlayType(d.mimeType) === '')
        warn = 'Este aparelho talvez não consiga tocar arquivos ' + esc((d.container || '').toUpperCase()) + (d.videoCodec ? ' (' + esc(d.videoCodec) + ')' : '') + '.';

      var h = '<div class="detail">' + (d.backdropUrl || d.posterUrl ? '<div class="bg" style="background-image:url(\'' + (d.backdropUrl || d.posterUrl) + '\')"></div>' : '') +
        '<div class="bgshade"></div><div class="inner">' +
        '<div class="poster"><div class="ph">' + esc(d.title) + '</div>' + (d.posterUrl ? '<div class="img" style="background-image:url(\'' + d.posterUrl + '\')"></div>' : '') + '</div>' +
        '<div class="info">' +
        (col ? '<a class="colink focusable" href="#/colecao/' + col.id + '">' + ICON.stack + esc(col.name) + '</a>' : '') +
        '<h1>' + esc(d.title) + '</h1>' +
        (d.originalTitle && d.originalTitle !== d.title ? '<div class="orig">' + esc(d.originalTitle) + '</div>' : '') +
        '<div class="meta">' + esc(d.infoLine || '') + '</div>' +
        '<div class="stars">' + stars(d.rating) + '</div>' +
        (d.unidentified ? '<div class="warnbar"><b>Vídeo não identificado.</b> Use "Identificar" no Cinemateca do computador.</div>' : '') +
        '<div class="buttons">' +
        '<a class="btn primary big focusable" href="#/assistir/' + d.id + '/' + (resume ? 'r' : '0') + '">' + ICON.play + (resume ? 'Continuar de ' + time(resume) : 'Assistir') + '</a>' +
        (resume ? '<a class="btn big focusable" href="#/assistir/' + d.id + '/0">' + ICON.restart + 'Do início</a>' : '') +
        '</div>' +
        (resume ? '<div class="bigprog"><div style="width:' + Math.round(d.progress * 100) + '%"></div></div>' : '') +
        (warn ? '<div class="warnbar">' + warn + '</div>' : '') +
        '<div class="synopsis">' + esc(d.synopsis || '') + '</div>' +
        '</div></div></div>';
      if (col) {
        get('/api/collections/' + col.id, function (c) {
          var others = c.movies.filter(function (x) { return x.id !== d.id; }).map(function (x) { return DB.byId[x.id] || x; });
          if (others.length) done(h + section('Mais da coleção ' + esc(c.name), '<div class="row">' + list(others, movieCard) + '</div>'));
          else done(h);
        }, function () { done(h); });
      } else done(h);
    }, function () { done('<div class="empty">Filme não encontrado.</div>'); });
  }

  function viewCollection(id, done) {
    get('/api/collections/' + encodeURIComponent(id), function (c) {
      var ms = c.movies.map(function (x) { return DB.byId[x.id] || x; });
      var next = ms.filter(function (m) { return m.canResume; })[0] || ms.filter(function (m) { return !m.watched; })[0] || ms[0];
      var bg = (ms.filter(function (m) { return m.backdropUrl; })[0] || {}).backdropUrl || c.posterUrl;
      var info = [c.count === 1 ? '1 filme' : c.count + ' filmes'];
      if (c.years) info.push(c.years);
      var h = '<div class="detail">' + (bg ? '<div class="bg" style="background-image:url(\'' + bg + '\')"></div>' : '') + '<div class="bgshade"></div><div class="inner">' +
        '<div class="poster c"><div class="ph">' + esc(c.name) + '</div>' + (c.posterUrl ? '<div class="img" style="background-image:url(\'' + c.posterUrl + '\')"></div>' : '') + '</div>' +
        '<div class="info"><div class="kicker">COLEÇÃO</div><h1 style="margin-top:4px">' + esc(c.name) + '</h1>' +
        '<div class="meta">' + esc(info.join('  •  ')) + '</div>' +
        (next ? '<div class="buttons"><a class="btn primary big focusable" href="#/assistir/' + next.id + '/' + (next.canResume ? 'r' : '0') + '">' + ICON.play +
          (next.canResume ? 'Continuar ' + esc(next.title) : 'Assistir coleção') + '</a></div>' : '') +
        (c.overview ? '<div class="synopsis">' + esc(c.overview) + '</div>' : '') +
        '</div></div></div>' + section('Filmes', '<div class="wrap">' + list(ms, movieCard) + '</div>');
      done(h);
    }, function () { done('<div class="empty">Coleção não encontrada.</div>'); });
  }

  // ---------------- rotas (hash: o botão Voltar do celular/navegador funciona) ----------------
  var depth = 0, current = null, playing = null;

  function route() {
    var parts = (location.hash || '#/').replace(/^#\/?/, '').split('/');
    var r = parts[0] || 'inicio', id = parts[1] ? decodeURIComponent(parts[1]) : null;
    if (r !== 'assistir' && playing) stopPlayer();
    if (r === 'assistir') { startPlayer(id, parts[2] === 'r'); return; }

    var nav = { inicio: 'home', colecoes: 'collections', todos: 'all', naoidentificados: 'unknown' }[r];
    var items = document.querySelectorAll('.nav-item');
    for (var i = 0; i < items.length; i++) cls(items[i], 'active', items[i].getAttribute('data-nav') === nav);
    cls($('back'), 'hidden', !!nav);
    if (r !== 'busca' && $('search').value && document.activeElement !== $('search')) $('search').value = '';

    var key = location.hash, saved = scrollMemory[key];
    current = key;
    function show(html) {
      if (current !== key) return;
      $('content').innerHTML = html;
      $('content').scrollTop = saved ? saved.top : 0;
      if (saved && saved.rows) { var rows = $('content').querySelectorAll('.row'); for (var k = 0; k < rows.length && k < saved.rows.length; k++) rows[k].scrollLeft = saved.rows[k]; }
      if (keyboard) focusFirst(saved && saved.focus);
    }
    refresh(function () {
      if (r === 'colecoes') show(viewCollections());
      else if (r === 'todos') show(viewMovies('all'));
      else if (r === 'naoidentificados') show(viewMovies('unknown'));
      else if (r === 'busca') show(viewSearch(id || ''));
      else if (r === 'filme') viewMovie(id, show);
      else if (r === 'colecao') viewCollection(id, show);
      else show(viewHome());
    });
  }

  var scrollMemory = {};
  function remember() {
    if (!current) return;
    var rows = $('content').querySelectorAll('.row'), rs = [];
    for (var i = 0; i < rows.length; i++) rs.push(rows[i].scrollLeft);
    scrollMemory[current] = { top: $('content').scrollTop, rows: rs, focus: focusedHref() };
  }
  function focusedHref() { var f = document.querySelector('.focus'); return f && f.getAttribute('href'); }

  function go(hash) { remember(); depth++; location.hash = hash; }
  function back() {
    if (depth > 0) { depth--; history.back(); return true; }
    var h = location.hash;
    if (h && h !== '#/' && h !== '#/inicio') { location.replace('#/'); return true; }
    return false;
  }

  window.onhashchange = route;
  document.addEventListener('click', function (e) {
    var a = e.target;
    while (a && a.tagName !== 'A') a = a.parentNode;
    if (!a || !a.getAttribute) return;
    var href = a.getAttribute('href');
    if (href && href.charAt(0) === '#') {
      e.preventDefault();
      if (href.indexOf('#/assistir/') === 0) enterFullscreen(); // precisa ser dentro do toque/clique
      go(href);
    }
  }, false);
  var navLinks = document.querySelectorAll('.nav-item');
  for (var n = 0; n < navLinks.length; n++) navLinks[n].setAttribute('href', { home: '#/', collections: '#/colecoes', all: '#/todos', unknown: '#/naoidentificados' }[navLinks[n].getAttribute('data-nav')]);
  $('back').onclick = function (e) { e.preventDefault(); e.stopPropagation(); back(); };

  var searchTimer = null;
  $('search').oninput = function () {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(function () {
      var q = $('search').value.replace(/^\s+|\s+$/g, '');
      var target = q ? '#/busca/' + encodeURIComponent(q) : '#/';
      if (location.hash.indexOf('#/busca/') === 0) location.replace(target); else go(target);
    }, 250);
  };

  // ---------------- foco para controle remoto / teclado ----------------
  var keyboard = false;
  function focusables() {
    var all = document.querySelectorAll(playing ? '#player .none' : '.nav-item:not(.hidden), #back:not(.hidden), #search-box, #content .focusable');
    var out = [];
    for (var i = 0; i < all.length; i++) if (all[i].offsetWidth > 0) out.push(all[i]);
    return out;
  }
  function focused() { return document.querySelector('.focus'); }
  function setFocus(el) {
    var f = focused();
    if (f) cls(f, 'focus', false);
    if (!el) return;
    cls(el, 'focus', true);
    if (el.id === 'search-box') $('search').focus(); else if (document.activeElement === $('search')) $('search').blur();
    reveal(el);
  }
  function focusFirst(href) {
    var list = focusables(), el = null;
    if (href) for (var i = 0; i < list.length; i++) if (list[i].getAttribute('href') === href) { el = list[i]; break; }
    if (!el) el = $('content').querySelector('.focusable') || list[0];
    setFocus(el);
  }
  function reveal(el) {
    var row = el.parentNode;
    if (row && row.className && (' ' + row.className + ' ').indexOf(' row ') >= 0) {
      var l = el.offsetLeft - row.offsetLeft;
      if (l - 20 < row.scrollLeft) row.scrollLeft = Math.max(0, l - 20);
      else if (l + el.offsetWidth + 20 > row.scrollLeft + row.clientWidth) row.scrollLeft = l + el.offsetWidth + 20 - row.clientWidth;
    }
    var c = $('content');
    if (!c.contains(el)) return;
    var r = el.getBoundingClientRect(), cr = c.getBoundingClientRect();
    if (r.top < cr.top + 20) c.scrollTop -= (cr.top + 20 - r.top) + 40;
    else if (r.bottom > cr.bottom - 20) c.scrollTop += (r.bottom - cr.bottom + 20) + 40;
  }
  function move(dir) {
    var cur = focused(), list = focusables();
    if (!cur || list.indexOf(cur) < 0) { focusFirst(); return; }
    var c = cur.getBoundingClientRect(), cx = c.left + c.width / 2, cy = c.top + c.height / 2, best = null, bestScore = 1e9;
    for (var i = 0; i < list.length; i++) {
      var el = list[i];
      if (el === cur) continue;
      var r = el.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2, main, cross;
      if (dir === 39) { if (r.left < c.right - 10) continue; main = r.left - c.right; cross = Math.abs(y - cy); }
      else if (dir === 37) { if (r.right > c.left + 10) continue; main = c.left - r.right; cross = Math.abs(y - cy); }
      else if (dir === 40) { if (r.top < c.bottom - 10) continue; main = r.top - c.bottom; cross = Math.abs(x - cx); }
      else { if (r.bottom > c.top + 10) continue; main = c.top - r.bottom; cross = Math.abs(x - cx); }
      var score = main + cross * 2.5;
      if (score < bestScore) { bestScore = score; best = el; }
    }
    var ct = $('content');
    if ((dir === 38 || dir === 40) && !playing && ct.contains(cur)) {
      // sem item focável na direção, ou o próximo está a mais de uma tela: rola o conteúdo
      var cr = ct.getBoundingClientRect(), step = Math.round(ct.clientHeight * 0.6);
      var far = best && (dir === 40 ? best.getBoundingClientRect().top > cr.bottom + 10 && c.bottom < cr.bottom - step
                                     : best.getBoundingClientRect().bottom < cr.top - 10 && c.top > cr.top + step);
      var canScroll = dir === 40 ? ct.scrollTop + ct.clientHeight < ct.scrollHeight - 1 : ct.scrollTop > 0;
      if (canScroll && (!best || far || !ct.contains(best))) { ct.scrollTop += dir === 40 ? step : -step; return; }
    }
    if (best) setFocus(best);
  }
  function activate() {
    var f = focused();
    if (!f) return;
    if (f.id === 'search-box') { $('search').focus(); return; }
    if (f.id === 'back') { back(); return; }
    var href = f.getAttribute('href');
    if (href) { if (href.indexOf('#/assistir/') === 0) enterFullscreen(); go(href); }
  }

  var BACK = [8, 27, 461, 10009, 166], PLAYPAUSE = [32, 179, 10252, 463], PLAY = [415, 250], PAUSE = [19], STOP = [413, 178], FF = [417, 228], RW = [412, 227];
  document.addEventListener('keydown', function (e) {
    var k = e.keyCode, typing = document.activeElement === $('search');
    if (k >= 37 && k <= 40 || k === 13 || has(BACK, k)) { if (!keyboard) { keyboard = true; cls(document.body, 'tv', true); } }
    if (playing) { playerKey(e, k); return; }
    if (typing) {
      if (k === 40 || k === 13) { e.preventDefault(); $('search').blur(); var first = $('content').querySelector('.focusable'); if (first) setFocus(first); }
      else if (k === 27 || k === 461 || k === 10009) { e.preventDefault(); $('search').blur(); }
      return;
    }
    if (has(BACK, k)) { e.preventDefault(); back(); return; }
    if (k >= 37 && k <= 40) { e.preventDefault(); if (!focused()) focusFirst(); else move(k); return; }
    if (k === 13) { e.preventDefault(); activate(); }
  }, false);

  // TVs: mesma tela, ampliada como na "10-foot UI"
  var isTV = /SmartTV|SMART-TV|Tizen|Web0S|WebOS|NetCast|BRAVIA|HbbTV|AFT|CrKey|GoogleTV|Android TV|VIDAA|Philips/i.test(navigator.userAgent);
  function scaleForTV() {
    var w = window.innerWidth || document.documentElement.clientWidth;
    var big = isTV || (w >= 1700 && !(window.matchMedia && window.matchMedia('(pointer: fine)').matches));
    if (isTV) { keyboard = true; cls(document.body, 'tv', true); }
    document.body.style.zoom = big ? String(Math.min(2.2, w / 1280)) : '';
  }
  scaleForTV();
  window.onresize = scaleForTV;
  try {
    if (window.tizen && tizen.tvinputdevice) ['MediaPlayPause', 'MediaPlay', 'MediaPause', 'MediaStop', 'MediaFastForward', 'MediaRewind'].forEach(function (n) {
      try { tizen.tvinputdevice.registerKey(n); } catch (e) { }
    });
  } catch (e) { }

  // ---------------- player ----------------
  var video = $('video'), osdTimer = null, stallTimer = null, saveTimer = null, failed = false;

  function enterFullscreen() {
    // a página inteira em tela cheia (inclusive na TV, para sumir a barra de endereço do navegador)
    var el = document.documentElement;
    try {
      var fn = el.requestFullscreen || el.webkitRequestFullscreen || el.webkitRequestFullScreen || el.mozRequestFullScreen || el.msRequestFullscreen;
      if (fn) { var r = fn.call(el); if (r && r.catch) r.catch(function () { }); }
    } catch (e) { }
  }
  function exitFullscreen() {
    try {
      var fe = document.fullscreenElement || document.webkitFullscreenElement;
      if (fe) (document.exitFullscreen || document.webkitExitFullscreen || document.webkitCancelFullScreen).call(document);
    } catch (e) { }
  }

  function startPlayer(id, resume) {
    if (playing) stopPlayer();
    var m = DB.byId[id];
    if (!m) { refresh(function () { if (DB.byId[id]) startPlayer(id, resume); else back(); }); return; }
    get('/api/movies/' + encodeURIComponent(id), function (d) { if (playing) { playing.container = d.container; playing.videoCodec = d.videoCodec; } });
    playing = { id: id, title: m.title, duration: m.durationSeconds, start: resume ? resumeOf(m) : 0 };
    failed = false;
    cls($('player'), 'hidden', false);
    cls($('player-msg'), 'hidden', true);
    cls($('spinner'), 'hidden', false);
    $('osd-title').innerHTML = esc(m.title);
    var seeked = false;
    video.onloadedmetadata = function () {
      if (playing && playing.start > 0 && !seeked) { try { video.currentTime = playing.start; } catch (e) { } }
      seeked = true;
    };
    video.onplaying = function () {
      cls($('spinner'), 'hidden', true);
      updateOsd();
      clearTimeout(stallTimer);
      // áudio tocando mas sem imagem = codec de vídeo não suportado
      stallTimer = setTimeout(function () { if (!failed && video.videoWidth === 0 && video.currentTime > 0) fail(); }, 4000);
    };
    video.onpause = updateOsd;
    video.onwaiting = function () { cls($('spinner'), 'hidden', false); };
    video.ontimeupdate = updateOsd;
    video.onerror = function () { fail(); };
    video.onended = function () { store('pos_' + id, '0|' + new Date().toISOString()); back(); };
    video.src = '/api/movies/' + encodeURIComponent(id) + '/stream';
    video.load();
    var p = video.play();
    if (p && p.catch) p.catch(function () { cls($('spinner'), 'hidden', true); showOsd(true); });
    clearTimeout(stallTimer);
    stallTimer = setTimeout(function () { if (!failed && video.readyState === 0) fail(); }, 20000);
    saveTimer = setInterval(savePos, 5000);
    lastPaused = null;
    setPFocus('osd-play');
    showOsd();
  }

  function fail() {
    if (failed || !playing) return;
    failed = true;
    cls($('spinner'), 'hidden', true);
    $('player-msg').innerHTML = 'Formato não suportado por este aparelho' +
      '<small>O navegador não consegue tocar este arquivo' + (playing.container ? ' (' + esc(playing.container.toUpperCase()) + (playing.videoCodec ? ' / ' + esc(playing.videoCodec) : '') + ')' : '') +
      '. Assista pelo computador ou converta para MP4 (H.264/AAC).<br>Pressione Voltar.</small>';
    cls($('player-msg'), 'hidden', false);
    try { video.pause(); } catch (e) { }
  }

  function savePos() {
    if (!playing || failed) return;
    var t = video.currentTime, d = video.duration || playing.duration;
    if (t > 15) store('pos_' + playing.id, (d && t >= d * 0.95 ? 0 : Math.floor(t)) + '|' + new Date().toISOString());
  }

  function stopPlayer() {
    savePos();
    playing = null; scrub = null;
    clearInterval(saveTimer); clearTimeout(stallTimer); clearTimeout(osdTimer);
    video.onloadedmetadata = video.onplaying = video.onpause = video.onwaiting = video.ontimeupdate = video.onerror = video.onended = null;
    try { video.pause(); } catch (e) { }
    video.removeAttribute('src');
    try { video.load(); } catch (e) { }
    cls($('player'), 'hidden', true);
    exitFullscreen();
  }

  function osdVisible() { return (' ' + $('osd').className + ' ').indexOf(' hidden ') < 0; }
  function hideOsd() { clearTimeout(osdTimer); cls($('osd'), 'hidden', true); }
  // o menu some sozinho após 5 s sem interação (inclusive pausado), deixando só o vídeo
  function showOsd(stay) {
    cls($('osd'), 'hidden', false);
    updateOsd();
    clearTimeout(osdTimer);
    if (!stay) osdTimer = setTimeout(hideOsd, 5000);
  }
  // navegação pelo controle remoto entre os botões do menu do player
  var PROWS = [['osd-back'], ['osd-rw', 'osd-play', 'osd-ff'], ['bar', 'osd-fs']], pfocus = 'osd-play';
  function pos(id) { for (var r = 0; r < PROWS.length; r++) for (var c = 0; c < PROWS[r].length; c++) if (PROWS[r][c] === id) return [r, c]; return [1, 1]; }
  function setPFocus(id) {
    var old = $(pfocus); if (old) cls(old, 'pfocus', false);
    pfocus = id;
    if (keyboard) cls($(id), 'pfocus', true);
  }
  function movePFocus(k) {
    var p = pos(pfocus), r = p[0], c = p[1];
    if (k === 38) r = Math.max(0, r - 1); else if (k === 40) r = Math.min(PROWS.length - 1, r + 1);
    else if (k === 37) c = c - 1; else if (k === 39) c = c + 1;
    if (k === 37 || k === 39) { if (c < 0 || c >= PROWS[r].length) return; }
    else if (r !== p[0]) c = r === 1 ? 1 : 0; // subindo/descendo: cai no play ou no primeiro item da linha
    setPFocus(PROWS[r][c]);
  }
  function activatePFocus() {
    if (pfocus === 'osd-back') back();
    else if (pfocus === 'osd-rw') seek(-10);
    else if (pfocus === 'osd-ff') seek(10);
    else if (pfocus === 'osd-fs') { if (document.fullscreenElement || document.webkitFullscreenElement) exitFullscreen(); else enterFullscreen(); showOsd(); }
    else togglePlay();
  }
  var lastPaused = null;
  function updateOsd() {
    if (!playing || scrub) return;
    var d = video.duration || playing.duration || 0;
    $('osd-time').innerHTML = time(video.currentTime);
    $('osd-dur').innerHTML = d ? time(d) : '';
    $('osd-fill').style.width = d ? (Math.min(1, video.currentTime / d) * 100) + '%' : '0';
    // SVG não tem className de texto em navegadores antigos de TV: troca o desenho do ícone direto
    var paused = video.paused;
    if (paused !== lastPaused) {
      lastPaused = paused;
      $('ico-pp').setAttribute('d', paused ? 'M8 5.1v13.8c0 .8.9 1.3 1.6.9l11-6.9a1 1 0 0 0 0-1.8l-11-6.9C8.9 3.8 8 4.3 8 5.1z' : 'M6 4h4v16H6zM14 4h4v16h-4z');
      $('osd-play').setAttribute('title', paused ? 'Reproduzir' : 'Pausar');
      cls($('osd'), 'paused', paused);
    }
  }
  function togglePlay() {
    if (video.paused) { var p = video.play(); if (p && p.catch) p.catch(function () { }); } else video.pause();
    updateOsd();
    showOsd();
  }
  function seek(delta) {
    var d = video.duration || 1e9;
    try { video.currentTime = Math.max(0, Math.min(d - 1, video.currentTime + delta)); } catch (e) { }
    showOsd();
  }
  // segurar ← / → (ou retroceder/avançar) vai acumulando o salto, cada vez mais rápido;
  // a barra mostra a prévia e o vídeo só pula ao soltar a tecla
  var scrub = null;
  function scrubStep(dir) {
    var d = video.duration || playing.duration || 0;
    if (!scrub) scrub = { t: video.currentTime, n: 0 };
    scrub.n++;
    var step = scrub.n < 8 ? 10 : scrub.n < 20 ? 30 : 60;
    scrub.t = Math.max(0, Math.min(d ? d - 1 : 1e9, scrub.t + dir * step));
    setPFocus('bar');
    showOsd();
    $('osd-time').innerHTML = time(scrub.t);
    if (d) $('osd-fill').style.width = (Math.min(1, scrub.t / d) * 100) + '%';
  }
  function scrubEnd() {
    if (!scrub) return;
    var t = scrub.t; scrub = null;
    try { video.currentTime = t; } catch (e) { }
    showOsd();
  }
  document.addEventListener('keyup', function (e) {
    var k = e.keyCode;
    if (playing && (k === 37 || k === 39 || has(FF, k) || has(RW, k))) scrubEnd();
  }, false);
  function playerKey(e, k) {
    e.preventDefault();
    if (e.repeat && !failed && (k === 37 || k === 39 || has(FF, k) || has(RW, k))) { scrubStep(k === 39 || has(FF, k) ? 1 : -1); return; }
    if (has(BACK, k) || has(STOP, k)) { back(); return; }
    if (failed) return;
    if (has(PLAYPAUSE, k)) togglePlay();
    else if (has(PLAY, k)) { video.play(); showOsd(); }
    else if (has(PAUSE, k)) { video.pause(); showOsd(); }
    else if (has(FF, k)) seek(10);
    else if (has(RW, k)) seek(-10);
    else if (!osdVisible()) {
      // menu escondido: setas laterais avançam/voltam direto; qualquer outra tecla só mostra o menu
      if (k === 39) { setPFocus('bar'); seek(10); }
      else if (k === 37) { setPFocus('bar'); seek(-10); }
      else if (k === 13) { setPFocus('osd-play'); togglePlay(); }
      else { setPFocus('osd-play'); showOsd(); }
    }
    else if (pfocus === 'bar' && (k === 37 || k === 39)) seek(k === 39 ? 10 : -10);
    else if (k >= 37 && k <= 40) { movePFocus(k); showOsd(); }
    else if (k === 13) activatePFocus();
    else showOsd();
  }

  // toque / mouse no player
  function tap(id, fn) { $(id).onclick = function (e) { e.preventDefault(); e.stopPropagation(); fn(e); }; }
  tap('osd-back', function () { back(); });
  tap('osd-play', togglePlay);
  tap('osd-rw', function () { seek(-10); });
  tap('osd-ff', function () { seek(10); });
  tap('osd-fs', function () { if (document.fullscreenElement || document.webkitFullscreenElement) exitFullscreen(); else enterFullscreen(); });
  tap('bar', function (e) {
    var r = $('bar').getBoundingClientRect(), d = video.duration || playing && playing.duration;
    if (d) { try { video.currentTime = Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)) * d; } catch (x) { } }
    showOsd();
  });
  $('player').onclick = function (e) {
    if (failed) { back(); return; }
    // clique em espaço livre (fora dos botões e da barra) pausa/continua
    for (var t = e.target; t && t !== this; t = t.parentNode) if (t.tagName === 'A' || t.id === 'bar') return;
    togglePlay();
  };
  // qualquer movimento do mouse/ponteiro do controle abre o menu (e reinicia os 5 s)
  var lastMove = '';
  $('player').onmousemove = function (e) {
    var k = e.screenX + ',' + e.screenY;
    if (k === lastMove) return; // alguns navegadores disparam mousemove sem o ponteiro ter mexido
    lastMove = k;
    if (playing) showOsd();
  };

  route();
})();
