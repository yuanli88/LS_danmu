'use strict';

// 原子写与配置读取工具。
// 写：先写同目录临时文件，再 rename 覆盖目标，避免写入中途被其他进程（如弹幕窗轮询）读到半截内容。
// 读：区分「文件不存在」（首次运行，静默返回 undefined）与「文件存在但读取/解析失败」
//     （打错误日志 + 备份为 <原文件名>.corrupt，再返回 undefined，由调用方回退默认值）。

const fs = require('fs');
const path = require('path');

// Windows 上目标文件正被其他进程打开读取时，rename 覆盖可能报这几个错误
const RENAME_FALLBACK_CODES = new Set(['EPERM', 'EACCES', 'EBUSY']);
let tmpSeq = 0;

function removeQuietly(file) {
  try { fs.unlinkSync(file); } catch {}
}

// 原子写：opts 可以是编码字符串（如 'utf8'）或 { encoding }，默认 utf8。
// 失败时会清理临时文件并把错误抛出，由调用方决定是否吞掉。
function writeFileAtomic(file, data, opts) {
  const encoding = typeof opts === 'string' ? opts : ((opts && opts.encoding) || 'utf8');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const tmp = `${file}.tmp-${process.pid}-${++tmpSeq}`;
  try {
    fs.writeFileSync(tmp, data, encoding);
  } catch (e) {
    removeQuietly(tmp);
    throw e;
  }
  try {
    fs.renameSync(tmp, file);
  } catch (e) {
    removeQuietly(tmp);
    // 弹幕窗 exe 正在轮询读 overlay-config.json 等文件时，Windows 上 rename 覆盖可能失败；
    // 退回直接覆写目标，避免写配置整体失败
    if (e && RENAME_FALLBACK_CODES.has(e.code)) {
      fs.writeFileSync(file, data, encoding);
      return;
    }
    throw e;
  }
}

// 把损坏的配置文件复制成 <原文件名>.corrupt（已存在则覆盖），方便事后找回内容
function backupCorruptFile(file) {
  const bak = file + '.corrupt';
  try {
    fs.copyFileSync(file, bak);
    return bak;
  } catch (e) {
    console.error(`[配置] 损坏文件备份失败：${bak}（${e && e.message ? e.message : e}）`);
    return '';
  }
}

// 读 JSON 配置：文件不存在静默返回 undefined；读取/解析失败打日志并备份 .corrupt 后返回 undefined
function readJsonFile(file) {
  let text;
  try {
    text = fs.readFileSync(file, 'utf8');
  } catch (e) {
    if (e && e.code === 'ENOENT') return undefined; // 首次运行，文件还没生成
    console.error(`[配置] 读取失败：${file}（${e && e.message ? e.message : e}），已回退默认值`);
    backupCorruptFile(file);
    return undefined;
  }
  try {
    return JSON.parse(text);
  } catch (e) {
    console.error(`[配置] JSON 解析失败：${file}（${e && e.message ? e.message : e}），已回退默认值`);
    backupCorruptFile(file);
    return undefined;
  }
}

module.exports = { writeFileAtomic, readJsonFile, backupCorruptFile };
