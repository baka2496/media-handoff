// 影音接播：在真正的 Chrome 裡測試（獨立的暫時設定檔、無視窗，不碰使用者自己的瀏覽器）
// 執行：node tests/extension.test.mjs
//   CHROME_PATH    指定瀏覽器（預設找已安裝的 Chrome / Edge）
//   EXTENSION_DIR  指定要測的擴充功能資料夾（預設 ../extension）
//   PROFILE_DIR    測試用設定檔的位置（預設在系統暫存區；每次重複使用同一個，不會越積越多，也不用刪）
//   SHOT_DIR       有設定時，把面板截圖存到這個資料夾
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const extensionDir = resolve(process.env.EXTENSION_DIR || join(here, '..', 'extension'));
const profile = resolve(process.env.PROFILE_DIR || join(tmpdir(), 'media-handoff-test-profile'));
const chromePath = [
  process.env.CHROME_PATH,
  join(process.env.ProgramFiles || '', 'Google/Chrome/Application/chrome.exe'),
  join(process.env['ProgramFiles(x86)'] || '', 'Google/Chrome/Application/chrome.exe'),
  join(process.env['ProgramFiles(x86)'] || '', 'Microsoft/Edge/Application/msedge.exe'),
  '/usr/bin/google-chrome'
].find(path => path && existsSync(path));

const sleep = ms => new Promise(done => setTimeout(done, ms));

async function until(check, what, timeout = 8000) {
  const end = Date.now() + timeout;
  let last;
  do {
    last = await check();
    if (last) return last;
    await sleep(100);
  } while (Date.now() < end);
  assert.fail(`等了 ${timeout / 1000} 秒仍未達成：${what}`);
}

// ---- 測試網頁：一個放音樂、一個放有聲影片 ----
// 音量只有 0.002：人聽不到、低於「音樂讓路」的 0.01 門檻，但 Chrome 仍會把分頁標成正在出聲。
// （不能用 --mute-audio，那樣 Chrome 不會標記出聲。）
const LEVEL = 0.002;
function toneWav() {
  const rate = 22050, samples = rate * 2;
  const wav = Buffer.alloc(44 + samples * 2);
  wav.write('RIFF', 0); wav.writeUInt32LE(36 + samples * 2, 4); wav.write('WAVEfmt ', 8);
  wav.writeUInt32LE(16, 16); wav.writeUInt16LE(1, 20); wav.writeUInt16LE(1, 22);
  wav.writeUInt32LE(rate, 24); wav.writeUInt32LE(rate * 2, 28); wav.writeUInt16LE(2, 32);
  wav.writeUInt16LE(16, 34); wav.write('data', 36); wav.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) wav.writeInt16LE(Math.sin(i * 440 * 2 * Math.PI / rate) * 32767 * LEVEL, 44 + i * 2);
  return wav;
}
// 記下每次播放、暫停的時間，用來量反應速度
const record = '<script>window.events = []; for (const type of ["play", "pause"]) media.addEventListener(type, () => events.push({ type, at: Date.now() }));</script>';
const pages = {
  '/music': '<!doctype html><title>測試音樂</title><audio id="media" src="/tone.wav" loop autoplay></audio>' + record,
  '/video': `<!doctype html><title>測試影片</title><video id="media" autoplay></video><script>
    const canvas = Object.assign(document.createElement('canvas'), { width: 64, height: 64 });
    const paint = canvas.getContext('2d');
    setInterval(() => { paint.fillStyle = '#' + (Date.now() % 4096).toString(16).padStart(3, '0'); paint.fillRect(0, 0, 64, 64); }, 40);
    const audio = new AudioContext(), tone = audio.createOscillator(), out = audio.createMediaStreamDestination();
    const volume = audio.createGain(); volume.gain.value = ${LEVEL};
    tone.connect(volume).connect(out); tone.start();
    media.srcObject = new MediaStream([...canvas.captureStream(25).getTracks(), ...out.stream.getTracks()]);
  </script>` + record
};

