# Как быстро удалить совместимость с WendyDrop

Весь код интеграции полностью изолирован и не затрагивает ядро `LuminaControl` и `LuminaMobile`.

Чтобы полностью удалить функцию:
1. Удалите пакет `LuminaMobile/app/src/main/java/com/luminacontrol/mobile/wendydrop/` (и тест `WendyDropProtocolTest.kt`).
2. В `LuminaMobile/app/src/main/java/com/luminacontrol/mobile/MainActivity.kt` уберите строки с пометкой `// WendyDrop bridge`.
3. В `LuminaControl/web/` удалите файлы `wendy-bridge.js`, `wendy-bridge.css`, `wendy-bridge.md`, 3 однострочных тега с пометкой `WendyDrop bridge` в `LuminaControl/web/index.html`, 2 строки `<EmbeddedResource Include="web\wendy-bridge..." />` в `LuminaControl/LuminaControl.csproj` и 2 строки `// WendyDrop bridge` из `StaticAssets` в `LuminaControl/Remote/RemoteServer.cs`.
4. Пересинхронизируйте `web/` в `LuminaMobile/app/src/main/assets/web/`.
