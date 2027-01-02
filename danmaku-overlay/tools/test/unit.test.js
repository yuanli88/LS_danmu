'use strict';

// 纯逻辑单元测试（node:test，零依赖）。运行：npm test 或 node --test tools/test/unit.test.js
//
// 只测不碰网络/浏览器的确定性逻辑：
//   parse-drama 的归一化与响应解析、config 的夹紧/档位、rooms 的输入归一、
//   protobuf 的基础遍历、http-utils.readBody 的 413/解析、api 的 Host/Origin 校验、
//   浏览器配置回退与解析（注入 exists 模拟安装位置，不依赖本机装没装浏览器）。
// 运行时数据指向系统临时目录，退出时删除，不碰生产 runtime/。

const os = require('os');
const path = require('path');
const fs = require('fs');
const test = require('node:test');
const assert = require('node:assert/strict');
const { Readable } = require('stream');

const TMP_RUNTIME = path.join(os.tmpdir(), 'danmaku-unit-test-' + process.pid);
process.argv.push('--runtime', TMP_RUNTIME);
process.on('exit', () => { try { fs.rmSync(TMP_RUNTIME, { recursive: true, force: true }); } catch {} });

const parse = require('../../app/core/parse-drama');
const textClean = require('../../app/core/text-clean');
const cfg = require('../../app/core/config');
const rooms = require('../../app/core/rooms');
const pb = require('../../app/core/protobuf');
const { readBody, json } = require('../../app/ui/http-utils');
const api = require('../../app/ui/api');
const lossless = require('../../app/core/lossless');
const overlay = require('../../app/core/overlay');

// 把若干 Buffer/字符串块包装成最小的 req（只需要 on('data')/on('end')/on('error')/resume()）
function fakeReq(chunks) {
  return Readable.from(chunks.map((c) => Buffer.from(c)));
}

test('parse-drama: normItem 归一化与丢弃', () => {
  const it = parse.normItem({ id: 7, userId: 9, text: '  hi   there ', timeMs: '120.6', likeCount: '3.4', liked: true, showDigg: false });
  assert.equal(it.id, '7');
  assert.equal(it.user, '9');
  assert.equal(it.text, 'hi there');
  assert.equal(it.timeMs, 121);
  assert.equal(it.likeCount, 3);
  assert.equal(it.liked, true);
  assert.equal(it.showDigg, false);
  assert.equal(it.showAddOne, false);
  assert.equal(parse.normItem({ text: '', timeMs: 1 }), null);
  assert.equal(parse.normItem({ text: 'x', timeMs: -1 }), null);
  assert.equal(parse.normItem({ text: 'x', timeMs: 'abc' }), null);
  assert.equal(parse.normItem(null), null);
});

test('parse-drama: parseDanmakuResponse 排序 / 跳过 / nextMs', () => {
  const r = parse.parseDanmakuResponse({
    items: [
      { id: 1, text: 'b', timeMs: 500 },
      { id: 2, text: '', timeMs: 1 },
      { id: 3, text: 'a', timeMs: '20' },
      { id: 4, text: 'c', timeMs: -5 },
    ],
    nextMs: '64000',
  });
  assert.equal(r.error, '');
  assert.equal(r.skipped, 2);
  assert.equal(r.nextMs, 64000);
  assert.deepEqual(r.items.map((x) => x.text), ['a', 'b']);
  assert.deepEqual(r.items.map((x) => x.timeMs), [20, 500]);

  assert.equal(parse.parseDanmakuResponse(null).error, '响应为空');
  assert.equal(parse.parseDanmakuResponse({ err: 'no-binding' }).error, 'no-binding');
  const empty = parse.parseDanmakuResponse({});
  assert.equal(empty.items.length, 0);
  assert.equal(empty.nextMs, 0);
});

test('parse-drama: parseSample 读真实样本', () => {
  const sample = JSON.parse(fs.readFileSync(path.join(cfg.ROOT, 'docs', 'samples', 'danmaku-sample.json'), 'utf8'));
  const r = parse.parseSample(sample);
  assert.equal(r.skipped, 0);
  assert.ok(r.items.length > 0);
  for (let i = 1; i < r.items.length; i++) assert.ok(r.items[i - 1].timeMs <= r.items[i].timeMs);
});