// ---- 用管線（pipe）控制 Chrome，不需要另外安裝套件 ----
let chrome, server, site, manager, nextId = 1, buffer = '';
const waiting = new Map();

function send(method, params = {}, sessionId) {
  const id = nextId++;
  chrome.stdio[3].write(JSON.stringify({ id, method, params, sessionId }) + '\0');
  return new Promise((ok, fail) => waiting.set(id, { ok, fail, method }));
}

async function open(url) {
  const { targetId } = await send('Target.createTarget', { url });
  const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true });
  const page = {
    async run(expression) {
      const { result, exceptionDetails } = await send('Runtime.evaluate',
        { expression, awaitPromise: true, returnByValue: true, userGesture: true }, sessionId);
      if (exceptionDetails) throw new Error(exceptionDetails.exception?.description || exceptionDetails.text);
      return result.value;
    },
    close: () => send('Target.closeTarget', { targetId }).catch(() => {}),
    async screenshot(name) {
      if (!process.env.SHOT_DIR) return;
      await send('Emulation.setDeviceMetricsOverride', { width: 320, height: 310, deviceScaleFactor: 2, mobile: false }, sessionId);
      await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'dark' }] }, sessionId);
      const { data } = await send('Page.captureScreenshot', { format: 'png' }, sessionId);
      writeFileSync(join(process.env.SHOT_DIR, `${name}.png`), Buffer.from(data, 'base64'));
    }
  };
  await until(async () => {
    const state = await page.run('[location.href, document.readyState].join()').catch(() => '');
    // 擴充功能重新載入的途中，它的網頁會變成錯誤頁，要再開一次
    if (state.startsWith('chrome-error:')) await send('Page.navigate', { url }, sessionId);
    return state === `${url},complete`;
  }, `${url} 載入`);
  return page;
}

const playing = page => page.run('!media.paused && media.currentTime > 0');
const paused = page => page.run('media.paused');

async function openPlaying(path, host = site) {
  const page = await open(host + path);
  await until(() => playing(page), `${path} 開始播放`);
  return page;
}

async function loadExtension() {
  const { id } = await send('Extensions.loadUnpacked', { path: extensionDir });
  return id;
}

// 等同在 chrome://extensions 更改「網站存取權」
const setSiteAccess = (id, hostAccess) => manager.run(
  `chrome.developerPrivate.updateExtensionConfiguration(${JSON.stringify({ extensionId: id, hostAccess })})`);

// 等同在 chrome://extensions 按「重新載入」
const reloadExtension = id => manager.run(`chrome.developerPrivate.reload(${JSON.stringify(id)}, { failQuietly: true })`);

// 打開面板，等它讀完狀態
async function openPopup(id) {
  const popup = await open(`chrome-extension://${id}/popup.html`);
  await until(() => popup.run('!document.getElementById("check").disabled'), '面板讀完狀態');
  popup.status = () => popup.run('document.getElementById("status").textContent');
  popup.badge = () => popup.run('chrome.action.getBadgeText({})');
  popup.recheck = async () => {
    await popup.run('document.getElementById("check").click()');
    await until(() => popup.run('!document.getElementById("check").disabled'), '重新檢查完成');
  };
  popup.audibleTabs = () => popup.run('chrome.tabs.query({ audible: true }).then(tabs => tabs.length)');
  return popup;
}

