export function initAdbControl({ apiPost, showToast, haptic, onStateChange }) {
  const adbStatusBtn = document.getElementById('adbStatusBtn');
  const adbStatusLabel = document.getElementById('adbStatusLabel');

  let currentState = {
    available: true,
    connected: false,
    scanning: false,
    deviceEndpoint: '',
    targetIp: '192.168.0.101',
    statusText: 'Не подключено',
    lastMessage: ''
  };
  let connecting = false;
  let capturingShot = false;

  function render(adb) {
    if (!adb) return;
    currentState = { ...currentState, ...adb };

    const isScanning = Boolean(currentState.scanning);
    const isConnected = Boolean(currentState.connected);
    const isAvailable = currentState.available !== false;

    if (adbStatusBtn) {
      adbStatusBtn.dataset.state = isScanning
        ? 'connecting'
        : (isConnected ? 'connected' : 'disconnected');
      adbStatusBtn.setAttribute('aria-busy', String(isScanning));

      let labelText = 'ADB';
      let ariaText = 'ADB по Wi‑Fi: не подключено, нажать для подключения';
      if (isScanning) {
        labelText = 'ADB…';
        ariaText = 'ADB по Wi‑Fi: поиск порта и подключение';
      } else if (isConnected) {
        labelText = 'ADB';
        ariaText = `ADB по Wi‑Fi: подключено (${currentState.deviceEndpoint}), нажать для проверки`;
      } else if (!isAvailable) {
        labelText = 'ADB ✕';
        ariaText = 'ADB по Wi‑Fi: adb.exe не найден на ПК';
      }

      if (adbStatusLabel) adbStatusLabel.textContent = labelText;
      adbStatusBtn.setAttribute('aria-label', ariaText);
    }

    onStateChange?.(currentState);
  }

  async function connect() {
    if (connecting || currentState.scanning) {
      showToast?.('Идёт поиск порта ADB...');
      return;
    }

    connecting = true;
    render({ ...currentState, scanning: true, statusText: 'Поиск порта...' });

    try {
      const res = await apiPost('/api/adb/connect', {});
      if (res?.state) {
        render(res.state);
        if (res.state.lastMessage) {
          showToast?.(res.state.lastMessage);
        } else {
          showToast?.(res.ok ? 'ADB подключён' : 'Телефон не найден по Wi‑Fi ADB');
        }
      } else {
        showToast?.('Не удалось проверить ADB');
      }
    } catch {
      render({ ...currentState, scanning: false });
      showToast?.('Ошибка связи при подключении ADB');
    } finally {
      connecting = false;
    }
  }

  async function captureScreenshot() {
    if (capturingShot) {
      showToast?.('Снимаем скриншот...');
      return;
    }

    capturingShot = true;
    showToast?.('Снимаем экран телефона...');
    try {
      const res = await apiPost('/api/adb/screenshot', {});
      showToast?.(res?.message || (res?.ok ? 'Скриншот скопирован в буфер ПК' : 'Не удалось снять скриншот'));
    } catch {
      showToast?.('Ошибка связи при снятии скриншота');
    } finally {
      capturingShot = false;
    }
  }

  adbStatusBtn?.addEventListener('click', () => {
    haptic?.();
    connect();
  });

  render(currentState);

  return {
    render,
    connect,
    captureScreenshot,
    getState: () => currentState
  };
}
