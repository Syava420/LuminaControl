const DB_NAME = 'lumina_finder_evidence_v1';
const DB_VERSION = 1;
const STORE_NAME = 'media';

let dbPromise = null;

function openDb() {
  if (dbPromise) return dbPromise;
  dbPromise = new Promise((resolve, reject) => {
    const req = indexedDB.open(DB_NAME, DB_VERSION);
    req.onupgradeneeded = () => {
      const db = req.result;
      if (!db.objectStoreNames.contains(STORE_NAME)) {
        const store = db.createObjectStore(STORE_NAME, { keyPath: 'uid' });
        store.createIndex('byRoom', 'roomKey', { unique: false });
      }
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error);
  });
  return dbPromise;
}

export function buildEvidenceUid(roomKey, item) {
  const key = item.id || `${item.kind}_${item.timestampMs || 0}_${item.facing || ''}`;
  return `${roomKey}:${key}`;
}

export async function saveMediaItems(roomKey, items) {
  if (!roomKey || !Array.isArray(items) || !items.length) return [];
  const db = await openDb();
  return new Promise((resolve, reject) => {
    const tx = db.transaction(STORE_NAME, 'readwrite');
    const store = tx.objectStore(STORE_NAME);
    const savedKeys = [];
    for (const raw of items) {
      if (!raw || !raw.dataUrl) continue;
      const uid = buildEvidenceUid(roomKey, raw);
      store.put({
        uid,
        roomKey,
        id: raw.id || uid,
        kind: raw.kind || 'photo',
        facing: raw.facing || '',
        reason: raw.reason || 'manual',
        durationSec: Number(raw.durationSec) || 0,
        dataUrl: raw.dataUrl,
        timestampMs: Number(raw.timestampMs) || Date.now()
      });
      if (raw.firebaseKey) savedKeys.push(raw.firebaseKey);
    }
    tx.oncomplete = () => resolve(savedKeys);
    tx.onerror = () => reject(tx.error);
  });
}

export async function listMediaItems(roomKey) {
  if (!roomKey) return [];
  const db = await openDb();
  return new Promise((resolve, reject) => {
    const tx = db.transaction(STORE_NAME, 'readonly');
    const idx = tx.objectStore(STORE_NAME).index('byRoom');
    const req = idx.getAll(roomKey);
    req.onsuccess = () => {
      const list = Array.isArray(req.result) ? req.result : [];
      list.sort((a, b) => (b.timestampMs || 0) - (a.timestampMs || 0));
      resolve(list);
    };
    req.onerror = () => reject(req.error);
  });
}

export async function deleteMediaItem(uid) {
  if (!uid) return;
  const db = await openDb();
  return new Promise((resolve, reject) => {
    const tx = db.transaction(STORE_NAME, 'readwrite');
    tx.objectStore(STORE_NAME).delete(uid);
    tx.oncomplete = () => resolve();
    tx.onerror = () => reject(tx.error);
  });
}

export async function clearRoomMedia(roomKey) {
  if (!roomKey) return;
  const db = await openDb();
  return new Promise((resolve, reject) => {
    const tx = db.transaction(STORE_NAME, 'readwrite');
    const store = tx.objectStore(STORE_NAME);
    const idx = store.index('byRoom');
    const req = idx.getAllKeys(roomKey);
    req.onsuccess = () => {
      for (const key of req.result || []) {
        store.delete(key);
      }
    };
    tx.oncomplete = () => resolve();
    tx.onerror = () => reject(tx.error);
  });
}