before(async () => {
  assert.ok(chromePath, '找不到 Chrome 或 Edge，請設定 CHROME_PATH');
  const wav = toneWav();
  server = createServer((request, response) => {
    if (request.url === '/tone.wav') return response.writeHead(200, { 'Content-Type': 'audio/wav' }).end(wav);
    const page = pages[request.url];
    response.writeHead(page ? 200 : 404, { 'Content-Type': 'text/html; charset=utf-8' }).end(page);
  });
  await new Promise(done => server.listen(0, '127.0.0.1', done));
  site = `http://127.0.0.1:${server.address().port}`;

  chrome = spawn(chromePath, [
    '--headless=new', '--remote-debugging-pipe', '--enable-unsafe-extension-debugging',
    `--user-data-dir=${profile}`, '--no-first-run', '--no-default-browser-check',
    // 不要加 --disable-renderer-backgrounding：使用者的 Chrome 會把背景分頁放慢，測試也要一樣，
    // 不然「電腦忙的時候變很慢」這種問題永遠測不到。
    '--autoplay-policy=no-user-gesture-required', '--disable-features=HardwareMediaKeyHandling', 'about:blank'
  ], { stdio: ['ignore', 'ignore', 'ignore', 'pipe', 'pipe'] });
  chrome.stdio[4].on('data', chunk => {
    buffer += chunk;
    const parts = buffer.split('\0');
    buffer = parts.pop();
    for (const part of parts) {
      const message = JSON.parse(part);
      const request = waiting.get(message.id);
      if (!request) continue;
      waiting.delete(message.id);
      if (message.error) request.fail(new Error(`${request.method}: ${message.error.message}`));
      else request.ok(message.result);
    }
  });

  manager = await open('chrome://extensions/');
  await manager.run('chrome.developerPrivate.updateProfileConfiguration({ inDeveloperMode: true })');
  // 設定檔會重複使用，先移除上次測試留下的擴充功能（只從測試瀏覽器移除，不會動到原始檔）
  await send('Extensions.uninstall', { id: await loadExtension() });
});

after(async () => {
  if (chrome) {
    const closed = new Promise(done => chrome.once('exit', done));
    send('Browser.close').catch(() => {});
    const stuck = setTimeout(() => chrome.kill(), 5000);
    await closed;
    clearTimeout(stuck);
  }
  server?.closeAllConnections();
  server?.close();
});

