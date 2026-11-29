# Как быстро удалить совместимость с WendyDrop

Весь код интеграции полностью изолирован и не затрагивает ядро `LuminaControl` и `LuminaMobile`.

Чтобы полностью удалить функцию:
1. На Android удалите пакет `LuminaMobile/app/src/main/java/com/luminacontrol/mobile/wendydrop/` (и тест `WendyDropProtocolTest.kt`), а в `MainActivity.kt` уберите строки с пометкой `// WendyDrop bridge`.
2. На ПК удалите `LuminaControl/Remote/WendyPcBridge.cs` и `LuminaControl/Remote/RemoteServer.Wendy.cs`, а в `Remote/RemoteServer.cs` и `Remote/DropWindow.cs` уберите строки с пометкой `// WendyDrop bridge`.
3. В `LuminaControl/web/` удалите файлы `wendy-bridge.js`, `wendy-actions.js`, `wendy-bridge.css`, `wendy-bridge.md`, 3 тега `<!-- WendyDrop bridge -->` в `LuminaControl/web/index.html` и 3 строки `<EmbeddedResource Include="web\wendy-..." />` в `LuminaControl/LuminaControl.csproj`.
4. Пересинхронизируйте `web/` в `LuminaMobile/app/src/main/assets/web/`.
