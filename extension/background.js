// A video that ended or is being swapped may be followed by the next one, so wait before resuming.
const RESUME_DELAY = 550;
// A video someone paused, or whose tab was closed, is really over. Only absorb event jitter.
const QUICK_RESUME_DELAY = 60;
const PAUSE_CHECK_DELAY = 180;
const CONNECT_TIMEOUT = 1500;
const ALL_SITES = ['http://*/*', 'https://*/*'];
const initialState = Promise.all([
  chrome.storage.local.get({ enabled: true }),
  chrome.storage.session.get({ frames: {}, musicTabs: {}, connectedOpenTabs: false })
]).then(([preferences, session]) => ({ ...preferences, ...session, lastBlocked: 0, failedPauses: new Set(), quickResume: false }));

let queue = Promise.resolve();
let resumeTimer;
let resumeSince = 0;
let badgeTurn = 0;

function enqueue(task) {
  const result = queue.then(async () => task(await initialState));
  queue = result.catch(error => console.error(error));
  return result;
}

function originOf(url) {
  try {
    const { origin, protocol } = new URL(url);
    return protocol === 'http:' || protocol === 'https:' ? origin : '';
  } catch {
    return '';
  }
}

function isMusicSite(origin) {
  return origin === 'https://music.youtube.com';
}

function isMusicTab(state, tabId, origin) {
  return isMusicSite(origin) || Boolean(origin && state.musicTabs[tabId] === origin);
}

async function ask(frame, message) {
  const target = frame.documentId ? { documentId: frame.documentId } : { frameId: 0 };
  try {
    return await chrome.tabs.sendMessage(frame.tabId, message, target);
  } catch {
    return null;
  }
}

// Chrome only adds media.js while a page loads, so tabs that were already open when the
// extension was installed, reloaded or re-enabled need it added here.
async function connect(tabId) {
  let timer;
  const timeout = new Promise(resolve => { timer = setTimeout(resolve, CONNECT_TIMEOUT); });
  const injected = chrome.scripting.executeScript({
    target: { tabId, allFrames: true }, files: ['media.js'], injectImmediately: true
  }).catch(() => {});
  await Promise.race([injected, timeout]);
  clearTimeout(timer);
  return ask({ tabId }, { type: 'readMedia' });
}

async function connectOpenTabs() {
  const tabs = await chrome.tabs.query({ url: ALL_SITES, discarded: false });
  await Promise.all(tabs.filter(tab => !tab.frozen).map(tab => connect(tab.id)));
}

async function checkConnections(live, currentTab) {
  const connected = new Set(live.filter(frame => frame.media).map(frame => frame.tabId));
  const audible = await chrome.tabs.query({ audible: true, status: 'complete' });
  // With access to every site, a tab whose address is still hidden is a browser or extension
  // page. No extension can control those, and refreshing them would not help.
  const allSites = await chrome.permissions.contains({ origins: ALL_SITES });
  const playingTabs = audible.filter(tab => !tab.frozen && !tab.mutedInfo?.muted &&
    (originOf(tab.url) || !allSites));
  const targets = new Set(playingTabs.map(tab => tab.id));
  if (currentTab?.status === 'complete' && originOf(currentTab.url)) targets.add(currentTab.id);

  const missing = new Set();
  let reconnected = false;
  await Promise.all([...targets].map(async tabId => {
    if (connected.has(tabId)) return;
    if (await ask({ tabId }, { type: 'readMedia' })) return;
    if (await connect(tabId)) reconnected = true;
    else missing.add(tabId);
  }));
  const disconnected = playingTabs.filter(tab => missing.has(tab.id));
  return {
    disconnected: disconnected.length,
    disconnectedTitles: disconnected.map(tab => tab.title).filter(Boolean),
    currentDisconnected: missing.has(currentTab?.id),
    reconnected
  };
}

async function showBadge(state, pauseFailed, held, disconnected) {
  const warning = pauseFailed || disconnected;
  const badge = !state.enabled ? 'OFF' : warning ? '!' : held ? String(held) : '';
  const color = !state.enabled ? '#5b6272' : warning ? '#ab421e' : '#18746d';
  await chrome.action.setBadgeBackgroundColor({ color });
  await chrome.action.setBadgeText({ text: badge });
}