test('擴充功能裝好之前就開著的分頁，不用重新整理就能連線', async t => {
  const music = await openPlaying('/music');
  const id = await loadExtension();
  const popup = await openPopup(id);
  await until(async () => await popup.audibleTabs() === 1, 'Chrome 認定音樂分頁正在出聲');
  await popup.recheck();
  await popup.screenshot('1-安裝前就開著的分頁');

  await t.test('面板沒有「未連線」警告', async () => {
    assert.doesNotMatch(await popup.status(), /未連線|連不上/);
    assert.notEqual(await popup.badge(), '!');
  });

  let video;
  await t.test('影片開始 → 音樂暫停', async () => {
    video = await openPlaying('/video');
    await until(() => paused(music), '音樂暫停');
  });

  await t.test('重新載入擴充功能 → 兩個舊分頁自動接回來', async () => {
    await reloadExtension(id);
    const reopened = await openPopup(id);
    await until(async () => await reopened.audibleTabs() === 1, '影片分頁仍在出聲');
    await reopened.recheck();
    await reopened.screenshot('2-重新載入後');
    assert.doesNotMatch(await reopened.status(), /未連線|連不上/);
    assert.notEqual(await reopened.badge(), '!');
    await reopened.close();
  });

  await t.test('重新載入前就被暫停的音樂，影片停了一樣會接播', async () => {
    assert.equal(await paused(music), true, '影片還在播，音樂應該保持暫停');
    await video.run('media.pause()');
    await until(() => playing(music), '音樂接播');
  });

  await t.test('接回來之後，暫停與接播照常運作', async () => {
    await video.run('media.play()');
    await until(() => paused(music), '音樂再次暫停');
    await video.run('media.pause()');
    await until(() => playing(music), '音樂再次接播');
  });

  await t.test('反應夠快：影片一播就停、按暫停就接播', async t => {
    await music.run('events.length = 0');
    await video.run('events.length = 0');
    for (let round = 0; round < 5; round++) {
      await video.run('media.play()');
      await sleep(600);
      await video.run('media.pause()');
      await sleep(900);
    }
    const [heard, seen] = await Promise.all([music.run('events'), video.run('events')]);
    const median = (cause, effect) => {
      const waits = seen.filter(event => event.type === cause)
        .map(event => (heard.find(other => other.type === effect && other.at >= event.at)?.at ?? Infinity) - event.at)
        .sort((a, b) => a - b);
      assert.equal(waits.length, 5);
      return waits[2];
    };
    const pause = median('play', 'pause'), resume = median('pause', 'play');
    t.diagnostic(`影片開始 → 音樂暫停 ${pause} 毫秒；影片暫停 → 音樂接播 ${resume} 毫秒（5 次的中位數）`);
    assert.ok(pause < 200, `暫停太慢：${pause} 毫秒`);
    assert.ok(resume < 300, `接播太慢：${resume} 毫秒`);
  });

  await t.test('影片換下一部的短暫空檔，音樂不會冒出來', async () => {
    await video.run('media.play()');
    await until(() => paused(music), '音樂暫停');
    await music.run('events.length = 0');
    await video.run(`{ const next = media.srcObject; media.srcObject = null;
      setTimeout(() => { media.srcObject = next; media.play(); }, 250); }`);
    await sleep(1000);
    assert.deepEqual(await music.run('events.map(event => event.type)'), []);
    await video.run('media.pause()');
    await until(() => playing(music), '音樂接播');
  });

  await t.test('直接關掉影片分頁，音樂也會接播', async () => {
    const other = await openPlaying('/video');
    await until(() => paused(music), '音樂暫停');
    await other.close();
    await until(() => playing(music), '音樂接播', 2000);
  });

  await t.test('有一個分頁卡死，也不會拖慢其他分頁', async t => {
    // 用另一個網址，Chrome 才會把它放在另一個程序，只卡住它自己
    const stuck = await openPlaying('/music', site.replace('127.0.0.1', 'localhost'));
    await video.run('media.play()');
    await until(async () => await paused(music) && await paused(stuck), '兩個音樂分頁都暫停');
    await sleep(600);
    await stuck.run('setTimeout(() => { const end = Date.now() + 5000; while (Date.now() < end); }, 0)');
    await sleep(100);
    await music.run('events.length = 0');

    const wait = async (action, effect) => {
      const at = await video.run(`media.${action}(); Date.now()`);
      return await until(() => music.run(`events.find(event => event.type === '${effect}')?.at`), `音樂 ${effect}`) - at;
    };
    const resume = await wait('pause', 'play');
    const pause = await wait('play', 'pause');
    t.diagnostic(`別的分頁卡死時：接播 ${resume} 毫秒、暫停 ${pause} 毫秒`);
    assert.ok(resume < 800, `接播太慢：${resume} 毫秒`);
    assert.ok(pause < 800, `暫停太慢：${pause} 毫秒`);

    // 卡住的分頁恢復後，要跟上現在的狀態：影片在播，所以它要保持暫停
    await until(() => stuck.run('true'), '卡住的分頁恢復', 10000);
    await sleep(1000);
    assert.equal(await paused(stuck), true);
    await stuck.close();
    await video.run('media.pause()');
    await until(() => playing(music), '音樂接播');
  });

  await t.test('使用者自己暫停的音樂，不會被亂接播', async () => {
    await music.run('media.pause()');
    await video.run('media.play()');
    await sleep(1000);
    await video.run('media.pause()');
    await sleep(1500);
    assert.equal(await paused(music), true);
  });

  await t.test('真的連不上時（網站存取權被關掉）仍會警告，開回來就恢復', async () => {
    await setSiteAccess(id, 'ON_CLICK');
    await reloadExtension(id);
    await video.run('media.play()');
    const blocked = await openPopup(id);
    await until(async () => await blocked.audibleTabs() === 1, '影片分頁正在出聲');
    await blocked.recheck();
    await blocked.screenshot('3-真的連不上');
    assert.match(await blocked.status(), /有 1 個播放聲音的分頁連不上/);
    assert.equal(await blocked.badge(), '!');

    await setSiteAccess(id, 'ON_ALL_SITES');
    await blocked.recheck();
    assert.equal(await blocked.status(), '偵測到 1 個影片分頁');
    assert.equal(await blocked.badge(), '');
  });
});
