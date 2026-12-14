/*
 * TTPlayer-Echo network music frontend.
 * Portions adapted from EchoMusic (https://github.com/hoowhoami/EchoMusic),
 * licensed under GPL-3.0. This file is part of TTPlayer-Echo (GPL-3.0).
 */
'use strict';

var S = {
  tab: (function () {
    var m = /[?&]tab=([a-z]+)/.exec(location.search);
    return m ? m[1] : 'rec';
  })(),
  quality: '128',
  rec: null,
  playHistory: null,
  rankList: null,
  rankId: null,
  rankSongs: null,
  searchSongs: null,
  playlist: null,
  mine: null,
  radio: null,
  radioClass: null,
  radioFm: null,
  radioMix: null,
  radioCur: null,
  radioBusy: false,
  personal: null,
  queue: [],
  index: -1,
  currentKey: '',
  shuffleAll: null, /* 点亮“随机播放全部”的页面：{key:'play'|'rank:<id>'} */
  favKeys: {}, /* 已加入“我喜欢”的歌：key -> fileid（fileid 用于剔除） */
  playing: false,
  status: 'stopped',
  loggedin: false,
  user: null,
  loadingTab: '',
  lastError: '',
  loginShown: false,
  lastStatus: ''
};

var QUAL_LABEL = { '128': '标准', '320': '高品', 'flac': '无损' };

/* ---------------- helpers ---------------- */
function $(s) { return document.querySelector(s); }
function mk(tag, cls, txt) {
  var e = document.createElement(tag);
  if (cls) e.className = cls;
  if (txt != null) e.textContent = txt;
  return e;
}
function api(p) {
  return fetch('/api' + p).then(function (r) { return r.json(); }).catch(function () { return null; });
}
function post(p, obj) {
  return fetch(p, {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(obj || {})
  }).then(function (r) { return r.json(); }).catch(function () { return null; });
}
function fmt(sec) {
  sec = Math.max(0, Math.floor(sec || 0));
  var m = Math.floor(sec / 60), s = sec % 60;
  return m + ':' + (s < 10 ? '0' : '') + s;
}
function pic(u) {
  if (!u) return '';
  return String(u).replace('{size}', '240');
}
function toast(msg) {
  var t = $('#toast');
  t.textContent = msg;
  t.classList.remove('hide');
  clearTimeout(t._h);
  t._h = setTimeout(function () { t.classList.add('hide'); }, 2600);
}
/*
 * 页内确认框：原生 confirm 由 WebView2 自己绘制，尺寸按固定 CSS 像素计算，
 * 不跟随本页根字号（面板大小/系统 DPI 缩放），在高缩放或小面板上会显示不全。
 * 这里改成页面内对话框，宽度、字号、间距都用 em，自动跟随整页缩放。
 */
function askConfirm(msg, okText, cancelText) {
  return new Promise(function (resolve) {
    var mask = mk('div', 'modal confirm');
    var box = mk('div', 'dialog');
    var text = mk('div', 'cmsg', msg);
    var acts = mk('div', 'cacts');
    var no = mk('button', 'cbtn', cancelText || '取消');
    var yes = mk('button', 'cbtn cok', okText || '确定');
    var closed = false;
    function done(ok) {
      if (closed) return;
      closed = true;
      document.removeEventListener('keydown', onKey, true);
      if (mask.parentNode) mask.parentNode.removeChild(mask);
      resolve(ok);
    }
    function onKey(e) {
      if (e.keyCode === 27) { e.preventDefault(); e.stopPropagation(); done(false); }
      else if (e.keyCode === 13) { e.preventDefault(); e.stopPropagation(); done(true); }
    }
    no.onclick = function () { done(false); };
    yes.onclick = function () { done(true); };
    mask.onmousedown = function (e) { if (e.target === mask) done(false); };
    acts.appendChild(no);
    acts.appendChild(yes);
    box.appendChild(text);
    box.appendChild(acts);
    mask.appendChild(box);
    $('#app').appendChild(mask);
    document.addEventListener('keydown', onKey, true);
    try { yes.focus(); } catch (err) {}
  });
}
function retryBox(msg, onRetry) {
  var b = mk('div', 'empty');
  b.appendChild(mk('b', '', msg));
  var btn = mk('button', 'btn ghost', '重试');
  btn.style.marginTop = '10px';
  btn.onclick = onRetry;
  b.appendChild(btn);
  return b;
}

/* ---------------- mappers ---------------- */
function fromSearch(r) {
  return {
    name: r.SongName || r.FileName || '',
    singer: r.SingerName || '',
    album: r.AlbumName || '',
    cover: pic(r.Image || r.AlbumImage || ''),
    hash: r.FileHash || '',
    hash320: r.HQFileHash || '',
    hashFlac: r.SQFileHash || '',
    albumId: r.AlbumID || 0,
    albumAudioId: r.MixSongID || r.Audioid || 0,
    duration: r.Duration || 0
  };
}
function fromRank(s) {
  var ai = s.audio_info || {}, al = s.album_info || {};
  return {
    name: s.songname || '',
    singer: s.author_name || '',
    album: al.album_name || '',
    cover: pic(al.sizable_cover || ''),
    hash: ai.hash_128 || '',
    hash320: ai.hash_320 || '',
    hashFlac: ai.hash_flac || '',
    albumId: s.album_id || 0,
    albumAudioId: s.album_audio_id || 0,
    duration: Math.round((ai.duration_128 || 0) / 1000)
  };
}
function fromRec(s) {
  return {
    name: s.songname || '',
    singer: s.author_name || '',
    album: s.album_name || '',
    cover: pic(s.sizable_cover || ''),
    hash: s.hash || '',
    hash320: s.hash_320 || '',
    hashFlac: s.hash_flac || '',
    albumId: s.album_id || 0,
    albumAudioId: s.mixsongid || s.album_audio_id || 0,
    duration: s.time_length || 0
  };
}
function fromPl(s) {
  var sg = s.singerinfo || [];
  var goods = s.relate_goods || [];
  var h320 = '', hflac = '';
  for (var i = 0; i < goods.length; i++) {
    var b = goods[i].bitrate || 0;
    if (b === 320) h320 = goods[i].hash;
    if (b > 320) hflac = goods[i].hash;
  }
  var al = s.albuminfo || {};
  var names = [];
  for (var j = 0; j < sg.length; j++) names.push(sg[j].name);
  return {
    name: s.name || s.filename || '',
    singer: names.join('、') || s.singername || '',
    album: al.name || s.album_name || '',
    cover: pic(al.sizable_cover || s.cover || ''),
    hash: s.hash || '',
    hash320: h320,
    hashFlac: hflac,
    albumId: s.album_id || 0,
    albumAudioId: s.mixsongid || s.album_audio_id || 0,
    duration: s.timelen || 0
  };
}

/* 电台（fm）里的歌曲：名字形如「歌手 - 歌名」，没有独立歌手字段 */
function splitName(nm) {
  var s = String(nm || '');
  var i = s.indexOf(' - ');
  if (i > 0) return { singer: s.slice(0, i), name: s.slice(i + 3) };
  return { singer: '', name: s };
}

function fromFm(s) {
  var parts = splitName(s.name);
  return {
    name: parts.name,
    singer: parts.singer || '酷狗电台',
    album: '',
    cover: '',
    hash: s.hash || '',
    hash320: s['320hash'] || s.hash_320 || '',
    hashFlac: s.hash_flac || s.hashflac || '',
    albumId: s.album_id || 0,
    albumAudioId: s.album_audio_id || s.audio_id || 0,
    duration: Math.round((s.time || 0) / 1000)
  };
}

function fromPersonal(s) {
  var names = [];
  var sg = s.singerinfo || [];
  for (var i = 0; i < sg.length; i++) names.push(sg[i].name);
  var parts = splitName(s.songname || s.filename || '');
  return {
    name: parts.name,
    singer: names.join('、') || parts.singer || '私人FM',
    album: '',
    cover: '',
    hash: s.hash || '',
    hash320: s.hash_320 || '',
    hashFlac: s.hash_flac || '',
    albumId: s.album_id || 0,
    albumAudioId: s.mixsongid || s.album_audio_id || 0,
    duration: s.time_length || 0
  };
}

function pickHash(t) {
  if (S.quality === 'flac' && t.hashFlac) return t.hashFlac;
  if (S.quality !== '128' && t.hash320) return t.hash320;
  return t.hash;
}