async function reconcile(state, currentTab, forPopup = false) {
  const live = await Promise.all(Object.values(state.frames).map(async frame => ({
    ...frame,
    musicTab: isMusicTab(state, frame.tabId, frame.origin),
    media: await ask(frame, { type: 'readMedia' })
  })));

  const videoTabs = new Set(live.filter(frame => frame.media?.video && !frame.musicTab)
    .map(frame => frame.tabId));
  const shouldPause = frame => state.enabled && videoTabs.size > Number(videoTabs.has(frame.tabId));
  const needsPause = frame => shouldPause(frame) &&
    (frame.media?.audio || (frame.media?.video && frame.musicTab));

  const toPause = live.filter(frame => needsPause(frame) && !state.failedPauses.has(frame.documentId));
  if (toPause.length) {
    await Promise.all(toPause.map(frame => ask(frame, { type: 'pauseMusic', musicTab: frame.musicTab })));
    // Let the site's pause handler run before checking whether playback stayed paused.
    await new Promise(resolve => setTimeout(resolve, PAUSE_CHECK_DELAY));
    await Promise.all(toPause.map(async frame => {
      frame.media = await ask(frame, { type: 'readMedia' });
    }));
  }
  const stillPlaying = live.filter(needsPause);
  state.failedPauses = new Set(stillPlaying.map(frame => frame.documentId));
  const pauseFailed = new Set(stillPlaying.map(frame => frame.tabId)).size;

  const ready = live.filter(frame => frame.media?.held && !shouldPause(frame));
  clearTimeout(resumeTimer);
  if (!ready.length) {
    resumeSince = 0;
  } else {
    resumeSince ||= Date.now();
    const remaining = resumeSince + (state.quickResume ? QUICK_RESUME_DELAY : RESUME_DELAY) - Date.now();
    if (!state.enabled || remaining <= 0) {
      await Promise.all(ready.map(async frame => {
        frame.media = await ask(frame, { type: 'resumeMusic' });
      }));
      resumeSince = 0;
    } else {
      resumeTimer = setTimeout(() => enqueue(reconcile), remaining);
    }
  }

  const heldTabs = new Set();
  for (const { documentId, media, tabId } of live) {
    if (media?.held) heldTabs.add(tabId);
    if (!media?.held && !media?.audio && !media?.video) delete state.frames[documentId];
  }

  await chrome.storage.session.set({ frames: state.frames });
  const turn = ++badgeTurn;
  const checked = (state.enabled ? checkConnections(live, currentTab) : Promise.resolve({})).then(async result => {
    if (turn === badgeTurn) await showBadge(state, pauseFailed, heldTabs.size, result.disconnected);
    return result;
  });
  // Only the popup needs the answer. Anything else waiting here would delay the next pause or resume.
  if (!forPopup) {
    checked.catch(error => console.error(error));
    return;
  }
  const health = await checked;
  return { videos: videoTabs.size, held: heldTabs.size, pauseFailed, ...health };
}

async function popupState(state, message) {
  const tab = await chrome.tabs.get(message.tabId).catch(() => null);
  const origin = originOf(tab?.url);

  if (message.type === 'setEnabled') {
    state.enabled = message.enabled === true;
    await chrome.storage.local.set({ enabled: state.enabled });
  } else if (message.type === 'checkHealth') {
    state.failedPauses.clear();
  } else if (message.type === 'setMusicTab' && origin) {
    if (message.music === true) state.musicTabs[tab.id] = origin;
    else delete state.musicTabs[tab.id];
    await chrome.storage.session.set({ musicTabs: state.musicTabs });
  }

  return {
    ...await reconcile(state, tab, true),
    enabled: state.enabled,
    canMark: Boolean(origin),
    autoMusic: isMusicSite(origin),
    markedMusic: isMusicTab(state, tab?.id, origin),
    resumeBlocked: Date.now() - state.lastBlocked < 60_000
  };
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (message.type === 'mediaChanged' && sender.tab && sender.documentId) {
    if (sender.documentLifecycle && sender.documentLifecycle !== 'active') return;
    const { tab, documentId } = sender;
    const origin = originOf(tab.url) || originOf(sender.url);
    enqueue(async state => {
      state.frames[documentId] = { tabId: tab.id, documentId, origin };
      if (message.stopped) state.quickResume = message.stopped === 'paused';
      await reconcile(state);
    });
  } else if (message.type === 'resumeBlocked' && sender.tab && sender.documentId) {
    enqueue(state => { state.lastBlocked = Date.now(); });
  } else if (sender.url === chrome.runtime.getURL('popup.html') &&
      ['getPopup', 'checkHealth', 'setEnabled', 'setMusicTab'].includes(message.type)) {
    enqueue(state => popupState(state, message))
      // A tab that was just connected reports what it is playing right after; read again so the
      // popup shows that instead of the state from before the connection.
      .then(result => result.reconnected ?
        enqueue(state => popupState(state, { type: 'getPopup', tabId: message.tabId })) : result)
      .then(reply, () => reply(null));
    return true;
  }
});

chrome.tabs.onRemoved.addListener(tabId => enqueue(async state => {
  const removed = Object.values(state.frames).filter(frame => frame.tabId === tabId);
  for (const frame of removed) delete state.frames[frame.documentId];
  if (removed.length) state.quickResume = true;
  if (state.musicTabs[tabId]) {
    delete state.musicTabs[tabId];
    await chrome.storage.session.set({ musicTabs: state.musicTabs });
  }
  await reconcile(state);
}));

chrome.tabs.onUpdated.addListener((tabId, change, tab) => {
  const audioChanged = change.audible !== undefined;
  if (!audioChanged && !change.url && !change.discarded && change.status !== 'complete') return;
  enqueue(async state => {
    if (change.url && state.musicTabs[tabId] && state.musicTabs[tabId] !== originOf(change.url)) {
      delete state.musicTabs[tabId];
      await chrome.storage.session.set({ musicTabs: state.musicTabs });
    }
    if (audioChanged || (change.status === 'complete' && tab.audible) ||
        Object.values(state.frames).some(frame => frame.tabId === tabId)) await reconcile(state);
  });
});

// Session storage is emptied whenever the browser restarts or the extension is reloaded or
// re-enabled, which is exactly when open tabs lose their connection.
enqueue(async state => {
  if (state.connectedOpenTabs) return;
  state.connectedOpenTabs = true;
  await chrome.storage.session.set({ connectedOpenTabs: true });
  // Not awaited: a stuck tab must not hold up the others. Each page reports in by itself.
  connectOpenTabs().catch(error => console.error(error));
});

chrome.runtime.onInstalled.addListener(() => enqueue(reconcile));
chrome.runtime.onStartup.addListener(() => enqueue(reconcile));