test('text-clean: 删除表情占位符与缺字形字符，保留其余文字', () => {
  // 表情占位符：整段删掉，其余文字保留
  assert.equal(textClean.cleanText('没吸到血气急败坏[捂脸][捂脸][捂脸]'), '没吸到血气急败坏');
  assert.equal(textClean.cleanText('扎啤倒加我啊[发怒]'), '扎啤倒加我啊');
  assert.equal(textClean.cleanText('[比心][比心][比心]'), '');
  assert.equal(textClean.cleanText('哈哈哈[666]笑死'), '哈哈哈笑死');
  assert.equal(textClean.cleanText('a[不失礼貌的微笑]b'), 'ab');
  // 缺字形字符（emoji 等）删掉，文字保留
  assert.equal(textClean.cleanText('小跑跑擤鼻涕🤧🤧🤧'), '小跑跑擤鼻涕');
  assert.equal(textClean.cleanText('送出洋味涨价橙×99🍊🍊'), '送出洋味涨价橙×99');
  assert.equal(textClean.cleanText('纯绿🈶打手'), '纯绿打手');
  // 正常文字原样保留，空白收尾
  assert.equal(textClean.cleanText('普通弹幕'), '普通弹幕');
  assert.equal(textClean.cleanText('  hi   there  '), 'hi there');
  // 非表情的方括号（超长）不误删
  assert.equal(textClean.cleanText('[这个太长了不是表情]'), '[这个太长了不是表情]');
  // 空输入
  assert.equal(textClean.cleanText(''), '');
  assert.equal(textClean.cleanText(null), '');
  assert.equal(textClean.cleanText('   '), '');
  // 宿主字体有字形时，常用中文/符号能通过
  assert.equal(textClean.hasGlyph('中'.codePointAt(0)), true);
  assert.equal(textClean.hasGlyph('×'.codePointAt(0)), true);
});

test('config: 夹紧与档位', () => {
  assert.equal(cfg.clampCooldown(99), 30);
  assert.equal(cfg.clampCooldown(-5), 0);
  assert.equal(cfg.clampCooldown('abc'), 0);
  assert.equal(cfg.clampCooldown(2.6), 3);
  assert.equal(cfg.clampSpeed('abc'), null);
  assert.equal(cfg.clampSpeed(10), cfg.SPEED_MIN);       // 慢 90
  assert.equal(cfg.clampSpeed(999), cfg.SPEED_MAX);      // 特快 180
  assert.equal(cfg.clampSpeed(130), 130);                // 快
  assert.equal(cfg.clampSpeed(60), 90);                  // 旧配置里的 60 归一到慢
  assert.equal(cfg.clampSpeed(150), 130);                // 非档位值取最近档
  assert.equal(cfg.clampFontSize('abc'), null);
  assert.equal(cfg.clampFontSize(10), cfg.FONT_MIN);     // 小 16
  assert.equal(cfg.clampFontSize(60), cfg.FONT_MAX);     // 大 26
  assert.equal(cfg.clampFontSize(20), 20);               // 中
  assert.equal(cfg.clampFontSize(30), 26);               // 旧默认 30 归一到最近档
  assert.equal(cfg.clampFontSize(18), 16);
  assert.deepEqual(cfg.FONT_TIERS.map((t) => t.value), [16, 20, 26]);
  assert.deepEqual(cfg.SPEED_TIERS.map((t) => t.value), [90, 130, 180]);
  assert.equal(cfg.clampOpacity(1.5), 1);
  assert.equal(cfg.clampOpacity(0.01), 0.2);
  assert.equal(cfg.clampOpacity(0.954), 0.95);

  assert.equal(cfg.parsePageCleanPreset('2'), 2);
  assert.equal(cfg.parsePageCleanPreset(3), 3);
  assert.equal(cfg.parsePageCleanPreset(4), null);
  assert.equal(cfg.parsePageCleanPreset('none'), null);
  assert.equal(cfg.parsePageCleanPreset(true), null);
  assert.equal(cfg.pageCleanPreset(9).preset, 1);          // 越界回退默认第 1 档
  assert.equal(cfg.pageCleanPreset(0).selectors.length, 0);

  const css = cfg.pageCleanCss(1, false);
  assert.ok(css.includes('#GiftEffectLayout'));
  assert.ok(css.includes('#RightBackgroundLayout')); // 第 1 档隐藏右侧边栏（聊天区/观众榜）
  assert.ok(!css.includes('body.xgplayer-fullscreen-parent'));
  assert.ok(cfg.pageCleanCss(1, true).startsWith('body.xgplayer-fullscreen-parent #GiftTrayLayout'));
  assert.equal(cfg.pageCleanCss(0, false), '');
  // 第 3 档也不隐藏控制条
  assert.ok(!cfg.pageCleanCss(3, false).split('\n').some((l) => l.trim() === '.douyin-player-controls,'));
  assert.equal(cfg.loadDramaCfg().earlyMs, 250);
});