/* ---------------- views ---------------- */
function setTab(tab) {
  if (tab !== S.tab) S.shuffleAll = null;
  S.tab = tab;
  /* 每次进入"我的"都重新拉歌单，收藏/网页添加后能看到最新内容 */
  if (tab === 'mine') S.mine = null;
  /* 每次进入"播放"都重新拉取播放历史，确保当前曲目和顺序最新 */
  if (tab === 'play') S.playHistory = null;
  var links = document.querySelectorAll('#tabs a');
  for (var i = 0; i < links.length; i++) links[i].className = links[i].dataset.tab === tab ? 'on' : '';
  render();
}

var reportedTab = '';
/* 把当前页签报给宿主：只有“播放”页解锁歌单窗口底部的原生工具栏。 */
function reportTab() {
  if (reportedTab === S.tab) return;
  reportedTab = S.tab;
  post('/tab', { tab: S.tab });
}

function render() {
  reportTab();
  var v = $('#view');
  v.innerHTML = '';
  if (S.tab === 'rec') renderRec(v);
  else if (S.tab === 'play') renderPlay(v);
  else if (S.tab === 'rank') renderRank(v);
  else if (S.tab === 'search') renderSearch(v);
  else if (S.tab === 'radio') renderRadio(v);
  else if (S.tab === 'list') renderPlaylist();
  else renderMine(v);
}

function sectionHeader(title, sub, actionText, action, shuffle) {
  var s = mk('div', 'sect');
  var h = mk('div', 'h', title);
  if (sub) { var em = mk('em', '', sub); h.appendChild(em); }
  s.appendChild(h);
  if (actionText || shuffle) {
    var acts = mk('div', 'acts');
    if (shuffle) {
      var lit = !!(S.shuffleAll && S.shuffleAll.key === shuffle.key);
      var r = mk('button', 'all shuffle' + (lit ? ' on' : ''), '随机播放全部');
      r.title = '随机播放该页全部歌曲';
      r.onclick = function () { toggleShuffleAll(shuffle.list, shuffle.key, r); };
      acts.appendChild(r);
    }
    if (actionText) {
      var a = mk('button', 'all', actionText);
      a.onclick = action;
      acts.appendChild(a);
    }
    s.appendChild(acts);
  }
  return s;
}

/* 点亮“随机播放全部”：把整页歌曲洗牌后开始播放；再点一次只熄灭，不打断播放。 */
function toggleShuffleAll(list, key, button) {
  if (!S.loggedin) { openLogin(); return; }
  if (!list || !list.length) { toast('这一页还没有可播放的歌曲'); return; }
  if (S.shuffleAll && S.shuffleAll.key === key) {
    S.shuffleAll = null;
    button.classList.remove('on');
    return;
  }
  S.shuffleAll = { key: key };
  button.classList.add('on');
  playAt(shuffled(list), 0, { shuffle: true });
}

function renderSongs(container, songs, onPlay, opts) {
  opts = opts || {};
  if (!songs || !songs.length) {
    var e = mk('div', 'empty');
    e.innerHTML = '<b>暂无内容</b>';
    container.appendChild(e);
    return;
  }
  var frag = document.createDocumentFragment();
  for (var i = 0; i < songs.length; i++) {
    (function (i) {
      var t = songs[i];
      var row = mk('div', 'row');
      var isPlaying = (opts.playingKey != null && opts.playingKey !== '')
        ? (songKey(t) === opts.playingKey)
        : (i === S.index && S.queue.length === songs.length);
      if (isPlaying) row.className += ' playing';
      row.setAttribute('data-key', songKey(t));
      row.appendChild(mk('div', 'idx', String(i + 1)));
      var info = mk('div', 'info');
      info.appendChild(mk('div', 'name', t.name || '未知歌曲'));
      info.appendChild(mk('div', 'sub', (t.singer || '未知歌手') + (t.album ? ' · ' + t.album : '')));
      row.appendChild(info);
      row.appendChild(mk('div', 'dur', fmt(t.duration)));
      var fav = mk('button', 'fav', '\u2665');
      if (S.favKeys[songKey(t)]) { fav.className = 'fav on'; fav.title = '从"我喜欢"移除'; }
      else fav.title = '加入"我喜欢"';
      fav.onclick = function (ev) { ev.stopPropagation(); favSong(t, fav); };
      row.appendChild(fav);
      var act = mk('button', 'act', '\u25B6');
      act.title = '播放';
      act.onclick = function (ev) { ev.stopPropagation(); onPlay(i); };
      row.appendChild(act);
      row.onclick = function () { onPlay(i); };
      row.oncontextmenu = function (ev) {
        ev.preventDefault();
        ev.stopPropagation();
        showSongMenu(t, songs, i, ev, opts);
      };
      frag.appendChild(row);
    })(i);
  }
  container.appendChild(frag);
}

/* ---------------- “我喜欢”收藏（点亮 + 加/剔切换） ---------------- */
var favBusy = {};
/* 找到收藏歌单（名字带"喜欢"的，没有就用第一个），返回 {listid, gcid} */
function findFav(cb) {
  var pick = function () {
    var list = S.mine || [];
    for (var i = 0; i < list.length; i++) {
      var n = list[i].name || '';
      if (n.indexOf('喜欢') >= 0 || /fav/i.test(n)) return list[i];
    }
    return list.length ? list[0] : null;
  };
  if (S.mine && S.mine.length) { cb(pick()); return; }
  api('/user/playlist?page=1&pagesize=40').then(function (d) {
    var info = d && d.status === 1 && d.data && d.data.info ? d.data.info : null;
    if (!info) { cb(null); return; }
    S.mine = info.map(function (p) {
      return {
        name: p.name || p.specialname || p.listname || '未命名歌单',
        count: p.count || p.songcount || p.total || 0,
        pic: pic(p.pic || p.imgurl || p.cover || ''),
        gcid: p.global_collection_id || p.gcid || '',
        listid: p.listid || p.specialid || p.id || ''
      };
    });
    cb(pick());
  });
}
/* 拉收藏歌单的歌曲，填充 S.favKeys（key -> fileid）。cb 可选，在填充完（或失败）后回调 */
function loadFavTracks(cb) {
  findFav(function (p) {
    if (!p || !p.listid) { if (cb) cb(); return; }
    var fetchPage = function (page) {
      var url = p.gcid
        ? '/playlist/track/all?id=' + encodeURIComponent(p.gcid) + '&page=' + page + '&pagesize=100'
        : '/playlist/track/all/new?listid=' + encodeURIComponent(p.listid) + '&page=' + page + '&pagesize=100';
      api(url).then(function (d) {
        var arr = [];
        if (d && d.data) {
          if (d.data.songs) arr = d.data.songs;
          else if (d.data.info) arr = d.data.info;
          else if (d.data.list) arr = d.data.list;
        }
        if (arr && arr.length) {
          for (var i = 0; i < arr.length; i++) {
            var s = arr[i];
            if (!s.hash) continue;
            var key = ((s.hash || '') + '').toUpperCase() + '_' + (s.mixsongid || s.album_audio_id || 0);
            S.favKeys[key] = s.fileid || s.file_id || s.kid || s.id || 1;
          }
          /* 满页说明可能还有下一页 */
          if (arr.length >= 100 && page < 5) { fetchPage(page + 1); return; }
        }
        if (cb) cb();
      });
    };
    fetchPage(1);
  });
}
function trackData(t) {
  return (t.name || '未知歌曲') + '|' + (t.hash || '') + '|' + (t.albumId || 0) + '|' + (t.albumAudioId || 0);
}
/* 点击爱心：已在歌单 → 剔除；不在 → 加入 */
function favSong(t, btn) {
  if (!S.loggedin) { openLogin(); return; }
  var key = songKey(t);
  if (favBusy[key]) return;
  if (!t.hash) { toast('这首没有可收藏的曲目信息'); return; }
  favBusy[key] = 1;
  findFav(function (p) {
    if (!p || !p.listid) { delete favBusy[key]; toast('没有可用的歌单'); return; }
    if (S.favKeys[key]) {
      /* 剔除：需要歌单里的 fileid（刚加进来还没有真实 fileid 时先拉一次） */
      var doDel = function () {
        var fid = S.favKeys[key];
        if (!fid) {
          delete favBusy[key];
          toast('移除失败，请稍后重试');
          return;
        }
        api('/playlist/tracks/del?listid=' + encodeURIComponent(p.listid) + '&fileids=' + encodeURIComponent(fid))
          .then(function (d) {
            delete favBusy[key];
            if (d && d.status === 1) {
              delete S.favKeys[key];
              if (btn) { btn.className = 'fav'; btn.title = '加入"我喜欢"'; }
              toast('已从"我喜欢"移除');
            } else {
              toast((d && (d.error_msg || (d.data && d.data.error_msg))) || '移除失败');
            }
          });
      };
      if (S.favKeys[key] === 1) loadFavTracks(doDel);
      else doDel();
    } else {
      /* 加入 */
      api('/playlist/tracks/add?listid=' + encodeURIComponent(p.listid) + '&data=' + encodeURIComponent(trackData(t)))
        .then(function (d) {
          delete favBusy[key];
          if (d && d.status === 1) {
            S.favKeys[key] = 1; /* 占位，后台刷新拿真实 fileid */
            if (btn) { btn.className = 'fav on'; btn.title = '从"我喜欢"移除'; }
            toast('已加入"我喜欢"');
            loadFavTracks();
          } else {
            toast((d && (d.error_msg || (d.data && d.data.error_msg))) || '加入"我喜欢"失败');
          }
        });
    }
  });
}
/* ---------------- 播放列表视图 ---------------- */
/* 播放列表改由千千静听原生窗口承载：这里不再渲染队列，播过的歌会自动进入原生列表 */

