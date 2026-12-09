/**
 * EchoMusic 专用：歌词搜索 + 下载。
 *
 * 背景：酷狗原有的 lyrics.kugou.com/v1/search 接口在当前网络环境下
 * 恒定返回 errcode=20010（无结果），导致小窗/千千静听都拿不到歌词。
 * 实测 krcs.kugou.com/search 反而稳定可用，因此这里改走它：
 *   1) GET  https://krcs.kugou.com/search?ver=1&hash=<歌曲hash>&client=pc
 *      → { candidates: [ { id, accesskey, singer, song, duration } ] }
 *   2) GET  https://lyrics.kugou.com/download?ver=1&client=pc&id=<id>&accesskey=<key>&fmt=lrc&charset=utf8
 *      → { content: "<base64 的 LRC 文本>", contenttype: 1 }
 *
 * 直连（proxy:false），不走任何代理。
 */
const axios = require('axios');

const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36';

function decodeBase64(text) {
  try {
    return Buffer.from(String(text || ''), 'base64').toString('utf8');
  } catch (e) {
    return '';
  }
}

async function searchLyric(hash, duration) {
  const resp = await axios.get('https://krcs.kugou.com/search', {
    params: { ver: 1, hash: String(hash || ''), client: 'pc' },
    proxy: false,
    timeout: 15000,
    headers: { 'User-Agent': UA, Referer: 'https://www.kugou.com/' },
  });
  const data = resp.data || {};
  const list = Array.isArray(data.candidates) ? data.candidates : [];
  // 优先官方歌词
  list.sort((a, b) => {
    const ao = a.product_from === '官方推荐歌词' ? 0 : 1;
    const bo = b.product_from === '官方推荐歌词' ? 0 : 1;
    return ao - bo;
  });
  for (const c of list) {
    if (c && c.id && c.accesskey) {
      return {
        id: String(c.id),
        accesskey: String(c.accesskey),
        duration: c.duration || duration || 0,
      };
    }
  }
  return null;
}

async function downloadLyric(id, accesskey) {
  const resp = await axios.get('https://lyrics.kugou.com/download', {
    params: {
      ver: 1,
      client: 'pc',
      id: String(id),
      accesskey: String(accesskey),
      fmt: 'lrc',
      charset: 'utf8',
    },
    proxy: false,
    timeout: 15000,
    responseType: 'arraybuffer',
    headers: { 'User-Agent': UA, Referer: 'https://www.kugou.com/' },
  });
  const raw = Buffer.from(resp.data || []);
  let obj = null;
  try {
    obj = JSON.parse(raw.toString('utf8'));
  } catch (e) {
    obj = null;
  }
  if (!obj || !obj.content) {
    return '';
  }
  // contenttype=1 表示内容是 base64
  const text = Number(obj.contenttype) === 0 ? raw.toString('utf8') : decodeBase64(obj.content);
  return text || '';
}

module.exports = async (params) => {
  const hash = String(params.hash || '');
  const duration = Number(params.duration || 0);
  if (!hash) {
    return { status: 400, body: { ok: false, msg: 'missing hash' }, headers: {} };
  }
  try {
    const cand = await searchLyric(hash, duration);
    if (!cand) {
      return { status: 404, body: { ok: false, msg: 'no lyric candidate' }, headers: {} };
    }
    const lrc = await downloadLyric(cand.id, cand.accesskey);
    if (!lrc || lrc.length < 10) {
      return { status: 404, body: { ok: false, msg: 'empty lyric' }, headers: {} };
    }
    return {
      status: 200,
      body: { ok: true, lrc, id: cand.id, duration: cand.duration },
      headers: {},
    };
  } catch (e) {
    return {
      status: 502,
      body: { ok: false, msg: String(e.message || e) },
      headers: {},
    };
  }
};