test('config: overlay queuePolicy 默认排队、只认 queue/drop', () => {
  const f = cfg.CFG_FILE;
  try { fs.rmSync(f, { force: true }); } catch {}
  assert.equal(cfg.loadOverlayCfg().queuePolicy, 'queue');
  fs.mkdirSync(path.dirname(f), { recursive: true });
  fs.writeFileSync(f, JSON.stringify({ region: 'half', queuePolicy: 'drop' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().queuePolicy, 'drop');
  fs.writeFileSync(f, JSON.stringify({ queuePolicy: 'bogus' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().queuePolicy, 'queue');
  fs.rmSync(f, { force: true });
});

test('config: overlay gpuAdapter 默认 auto、只认 auto/discrete/integrated；旧 renderer 字段被忽略', () => {
  const f = cfg.CFG_FILE;
  try { fs.rmSync(f, { force: true }); } catch {}
  assert.equal(cfg.loadOverlayCfg().gpuAdapter, 'auto');
  assert.deepEqual(cfg.ADAPTERS, ['auto', 'discrete', 'integrated']);
  // DIB 渲染已移除：不再有渲染方式开关
  assert.equal(cfg.RENDERERS, undefined);
  assert.equal(cfg.OVERLAY_SCRIPT, undefined);
  fs.mkdirSync(path.dirname(f), { recursive: true });
  fs.writeFileSync(f, JSON.stringify({ renderer: 'dib', gpuAdapter: 'discrete' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().gpuAdapter, 'discrete');
  assert.equal('renderer' in cfg.loadOverlayCfg(), false);
  fs.writeFileSync(f, JSON.stringify({ gpuAdapter: 'integrated' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().gpuAdapter, 'integrated');
  fs.writeFileSync(f, JSON.stringify({ gpuAdapter: 'bogus' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().gpuAdapter, 'auto');
  // 旧配置文件没有 gpuAdapter 字段时保持 auto，不破坏既有行为
  fs.writeFileSync(f, JSON.stringify({ renderer: 'gpu' }), 'utf8');
  assert.equal(cfg.loadOverlayCfg().gpuAdapter, 'auto');
  fs.rmSync(f, { force: true });
});

// ------------------------------ 抓弹幕浏览器配置与解析（browser-config.json） ------------------------------
// 解析结果全靠注入的 exists 模拟，不依赖本机装没装 Edge/Chrome

test('config: browserCandidates 按类型过滤，auto 时 Edge 优先再 Chrome', () => {
  const edge = cfg.browserCandidates('edge');
  const chrome = cfg.browserCandidates('chrome');
  const auto = cfg.browserCandidates('auto');
  assert.equal(edge.length, 2);
  assert.ok(edge.every((p) => /msedge\.exe$/i.test(p)));
  assert.equal(chrome.length, 2);
  assert.ok(chrome.every((p) => /chrome\.exe$/i.test(p)));
  // auto = Edge 两个位置在前，Chrome 两个位置在后；旧导出 BROWSERS 与 auto 同序
  assert.deepEqual(auto, edge.concat(chrome));
  assert.deepEqual(cfg.BROWSERS, auto);
  // 非法/缺失类型一律按 auto
  assert.deepEqual(cfg.browserCandidates('firefox'), auto);
  assert.deepEqual(cfg.browserCandidates(undefined), auto);
});

test('config: resolveBrowser 注入 exists 解析（Edge 优先 / 类型过滤 / 显式 exe 优先 / 找不到返回 null）', () => {
  const edgeExe = cfg.BROWSER_PATHS.edge[1];
  const chromeExe = cfg.BROWSER_PATHS.chrome[0];
  const custom = 'D:\\Tools\\MyBrowser\\msedge.exe';
  // 第一次命中的路径就是结果；记录探测顺序
  const spy = (present) => {
    const tried = [];
    const fn = (p) => { tried.push(p); return present.includes(p); };
    return { fn, tried };
  };

  // auto 下 Edge 和 Chrome 都装了 → Edge 优先，且只探测到 Edge 就停
  let s = spy([edgeExe, chromeExe]);
  let r = cfg.resolveBrowser({ type: 'auto', exe: '' }, s.fn);
  assert.equal(r.type, 'edge');
  assert.equal(r.exe, edgeExe);
  assert.deepEqual(s.tried, [cfg.BROWSER_PATHS.edge[0], edgeExe]);

  // auto 下只有 Chrome → 回落到 Chrome
  s = spy([chromeExe]);
  r = cfg.resolveBrowser({ type: 'auto', exe: '' }, s.fn);
  assert.equal(r.type, 'chrome');
  assert.equal(r.exe, chromeExe);
  // 两个 Edge 位置都没命中，第三个（Chrome 第一个位置）命中就停
  assert.equal(s.tried.length, 3);

  // type=chrome 只探 Chrome 候选，即使 Edge 存在也不选
  s = spy([edgeExe, chromeExe]);
  r = cfg.resolveBrowser({ type: 'chrome', exe: '' }, s.fn);
  assert.equal(r.type, 'chrome');
  assert.equal(r.exe, chromeExe);
  assert.ok(s.tried.every((p) => /chrome\.exe$/i.test(p)));

  // type=edge 只探 Edge 候选：Edge 没装 → null，不会偷偷用 Chrome
  s = spy([chromeExe]);
  r = cfg.resolveBrowser({ type: 'edge', exe: '' }, s.fn);
  assert.equal(r.type, null);
  assert.equal(r.exe, '');
  assert.ok(s.tried.every((p) => /msedge\.exe$/i.test(p)));

  // 显式 exe 存在 → 排第一直接用，类型按文件名判定；探测一次就停
  s = spy([custom, edgeExe]);
  r = cfg.resolveBrowser({ type: 'edge', exe: custom }, s.fn);
  assert.equal(r.exe, custom);
  assert.equal(r.type, 'edge');
  assert.equal(r.candidates[0], custom);
  assert.deepEqual(s.tried, [custom]);
  r = cfg.resolveBrowser({ type: 'auto', exe: 'D:\\x\\chrome.exe' }, spy(['D:\\x\\chrome.exe']).fn);
  assert.equal(r.type, 'chrome');
  assert.equal(r.exe, 'D:\\x\\chrome.exe');

  // 显式 exe 不存在 → 回退到 type 的候选（不直接判死）；custom 是 msedge.exe 但没装，结果按 chrome 候选走
  s = spy([chromeExe]);
  r = cfg.resolveBrowser({ type: 'chrome', exe: custom }, s.fn);
  assert.equal(r.type, 'chrome');
  assert.equal(r.exe, chromeExe);
  assert.equal(s.tried[0], custom);

  // 全都不存在 → type:null / exe:''，但候选仍列出便于报错/排查
  const none = () => false;
  r = cfg.resolveBrowser({ type: 'auto', exe: '' }, none);
  assert.equal(r.type, null);
  assert.equal(r.exe, '');
  assert.equal(r.candidates.length, 4);
  assert.equal(cfg.resolveBrowser({ type: 'chrome', exe: 'D:\\no\\chrome.exe' }, none).type, null);
  // 缺参数不抛
  assert.equal(cfg.resolveBrowser(null, none).type, null);
  assert.equal(cfg.resolveBrowser(undefined, none).type, null);
});

test('config: profileDir 按类型与端口命名，在 ROOT 下', () => {
  assert.equal(cfg.profileDir('edge', 9222), path.join(cfg.ROOT, 'edge-profile-9222'));
  assert.equal(cfg.profileDir('chrome', 9222), path.join(cfg.ROOT, 'chrome-profile-9222'));
  assert.equal(cfg.profileDir('chrome', 9333), path.join(cfg.ROOT, 'chrome-profile-9333'));
  // 旧导出 PROFILE 仍是 edge-profile-<PORT>，老登录态位置不变
  assert.equal(cfg.PROFILE, cfg.profileDir('edge', cfg.PORT));
  // 类型缺失/未知按 edge 算，端口无效回退 cfg.PORT
  assert.equal(cfg.profileDir('', 9222), cfg.profileDir('edge', 9222));
  assert.equal(cfg.profileDir(null, 9222), cfg.profileDir('edge', 9222));
  assert.equal(cfg.profileDir('chrome', NaN), cfg.profileDir('chrome', cfg.PORT));
});

test('config: loadBrowserCfg 缺文件 / 坏 JSON / 非法值回退默认，不写回文件', () => {
  const f = cfg.BROWSER_CFG_FILE;
  assert.ok(f.startsWith(TMP_RUNTIME)); // 单测只写临时 --runtime，不碰生产 runtime/
  try { fs.rmSync(f, { force: true }); } catch {}

  // 文件缺失 → 默认全 auto
  const def = { type: 'auto', exe: '', uiType: 'auto', uiExe: '' };
  assert.deepEqual(cfg.loadBrowserCfg(), def);
  assert.equal(fs.existsSync(f), false); // 读不到也不创建

  fs.mkdirSync(path.dirname(f), { recursive: true });

  // 坏 JSON → 默认，且不写回（文件内容保持原样）；同时备份 .corrupt 并打错误日志
  fs.writeFileSync(f, '{ not json', 'utf8');
  const origErr = console.error;
  console.error = () => {};
  try { assert.deepEqual(cfg.loadBrowserCfg(), def); } finally { console.error = origErr; }
  assert.equal(fs.readFileSync(f, 'utf8'), '{ not json');
  assert.equal(fs.readFileSync(f + '.corrupt', 'utf8'), '{ not json');
  fs.rmSync(f + '.corrupt', { force: true });

  // 合法值全部生效
  fs.writeFileSync(f, JSON.stringify({ type: 'chrome', exe: ' D:\\c\\chrome.exe ', uiType: 'edge', uiExe: 'C:\\e\\msedge.exe' }), 'utf8');
  assert.deepEqual(cfg.loadBrowserCfg(), { type: 'chrome', exe: 'D:\\c\\chrome.exe', uiType: 'edge', uiExe: 'C:\\e\\msedge.exe' });

  // type / uiType 越界 → 只回退该字段为 auto，其余合法字段保留，不改写文件
  const bogus = JSON.stringify({ type: 'firefox', exe: 'D:\\c\\chrome.exe', uiType: 123, uiExe: 'x' });
  fs.writeFileSync(f, bogus, 'utf8');
  assert.deepEqual(cfg.loadBrowserCfg(), { type: 'auto', exe: 'D:\\c\\chrome.exe', uiType: 'auto', uiExe: 'x' });
  assert.equal(fs.readFileSync(f, 'utf8'), bogus);

  // exe 非字符串 → 回退空串；顶层不是对象（数组/null/数字）→ 默认
  fs.writeFileSync(f, JSON.stringify({ type: 'edge', exe: 123, uiType: 'chrome' }), 'utf8');
  assert.deepEqual(cfg.loadBrowserCfg(), { type: 'edge', exe: '', uiType: 'chrome', uiExe: '' });
  fs.writeFileSync(f, JSON.stringify(['chrome']), 'utf8');
  assert.deepEqual(cfg.loadBrowserCfg(), def);
  fs.writeFileSync(f, 'null', 'utf8');
  assert.deepEqual(cfg.loadBrowserCfg(), def);

  fs.rmSync(f, { force: true });
});

test('rooms: parseInput 只认房间号与抖音链接', () => {
  assert.deepEqual(rooms.parseInput('123456'), { room: '123456', url: 'https://live.douyin.com/123456' });
  assert.deepEqual(rooms.parseInput('https://live.douyin.com/504448096643'), { room: '504448096643', url: 'https://live.douyin.com/504448096643' });
  assert.deepEqual(rooms.parseInput('www.douyin.com/follow/live/897866748433'), { room: '897866748433', url: 'https://live.douyin.com/897866748433' });
  assert.equal(rooms.parseInput('12345'), null);
  assert.equal(rooms.parseInput('https://evil.com/123456'), null);
  assert.equal(rooms.parseInput(''), null);
  assert.equal(rooms.parseInput('https://douyin.com.evil.com/123456'), null);
});

test('protobuf: pbVarint / pbFields 基础遍历', () => {
  assert.deepEqual(pb.pbVarint(Buffer.from([0x96, 0x01]), 0), [150, 2]);
  const f = pb.pbFields(Buffer.from([0x08, 0x01, 0x12, 0x02, 0x68, 0x69]));
  assert.equal(f.length, 2);
  assert.deepEqual(f[0], [1, 0, 1]);
  assert.equal(f[1][0], 2);
  assert.equal(String(f[1][2]), 'hi');
  assert.deepEqual(pb.decodeFrame(''), []);
});

test('http-utils: readBody 正常 / 坏 JSON / 超限 413', async () => {
  assert.deepEqual(await readBody(fakeReq(['{"a":1}'])), { a: 1 });
  assert.deepEqual(await readBody(fakeReq(['not json'])), {});
  assert.deepEqual(await readBody(fakeReq([])), {});

  await assert.rejects(
    readBody(fakeReq(['x'.repeat(5000)])),
    (e) => e.status === 413 && /4096/.test(e.message)
  );
  await assert.rejects(
    readBody(fakeReq(['12345']), 4),
    (e) => e.status === 413 && /4/.test(e.message)
  );
  // 多块累加也算超限，且只 reject 一次
  await assert.rejects(
    readBody(fakeReq(['abc', 'def', 'ghi']), 5),
    (e) => e.status === 413
  );
});

test('api: Host 校验', () => {
  const port = cfg.UI_PORT;
  const ok = [`127.0.0.1:${port}`, `localhost:${port}`, `[::1]:${port}`];
  for (const h of ok) assert.equal(api.hostAllowed(h), true, h);
  assert.equal(api.hostAllowed(`127.0.0.1:${port + 1}`), false);
  assert.equal(api.hostAllowed('evil.com'), false);
  assert.equal(api.hostAllowed(`evil.com:${port}`), false);
  assert.equal(api.hostAllowed(''), false);
  assert.equal(api.hostAllowed(undefined), false);
  assert.equal(api.hostAllowed('127.0.0.1.evil.com:' + port), false);
  // IPv6 在 Host 头里必须带方括号；不带端口按 80 算，不匹配 UI_PORT
  assert.equal(api.hostAllowed('[::1]'), false);
  assert.equal(api.hostAllowed('::1:' + port), false);
});

test('api: Origin 校验', () => {
  const port = cfg.UI_PORT;
  assert.equal(api.originAllowed(undefined), true);            // curl / 脚本无 Origin
  assert.equal(api.originAllowed(`http://127.0.0.1:${port}`), true);
  assert.equal(api.originAllowed(`http://localhost:${port}`), true);
  assert.equal(api.originAllowed('http://[::1]:' + port), true);
  assert.equal(api.originAllowed('https://evil.com'), false);
  assert.equal(api.originAllowed(`https://127.0.0.1:${port}`), false);
  assert.equal(api.originAllowed('http://127.0.0.1:' + (port + 1)), false);
  assert.equal(api.originAllowed('null'), false);
  assert.equal(api.originAllowed(''), false);
  assert.equal(api.originAllowed('not a url'), false);
});

test('http-utils: json 写响应头与 JSON 体', () => {
  const calls = [];
  const res = {
    writeHead(code, headers) { calls.push(['head', code, headers]); },
    end(body) { calls.push(['end', body]); },
  };
  json(res, 403, { ok: false, note: 'x' });
  assert.equal(calls[0][0], 'head');
  assert.equal(calls[0][1], 403);
  assert.equal(calls[0][2]['Content-Type'], 'application/json; charset=utf-8');
  assert.equal(calls[1][1], JSON.stringify({ ok: false, note: 'x' }));
});

// ------------------------------ 小黄鸭（Lossless Scaling） ------------------------------
// 只测纯函数：路径校验与 VDF 解析。真实探测/启动依赖本机安装位置和进程，不放进单测

test('lossless: isLosslessExe 只认真实存在的 LosslessScaling.exe（文件名大小写不敏感）', () => {
  const dir = path.join(TMP_RUNTIME, 'lossless-exe');
  fs.mkdirSync(dir, { recursive: true });
  // 实际文件名取小写，校验时分别用三种大小写去问
  const lower = path.join(dir, 'losslessscaling.exe');
  fs.writeFileSync(lower, '', 'utf8');
  assert.equal(lossless.isLosslessExe(lower), true);
  assert.equal(lossless.isLosslessExe(path.join(dir, 'LosslessScaling.exe')), true);
  assert.equal(lossless.isLosslessExe(path.join(dir, 'LOSSLESSSCALING.EXE')), true);

  // 文件名不对 / 不存在 / 空值 / 非字符串一律拒绝
  assert.equal(lossless.isLosslessExe(path.join(dir, 'other.exe')), false);
  assert.equal(lossless.isLosslessExe(path.join(dir, 'LosslessScaling.exe.bak')), false);
  assert.equal(lossless.isLosslessExe(path.join(dir, 'missing', 'LosslessScaling.exe')), false);
  assert.equal(lossless.isLosslessExe(''), false);
  assert.equal(lossless.isLosslessExe('   '), false);
  assert.equal(lossless.isLosslessExe(null), false);
  assert.equal(lossless.isLosslessExe(undefined), false);
  assert.equal(lossless.isLosslessExe(123), false);

  // 同名目录不算文件（Windows 文件名不区分大小写，放独立子目录里免得和上面的真文件撞名）
  const dir2 = path.join(TMP_RUNTIME, 'lossless-dir');
  const asDir = path.join(dir2, 'LosslessScaling.exe');
  fs.mkdirSync(asDir, { recursive: true });
  assert.equal(lossless.isLosslessExe(asDir), false);
});

test('lossless: resolveLosslessPath 支持只填安装目录，也支持完整 exe', () => {
  const base = path.join(TMP_RUNTIME, 'lossless-dir-input');
  const dir = path.join(base, 'Lossless Scaling');
  fs.mkdirSync(dir, { recursive: true });
  const exe = path.join(dir, 'LosslessScaling.exe');
  fs.writeFileSync(exe, '', 'utf8');

  // 只填目录：解析成目录下的 exe
  assert.equal(lossless.resolveLosslessPath(dir), exe);
  // 目录带首尾空白 / 引号（复制路径常见形态）也能认
  assert.equal(lossless.resolveLosslessPath('  "' + dir + '"  '), exe);
  // 目录末尾带分隔符
  assert.equal(lossless.resolveLosslessPath(dir + path.sep), exe);

  // 直接填 exe 完整路径照旧
  assert.equal(lossless.resolveLosslessPath(exe), exe);

  // 目录里没有 exe / 路径不存在 / 空 / 非字符串 → ''
  const emptyDir = path.join(base, 'empty');
  fs.mkdirSync(emptyDir, { recursive: true });
  assert.equal(lossless.resolveLosslessPath(emptyDir), '');
  assert.equal(lossless.resolveLosslessPath(path.join(base, 'nope')), '');
  assert.equal(lossless.resolveLosslessPath(''), '');
  assert.equal(lossless.resolveLosslessPath('   '), '');
  assert.equal(lossless.resolveLosslessPath(null), '');
  assert.equal(lossless.resolveLosslessPath(undefined), '');
  assert.equal(lossless.resolveLosslessPath(123), '');
});

test('lossless: parseSteamLibraries 还原 VDF 转义反斜杠并按小写去重', () => {
  const vdf = [
    '"libraryfolders"',
    '{',
    '\t"0"',
    '\t{',
    '\t\t"path"\t\t"C:\\\\Program Files (x86)\\\\Steam"',
    '\t\t"label"\t\t""',
    '\t\t"contentid"\t\t"3522629805737104022"',
    '\t}',
    '\t"1"',
    '\t{',
    '\t\t"path"\t\t"D:\\\\SteamLibrary"',
    '\t}',
    '\t"2"',
    '\t{',
    '\t\t"path"\t\t"d:\\\\steamlibrary"',
    '\t}',
    '\t"3"',
    '\t{',
    '\t\t"path"\t\t"E:\\\\游戏 库\\\\Steam"',
    '\t}',
    '}',
  ].join('\n');
  assert.deepEqual(lossless.parseSteamLibraries(vdf), [
    'C:\\Program Files (x86)\\Steam',
    'D:\\SteamLibrary',
    'E:\\游戏 库\\Steam',
  ]);

  // 没有 path 行 / 空输入 / 非字符串返回空数组
  assert.deepEqual(lossless.parseSteamLibraries('"libraryfolders" { }'), []);
  assert.deepEqual(lossless.parseSteamLibraries(''), []);
  assert.deepEqual(lossless.parseSteamLibraries(null), []);
  assert.deepEqual(lossless.parseSteamLibraries(undefined), []);
});

// ------------------------------ 配置原子写与损坏备份（atomic-write） ------------------------------

test('atomic-write: 原子写内容正确、自动建父目录、无残留 .tmp；失败清理临时文件并抛错', () => {
  const { writeFileAtomic } = require('../../app/core/atomic-write');
  const dir = path.join(TMP_RUNTIME, 'atomic-test');
  const f = path.join(dir, 'nested', 'cfg.json');
  fs.rmSync(dir, { recursive: true, force: true });

  const obj = { source: 'drama', 关键词: ['a', 'b'] };
  writeFileAtomic(f, JSON.stringify(obj, null, 2), 'utf8');
  assert.deepEqual(JSON.parse(fs.readFileSync(f, 'utf8')), obj);
  // 再覆盖一次，内容以新的为准
  writeFileAtomic(f, JSON.stringify({ ok: true }, null, 2), 'utf8');
  assert.deepEqual(JSON.parse(fs.readFileSync(f, 'utf8')), { ok: true });
  // 目录里只剩目标文件，没有 .tmp 残留
  assert.deepEqual(fs.readdirSync(path.dirname(f)), ['cfg.json']);
  assert.ok(!fs.readdirSync(dir).some((n) => n.includes('.tmp')));

  // 失败（目标是已存在的目录，覆盖必失败）：抛错且临时文件被清掉
  const badTarget = path.join(dir, 'target-dir');
  fs.mkdirSync(badTarget, { recursive: true });
  assert.throws(() => writeFileAtomic(badTarget, '{}', 'utf8'));
  assert.ok(!fs.readdirSync(dir).some((n) => n.includes('.tmp')));

  fs.rmSync(dir, { recursive: true, force: true });
});

test('config: 配置文件坏 JSON 时回退默认、生成 .corrupt 备份并打错误日志，不抛异常', () => {
  const f = cfg.DANMAKU_CFG_FILE;
  assert.ok(f.startsWith(TMP_RUNTIME)); // 只动临时 --runtime
  const bak = f + '.corrupt';
  fs.rmSync(f, { force: true });
  fs.rmSync(bak, { force: true });
  fs.mkdirSync(path.dirname(f), { recursive: true });
  fs.writeFileSync(f, '{ 坏 json', 'utf8');

  const errs = [];
  const origErr = console.error;
  const origWarn = console.warn;
  console.error = (...a) => { errs.push(a.join(' ')); };
  console.warn = (...a) => { errs.push(a.join(' ')); };
  let out;
  try {
    out = cfg.loadDanmakuCfg();
  } finally {
    console.error = origErr;
    console.warn = origWarn;
  }
  assert.deepEqual(out, { cooldown: 0, scope: 'user' }); // 回退默认值
  assert.ok(errs.some((s) => s.includes(f) && s.includes('解析失败'))); // 日志带文件名与原因
  assert.equal(fs.readFileSync(bak, 'utf8'), '{ 坏 json'); // 原损坏内容备份到 .corrupt
  assert.equal(fs.readFileSync(f, 'utf8'), '{ 坏 json');  // 原文件保持不动
  fs.rmSync(f, { force: true });
  fs.rmSync(bak, { force: true });

  // 关键词同样走备份回退，便于事后找回
  const kf = cfg.FILTER_FILE;
  const kbak = kf + '.corrupt';
  fs.rmSync(kf, { force: true });
  fs.rmSync(kbak, { force: true });
  fs.writeFileSync(kf, '[{"k":"关键词"', 'utf8');
  console.error = () => {};
  let kws;
  try { kws = cfg.loadKeywords(); } finally { console.error = origErr; }
  assert.deepEqual(kws, []);
  assert.equal(fs.readFileSync(kbak, 'utf8'), '[{"k":"关键词"');
  fs.rmSync(kf, { force: true });
  fs.rmSync(kbak, { force: true });
});

test('config: 配置文件不存在时静默回退默认，不生成 .corrupt、不打日志', () => {
  const f = cfg.SOURCE_FILE;
  assert.ok(f.startsWith(TMP_RUNTIME));
  const bak = f + '.corrupt';
  fs.rmSync(f, { force: true });
  fs.rmSync(bak, { force: true });

  const logs = [];
  const origErr = console.error;
  const origWarn = console.warn;
  console.error = (...a) => { logs.push(a.join(' ')); };
  console.warn = (...a) => { logs.push(a.join(' ')); };
  let out;
  try {
    out = cfg.loadSourceCfg();
  } finally {
    console.error = origErr;
    console.warn = origWarn;
  }
  assert.deepEqual(out, { source: 'douyin' });
  assert.equal(fs.existsSync(f), false);
  assert.equal(fs.existsSync(bak), false);
  assert.equal(logs.length, 0);
});

// ------------------------------ 弹幕窗启动命令构造（原生 exe，唯一入口） ------------------------------
// buildOverlayLaunch 是纯函数：文件是否存在（exists）可注入，不依赖本机有没有 exe

test('overlay: buildOverlayLaunch 只走原生 exe，参数带 -Adapter 不再带 -Renderer', () => {
  const onlyExe = (p) => p === cfg.OVERLAY_EXE;
  const feed = path.join(TMP_RUNTIME, 'danmaku.jsonl');
  const oc = { region: 'half', fontSize: 32, speed: 240, opacity: 0.8, gpuAdapter: 'discrete' };
  const r = overlay.buildOverlayLaunch(oc, feed, ['-Demo', '-Stats', '-DemoInterval', '500'], { exists: onlyExe });
  assert.equal(r.ok, true);
  assert.equal(r.engine, 'exe');
  assert.equal(r.cmd, cfg.OVERLAY_EXE);
  assert.deepEqual(r.argv, [
    '-Region', 'half',
    '-FontSize', '32',
    '-Speed', '240',
    '-Opacity', '0.8',
    '-MaxItems', String(cfg.maxItemsFor('half')),
    '-Feed', feed,
    '-Adapter', 'discrete',
    '-Demo', '-Stats', '-DemoInterval', '500',
  ]);
  // exe 直接接参数，不能带 powershell 专属前缀；DIB 渲染已移除，不再传 -Renderer
  for (const bad of ['-NoProfile', '-STA', '-ExecutionPolicy', '-File', cfg.PS_EXE, '-Renderer']) {
    assert.ok(!r.argv.includes(bad), 'exe 参数不应包含 ' + bad);
  }
  // 缺省/非法 adapter 按 auto；extraArgs 省略时无多余参数
  const d = overlay.buildOverlayLaunch(
    { region: 'quarter', fontSize: 30, speed: 180, opacity: 0.95, gpuAdapter: 'bogus' },
    feed, undefined, { exists: onlyExe });
  assert.equal(d.engine, 'exe');
  assert.equal(d.argv[d.argv.indexOf('-Adapter') + 1], 'auto');
  assert.equal(d.argv.length, 14);
  assert.equal(cfg.OVERLAY_EXE, path.join(cfg.ROOT, 'bin', 'danmaku-overlay.exe'));
});

test('overlay: buildOverlayLaunch 找不到 exe 直接报错，没有 ps1 回退', () => {
  const feed = path.join(TMP_RUNTIME, 'danmaku-drama.jsonl');
  const oc = { region: 'full', fontSize: 30, speed: 180, opacity: 0.95, gpuAdapter: 'auto' };
  const c = overlay.buildOverlayLaunch(oc, feed, [], { exists: () => false });
  assert.equal(c.ok, false);
  assert.equal(c.engine, null);
  assert.ok(c.note.includes('bin\\danmaku-overlay.exe'));
  // DA_OVERLAY_ENGINE=ps1 旧应急开关已失效，不会改变结果
  const e = overlay.buildOverlayLaunch(oc, feed, [], { exists: () => false, env: { DA_OVERLAY_ENGINE: 'ps1' } });
  assert.equal(e.ok, false);
  assert.equal(e.engine, null);
});