function renderRec(v) {
  if (!S.loggedin) {
    var lb = mk('div', 'loginbar');
    lb.innerHTML = '<span>登录酷狗账号后即可在线播放</span><b>立即登录</b>';
    lb.onclick = openLogin;
    v.appendChild(lb);
  }
  if (S.rec) {
    v.appendChild(sectionHeader('每日推荐', S.rec.length + ' 首', '播放全部', function () { playAt(S.rec, 0); },
      { key: 'rec', list: S.rec }));
    renderSongs(v, S.rec, function (i) { playAt(S.rec, i); });
    return;
  }
  v.appendChild(sectionHeader('每日推荐', '', null, null));
  v.appendChild(mk('div', 'spin'));
  api('/everyday/recommend').then(function (d) {
    var list = d && d.data && d.data.song_list ? d.data.song_list : [];
    var songs = list.map(fromRec).filter(function (x) { return x.hash; });
    if (!songs.length) {
      // 失败时不缓存，下次进入推荐会重新拉取
      S.rec = null;
      v.innerHTML = '';
      v.appendChild(retryBox('推荐加载失败，请检查网络后重试', function () { S.rec = null; render(); }));
      return;
    }
    S.rec = songs;
    if (S.tab === 'rec') render();
  });
}

/* ---------------- 播放（当前 + 已播放历史） ---------------- */
function renderPlay(v) {
  if (S.playHistory) {
    var h = S.playHistory;
    var songs = h.songs || [];
    var hasSongs = songs.length > 0;
    v.appendChild(sectionHeader('播放历史', songs.length ? songs.length + ' 首' : '',
      hasSongs ? '播放全部' : null,
      hasSongs ? function () { playAt(songs, 0); } : null,
      hasSongs ? { key: 'play', list: songs } : null));
    if (!songs.length) {
      var e = mk('div', 'empty');
      e.innerHTML = '<b>还没有播放记录</b>播放过的网络歌曲会显示在这里';
      v.appendChild(e);
      return;
    }
    renderSongs(v, songs, function (i) { playAt(songs, i); }, { playingKey: h.current || '', history: true });
    return;
  }
  v.appendChild(sectionHeader('播放历史', '', null, null));
  v.appendChild(mk('div', 'spin'));
  fetch('/history').then(function (r) { return r.json(); }).then(function (d) {
    S.playHistory = d && d.songs ? d : { songs: [], current: '' };
    if (S.tab === 'play') render();
  }).catch(function () {
    v.innerHTML = '';
    v.appendChild(retryBox('播放记录加载失败，请稍后重试', function () { S.playHistory = null; render(); }));
  });
}

function renderRank(v) {
  /* 分类胶囊放不下时自动换行（与电台分类一致） */
  var chips = mk('div', 'chips wrap');
  v.appendChild(chips);
  if (!S.rankList) {
    if (S.rankErr) {
      v.appendChild(retryBox('排行榜加载失败（网络波动）', function () { S.rankErr = false; render(); }));
      return;
    }
    v.appendChild(mk('div', 'spin'));
    api('/rank/list').then(function (d) {
      var info = d && d.data && d.data.info ? d.data.info : [];
      var list = info.filter(function (x) { return x.rankname; });
      if (!list.length) {
        // 请求失败（网络抖动）时不要缓存空列表，否则排行榜会一直空白
        S.rankErr = true;
        if (S.tab === 'rank') render();
        return;
      }
      S.rankErr = false;
      S.rankList = list;
      if (!S.rankId) S.rankId = S.rankList[0].rankid || S.rankList[0].id;
      if (S.tab === 'rank') render();
    });
    return;
  }
  for (var i = 0; i < S.rankList.length && i < 20; i++) {
    (function (r) {
      var id = r.rankid || r.id;
      var c = mk('div', 'chip' + (String(id) === String(S.rankId) ? ' on' : ''), r.rankname);
      c.onclick = function () {
        if (String(S.rankId) === String(id)) return;
        S.rankId = id; S.rankSongs = null; render();
      };
      chips.appendChild(c);
    })(S.rankList[i]);
  }
  var body = mk('div', 'rankbody');
  v.appendChild(body);
  if (S.rankSongs) {
    var name = '';
    for (var k = 0; k < S.rankList.length; k++) if (String(S.rankList[k].rankid || S.rankList[k].id) === String(S.rankId)) name = S.rankList[k].rankname;
    body.appendChild(sectionHeader(name || '排行榜', S.rankSongs.length + ' 首', '播放全部', function () { playAt(S.rankSongs, 0); },
      { key: 'rank:' + S.rankId, list: S.rankSongs }));
    renderSongs(body, S.rankSongs, function (i) { playAt(S.rankSongs, i); });
    return;
  }
  body.appendChild(mk('div', 'spin'));
  api('/rank/audio?rankid=' + encodeURIComponent(S.rankId) + '&page=1&limit=50').then(function (d) {
    var sl = d && d.data && d.data.songlist ? d.data.songlist : [];
    var songs = sl.map(fromRank).filter(function (x) { return x.hash; });
    if (!songs.length) {
      S.rankSongs = null;
      body.innerHTML = '';
      body.appendChild(retryBox('该榜单加载失败，请重试', function () { render(); }));
      return;
    }
    S.rankSongs = songs;
    if (S.tab === 'rank') render();
  });
}

var HOT_WORDS = ['海阔天空', '周杰伦', '陈奕迅', '林俊杰', '薛之谦', '邓紫棋', '纯音乐', '粤语经典'];

