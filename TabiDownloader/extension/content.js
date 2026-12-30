// Shows a floating button while the page has a visible video.
(() => {
  const button = document.createElement('button');
  button.textContent = '⬇ Download with Tabi';
  button.style.cssText = 'position:fixed;z-index:2147483647;display:none;background:#E53935;color:#fff;' +
    'border:0;border-radius:14px;padding:9px 16px;font:600 13px Segoe UI,sans-serif;cursor:pointer;' +
    'box-shadow:0 4px 14px rgba(0,0,0,.4)';
  button.addEventListener('click', async () => {
    const taken = await chrome.runtime.sendMessage({ url: location.href }).catch(() => false);
    if (!taken) alert('Could not reach Tabi Downloader. Open the app once, then refresh this page.');
  });
  document.documentElement.appendChild(button);

  setInterval(() => {
    const video = [...document.querySelectorAll('video')]
      .map(v => v.getBoundingClientRect())
      .find(r => r.width > 250 && r.height > 140 && r.bottom > 60 && r.top < innerHeight);
    const youtubeHome = location.hostname.endsWith('youtube.com') &&
      !/^\/(watch|shorts|live)/.test(location.pathname);
    if (!video || youtubeHome || document.fullscreenElement) {
      button.style.display = 'none';
      return;
    }
    button.style.display = 'block';
    button.style.top = Math.max(8, video.top + 8) + 'px';
    button.style.left = Math.max(8, video.right - button.offsetWidth - 8) + 'px';
  }, 700);
})();
