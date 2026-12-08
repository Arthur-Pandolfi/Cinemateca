/* Cinemateca na TV — ES5 puro (navegadores de TV antigos: Tizen / webOS). */
(function () {
  'use strict';

  var KEY = { LEFT: 37, UP: 38, RIGHT: 39, DOWN: 40, ENTER: 13 };
  var BACK_KEYS = [8, 27, 461, 10009, 166];
  var PLAYPAUSE_KEYS = [32, 179, 10252, 463];
  var PLAY_KEYS = [415, 250];
  var PAUSE_KEYS = [19];
  var STOP_KEYS = [413, 178];
  var FF_KEYS = [417, 228];
  var RW_KEYS = [412, 227];

  function $(id) { return document.getElementById(id); }
  function has(arr, v) { for (var i = 0; i < arr.length; i++) if (arr[i] === v) return true; return false; }
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
  function fmt(s) {
    s = Math.max(0, Math.floor(s || 0));
    var h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), x = s % 60;
    return (h > 0 ? h + ':' + (m < 10 ? '0' : '') : '') + m + ':' + (x < 10 ? '0' : '') + x;
  }
  function getJSON(url, ok, fail) {
    var x = new XMLHttpRequest();
    x.open('GET', url, true);
    x.onreadystatechange = function () {
      if (x.readyState !== 4) return;
      if (x.status === 200) { try { ok(JSON.parse(x.responseText)); } catch (e) { if (fail) fail(); } }
      else if (fail) fail();
    };
    x.send();
  }
  function store(k, v) { try { if (v == null) localStorage.removeItem(k); else localStorage.setItem(k, v); } catch (e) { } }
  function load(k) { try { return localStorage.getItem(k); } catch (e) { return null; } }

  // ---------- estado ----------
  var stack = [];      // telas anteriores: { name, focus, scroll, collection }
  var view = null;     // { name: 'grid'|'details'|'player', ... }
  var focusables = [];
  var focusIndex = 0;

  function setFocus(i) {
    if (!focusables.length) return;
    i = Math.max(0, Math.min(focusables.length - 1, i));
    if (focusables[focusIndex]) focusables[focusIndex].className = focusables[focusIndex].className.replace(/ ?\bfocus\b/g, '');
    focusIndex = i;
    var el = focusables[i];
    el.className += ' focus';
    if (view && view.name === 'grid') scrollIntoView(el);
  }

  function scrollIntoView(el) {
    var screen = $('screen-grid');
    var top = el.offsetTop, h = el.offsetHeight, vh = screen.clientHeight;
    if (top - 40 < screen.scrollTop) screen.scrollTop = Math.max(0, top - 40);
    else if (top + h + 60 > screen.scrollTop + vh) screen.scrollTop = top + h + 60 - vh;
  }

  /** Navegação espacial: escolhe o elemento mais próximo na direção da seta. */
  function move(dir) {
    var cur = focusables[focusIndex];
    if (!cur) return;
    var c = rect(cur), best = -1, bestScore = 1e9;
    for (var i = 0; i < focusables.length; i++) {
      if (i === focusIndex) continue;
      var r = rect(focusables[i]);
      var dx = r.cx - c.cx, dy = r.cy - c.cy, main, cross;
      if (dir === KEY.RIGHT) { if (dx <= 5) continue; main = dx; cross = Math.abs(dy); }
      else if (dir === KEY.LEFT) { if (dx >= -5) continue; main = -dx; cross = Math.abs(dy); }
      else if (dir === KEY.DOWN) { if (dy <= 5) continue; main = dy; cross = Math.abs(dx); }
      else { if (dy >= -5) continue; main = -dy; cross = Math.abs(dx); }
      var score = main + cross * 3;
      if (score < bestScore) { bestScore = score; best = i; }
    }
    if (best >= 0) setFocus(best);
  }
  function rect(el) {
    var x = 0, y = 0, e = el;
    while (e) { x += e.offsetLeft; y += e.offsetTop; e = e.offsetParent; }
    return { cx: x + el.offsetWidth / 2, cy: y + el.offsetHeight / 2 };
  }

  function show(name) {
    $('screen-grid').className = 'screen' + (name === 'grid' ? '' : ' hidden');
    $('screen-details').className = 'screen' + (name === 'details' ? '' : ' hidden');
    $('screen-player').className = name === 'player' ? '' : 'hidden';
    $('top').className = name === 'player' ? 'hidden' : '';
  }

  function push(next) {
    if (view) {
      view.focus = focusIndex;
      view.scroll = $('screen-grid').scrollTop;
      stack.push(view);
    }
    open(next);
  }

  function back() {
    if (view && view.name === 'player') stopPlayer();
    if (!stack.length) return false;
    open(stack.pop(), true);
    return true;
  }

  function open(v, restoring) {
    view = v;
    if (v.name === 'grid') renderGrid(v, restoring);
    else if (v.name === 'details') renderDetails(v, restoring);
    else if (v.name === 'player') startPlayer(v);
  }

  // ---------- grade ----------
  function renderGrid(v, restoring) {
    show('grid');
    $('crumb').innerHTML = v.collection ? esc(v.collection.name) : '';
    var grid = $('grid');
    if (v.items) return fill(v.items);
    grid.innerHTML = '';
    if (v.collection) {
      getJSON('/api/collections/' + encodeURIComponent(v.collection.id), function (c) {
        v.items = c.movies.map(function (m) { return { type: 'movie', data: m }; });
        fill(v.items);
      });
    } else {
      getJSON('/api/collections', function (cols) {
        getJSON('/api/movies', function (movies) {
          var colIds = {}, items = [];
          cols.forEach(function (c) { colIds[c.id] = 1; items.push({ type: 'collection', data: c }); });
          movies.forEach(function (m) { if (!m.collectionId || !colIds[m.collectionId]) items.push({ type: 'movie', data: m }); });
          items.sort(function (a, b) {
            var x = (a.data.title || a.data.name || '').toLowerCase(), y = (b.data.title || b.data.name || '').toLowerCase();
            return x < y ? -1 : x > y ? 1 : 0;
          });
          v.items = items;
          fill(items);
        });
      });
    }

    function fill(items) {
      var html = [];
      for (var i = 0; i < items.length; i++) {
        var it = items[i], d = it.data, isCol = it.type === 'collection';
        var title = isCol ? d.name : d.title;
        var sub = isCol ? (d.count === 1 ? '1 filme' : d.count + ' filmes') : (d.year || '') + (d.rating ? '  ' + stars(d.rating, true) : '');
        html.push('<div class="card' + (isCol ? ' collection' : '') + '" data-i="' + i + '">' +
          '<div class="img"' + (d.posterUrl ? ' style="background-image:url(\'' + d.posterUrl + '\')"' : '') + '>' +
          (d.posterUrl ? '' : '<div class="ph">' + esc(title) + '</div>') +
          (isCol ? '<div class="badge">' + d.count + '</div>' : '') + '</div>' +
          '<div class="t">' + esc(title) + '</div><div class="s">' + esc(sub) + '</div></div>');
      }
      grid.innerHTML = html.join('');
      $('empty').className = items.length ? 'empty hidden' : 'empty';
      focusables = Array.prototype.slice.call(grid.childNodes);
      focusIndex = 0;
      if (restoring && v.scroll) $('screen-grid').scrollTop = v.scroll; else $('screen-grid').scrollTop = 0;
      setFocus(restoring && v.focus ? v.focus : 0);
    }
  }

  function stars(n, plain) {
    if (plain) return new Array(n + 1).join('★');
    var s = '';
    for (var i = 1; i <= 5; i++) s += i <= n ? '★' : '<span class="off">★</span>';
    return s;
  }

  function activateGrid() {
    var it = view.items && view.items[focusIndex];
    if (!it) return;
    if (it.type === 'collection') push({ name: 'grid', collection: it.data });
    else push({ name: 'details', id: it.data.id });
  }

  // ---------- detalhes ----------
  function renderDetails(v, restoring) {
    show('details');
    focusables = [];
    getJSON('/api/movies/' + encodeURIComponent(v.id), function (m) {
      v.movie = m;
      $('crumb').innerHTML = esc(m.collectionName || '');
      $('d-title').innerHTML = esc(m.title);
      var meta = [];
      if (m.year) meta.push(m.year);
      if (m.genre) meta.push(esc(m.genre));
      if (m.durationSeconds > 0) meta.push(fmt(m.durationSeconds));
      if (m.resolution) meta.push(esc(m.resolution));
      $('d-meta').innerHTML = meta.join('  •  ');
      $('d-stars').innerHTML = m.rating ? stars(m.rating) : '';
      $('d-synopsis').innerHTML = esc(m.synopsis || '');
      var p = $('d-poster');
      if (m.posterUrl) { p.src = m.posterUrl; p.className = 'd-poster'; } else p.className = 'd-poster hidden';
      $('d-backdrop').style.backgroundImage = m.backdropUrl ? "url('" + m.backdropUrl + "')" : 'none';

      var resume = resumePosition(m);
      var rb = $('b-resume');
      rb.innerHTML = 'Continuar de ' + fmt(resume);
      rb.className = 'btn primary focusable' + (resume > 0 ? '' : ' hidden');
      $('b-play').innerHTML = resume > 0 ? 'Assistir do início' : 'Assistir';
      $('b-play').className = 'btn focusable';

      var warn = '';
      var probe = document.createElement('video');
      if (probe.canPlayType && m.mimeType && probe.canPlayType(m.mimeType) === '') warn = 'Atenção: o formato ' + m.container.toUpperCase() + ' talvez não seja suportado pela TV.';
      $('d-warn').innerHTML = esc(warn);
      $('d-warn').className = warn ? 'warn' : 'warn hidden';

      focusables = resume > 0 ? [rb, $('b-play')] : [$('b-play')];
      focusIndex = 0;
      setFocus(0);
    }, function () { back(); });
  }

  function resumePosition(m) {
    var local = parseFloat(load('pos_' + m.id) || '0') || 0;
    var pos = Math.max(local, m.canResume ? m.positionSeconds : 0);
    if (m.durationSeconds > 0 && pos >= m.durationSeconds * 0.95) pos = 0;
    return pos > 15 ? pos : 0;
  }

  function activateDetails() {
    var el = focusables[focusIndex], m = view.movie;
    if (!m || !el) return;
    push({ name: 'player', movie: m, start: el.id === 'b-resume' ? resumePosition(m) : 0 });
  }

  // ---------- player ----------
  var video = $('video'), osdTimer = null, stallTimer = null, saveTimer = null, failed = false;

  function startPlayer(v) {
    show('player');
    failed = false;
    focusables = [];
    $('player-msg').className = 'player-msg hidden';
    $('osd-title').innerHTML = esc(v.movie.title);
    $('spinner').className = 'spinner';
    var started = false;
    video.onloadedmetadata = function () {
      if (v.start > 0 && !started) { try { video.currentTime = v.start; } catch (e) { } }
      started = true;
    };
    video.onplaying = function () {
      $('spinner').className = 'spinner hidden';
      clearTimeout(stallTimer);
      // áudio tocando mas sem imagem = codec de vídeo não suportado
      stallTimer = setTimeout(function () { if (!failed && video.videoWidth === 0 && video.currentTime > 0) fail(); }, 4000);
    };
    video.onwaiting = function () { $('spinner').className = 'spinner'; };
    video.ontimeupdate = updateOsd;
    video.onerror = function () { fail(); };
    video.onended = function () { store('pos_' + v.movie.id, null); back(); };
    video.src = v.movie.streamUrl;
    video.load();
    var p = video.play();
    if (p && p.catch) p.catch(function () { });
    // nada carregou depois de um bom tempo: provavelmente formato não suportado
    clearTimeout(stallTimer);
    stallTimer = setTimeout(function () { if (!failed && video.readyState === 0) fail(); }, 20000);
    saveTimer = setInterval(savePos, 5000);
    showOsd();
  }

  function fail() {
    if (failed || !view || view.name !== 'player') return;
    failed = true;
    $('spinner').className = 'spinner hidden';
    var c = (view.movie.container || '').toUpperCase();
    $('player-msg').innerHTML = 'Formato não suportado pela TV' +
      '<small>O navegador da TV não consegue tocar este arquivo (' + esc(c) + (view.movie.videoCodec ? ' / ' + esc(view.movie.videoCodec) : '') +
      '). Assista pelo computador ou converta para MP4 (H.264/AAC).<br>Pressione Voltar.</small>';
    $('player-msg').className = 'player-msg';
    try { video.pause(); } catch (e) { }
  }

  function savePos() {
    if (!view || view.name !== 'player' || failed) return;
    var t = video.currentTime, d = video.duration || view.movie.durationSeconds;
    if (t > 15 && (!d || t < d * 0.95)) store('pos_' + view.movie.id, String(Math.floor(t)));
    else if (d && t >= d * 0.95) store('pos_' + view.movie.id, null);
  }

  function stopPlayer() {
    savePos();
    clearInterval(saveTimer); clearTimeout(stallTimer); clearTimeout(osdTimer);
    video.onloadedmetadata = video.onplaying = video.onwaiting = video.ontimeupdate = video.onerror = video.onended = null;
    try { video.pause(); } catch (e) { }
    video.removeAttribute('src');
    try { video.load(); } catch (e) { }
    try { if (document.exitFullscreen && document.fullscreenElement) document.exitFullscreen(); } catch (e) { }
  }

  function showOsd() {
    $('osd').className = 'osd';
    updateOsd();
    clearTimeout(osdTimer);
    osdTimer = setTimeout(function () { if (!video.paused) $('osd').className = 'osd hidden'; }, 4000);
  }

  function updateOsd() {
    var d = video.duration || (view && view.movie && view.movie.durationSeconds) || 0;
    $('osd-time').innerHTML = fmt(video.currentTime);
    $('osd-dur').innerHTML = d ? fmt(d) : '';
    $('osd-state').innerHTML = video.paused ? '❚❚ Pausado' : '';
    $('osd-fill').style.width = d ? (Math.min(1, video.currentTime / d) * 100) + '%' : '0';
  }

  function togglePlay() {
    if (video.paused) { var p = video.play(); if (p && p.catch) p.catch(function () { }); } else video.pause();
    showOsd();
  }

  function seek(delta) {
    var d = video.duration || 1e9;
    try { video.currentTime = Math.max(0, Math.min(d - 1, video.currentTime + delta)); } catch (e) { }
    showOsd();
  }

  function playerKey(k) {
    if (failed) return;
    if (k === KEY.ENTER || has(PLAYPAUSE_KEYS, k)) togglePlay();
    else if (has(PLAY_KEYS, k)) { video.play(); showOsd(); }
    else if (has(PAUSE_KEYS, k)) { video.pause(); showOsd(); }
    else if (k === KEY.RIGHT || has(FF_KEYS, k)) seek(10);
    else if (k === KEY.LEFT || has(RW_KEYS, k)) seek(-10);
    else if (k === KEY.UP || k === KEY.DOWN) showOsd();
  }

  // ---------- teclado / controle remoto ----------
  document.addEventListener('keydown', function (e) {
    var k = e.keyCode;
    if (!view) return;
    if (has(BACK_KEYS, k) || (view.name === 'player' && has(STOP_KEYS, k))) {
      if (back()) e.preventDefault();
      else if (k === 8) e.preventDefault(); // na tela inicial, Backspace não sai da página
      return;
    }
    e.preventDefault();
    if (view.name === 'player') return playerKey(k);
    if (k === KEY.ENTER) return view.name === 'grid' ? activateGrid() : activateDetails();
    if (k >= 37 && k <= 40) move(k);
  }, false);

  // mouse/toque também funcionam (útil para testar no PC)
  document.addEventListener('click', function (e) {
    if (!view || view.name === 'player') { togglePlay(); return; }
    var el = e.target;
    while (el && el !== document.body) {
      for (var i = 0; i < focusables.length; i++) if (focusables[i] === el) {
        setFocus(i);
        return view.name === 'grid' ? activateGrid() : activateDetails();
      }
      el = el.parentNode;
    }
  }, false);

  // Tizen: pede as teclas de mídia (só funciona como app; no navegador é ignorado)
  try {
    if (window.tizen && tizen.tvinputdevice) ['MediaPlayPause', 'MediaPlay', 'MediaPause', 'MediaStop', 'MediaFastForward', 'MediaRewind'].forEach(function (n) {
      try { tizen.tvinputdevice.registerKey(n); } catch (e) { }
    });
  } catch (e) { }

  open({ name: 'grid' });
})();
