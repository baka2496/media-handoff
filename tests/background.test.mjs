// 影音接播：只測背景程式的判斷，用假的 chrome 來安排真瀏覽器裡很難剛好碰到的先後順序
// 執行：node tests/background.test.mjs（EXTENSION_DIR 可指定要測的擴充功能資料夾）
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const here = dirname(fileURLToPath(import.meta.url));
const file = join(resolve(process.env.EXTENSION_DIR || join(here, '..', 'extension')), 'background.js');
const sleep = ms => new Promise(done => setTimeout(done, ms));
const never = new Promise(() => {});

// answer(tabId, message)：假分頁怎麼回答。sent：擴充功能送出過的所有指令
function start(answer, audibleTabs = []) {
  const sent = [], listeners = {};
  const event = name => ({ addListener: listener => { listeners[name] = listener; } });
  const area = { get: async defaults => ({ ...defaults }), set: async () => {} };
  const chrome = {
    storage: { local: area, session: area },
    permissions: { contains: async () => true },
    scripting: { executeScript: () => never },
    action: { setBadgeBackgroundColor: async () => {}, setBadgeText: async () => {} },
    runtime: {
      getURL: path => `chrome-extension://test/${path}`,
      onMessage: event('message'), onInstalled: event('installed'), onStartup: event('startup')
    },
    tabs: {
      query: async filter => filter.audible ? audibleTabs : [],
      get: async () => null,
      sendMessage: async (tabId, message) => { sent.push(`${message.type}:${tabId}`); return answer(tabId, message); },
      onRemoved: event('removed'), onUpdated: event('updated')
    }
  };
  vm.runInNewContext(readFileSync(file, 'utf8'), { chrome, console, URL, setTimeout, clearTimeout });
  return {
    sent,
    // 分頁主動通知。state 不給就是定期檢查，擴充功能會重新詢問每個分頁
    report: (tabId, state, stopped) => listeners.message({ type: 'mediaChanged', state, stopped },
      { tab: { id: tabId, url: `https://site${tabId}.test/` }, documentId: `doc${tabId}` }, () => {}),
    popup: () => new Promise(done => listeners.message({ type: 'getPopup', tabId: 9 },
      { url: 'chrome-extension://test/popup.html' }, done))
  };
}

const MUSIC = 1, VIDEO = 2;
const state = (seq, active) => ({ audio: false, video: false, held: false, ...active, seq });

test('舊的回答比新的通知晚到，不能蓋掉新狀態', async () => {
  let late;
  const extension = start((tabId, message) => {
    if (tabId === VIDEO) return state(1, { video: true });
    if (message.type === 'pauseMusic') return state(2, { held: true });
    return late ?? state(3, { held: true });
  });
  extension.report(MUSIC, state(1, { audio: true }));
  extension.report(VIDEO, state(1, { video: true }));
  await sleep(300);
  assert.equal(extension.sent.filter(entry => entry === `pauseMusic:${MUSIC}`).length, 1, '影片開始時應該暫停音樂');

  // 擴充功能正在詢問，音樂分頁的回答（還暫停著）在路上；這時音樂又響了，通知先到
  let deliver;
  late = new Promise(done => { deliver = done; });
  extension.report(MUSIC, undefined);
  await sleep(50);
  extension.report(MUSIC, state(5, { audio: true }));
  deliver(state(4, { held: true }));
  late = undefined;
  await sleep(300);
  assert.equal(extension.sent.filter(entry => entry === `pauseMusic:${MUSIC}`).length, 2, '影片還在播，音樂又響了就要再暫停');
});

test('有分頁一直不回答，也照樣暫停其他分頁', async () => {
  const STUCK = 3;
  const extension = start((tabId, message) => tabId === STUCK ? never :
    tabId === VIDEO ? state(1, { video: true }) : state(2, message.type === 'readMedia' ? { audio: true } : { held: true }));
  extension.report(STUCK, state(1, { held: true }));
  extension.report(MUSIC, state(1, { audio: true }));
  await sleep(50);
  extension.report(VIDEO, state(1, { video: true }));
  await sleep(100);
  assert.ok(extension.sent.includes(`pauseMusic:${MUSIC}`));
});

test('只是太忙、沒有馬上回答的分頁，面板不會誤報「未連線」', async () => {
  const extension = start(() => never, [{ id: 7, url: 'https://busy.test/', title: '很忙的分頁' }]);
  assert.equal((await extension.popup()).disconnected, 0);
});

test('真的沒有連上的分頁，面板仍會警告', async () => {
  const extension = start(() => Promise.reject(new Error('Receiving end does not exist.')),
    [{ id: 7, url: 'https://gone.test/', title: '沒連上的分頁' }]);
  assert.deepEqual([...(await extension.popup()).disconnectedTitles], ['沒連上的分頁']);
});