function renderSearch(v) {
  var bar = mk('div', 'searchbar');
  var input = mk('input');
  input.type = 'search';
  input.placeholder = '搜索歌曲、歌手、专辑';
  input.value = S.q || '';
  var btn = mk('button', '', '搜索');
  var res = mk('div', 'searchres');
  var timer = null;
  var composing = false;

  function fill() {
    res.innerHTML = '';
    if (S.searchSongs) {
      res.appendChild(sectionHeader('搜索结果', S.searchSongs.length + ' 首', '播放全部', function () { playAt(S.searchSongs, 0); }));
      renderSongs(res, S.searchSongs, function (i) { playAt(S.searchSongs, i); });
    } else if (S.q) {
      if (S.searchErr) res.appendChild(retryBox('没有找到「' + S.q + '」，或网络请求失败', function () { S.searchErr = false; search(S.q); }));
      else res.appendChild(mk('div', 'spin'));
    } else {
      var box = mk('div', 'hotbox');
      box.appendChild(mk('div', 'h', '热门搜索'));
      var chips = mk('div', 'chips');
      for (var i = 0; i < HOT_WORDS.length; i++) {
        (function (w) {
          var c = mk('div', 'chip', w);
          c.onclick = function () { input.value = w; search(w); };
          chips.appendChild(c);
        })(HOT_WORDS[i]);
      }
      box.appendChild(chips);
      res.appendChild(box);
      var e = mk('div', 'empty');
      e.innerHTML = '<b>搜索你喜欢的音乐</b>直接输入即可，边打边搜';
      res.appendChild(e);
    }
  }

  function search(kw) {
    kw = String(kw || '').trim();
    if (!kw) return;
    S.q = kw;
    S.searchSongs = null;
    S.searchErr = false;
    fill();
    var token = (S.searchSeq = (S.searchSeq || 0) + 1);
    api('/search?keywords=' + encodeURIComponent(kw) + '&page=1&limit=40').then(function (d) {
      if (token !== S.searchSeq) return; /* 已有更新的搜索，丢弃旧结果 */
      var lists = d && d.data && d.data.lists ? d.data.lists : [];
      var songs = lists.map(fromSearch).filter(function (x) { return x.hash; });
      S.searchSongs = songs.length ? songs : null;
      S.searchErr = !songs.length;
      fill();
    });
  }
  // 输入即搜：中文输入法下按回车往往只是确认候选词，不一定能触发到搜索
  function queue() {
    clearTimeout(timer);
    var kw = input.value.trim();
    if (!kw) return;
    timer = setTimeout(function () { if (kw !== S.q) search(kw); }, 420);
  }
  input.addEventListener('compositionstart', function () { composing = true; });
  input.addEventListener('compositionend', function () { composing = false; queue(); });
  input.addEventListener('input', function () { if (!composing) queue(); });
  input.addEventListener('keydown', function (e) {
    // 输入法正在拼写时按回车只是确认候选词，不要拿半成品拼音去搜
    if (composing || e.isComposing) return;
    if (e.key === 'Enter' || e.keyCode === 13) { e.preventDefault(); clearTimeout(timer); search(input.value); }
  });
  btn.onclick = function () { clearTimeout(timer); search(input.value); };

  bar.appendChild(input); bar.appendChild(btn);
  v.appendChild(bar);
  v.appendChild(res);
  fill();
}

/* ---------------- 电台 ---------------- */
function chipItem(text, on, onclick) {
  var c = mk('div', 'chip' + (on ? ' on' : ''), text);
  c.onclick = onclick;
  return c;
}

function renderRadio(v) {
  if (S.radioFm) { renderRadioSongs(v); return; }
  if (!S.radio) {
    v.appendChild(mk('div', 'spin'));
    api('/fm/class').then(function (d) {
      var list = d && d.data && d.data.class_list ? d.data.class_list : [];
      if (!list.length) {
        S.radio = null;
        v.innerHTML = '';
        v.appendChild(retryBox('电台加载失败，请检查网络后重试', function () { S.radio = null; render(); }));
        return;
      }
      S.radio = list;
      if (!S.radioClass) S.radioClass = String(list[0].classid);
      if (S.tab === 'radio') render();
    });
    return;
  }
  /* 分类很多时横向放不下：换成自动换行（不再横向滚动） */
  var chips = mk('div', 'chips wrap');
  v.appendChild(chips);
  chips.appendChild(chipItem('私人FM', S.radioClass === 'personal', function () {
    if (S.radioClass === 'personal') return;
    S.radioClass = 'personal'; S.radioFm = null; render();
  }));
  for (var i = 0; i < S.radio.length; i++) {
    (function (c) {
      var id = String(c.classid);
      chips.appendChild(chipItem(c.classname || ('分类' + id), S.radioClass === id, function () {
        if (S.radioClass === id) return;
        S.radioClass = id; S.radioFm = null; render();
      }));
    })(S.radio[i]);
  }

  if (S.radioClass === 'personal') { renderPersonal(v); return; }

  var cls = null;
  for (var k = 0; k < S.radio.length; k++) {
    if (String(S.radio[k].classid) === String(S.radioClass)) cls = S.radio[k];
  }
  if (!cls) return;
  var fms = cls.fmlist || [];
  v.appendChild(sectionHeader(cls.classname || '电台', fms.length + ' 个', null, null));
  if (!fms.length) {
    var e0 = mk('div', 'empty');
    e0.innerHTML = '<b>这个分类暂时没有电台</b>换一个分类试试';
    v.appendChild(e0);
    return;
  }
  for (var j = 0; j < fms.length; j++) {
    (function (f) {
      var row = mk('div', 'fm');
      var logo = mk('div', 'logo2');
      var img = pic(f.imgurl || '');
      if (img) logo.style.backgroundImage = 'url("' + img + '")';
      row.appendChild(logo);
      var box = mk('div');
      box.appendChild(mk('div', 'nm', f.fmname || '电台'));
      box.appendChild(mk('div', 'st', '点卡片进歌单 · 右侧键随机播'));
      row.appendChild(box);
      var go = mk('div', 'go', '\u25B6');
      go.title = '直接随机播放这个电台';
      go.onclick = function (ev) {
        // 播放键：不进歌单，直接开始随机播放这个电台的歌
        if (ev) ev.stopPropagation();
        var fm = { name: f.fmname || '电台', fmid: f.fmid, songs: [], offset: 0, done: false, busy: false, random: true };
        S.radioMix = fm;
        toast('正在随机播放：' + fm.name);
        loadRadioSongs(fm, true, true);
      };
      row.appendChild(go);
      row.onclick = function () {
        // 点卡片本身：进入歌单页，只列歌不自动播，点歌才播
        S.radioFm = { name: f.fmname || '电台', fmid: f.fmid, songs: [], offset: 0, done: false, busy: false };
        render();
      };
      v.appendChild(row);
    })(fms[j]);
  }
}

/* 电台随机播放用：洗牌 + 已播/已入队去重 */
function shuffled(arr) {
  var a = arr.slice();
  for (var i = a.length - 1; i > 0; i--) {
    var j = Math.floor(Math.random() * (i + 1));
    var t = a[i]; a[i] = a[j]; a[j] = t;
  }
  return a;
}
function radioHas(fm, t) {
  for (var i = 0; i < fm.songs.length; i++) {
    if (fm.songs[i].hash === t.hash) return true;
  }
  return false;
}

/* 拉取电台歌曲：每次 5 首，offset 递增，可反复续拉；
   random 电台会把每批先去重、打乱顺序再入队，实现「随机连播」。
   传入的 fm 可以是歌单页状态（S.radioFm）或“直接随机播放”状态（S.radioMix）。 */
function loadRadioSongs(fm, playNew, resetList, retry) {
  if (!fm || fm.busy || fm.done) {
    if (fm && fm.done && playNew) toast('这个电台暂时没有更多歌曲了');
    return;
  }
  fm.busy = true;
  var url = '/fm/songs?fmid=' + encodeURIComponent(fm.fmid) + '&fmoffset=' + fm.offset + '&fmsize=5';
  api(url).then(function (d) {
    // 期间又点了别的电台：这次结果作废
    if (fm !== S.radioMix && fm !== S.radioFm) return;
    fm.busy = false;
    var list = [];
    var arr = (d && d.data) ? d.data : [];
    if (!Object.prototype.toString.call(arr).match(/Array/)) arr = [arr];
    for (var i = 0; i < arr.length; i++) {
      var songs = (arr[i] && arr[i].songs) ? arr[i].songs : [];
      for (var j = 0; j < songs.length; j++) list.push(fromFm(songs[j]));
    }
    list = list.filter(function (x) { return x.hash; });
    if (fm.random) {
      // 已经在队列里的不再要（接口翻页偶尔会重复）
      list = list.filter(function (x) { return !radioHas(fm, x); });
    }
    if (!list.length) {
      if (fm.random && !fm.done) {
        // 整页都是重复/空的：再翻一页接着找，最多连翻 6 页
        retry = retry || 0;
        if (retry < 6) { fm.offset = fm.offset + 5; loadRadioSongs(fm, playNew, resetList, retry + 1); return; }
      }
      fm.done = true;
      if (S.tab === 'radio') render();
      if (playNew) {
        if (fm.songs.length) toast('这个电台暂时没有更多歌曲了');
        else toast('这个电台暂时没有可播放歌曲');
      }
      return;
    }
    if (fm.random) list = shuffled(list);
    var start = fm.songs.length;
    fm.songs = fm.songs.concat(list);
    fm.offset = fm.offset + 5;
    if (resetList) { S.queue = []; S.index = -1; }
    if (S.tab === 'radio') render();
    if (playNew) {
      playAt(fm.songs, start, { radio: true, reset: !fm.songs.slice(0, start).length });
      S.radioCur = fm;
    }
  }).catch(function () {
    fm.busy = false;
    fm.done = true;
    if (playNew) toast('电台歌曲加载失败，请稍后重试');
  });
}

