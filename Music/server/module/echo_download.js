/**
 * EchoMusic 专用：代为下载音频文件到本地缓存目录。
 *
 * 背景：宿主程序（.NET）所在环境可能限制普通进程直连外网，
 * 而本服务进程可以直连。C# 端调用：
 *   GET /echo/download?url=<音频地址>&dir=<缓存目录>&file=<文件名>
 * 成功返回 {"ok":true,"size":N}，文件写入 dir/file。
 *
 * direct=1（边下边放）：历史上会直接写目标文件，让 C# 端在下载没结束时
 * 就交给千千静听播放。这样千千静听拿到的是半截文件，EchoMusic 会在下载
 * 完成后几秒再「续播」一次（start.log 里的 resume truncated file）——
 * 如果用户此时按了停止，这次续播会把歌重新放起来。
 * 现在统一先写 .nodepart，下完再改名：千千静听只会看到完整文件，
 * 也就不会再触发那次续播。
 *
 * 安全限制：仅接受纯文件名（不含路径分隔符与 ..），目录由调用方传入。
 * 直连（proxy:false），不走任何代理。
 */
const fs = require('node:fs');
const path = require('node:path');
const axios = require('axios');

module.exports = async (params) => {
  const url = String(params.url || '');
  const dir = String(params.dir || '');
  const file = String(params.file || '');
  const direct = String(params.direct || '') === '1';

  if (!/^https?:\/\//i.test(url)) {
    return { status: 400, body: { ok: false, msg: 'bad url' }, headers: {} };
  }
  if (!dir || !file || /[\\/]/.test(file) || file.includes('..')) {
    return { status: 400, body: { ok: false, msg: 'bad file' }, headers: {} };
  }

  fs.mkdirSync(dir, { recursive: true });
  const target = path.join(dir, file);
  // 永远先写临时文件，下完再改名，避免千千静听播到半截文件
  const tmp = target + '.nodepart';
  const t0 = Date.now();

  try {
    const resp = await axios({
      method: 'get',
      url,
      responseType: 'stream',
      timeout: 180000,
      proxy: false,
      maxRedirects: 5,
      headers: {
        'User-Agent':
          'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36',
        Referer: 'https://www.kugou.com/',
      },
    });

    const status = resp.status;
    const useDirect = direct && status >= 200 && status < 300;
    await new Promise((resolve, reject) => {
      // direct=1：直接写目标文件（边下边放，宿主端在够 start_bytes 时就交给千千静听）。
      // 下载速度（约 1MB/s）远快于播放消耗（无损约 0.1MB/s），播到哪下到哪，
      // 不会出现“追上下载进度”的情况；宿主端还有 resume truncated 兜底。
      // direct!=1：先写 .nodepart，下完再改名，千千静听只会看到完整文件。
      const ws = fs.createWriteStream(useDirect ? target : tmp, { flags: 'w' });
      resp.data.pipe(ws);
      ws.on('finish', () => ws.close(resolve));
      ws.on('error', reject);
      resp.data.on('error', reject);
    });

    const size = fs.statSync(useDirect ? target : tmp).size;
    if (status < 200 || status >= 300 || size < 20000) {
      try {
        fs.unlinkSync(useDirect ? target : tmp);
      } catch (e) {
        /* ignore */
      }
      return {
        status: 502,
        body: { ok: false, msg: 'invalid upstream status=' + status + ' size=' + size },
        headers: {},
      };
    }

    if (!useDirect) {
      fs.renameSync(tmp, target);
    }
    return {
      status: 200,
      body: { ok: true, size, ms: Date.now() - t0, direct: useDirect },
      headers: {},
    };
  } catch (e) {
    try {
      fs.unlinkSync(tmp);
    } catch (e2) {
      /* ignore */
    }
    return { status: 502, body: { ok: false, msg: String(e.message || e) }, headers: {} };
  }
};
