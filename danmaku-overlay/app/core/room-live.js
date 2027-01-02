'use strict';

// 关注直播间开播状态：控制中心打开时查一次，之后由「刷新状态」按钮手动强制重查，不常驻、不轮询。
//
// 做法：Node 直接请求 https://live.douyin.com/<房间号> 的 SSR 页面，
// 从页面内嵌 JSON 的 roomInfo.room.status 判断：2 = 直播中，4 = 未开播/已结束。
// 不需要登录、浏览器或签名；单间一个请求（gzip 后约 160~200KB）。
// 失败（超时 / 非 200 / 解析不到 status）记 null，前端单独显示「检测失败」，不混进未开播。
// 同一次运行内 60 秒 TTL：页面刷新、WebView2 壳重试导航时复用上次结果，不重复打抖音。

const rooms = require('./rooms');
const { now, state } = require('./state');

const TTL = 60000;
const TIMEOUT = 8000;
const CONCURRENCY = 3;
const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';

// results[room] = true(直播中) / false(未开播) / null(检测失败)
let snap = { phase: 'idle', at: 0, results: {} };
let inflight = null;

function snapshot() {
  return snap;
}

// 自动检查（打开控制中心）复用 TTL 内结果；force=true（点「刷新状态」）绕过 TTL 重新检测，
// 并把旧结果清空，避免刷新期间还挂着上一轮的「直播中 / 未开播」。
// 正在检测时重复触发直接复用这次进行中的请求。
function trigger(force) {
  if (inflight) return { ok: true, checking: true, note: '' };
  if (!force && snap.at && now() - snap.at < TTL) return { ok: true, cached: true, note: '' };
  const firstRun = !snap.at;
  snap = { phase: 'checking', at: snap.at, results: (force || firstRun) ? {} : snap.results };
  inflight = run().catch((e) => {
    console.log('直播间状态检测出错：' + (e && e.message ? e.message : e));
  }).finally(() => {
    inflight = null;
    // 兜底：run 异常退出时不要永远停在 checking（否则前端按钮一直禁用）
    if (snap.phase === 'checking') snap = { phase: 'done', at: now(), results: snap.results };
  });
  return { ok: true, checking: true, note: '' };
}

// 页面里 roomInfo 是转义过的内嵌 JSON：roomInfo\":{\"room\":{\"id_str\":\"...\",\"status\":4
// 锚定到 roomInfo.room 后面的第一个 status，别被页面里其它 status 字段串了。
function parseStatus(html) {
  if (typeof html !== 'string') return null;
  const anchor = html.indexOf('roomInfo\\":{\\"room\\":');
  if (anchor < 0) return null;
  const m = html.slice(anchor, anchor + 240).match(/\\"status\\":(\d+)/);
  return m ? Number(m[1]) : null;
}

async function checkOne(room) {
  const ctl = new AbortController();
  const t = setTimeout(() => ctl.abort(), TIMEOUT);
  try {
    const r = await fetch('https://live.douyin.com/' + encodeURIComponent(room), {
      signal: ctl.signal,
      redirect: 'follow',
      headers: {
        'User-Agent': UA,
        'Accept': 'text/html,application/xhtml+xml',
        'Accept-Language': 'zh-CN,zh;q=0.9',
      },
    });
    if (!r.ok) return null;
    // 房间不存在时可能被重定向到别的页面，避免把别人的状态安到它头上
    if (!String(r.url || '').includes(room)) return null;
    const st = parseStatus(await r.text());
    if (st === 2) return true;
    if (st === 4) return false;
    return null;
  } catch {
    return null;
  } finally {
    clearTimeout(t);
  }
}

async function run() {
  const list = rooms.snapshot().rooms.map((r) => r.room);
  if (!list.length) {
    snap = { phase: 'done', at: now(), results: {} };
    return;
  }

  // 正在抓的直播间肯定在播，直接算上，不发请求
  const cur = state.phase === 'reading' && state.room ? String(state.room) : '';
  const results = {};
  const queue = [];
  for (const room of list) {
    if (room === cur) results[room] = true;
    else queue.push(room);
  }

  // 固定 3 路并发：每路查完一个再取下一个，不把 N 个请求一次全怼出去
  const workers = [];
  for (let i = 0; i < Math.min(CONCURRENCY, queue.length); i++) {
    workers.push((async () => {
      while (queue.length) {
        const room = queue.shift();
        results[room] = await checkOne(room);
      }
    })());
  }
  await Promise.all(workers);

  // 只保留本次收藏里还在的房间，避免把检测期间已删除的房间带回前端
  const keep = {};
  for (const room of list) if (Object.prototype.hasOwnProperty.call(results, room)) keep[room] = results[room];
  snap = { phase: 'done', at: now(), results: keep };

  const on = list.filter((r) => keep[r] === true).length;
  const fail = list.filter((r) => keep[r] === null).length;
  console.log(`直播间状态检测：收藏 ${list.length} 个，直播中 ${on} 个${fail ? `，检测失败 ${fail} 个` : ''}`);
}

module.exports = { snapshot, trigger, parseStatus };