function renderPersonal(v) {
  v.appendChild(sectionHeader('私人FM', '为你推荐', '换一批', function () {
    S.personal = null;
    render();
  }));
  if (!S.personal) {
    v.appendChild(mk('div', 'spin'));
    api('/personal/fm').then(function (d) {
      var list = d && d.data && d.data.song_list ? d.data.song_list : [];
      if (!list.length) {
        S.personal = null;
        v.innerHTML = '';
        v.appendChild(retryBox('私人FM 加载失败，请重试', function () { S.personal = null; render(); }));
        return;
      }
      S.personal = list.map(fromPersonal).filter(function (x) { return x.hash; });
      if (S.tab === 'radio') render();
    });
    return;
  }
  renderSongs(v, S.personal, function (i) { playAt(S.personal, i); });
}

function renderRadioSongs(v) {
  var head = mk('div', 'sect');
  var back = mk('button', 'all', '\u2039 返回');
  back.onclick = function () { S.radioFm = null; render(); };
  head.appendChild(back);
  var h = mk('div', 'h', S.radioFm.name);
  var em = mk('em', '', S.radioFm.songs.length + ' 首');
  h.appendChild(em);
  head.appendChild(h);
  var more = mk('button', 'all', '更多');
  more.onclick = function () { loadRadioSongs(S.radioFm, false, false); };
  head.appendChild(more);
  v.appendChild(head);
  if (!S.radioFm.songs.length) {
    if (S.radioFm.busy) v.appendChild(mk('div', 'spin'));
    else {
      var e = mk('div', 'empty');
      e.innerHTML = '<b>正在获取歌单…</b>';
      v.appendChild(e);
      loadRadioSongs(S.radioFm, false, false);
    }
    return;
  }
  renderSongs(v, S.radioFm.songs, function (i) {
    S.radioCur = S.radioFm;
    playAt(S.radioFm.songs, i, { radio: true, reset: i === 0 });
  });
}

function renderMine(v) {
  var card = mk('div', 'mecard');
  var av = mk('div', 'big');
  if (S.user && S.user.pic) av.style.backgroundImage = 'url("' + S.user.pic + '")';
  card.appendChild(av);
  var box = mk('div');
  box.appendChild(mk('div', 'nm', S.loggedin ? (S.user && S.user.name ? S.user.name : '已登录') : '未登录'));
  box.appendChild(mk('div', 'st', S.loggedin ? '酷狗账号已连接' : '登录后可使用完整曲库'));
  card.appendChild(box);
  var b = mk('button', 'btn' + (S.loggedin ? ' ghost' : ''), S.loggedin ? '退出' : '扫码登录');
  b.onclick = function () { if (S.loggedin) doLogout(); else openLogin(); };
  card.appendChild(b);
  v.appendChild(card);

  var qr = mk('div', 'qrow');
  ['128', '320', 'flac'].forEach(function (q) {
    var qb = mk('button', S.quality === q ? 'on' : '', QUAL_LABEL[q]);
    qb.onclick = function () {
      S.quality = q;
      post('/quality', { q: q });
      toast('音质已切换为' + QUAL_LABEL[q]);
      render();
    };
    qr.appendChild(qb);
  });
  v.appendChild(qr);

  if (!S.loggedin) {
    var e = mk('div', 'empty');
    e.innerHTML = '<b>还没有登录</b>登录后可以查看收藏的歌单';
    v.appendChild(e);
    return;
  }
  if (!S.mine) {
    v.appendChild(mk('div', 'spin'));
    api('/user/playlist?page=1&pagesize=40').then(function (d) {
      var info = d && d.status === 1 && d.data && d.data.info ? d.data.info : (d && d.status === 1 && d.data && d.data.list ? d.data.list : null);
      /* 拉取失败（风控/网络）：不缓存，下次进入"我的"会重试 */
      if (!info) {
        v.innerHTML = '';
        v.appendChild(retryBox('歌单加载失败，请稍后重试', function () { S.mine = null; render(); }));
        return;
      }
      S.mine = info.map(function (p) {
        return {
          name: p.name || p.specialname || p.listname || '未命名歌单',
          count: p.count || p.songcount || p.total || 0,
          pic: pic(p.pic || p.imgurl || p.cover || ''),
          gcid: p.global_collection_id || p.gcid || '',
          listid: p.listid || p.specialid || p.id || ''
        };
      });
      if (S.tab === 'mine') render();
      /* 顺手刷新收藏点亮状态 */
      loadFavTracks();
    });
    return;
  }
  v.appendChild(sectionHeader('我的歌单', S.mine.length + ' 个', null, null));
  for (var i = 0; i < S.mine.length; i++) {
    (function (p) {
      var row = mk('div', 'pl');
      var im = mk('div', 'pic');
      if (p.pic) im.style.backgroundImage = 'url("' + p.pic + '")';
      row.appendChild(im);
      var t = mk('div');
      t.appendChild(mk('div', 'nm', p.name));
      t.appendChild(mk('div', 'ct', p.count ? p.count + ' 首' : ''));
      row.appendChild(t);
      row.onclick = function () { openPlaylist(p); };
      v.appendChild(row);
    })(S.mine[i]);
  }
}

function openPlaylist(p) {
  S.playlist = { name: p.name, songs: null, listid: p.listid || '', gcid: p.gcid || '' };
  S.tab = 'list';
  renderPlaylist();
}

function renderPlaylist() {
  var v = $('#view');
  v.innerHTML = '';
  var back = mk('div', 'sect');
  var b = mk('button', 'all', '‹ 返回');
  b.onclick = function () { S.tab = 'mine'; S.mine = null; render(); };
  back.appendChild(b);
  back.appendChild(mk('div', 'h', S.playlist.name));
  v.appendChild(back);
  if (S.playlist.songs) {
    renderSongs(v, S.playlist.songs, function (i) { playAt(S.playlist.songs, i); });
    return;
  }
  v.appendChild(mk('div', 'spin'));
  var p = S.playlist;
  var url = p.gcid
    ? '/playlist/track/all?id=' + encodeURIComponent(p.gcid) + '&page=1&pagesize=100'
    : '/playlist/track/all/new?listid=' + encodeURIComponent(p.listid) + '&pagesize=100';
  api(url).then(function (d) {
    var songs = [];
    if (d && d.data) {
      if (d.data.songs) songs = d.data.songs;
      else if (d.data.info) songs = d.data.info;
      else if (d.data.list) songs = d.data.list;
    }
    p.songs = songs.map(fromPl).filter(function (x) { return x.hash; });
    if (S.tab === 'list') renderPlaylist();
  });
}

/* ---------------- 右键菜单 / 加入我的歌单 ---------------- */
var ctxMenu = null;
function closeSongMenu() {
  if (ctxMenu) {
    if (ctxMenu.parentNode) ctxMenu.parentNode.removeChild(ctxMenu);
    ctxMenu = null;
  }
}
function showSongMenu(t, list, i, ev, opts) {
  closeSongMenu();
  var m = mk('div', 'ctxmenu');
  var add = function (label, fn) {
    var it = mk('div', 'it', label);
    it.onclick = function (e) { e.stopPropagation(); closeSongMenu(); fn(); };
    m.appendChild(it);
  };
  add('播放', function () { playAt(list, i); });
  if (S.favKeys[songKey(t)]) add('从“我喜欢”移除', function () { favSong(t); });
  else add('加入“我喜欢”', function () { favSong(t); });
  add('加入我的歌单…', function () { choosePlaylist(t); });
  if (opts && opts.history) {
    m.appendChild(mk('div', 'sep'));
    add('删除', function () { removeHistory(t); });
    add('删除全部', function () { clearHistory(); });
  }
  document.body.appendChild(m);
  var w = m.offsetWidth, hgt = m.offsetHeight;
  var x = Math.min(ev.clientX, window.innerWidth - w - 6);
  var y = Math.min(ev.clientY, window.innerHeight - hgt - 6);
  m.style.left = Math.max(4, x) + 'px';
  m.style.top = Math.max(4, y) + 'px';
  ctxMenu = m;
}

