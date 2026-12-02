/**
 * Reliable clipboard copy (Native -> Clipboard API -> hidden textarea fallback)
 * and file/screenshot extraction from Paste events.
 */
export async function copyTextReliable(text, nativeBridge = null) {
  const val = String(text ?? '');
  if (!val) return false;

  try {
    if (nativeBridge?.copyText?.(val) || window.LuminaNative?.copyText?.(val)) {
      return true;
    }
  } catch {}

  if (navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(val);
      return true;
    } catch {}
  }

  try {
    const ta = document.createElement('textarea');
    ta.value = val;
    ta.setAttribute('readonly', '');
    ta.style.cssText = 'position:fixed;left:-9999px;top:-9999px;opacity:0;pointer-events:none;';
    document.body.appendChild(ta);
    ta.focus({ preventScroll: true });
    ta.select();
    ta.setSelectionRange(0, val.length);
    const ok = document.execCommand('copy');
    ta.remove();
    if (ok) return true;
  } catch {}

  try {
    if (window.LuminaNative?.setClipboardText) {
      window.LuminaNative.setClipboardText(val);
      return true;
    }
  } catch {}

  return false;
}

function makeScreenshotFilename(mimeType, index) {
  const now = new Date();
  const pad = (n) => String(n).padStart(2, '0');
  const stamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}_${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
  const ext = String(mimeType || '').includes('jpeg') ? 'jpg'
    : (String(mimeType || '').includes('webp') ? 'webp' : 'png');
  return index > 0 ? `screenshot_${stamp}_${index + 1}.${ext}` : `screenshot_${stamp}.${ext}`;
}

export function extractClipboardFiles(clipboardData) {
  if (!clipboardData) return [];
  const collected = [];
  const seenKeys = new Set();

  const pushFile = (file) => {
    if (!file || file.size < 0) return;
    let normalized = file;
    const rawName = (file.name || '').trim();
    if ((!rawName || /^image\.(png|jpe?g|webp)$/i.test(rawName)) && (file.type || '').startsWith('image/')) {
      const renamed = makeScreenshotFilename(file.type, collected.length);
      try {
        normalized = new File([file], renamed, { type: file.type, lastModified: file.lastModified || Date.now() });
      } catch {
        normalized = file;
      }
    }
    const key = `${normalized.name}:${normalized.size}:${normalized.type}`;
    if (!seenKeys.has(key)) {
      seenKeys.add(key);
      collected.push(normalized);
    }
  };

  if (clipboardData.items?.length) {
    for (const item of Array.from(clipboardData.items)) {
      if (item.kind === 'file') {
        const f = item.getAsFile?.();
        if (f) pushFile(f);
      }
    }
  }

  if (clipboardData.files?.length) {
    for (const f of Array.from(clipboardData.files)) {
      pushFile(f);
    }
  }

  return collected;
}
