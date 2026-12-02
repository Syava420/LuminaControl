/*
 * Bridge adapter separating WendyNative (Android) vs /api/wendy/* (PC HTTP) calls and clipboard helper.
 */
export function makeAuthQuery(urlToken) {
  return (extra = '') => {
    const t = urlToken ? `token=${encodeURIComponent(urlToken)}` : '';
    if (t && extra) return `?${t}&${extra}`;
    if (t) return `?${t}`;
    return extra ? `?${extra}` : '';
  };
}

export function createWendyAdapter({ native, urlToken, pcFileInput, onStateChange }) {
  const authQuery = makeAuthQuery(urlToken);
  let cachedPcState = null;

  async function apiJson(path, body) {
    const opts = body !== undefined
      ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
      : { method: 'GET' };
    const r = await fetch(`${path}${authQuery()}`, opts);
    if (!r.ok) return null;
    return r.json();
  }

  return {
    authQuery,
    apiJson,
    async initPcState() {
      if (native) return null;
      cachedPcState = await apiJson('/api/wendy/state').catch(() => null);
      return cachedPcState;
    },
    getState() {
      if (native) {
        try { return JSON.parse(native.getStateJson()); } catch { return null; }
      }
      return cachedPcState;
    },
    async refreshState() {
      if (native) { onStateChange(); return; }
      const next = await apiJson('/api/wendy/state').catch(() => null);
      if (next) {
        cachedPcState = next;
        onStateChange();
      }
    },
    setNick(val) {
      if (native) return native.setNickname?.(val);
      return apiJson('/api/wendy/nick', { nick: val }).then(() => this.refreshState());
    },
    setSound(enabled) {
      if (native) return native.setNotificationSound?.(Boolean(enabled));
      return apiJson('/api/wendy/sound', { enabled: Boolean(enabled) }).then(() => this.refreshState());
    },
    startDiscovery() {
      if (native) native.startDiscovery?.();
      else apiJson('/api/wendy/discover', {}).then(() => this.refreshState());
    },
    stopDiscovery() {
      native?.stopDiscovery?.();
    },
    connectPeer(p) {
      if (native) native.connectPeer?.(p.ip, Number(p.port || 8080), p.pin || '', p.name || '');
      else apiJson('/api/wendy/connect', { ip: p.ip, port: Number(p.port || 8080), pin: p.pin || '', name: p.name || '' }).then(() => this.refreshState());
    },
    connectByPin(pin) {
      if (native) native.connectByPin?.(pin);
      else apiJson('/api/wendy/connect', { pin }).then(() => this.refreshState());
    },
    disconnect() {
      if (native) native.disconnect?.();
      else apiJson('/api/wendy/disconnect', {}).then(() => this.refreshState());
    },
    clearHistory() {
      if (native) native.clearHistory?.();
      else apiJson('/api/wendy/clear', {}).then(() => this.refreshState());
    },
    deleteMessage(id) {
      if (native) native.deleteMessage?.(id);
      else apiJson('/api/wendy/delete', { id }).then(() => this.refreshState());
    },
    cancelTransfer(id) {
      if (!native) apiJson('/api/wendy/cancel', { id }).then(() => this.refreshState());
      else this.deleteMessage(id);
    },
    async sendText(text) {
      if (native) return Boolean(native.sendText?.(text));
      const res = await apiJson('/api/wendy/text', { text });
      await this.refreshState();
      return Boolean(res?.ok);
    },
    pickAndSendFiles() {
      if (native) { native.pickAndSendFiles?.(); return; }
      pcFileInput?.click();
    },
    downloadFile(id, url, filename, force = false) {
      if (native) native.downloadFile?.(id || '', url || '', filename || '', Boolean(force));
      else apiJson('/api/wendy/download', { id: id || '', url: url || '', filename: filename || '', force: Boolean(force) }).then(() => this.refreshState());
    },
    shareFile(id, url, filename) {
      if (native && typeof native.shareFile === 'function') {
        native.shareFile(id || '', url || '', filename || '');
      } else {
        this.downloadFile(id, url, filename, false);
      }
    },
    resolveImgUrl(rawUrl) {
      if (native || !rawUrl) return rawUrl;
      if (rawUrl.startsWith('/') && !rawUrl.startsWith('/files/')) return rawUrl;
      return `/api/wendy/proxy-file${authQuery(`url=${encodeURIComponent(rawUrl)}`)}`;
    }
  };
}

export function copyWendyText(text, native) {
  const val = String(text || '');
  if (!val) return;
  try {
    if (native?.copyText?.(val) || window.LuminaNative?.copyText?.(val)) return;
  } catch {}
  try {
    if (navigator.clipboard?.writeText) {
      navigator.clipboard.writeText(val).catch(() => {});
      return;
    }
  } catch {}
  try {
    const ta = document.createElement('textarea');
    ta.value = val;
    ta.setAttribute('readonly', '');
    ta.style.cssText = 'position:fixed;left:-9999px;top:-9999px;opacity:0;';
    document.body.appendChild(ta);
    ta.select();
    document.execCommand('copy');
    ta.remove();
  } catch {}
}