/* 播放历史：删除单曲 / 清空 */
function removeHistory(t) {
  var hash = t.hash128 || t.hash || '';
  if (!hash) { toast('这首没有可删除的记录'); return; }
  post('/history/remove', { hash: hash, albumAudioId: t.albumAudioId || 0 }).then(function (d) {
    if (!d || !d.ok) { toast('删除失败，请稍后重试'); return; }
    if (S.playHistory && S.playHistory.songs) {
      var key = songKey(t);
      S.playHistory.songs = S.playHistory.songs.filter(function (x) { return songKey(x) !== key; });
      if (S.playHistory.current === key) S.playHistory.current = '';
    }
    if (S.tab === 'play') render();
    toast('已从播放历史删除');
  });
}
function clearHistory() {
  askConfirm('确定要删除全部播放历史吗？').then(function (ok) {
    if (!ok) return;
    post('/history/clear', {}).then(function (d) {
      if (!d || !d.ok) { toast('删除失败，请稍后重试'); return; }
      S.playHistory = { songs: [], current: '' };
      if (S.tab === 'play') render();
      toast('已删除全部播放历史');
    });
  });
}
document.addEventListener('mousedown', function (e) {
  if (ctxMenu && e.target !== ctxMenu && !ctxMenu.contains(e.target)) closeSongMenu();
}, true);
document.addEventListener('keydown', function (e) {
  if (e.keyCode === 27) closeSongMenu();
});

var plPickSong = null;
function fillMine(info) {
  S.mine = info.map(function (p) {
    return {
      name: p.name || p.specialname || p.listname || '未命名歌单',
      count: p.count || p.songcount || p.total || 0,
      pic: pic(p.pic || p.imgurl || p.cover || ''),
      gcid: p.global_collection_id || p.gcid || '',
      listid: p.listid || p.specialid || p.id || ''
    };
  });
}
function choosePlaylist(t) {
  if (!S.loggedin) { openLogin(); return; }
  plPickSong = t;
  var show = function () {
    var box = $('#plList');
    box.innerHTML = '';
    var list = S.mine || [];
    if (!list.length) {
      var e = mk('div', 'empty');
      e.innerHTML = '<b>没有可用歌单</b>请先在“我的”里创建歌单';
      box.appendChild(e);
    } else {
      for (var i = 0; i < list.length; i++) {
        (function (p) {
          var row = mk('div', 'pl');
          var im = mk('div', 'pic');
          if (p.pic) im.style.backgroundImage = 'url("' + p.pic + '")';
          row.appendChild(im);
          var info = mk('div');
          info.appendChild(mk('div', 'nm', p.name));
          info.appendChild(mk('div', 'ct', p.count ? p.count + ' 首' : ''));
          row.appendChild(info);
          row.onclick = function () { addToPlaylist(plPickSong, p); };
          box.appendChild(row);
        })(list[i]);
      }
    }
    $('#plModal').classList.remove('hide');
  };
  if (S.mine && S.mine.length) { show(); return; }
  api('/user/playlist?page=1&pagesize=40').then(function (d) {
    var info = d && d.status === 1 && d.data && d.data.info ? d.data.info
      : (d && d.status === 1 && d.data && d.data.list ? d.data.list : null);
    if (!info) { toast('歌单加载失败，请稍后重试'); return; }
    fillMine(info);
    show();
  });
}
function addToPlaylist(t, p) {
  $('#plModal').classList.add('hide');
  if (!p || !p.listid) { toast('歌单信息不完整'); return; }
  var h = t.hash || t.hash128 || '';
  if (!h || /^url/i.test(h)) { toast('这首没有可加入歌单的曲目信息'); return; }
  api('/playlist/tracks/add?listid=' + encodeURIComponent(p.listid) + '&data=' + encodeURIComponent(trackData(t)))
    .then(function (d) {
      if (d && d.status === 1) toast('已加入“' + p.name + '”');
      else toast((d && (d.error_msg || (d.data && d.data.error_msg))) || '加入歌单失败');
    });
}

/* ---------------- playback ---------------- */
function songKey(t) {
  return ((t.hash || '') + '').toUpperCase() + '_' + (t.albumAudioId || 0);
}
function queuePos(t) {
  var key = songKey(t);
  for (var k = 0; k < S.queue.length; k++) if (songKey(S.queue[k]) === key) return k;
  return -1;
}
function playAt(list, i, opts) {
  if (!S.loggedin) { openLogin(); return; }
  opts = opts || {};
  /* 普通点歌/播放全部会退出“随机播放全部”的点亮状态 */
  if (!opts.shuffle) S.shuffleAll = null;
  var radio = !!opts.radio;
  var q = [];
  for (var k = 0; k < list.length; k++) {
    var t = list[k];
    q.push({
      hash: pickHash(t), hash128: t.hash || '', hash320: t.hash320 || '', hashFlac: t.hashFlac || '',
      name: t.name, singer: t.singer, album: t.album,
      cover: t.cover, albumId: t.albumId, albumAudioId: t.albumAudioId, duration: t.duration
    });
  }
  S.playing = true;
  S.radioActive = radio;
  if (!radio) S.radioCur = null; /* 非电台点歌：停止电台自动续播 */
  var body;
  if (radio) {
    S.queue = q;
    S.index = i;
    /* 电台也不清千千原生播放列表：播过的歌留在原生列表里，顺序累积 */
    body = { queue: q, index: i, reset: 0 };
  } else {
    // 追加模式：后端保留队列里已有的歌，只补没有的（不再自动覆盖）
    var pos = queuePos(q[i]);
    S.index = (pos >= 0) ? pos : S.queue.length + i;
    S.queue = S.queue.concat(q); /* 镜像先粗略更新，refreshState 会用后端队列校正 */
    body = { queue: q, index: i, append: 1, reset: 0 };
  }
  post('/play', body).then(function (r) {
    if (r && r.ok === false) toast(r.error || '播放失败');
  });
  highlight();
  setTimeout(refreshState, 400);
}

function highlight() {
  var rows = document.querySelectorAll('#view .row');
  var cur = S.currentKey || '';
  for (var i = 0; i < rows.length; i++) {
    var key = rows[i].getAttribute('data-key');
    var on;
    if (key) on = !!cur && key === cur;
    else on = (i === S.index && S.queue.length === rows.length);
    if (on) rows[i].classList.add('playing');
    else rows[i].classList.remove('playing');
  }
}

/* ---------------- state ---------------- */
function refreshState() {
  fetch('/state').then(function (r) { return r.json(); }).then(function (st) {
    if (!st) return;
    S.status = st.status;
    if (st.status === 'error' && st.error) {
      if (st.error !== S.lastError) {
        S.lastError = st.error;
        toast(st.error);
        if ((st.error.indexOf('登录') >= 0 || st.error.indexOf('验证') >= 0) && !S.loginShown) {
          S.loginShown = true;
          openLogin();
        }
      }
    } else {
      S.lastError = '';
    }
    if (st.loggedin !== S.loggedin) {
      S.loggedin = st.loggedin;
      if (!st.loggedin) { S.user = null; S.mine = null; S.favKeys = {}; }
      else loadUser();
      if (S.tab === 'mine') render();
    }
    if (st.quality && st.quality !== S.quality) { S.quality = st.quality; $('#btnQual').textContent = QUAL_LABEL[st.quality] || '标准'; }
    // 当前曲目：用于“播放”页高亮，并在切歌时刷新播放历史
    var curHash = st.hash128 || st.hash || '';
    var curKey = curHash ? ((curHash + '').toUpperCase() + '_' + (st.albumAudioId || 0)) : '';
    if (curKey !== S.currentKey) {
      S.currentKey = curKey;
      if (S.tab === 'play') {
        S.playHistory = null;
        render();
      } else {
        highlight();
      }
    }
    // 后端队列镜像同步（追加合并以后端为准）
    if (st.queueList) {
      var same = st.queueList.length === S.queue.length;
      if (same) {
        for (var i = 0; i < S.queue.length; i++) {
          if (songKey(st.queueList[i]) !== songKey(S.queue[i])) { same = false; break; }
        }
      }
      if (!same) {
        S.queue = st.queueList;
        if (st.index >= 0) S.index = st.index;
        highlight();
      }
    }
    if (st.index >= 0 && st.index !== S.index && st.queue > 0 && S.queue.length > 0) {
      S.index = st.index;
      highlight();
    }
    // 电台连播：这一首放完、队列到底了就接着取下一批继续播
    if (S.radioCur && S.radioActive) {
      var ended = (S.lastStatus === 'playing' || S.lastStatus === 'paused') && st.status === 'stopped';
      if (ended && st.index >= S.queue.length - 1) {
        loadRadioSongs(S.radioCur, true, false);
      }
    }
    S.lastStatus = st.status;
  }).catch(function () { });
}

