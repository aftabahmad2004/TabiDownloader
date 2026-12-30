const HOST = 'com.tabi.downloader';

async function catching() {
  return (await chrome.storage.local.get({ catching: true })).catching;
}

/** Sends a link to the app. Resolves to true only if the app took it. */
async function send(message) {
  try {
    const reply = await chrome.runtime.sendNativeMessage(HOST, { userAgent: navigator.userAgent, ...message });
    return reply?.ok === true;
  } catch {
    return false; // app not installed or not yet opened once
  }
}

// Browser downloads: pause, offer to Tabi, and give back to the browser if Tabi cannot take it.
chrome.downloads.onCreated.addListener(async item => {
  const url = item.finalUrl || item.url;
  if (item.state !== 'in_progress' || item.incognito || !/^https?:/.test(url) || !(await catching())) return;
  if (item.totalBytes > 0 && item.totalBytes < 1024 * 1024) return; // small files stay in the browser
  try { await chrome.downloads.pause(item.id); } catch { return; }
  const fileName = (item.filename || '').split(/[\\/]/).pop() || null;
  if (await send({ url, fileName, referrer: item.referrer || null, capture: true })) {
    await chrome.downloads.cancel(item.id);
    await chrome.downloads.erase({ id: item.id });
  } else {
    await chrome.downloads.resume(item.id);
  }
});

async function sendPage(url) {
  return send({ url });
}

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  sendPage(message.url).then(respond);
  return true; // the reply comes later
});

// Toolbar icon switches catching on and off.
function badge(on) {
  chrome.action.setBadgeText({ text: on ? '' : 'off' });
  chrome.action.setTitle({ title: on ? 'Tabi: catching downloads (click to turn off)' : 'Tabi: off (click to turn on)' });
}
chrome.action.onClicked.addListener(async () => {
  const on = !(await catching());
  await chrome.storage.local.set({ catching: on });
  badge(on);
});
catching().then(badge);

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.create({ id: 'tabi', title: 'Download with Tabi', contexts: ['link', 'video', 'audio', 'page'] });
});

chrome.contextMenus.onClicked.addListener(info => {
  const media = info.srcUrl && info.srcUrl.startsWith('http') ? info.srcUrl : null;
  sendPage(info.linkUrl || media || info.pageUrl);
});
