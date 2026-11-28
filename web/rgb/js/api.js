(function (global) {
  "use strict";

  const params = new URLSearchParams(global.location.search);
  const urlToken = params.get("token");
  if (urlToken) {
    try { global.localStorage.setItem("lumina_token", urlToken); } catch {}
  }
  const token = urlToken || (() => {
    try { return global.localStorage.getItem("lumina_token") || ""; } catch { return ""; }
  })();

  async function requestJson(url, options) {
    const headers = { "Content-Type": "application/json" };
    if (token) headers["X-Remote-Token"] = token;

    const resp = await fetch(url, {
      cache: "no-store",
      credentials: "same-origin",
      headers,
      ...options
    });
    if (resp.status === 401) {
      throw new Error("Требуется токен доступа LuminaControl");
    }
    const data = await resp.json();
    if (!resp.ok || data.ok === false) {
      throw new Error(data.error || `Ошибка HTTP ${resp.status}`);
    }
    return data;
  }

  global.LegionApi = {
    getToken: () => token,
    getState: () => requestJson("/api/rgb/state", { method: "GET" }),
    applyState: (payload) => requestJson("/api/rgb/apply", { method: "POST", body: JSON.stringify(payload) }),
    reapply: () => requestJson("/api/rgb/reapply", { method: "POST", body: "{}" }),
    hardwareMode: () => requestJson("/api/rgb/hardware", { method: "POST", body: "{}" }),
    savePreset: (payload) => requestJson("/api/rgb/presets/save", { method: "POST", body: JSON.stringify(payload) }),
    selectPreset: (id) => requestJson("/api/rgb/presets/select", { method: "POST", body: JSON.stringify({ id }) }),
    deletePreset: (id) => requestJson("/api/rgb/presets/delete", { method: "POST", body: JSON.stringify({ id }) }),
    updateSettings: (payload) => requestJson("/api/rgb/settings", { method: "POST", body: JSON.stringify(payload) })
  };
})(window);