/* 面板底部不显示正在播放：歌名/歌词都在千千静听自己的窗口里 */

/* 歌词不在这里显示：千千静听自己的 Lyric 窗口会跟着 .lrc 文件滚动 */

var userTry = 0;

var userTry = 0;
function loadUser() {
  api('/user/detail').then(function (d) {
    var u = d && d.data ? d.data : null;
    if (!u) {
      // 登录后 t1 票据还在后台换取，用户信息可能晚几百毫秒才可用
      if (userTry < 5) { userTry++; setTimeout(loadUser, 1200); }
      return;
    }
    userTry = 0;
    S.user = {
      name: u.nickname || u.name || u.username || '已登录',
      pic: pic(u.pic || u.avatar || u.img || '')
    };
    $('#uname').textContent = S.user.name;
    if (S.user.pic) $('#avatar').style.backgroundImage = 'url("' + S.user.pic + '")';
    /* 登录可用后拉一次收藏歌单内容，点亮已收藏歌曲的爱心 */
    loadFavTracks();
    if (S.tab === 'mine') render();
  });
}

/* ---------------- login ---------------- */
var qrTimer = null;
var qrRetry = 0;
var qrKeyTry = 0;
function openLogin() {
  $('#loginModal').classList.remove('hide');
  $('#qrPane').classList.remove('hide');
  $('#smsPane').classList.add('hide');
  $('#qrTip').textContent = '正在获取二维码…';
  $('#qrImg').removeAttribute('src');
  $('#qrImg').style.visibility = 'hidden';
  api('/login/qr/key').then(function (d) {
    if (!d || !d.data || !d.data.qrcode) {
      qrKeyTry++;
      if (qrKeyTry <= 6) {
        $('#qrTip').textContent = '正在获取二维码…（重试 ' + qrKeyTry + '）';
        setTimeout(openLogin, 1200);
      } else {
        qrKeyTry = 0;
        $('#qrTip').textContent = '获取二维码失败，请点下方「刷新二维码」重试';
      }
      return;
    }
    qrKeyTry = 0;
    var key = d.data.qrcode;
    var img = d.data.qrcode_img;
    if (img) { $('#qrImg').src = img; $('#qrImg').style.visibility = 'visible'; }
    else {
      api('/login/qr/create?key=' + encodeURIComponent(key) + '&qrimg=true').then(function (c) {
        if (c && c.data && c.data.base64) { $('#qrImg').src = c.data.base64; $('#qrImg').style.visibility = 'visible'; }
      });
    }
    $('#qrTip').textContent = '请使用酷狗音乐 App 扫码登录';
    clearInterval(qrTimer);
    qrTimer = setInterval(function () {
      api('/login/qr/check?key=' + encodeURIComponent(key) + '&_=' + Date.now()).then(function (r) {
        var st = r && r.data ? r.data.status : -1;
        if (st === 2) $('#qrTip').textContent = '已扫码，请在手机上确认';
        if (st === 4) {
          clearInterval(qrTimer);
          qrRetry = 0;
          S.loginShown = false;
          $('#qrTip').textContent = '登录成功';
          setTimeout(function () {
            // 立刻用新 token 换 t1 并写回 cookie.txt，保证马上可以播放
            fetch('/refreshlogin').catch(function () { }).finally(function () {
              $('#loginModal').classList.add('hide');
              toast('登录成功');
              S.rec = null; S.mine = null;
              loadSession();
              refreshState();
              if (S.tab === 'rec' || S.tab === 'mine') render();
            });
          }, 500);
        }
        if (st === 0) {
          // 二维码过期：自动换一张，最多连续换 5 次
          clearInterval(qrTimer);
          if (qrRetry < 5) { qrRetry++; setTimeout(openLogin, 600); }
          else { $('#qrTip').textContent = '二维码已过期，请点“立即登录”重试'; }
        }
      });
    }, 2000);
  });
}

/* ---------------- 手机号验证码登录 ---------------- */
var smsTimer = null;
function openSms() {
  clearInterval(qrTimer);
  $('#loginModal').classList.remove('hide');
  $('#qrPane').classList.add('hide');
  $('#smsPane').classList.remove('hide');
  $('#smsTip').textContent = '';
  setTimeout(function () { try { $('#smsPhone').focus(); } catch (e) { } }, 50);
}
function openQr() {
  $('#smsPane').classList.add('hide');
  $('#qrPane').classList.remove('hide');
  openLogin();
}
function smsSend() {
  var phone = ($('#smsPhone').value || '').trim();
  if (!/^1\d{10}$/.test(phone)) { $('#smsTip').textContent = '请输入正确的 11 位手机号'; return; }
  $('#smsSend').disabled = true;
  $('#smsTip').textContent = '正在发送…';
  api('/captcha/sent?mobile=' + phone).then(function (d) {
    if (d && d.status === 1) {
      $('#smsTip').textContent = '验证码已发送，请查收短信';
      var n = 60;
      clearInterval(smsTimer);
      smsTimer = setInterval(function () {
        n--;
        if (n <= 0) { clearInterval(smsTimer); $('#smsSend').disabled = false; $('#smsSend').textContent = '获取验证码'; }
        else $('#smsSend').textContent = n + 's';
      }, 1000);
      $('#smsSend').textContent = n + 's';
    } else {
      $('#smsSend').disabled = false;
      $('#smsTip').textContent = (d && (d.data || d.error_msg)) || '发送失败，请稍后再试';
    }
  });
}
function smsLogin() {
  var phone = ($('#smsPhone').value || '').trim();
  var code = ($('#smsCode').value || '').trim();
  if (!/^1\d{10}$/.test(phone)) { $('#smsTip').textContent = '请输入正确的 11 位手机号'; return; }
  if (code.length < 4) { $('#smsTip').textContent = '请输入短信验证码'; return; }
  $('#smsTip').textContent = '正在登录…';
  api('/login/cellphone?mobile=' + phone + '&code=' + code).then(function (d) {
    if (d && d.status === 1) {
      $('#smsTip').textContent = '登录成功';
      setTimeout(function () {
        fetch('/refreshlogin').catch(function () { }).finally(function () {
          $('#loginModal').classList.add('hide');
          toast('登录成功');
          S.rec = null; S.mine = null;
          loadSession();
          refreshState();
          if (S.tab === 'rec' || S.tab === 'mine') render();
        });
      }, 400);
    } else {
      var m = d && (d.data || d.error_msg);
      if (m && typeof m === 'object') m = '登录失败，请检查验证码';
      $('#smsTip').textContent = m || '登录失败，请检查验证码';
    }
  });
}

function doLogout() {  post('/logout', {}).then(function () {
    S.loggedin = false; S.user = null; S.mine = null; S.rec = null;
    $('#uname').textContent = '未登录';
    $('#avatar').style.backgroundImage = '';
    toast('已退出登录');
    render();
  });
}

function loadSession() {
  fetch('/session').then(function (r) { return r.json(); }).then(function (s) {
    S.loggedin = !!(s && s.loggedin);
    if (s && s.quality) S.quality = s.quality;
    $('#btnQual').textContent = QUAL_LABEL[S.quality] || '标准';
    if (S.loggedin) loadUser(); else $('#uname').textContent = '未登录';
  });
}

