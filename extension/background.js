// A video that ended or is being swapped may be followed by the next one, so wait before resuming.
const RESUME_DELAY = 550;
// A video someone paused, or whose tab was closed, is really over. Only absorb event jitter.
const QUICK_RESUME_DELAY = 60;
const PAUSE_CHECK_DELAY = 180;
const CONNECT_TIMEOUT = 1500;
// A tab that is frozen or starved of CPU must not hold up the others.
const ANSWER_LIMIT = 250;
const ALL_SITES = ['http://*/*', 'https://*/*'];
const initialState = Promise.all([
  chrome.storage.local.get({ enabled: true }),
  chrome.storage.session.get({ frames: {}, musicTabs: {}, connectedOpenTabs: false })
]).then(([preferences, session]) => ({ ...preferences, ...session, lastBlocked: 0, failedPauses: new Set(), quickResume: false }));

let queue = Promise.resolve();
let resumeTimer;
let resumeSince = 0;
let badgeTurn = 0;
// Every page sends its state along with each change, so the newest one is known without asking.
const latest = new Map();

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

// Answers and reports travel separately, so an older one can arrive last. Keep the newest.
function remember(documentId, media) {
  const known = latest.get(documentId);
  if (known && known.seq > media.seq) return known;
  latest.set(documentId, media);
  return media;
}

// null: the page is gone or has no media.js. undefined: it is too busy to answer in time, but
// the message still reaches it, in order, once it gets going again.
async function ask(frame, message, limit = ANSWER_LIMIT) {
  const target = frame.documentId ? { documentId: frame.documentId } : { frameId: 0 };
  const answer = (async () => await chrome.tabs.sendMessage(frame.tabId, message, target) ?? null)()
    .catch(() => null);
  let timer;
  const tooSlow = new Promise(resolve => { timer = setTimeout(resolve, limit); });
  const result = await Promise.race([answer, tooSlow]);
  clearTimeout(timer);
  return result && frame.documentId ? remember(frame.documentId, result) : result;
}

// With trust, only pages that never sent their state are asked for it.
async function readFrame(frame, trust) {
  const known = () => latest.get(frame.documentId) ?? frame.media;
  if (trust && known()) return known();
  const answer = await ask(frame, { type: 'readMedia' });
  return answer === undefined ? known() : answer;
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
  return ask({ tabId }, { type: 'readMedia' }, CONNECT_TIMEOUT);
}

async function connectOpenTabs() {
  const tabs = await chrome.tabs.query({ url: ALL_SITES, discarded: false });
  await Promise.all(tabs.filter(tab => !tab.frozen).map(tab => connect(tab.id)));
}

async function checkConnections(live, currentTab) {
  const connected = new Set(live.filter(frame => frame.media !== null).map(frame => frame.tabId));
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
    // A page that is only slow to answer is not disconnected; do not raise a false alarm.
    if (await ask({ tabId }, { type: 'readMedia' }, CONNECT_TIMEOUT) !== null) return;
    const answer = await connect(tabId);
    if (answer) reconnected = true;
    else if (answer === null) missing.add(tabId);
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

// trust: act on the states the pages already sent instead of asking all of them again. On a busy
// computer each question can take seconds. Pages that vanished without a word are caught by the
// other callers, which do ask.
async function reconcile(state, currentTab, { forPopup = false, trust = false } = {}) {
  const live = await Promise.all(Object.values(state.frames).map(async frame => ({
    ...frame,
    musicTab: isMusicTab(state, frame.tabId, frame.origin),
    media: await readFrame(frame, trust)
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
      const answer = await ask(frame, { type: 'readMedia' });
      frame.busy = answer === undefined;
      if (!frame.busy) frame.media = answer;
    }));
  }
  // A busy page has not refused to pause; it reports by itself once it gets the message.
  const stillPlaying = live.filter(frame => needsPause(frame) && !frame.busy);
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
        const answer = await ask(frame, { type: 'resumeMusic' });
        if (answer !== undefined) frame.media = answer;
      }));
      resumeSince = 0;
    } else {
      resumeTimer = setTimeout(() => enqueue(state => reconcile(state, null, { trust: true })), remaining);
    }
  }

  const heldTabs = new Set();
  for (const { documentId, media, tabId } of live) {
    if (media?.held) heldTabs.add(tabId);
    if (media === undefined || media?.held || media?.audio || media?.video) {
      state.frames[documentId].media = media;
      continue;
    }
    delete state.frames[documentId];
    // Keep a newer state that arrived in the meantime; its own turn comes next.
    if (!media || latest.get(documentId) === media) latest.delete(documentId);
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
    ...await reconcile(state, tab, { forPopup: true }),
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
    if (message.state) remember(documentId, message.state);
    enqueue(async state => {
      const media = message.state || state.frames[documentId]?.media;
      state.frames[documentId] = { tabId: tab.id, documentId, origin, media };
      if (message.stopped) state.quickResume = message.stopped === 'paused';
      await reconcile(state, null, { trust: Boolean(message.state) });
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
  for (const { documentId } of removed) {
    delete state.frames[documentId];
    latest.delete(documentId);
  }
  if (removed.length) state.quickResume = true;
  if (state.musicTabs[tabId]) {
    delete state.musicTabs[tabId];
    await chrome.storage.session.set({ musicTabs: state.musicTabs });
  }
  await reconcile(state, null, { trust: true });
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
