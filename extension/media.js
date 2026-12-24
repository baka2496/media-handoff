(() => {
  // The page load and background.js can both add this file; run it once per page.
  if (globalThis.mediaHandoffConnected) return;
  globalThis.mediaHandoffConnected = true;

  const TAKEOVER = 'media-handoff-takeover';
  const HELD = 'media-handoff-held';
  const lifetime = new AbortController();
  const { signal } = lifetime;
  const selector = 'audio, video';
  const mediaElements = new Set();
  const held = new Map();
  let available = true;
  let lastReport = '';
  let stopped = 'ended';
  let heartbeat;
  let pending = false;
  let sequence = 0;

  function kind(media) {
    if (!media.isConnected || media.paused || media.ended || media.error ||
        media.muted || media.volume === 0 || media.readyState < HTMLMediaElement.HAVE_METADATA) {
      return null;
    }
    return media instanceof HTMLVideoElement && media.videoWidth > 0 ? 'video' : 'audio';
  }

  function currentHold(media, saved) {
    return media.isConnected && media.paused && !media.ended && !media.error &&
      media.currentSrc === saved.source && media.srcObject === saved.stream &&
      location.href === saved.page;
  }

  function snapshot() {
    if (!available) return null;

    for (const [media, saved] of held) {
      if (!currentHold(media, saved)) held.delete(media);
    }
    const state = { audio: false, video: false, held: held.size > 0 };
    for (const media of mediaElements) {
      const type = kind(media);
      if (type) state[type] = true;
    }
    return state;
  }

  // Lets the receiver tell which of two states is the newer one.
  function numbered(state) {
    return state && { ...state, seq: ++sequence };
  }

  function send(type, details) {
    try {
      chrome.runtime.sendMessage({ type, ...details }).catch(() => {});
    } catch {
      // The extension can be reloaded while this page is still open.
    }
  }

  function hold(media) {
    held.set(media, { source: media.currentSrc, stream: media.srcObject, page: location.href });
  }

  function report() {
    const state = snapshot() || { audio: false, video: false, held: false };
    const active = state.audio || state.video || state.held;
    const next = active ? JSON.stringify(state) : lastReport && stopped;
    if (next !== lastReport) {
      lastReport = next;
      send('mediaChanged', { state: numbered(state), ...(active ? {} : { stopped }) });
    }
    if (state.held && heartbeat === undefined) {
      // Without a state, every page is asked again: an embedded player can disappear without a
      // final media event.
      heartbeat = setInterval(() => send('mediaChanged'), 2500);
    } else if (!state.held && heartbeat !== undefined) {
      clearInterval(heartbeat);
      heartbeat = undefined;
    }
  }

  function scheduleReport() {
    if (pending) return;
    pending = true;
    queueMicrotask(() => {
      pending = false;
      report();
    });
  }

  function discover(node) {
    if (!(node instanceof Element)) return;
    if (node instanceof HTMLMediaElement) mediaElements.add(node);
    for (const media of node.querySelectorAll(selector)) mediaElements.add(media);
  }

  const events = ['play', 'playing', 'pause', 'ended', 'error', 'emptied',
    'loadedmetadata', 'resize', 'volumechange'];
  for (const name of events) {
    document.addEventListener(name, event => {
      const media = event.target;
      if (!(media instanceof HTMLMediaElement)) return;
      mediaElements.add(media);
      if (name === 'emptied' || name === 'ended' || name === 'error') held.delete(media);
      // "paused": someone stopped or muted it on purpose. "ended": it ran out or is being replaced.
      if (name === 'pause' || name === 'volumechange') stopped = media.ended || media.seeking ? 'ended' : 'paused';
      else if (name === 'emptied' || name === 'ended' || name === 'error') stopped = 'ended';
      scheduleReport();
    }, { capture: true, signal });
  }

  const observer = new MutationObserver(changes => {
    const previous = mediaElements.size;
    for (const change of changes) {
      for (const node of change.addedNodes) discover(node);
    }
    let removed = false;
    for (const media of mediaElements) {
      if (media.isConnected) continue;
      mediaElements.delete(media);
      held.delete(media);
      stopped = 'ended';
      removed = true;
    }
    if (removed || previous !== mediaElements.size) scheduleReport();
  });
  observer.observe(document, { childList: true, subtree: true });

  addEventListener('pagehide', () => {
    available = false;
    stopped = 'ended';
    held.clear();
    report();
  }, { signal });
  addEventListener('pageshow', () => {
    available = true;
    report();
  }, { signal });

  chrome.runtime.onMessage.addListener((message, sender, reply) => {
    if (sender.id !== chrome.runtime.id || !available) return;

    if (message.type === 'pauseMusic') {
      for (const media of mediaElements) {
        const type = kind(media);
        if (!type || (type === 'video' && !message.musicTab)) continue;
        media.pause();
        if (media.paused) hold(media);
      }
    } else if (message.type === 'resumeMusic') {
      for (const [media, saved] of held) {
        if (currentHold(media, saved)) {
          media.play().catch(error => {
            if (error.name === 'NotAllowedError') send('resumeBlocked');
          });
        }
      }
      held.clear();
    } else if (message.type !== 'readMedia') {
      return;
    }

    reply(numbered(snapshot()));
    scheduleReport();
  });

  // After the extension reloads, the copy it left in this page can no longer reach it. The new
  // copy announces itself; the old one hands over the music it paused, then shuts down.
  document.addEventListener(TAKEOVER, () => {
    if (chrome.runtime?.id) return;
    snapshot();
    for (const media of held.keys()) media.dispatchEvent(new Event(HELD));
    held.clear();
    clearInterval(heartbeat);
    observer.disconnect();
    lifetime.abort();
  }, { signal });

  discover(document.documentElement);
  const receive = event => {
    if (mediaElements.has(event.target) && event.target.paused) hold(event.target);
  };
  document.addEventListener(HELD, receive, true);
  document.dispatchEvent(new Event(TAKEOVER));
  document.removeEventListener(HELD, receive, true);
  report();
})();