/* ---------------- 皮肤 / 播放列表字体：跟随千千静听 ---------------- */
var skinVer = '';
function applySkin(s) {
  if (!s || !s.bg) return;
  var v = [s.name, s.bg, s.bg2, s.text, s.sub, s.accent,
    s.fontFace, s.fontSize, s.fontWeight, s.fontItalic].join('|');
  if (v === skinVer) return;
  skinVer = v;
  var r = document.documentElement.style;
  r.setProperty('--bg', s.bg);
  r.setProperty('--bg2', s.bg2 || s.bg);
  r.setProperty('--text', s.text || '#e8eaed');
  r.setProperty('--sub', s.sub || '#8b93a7');
  r.setProperty('--accent', s.accent || '#35d0a5');
  r.setProperty('--line', s.line || s.bg2 || s.bg);
  r.setProperty('--hover', s.hover || s.bg2 || s.bg);
  // 千千选项 → 播放列表：字体、字号、颜色同样作用于网络音乐窗口。
  if (s.fontFace) {
    var face = String(s.fontFace).replace(/\\/g, '\\\\').replace(/"/g, '\\"');
    r.setProperty('--font-family', '"' + face + '",Tahoma,"宋体",SimSun,"Microsoft YaHei",sans-serif');
  } else {
    r.removeProperty('--font-family');
  }
  if (s.fontSize > 0) {
    var scale = Math.max(0.6, Math.min(2, s.fontSize / 12));
    r.setProperty('--font-scale', scale.toFixed(4));
  } else {
    r.removeProperty('--font-scale');
  }
  if (s.fontWeight > 0) r.setProperty('--font-weight', String(s.fontWeight));
  else r.removeProperty('--font-weight');
  r.setProperty('--font-style', s.fontItalic ? 'italic' : 'normal');
  try { document.body.style.background = s.bg; } catch (e) { }
}
function refreshSkin() {
  fetch('/skin', { cache: 'no-store' })
    .then(function (r) { return r.json(); })
    .then(applySkin)
    .catch(function () { });
}

/* ---------------- 列表滚动（替代滚轮调音量） ---------------- */
var lastMouse = { x: 0, y: 0 };
document.addEventListener('mousemove', function (e) {
  lastMouse.x = e.clientX;
  lastMouse.y = e.clientY;
});
function scrollPanel(dy) {
  if (!dy) return;
  var el = null;
  try { el = document.elementFromPoint(lastMouse.x, lastMouse.y); } catch (e) { el = null; }
  while (el && el !== document.body) {
    // 横向滚动条（分类胶囊）
    if (el.scrollWidth > el.clientWidth + 1 && el.className === 'chips') {
      el.scrollLeft -= dy;
      return;
    }
    if (el.scrollHeight > el.clientHeight + 1) {
      var before = el.scrollTop;
      el.scrollTop = before + dy;
      if (el.scrollTop !== before) return;
    }
    el = el.parentNode;
  }
  var main = document.querySelector('main');
  if (main) main.scrollTop += dy;
}

/* ---------------- init ---------------- */
function init() {
  var links = document.querySelectorAll('#tabs a');
  for (var i = 0; i < links.length; i++) {
    links[i].onclick = function () { setTab(this.dataset.tab); };
  }
  $('#userChip').onclick = function () { if (S.loggedin) setTab('mine'); else openLogin(); };
  $('#loginClose').onclick = function () { $('#loginModal').classList.add('hide'); clearInterval(qrTimer); };
  $('#toSms').onclick = function () { openSms(); };
  $('#qrRefresh').onclick = function () { qrRetry = 0; openLogin(); };
  $('#toQr').onclick = function () { openQr(); };
  $('#smsSend').onclick = function () { smsSend(); };
  $('#smsLogin').onclick = function () { smsLogin(); };
  $('#smsCode').onkeydown = function (e) { if (e.keyCode === 13) smsLogin(); };
  $('#btnQual').onclick = function () {
    var order = ['128', '320', 'flac'];
    var i = order.indexOf(S.quality);
    S.quality = order[(i + 1) % order.length];
    post('/quality', { q: S.quality });
    $('#btnQual').textContent = QUAL_LABEL[S.quality];
    toast('音质：' + QUAL_LABEL[S.quality]);
    if (S.tab === 'mine') render();
  };
  document.addEventListener('wheel', function (e) {
    // 小窗里滚轮只用来滚动列表，不再去改千千静听的音量
    e.preventDefault();
    var dy = e.deltaMode === 1 ? e.deltaY * 16 : (e.deltaMode === 2 ? e.deltaY * 400 : e.deltaY);
    scrollPanel(dy);
  }, { passive: false });
  // 宿主程序在鼠标没有点进小窗时也会把滚轮转发过来，这里同样只滚动列表
  try {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.addEventListener('message', function (e) {
        var d = e.data;
        if (d && d.type === 'wheel') scrollPanel((d.dy || 0) * 16);
        // 宿主程序在主窗口换肤/重开时会把整份配色直接推过来，立即重涂，避免底色与主窗口不一致
        if (d && d.type === 'skin' && d.p) applySkin(d.p);
      });
    }
  } catch (err) { }
  document.addEventListener('keydown', function (e) {
    if (e.target && e.target.tagName === 'INPUT') return;
    if (e.code === 'Space') { e.preventDefault(); post('/cmd', { c: 'toggle' }); }
    if (e.code === 'ArrowRight') post('/cmd', { c: 'next' });
    if (e.code === 'ArrowLeft') post('/cmd', { c: 'prev' });
  });
  // 把面板实际 CSS 尺寸和根字号报给宿主（写进 start.log，方便远程排障分辨率/缩放问题）
  function reportViewport() {
    try {
      if (!(window.chrome && window.chrome.webview)) return;
      var fs = getComputedStyle(document.documentElement).fontSize;
      window.chrome.webview.postMessage({
        type: 'viewport',
        w: window.innerWidth,
        h: window.innerHeight,
        dpr: window.devicePixelRatio || 1,
        fs: fs,
        host: FIT.w + 'x' + FIT.h,
        fit: FIT.s
      });
    } catch (e) { }
  }
  // 宿主会告知面板的真实可视尺寸；若 WebView2 的视口比它大（不同电脑缩放
  // 不同就会出现），整页等比缩小，保证右/下边缘不被裁掉。
  var FIT = { w: 0, h: 0, s: 1 };
  function applyFit() {
    var appEl = document.getElementById('app');
    if (!appEl) return;
    var iw = window.innerWidth || 1;
    var ih = window.innerHeight || 1;
    var s = 1;
    if (FIT.w > 4 && FIT.h > 4) {
      s = Math.min(1, FIT.w / iw, FIT.h / ih);
      if (Math.abs(s - 1) < 0.02) s = 1;   // 尺寸本来就一致就别缩放
      s = Math.max(0.5, s);
    }
    if (Math.abs(s - FIT.s) < 0.005) return;
    FIT.s = s;
    if (s === 1) {
      appEl.style.transform = '';
      appEl.style.width = '';
      appEl.style.height = '';
    } else {
      appEl.style.transform = 'scale(' + s + ')';
      appEl.style.width = (100 / s) + '%';
      appEl.style.height = (100 / s) + '%';
    }
    reportViewport();
  }
  try {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.addEventListener('message', function (e) {
        var d = e.data;
        if (d && d.type === 'fit') {
          // fm = 根字号上限（宿主按 12×显示器缩放/k² 算出），写进 CSS 变量，
          // style.css 的 html font-size clamp 用它封顶——保证 100%/150% 机器
          // 文字物理大小都等于主窗口字体
          if (d.fm > 4) {
            try {
              document.documentElement.style.setProperty('--fsmax', d.fm + 'px');
            } catch (e) { }
          }
          FIT.w = d.w || 0; FIT.h = d.h || 0; applyFit(); reportViewport();
          // 缩放/尺寸生效可能晚于这条消息：稍后再校正一次，避免用旧视口
          // 算出的缩小比例被永久保留（会表现为右侧/底部整块空白）
          setTimeout(function () { applyFit(); reportViewport(); }, 350);
        }
      });
    }
  } catch (err) { }
  // 调试用：在控制台/自动化里直接指定面板可视尺寸，验证等比缩放
  window.__echoFit = function (w, h) { FIT.w = w; FIT.h = h; applyFit(); reportViewport(); };
  reportViewport();
  window.addEventListener('resize', function () {
    // 视口变了（ZoomFactor / 窗口尺寸）→ 重新计算缩放比例，再上报
    setTimeout(function () { applyFit(); reportViewport(); }, 120);
  });
  loadSession();
  refreshSkin();
  setTab(S.tab);
  var plClose = $('#plClose');
  if (plClose) plClose.onclick = function () { $('#plModal').classList.add('hide'); };
  var plModal = $('#plModal');
  if (plModal) plModal.onclick = function (e) { if (e.target === plModal) plModal.classList.add('hide'); };
  refreshState();
  setInterval(refreshState, 900);
  setInterval(refreshSkin, 1200);
  var m = /[?&]login=([^&]+)/.exec(location.search);
  if (m) {
    if (m[1] === 'sms') openSms();
    else openLogin();
  }
}

document.addEventListener('DOMContentLoaded', init);
