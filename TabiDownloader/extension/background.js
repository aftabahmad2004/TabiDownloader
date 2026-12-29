chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.create({ id: 'tabi', title: 'Download with Tabi', contexts: ['link', 'video', 'audio', 'page'] });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  const media = info.srcUrl && info.srcUrl.startsWith('http') ? info.srcUrl : null;
  const url = info.linkUrl || media || info.pageUrl;
  chrome.tabs.update(tab.id, { url: 'tabi://add?url=' + encodeURIComponent(url) });
});
