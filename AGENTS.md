# AGENTS.md

Краткая техническая справка по билду Monolith-DS для Codex.

## Что это

Русскоязычный форк Space Station 14 на базе Monolith (линия Frontier / New Frontiers). Движок — сабмодуль `RobustToolbox`, наш форк от тега space-wizards v291.0.4. Основная ветка — `master`.

## Сборка и запуск

```bash
python RUN_THIS.py                      # один раз после клонирования (сабмодули)
dotnet build --configuration DebugOpt   # .NET SDK 10 (global.json)
./runserver.bat
./runclient.bat
```

Dev-сборка стартует с пресетом Greenshift и выключенным worldgen: POI, астероиды и туманности не создаются. Чтобы проверить сектор, запускайте сервер с `--cvar worldgen.enabled=true --cvar game.defaultpreset=MonoStandard`.

Собранное лежит в `bin/`. `bin/Content.Server/server_config.toml` перезаписывается копией из `RobustToolbox/Robust.Server/server_config.toml` при её изменении, поэтому свои cvars после обновления движка нужно вернуть.

## Тесты

```bash
dotnet test Content.Tests/Content.Tests.csproj -- NUnit.ConsoleOut=0
dotnet test Content.IntegrationTests/Content.IntegrationTests.csproj --filter "FullyQualifiedName!~ShipyardTest"
dotnet test Content.IntegrationTests/Content.IntegrationTests.csproj --filter "FullyQualifiedName~ShipyardTest"
runTestsYAML.bat                        # YAML-линтер, лог в Scripts/logs
```

- Связанные правки по возможности вносите одним пакетом и проверяйте одним целевым прогоном. При сбоях, сомнениях в результате или необходимости отдельно воспроизвести баг запускайте дополнительные точечные проверки.
- CI собирает с `/p:WarningsAsErrors=nullable`.
- `stackalloc` в клиентском коде валит `SandboxTest` (ILVerify) — используйте массив.
- Тесты, которые запускают полный раунд, могут падать из-за случайно загруженной POI-карты: ошибки ищите в StdOut trx-лога (`--logger trx`).
- `NoShipyardShipArbitrage` чувствителен к случайным спавнерам: цену шаттла ставить с запасом над максимальной оценкой.
- Тесты, упавшие по таймауту, при запущенном рядом своём сервере или клиенте — перезапустите на свободной машине.
- В `PoolManager.Cvars.cs` перечислены cvars для тестового пула; новый cvar, который перезапускает или выключает сервер в конце раунда, нужно выключить там же.

## Структура

- `Content.Shared` / `Content.Server` / `Content.Client` — основной код; плюс проекты `Content.Goobstation.*`.
- Код других форков лежит в папках с префиксом: `_Mono`, `_NF`, `_Goobstation`, `_DeadSpace` и т.д.
- Собственный код Monolith-DS — папки `_Lua` и `_LuaM`; **новое добавляется в `_LuaM`** (`Content.*/_LuaM`, `Resources/Prototypes/_LuaM`, `Resources/Audio/_LuaM` …).
- Локализация: основная `Resources/Locale/ru-RU` (автопереводы прототипов — `ru-RU/ss14-ru/prototypes/...`), запасная `en-US`.

## Правила

- **`RobustToolbox/` — наш форк v291.0.4, его можно и нужно править**, когда баг или ограничение сидит в движке: чинить в движке вместо костылей в контенте. Правки делать крайне осторожно и только когда уверены, что ошибка не положит весь билд: минимальный дифф, тест в тестах движка, полная сборка и тесты контента до того, как правка уйдёт дальше. Лаунчер берёт клиентский движок только с CDN space-wizards по строке версии и проверяет подпись, поэтому изменения клиентского движка игрокам штатно не доставить (хаб их не запрещает, но доставки нет). Отсюда: `Robust.Client` не меняем; `Robust.Server` правим свободно; `Robust.Shared` — только без изменения сетевого формата и клиентского предсказания; `MSBuild/Robust.Engine.Version.props` не трогаем; `Content.Client`/`Content.Shared` не ссылаются на члены, которых нет в стоковом движке. Всё, что должно работать у игроков, делается в `Content.Client` или уходит PR в space-wizards. Изменения движка помечайте `// LuaM` и покрывайте тестом в тестах движка. После смены коммита сабмодуля — `git submodule sync --recursive` и `git submodule update --init --recursive` внутри него.
- Маркировка изменений — по [MARKERS.md](MARKERS.md). Мелкие правки в чужих файлах помечаются `// LuaM` или блоком `// LuaM-start` … `// LuaM-end` (в YAML — `# LuaM`).
- Правило «новое — в `_LuaM`» относится к новым системам и фичам. Доработку существующего файла делайте прямо в нём, блоками `// LuaM-start` … `// LuaM-end`, даже если она большая: логику одного класса не разносят по `partial`-файлам в `_LuaM` ради правила. Это заодно относится к файлам из `_NF`, `_Mono` и т.д., которые фактически стали нашими и сверху не обновляются (например, `_NF/StationEvents/Events/BluespaceErrorRule.cs`). Вынос в отдельный файл — только по прямой просьбе.
- Служебные карты (например, карта настольных игр) нужно защищать от очистки `_Mono/Cleanup`: `EnsureComp<CleanupImmuneComponent>(mapUid)`, иначе сущности на карте удаляются.

## Ловушки движка (RT 291)

- На клиенте `SetWorldPosition` / `SetLocalPosition` / `SetLocalRotation` запускают интерполяцию и оставляют устаревшую цель `NextPosition`/`NextRotation`. При ручном перемещении каждый кадр (перетаскивание, клиентские призраки) используйте `SetLocalPositionNoLerp`, иначе объект дёргается и потом уезжает к старой цели.
- Свет с тенями, центр которого попал внутрь окклюдера (`IsLightEmbeddedInOccluder`), не рисуется — не ставьте `offset` ровно на край тайла.
- `OccluderComponent` принимает `polygon`; у диагональных стен он обязателен.
- Незаякоренная сущность, лежащая прямо на карте, перепривязывается к гриду, который пролетел над её точкой (grid traversal срабатывает и от движения грида, даже если у сущности нет физики), и дальше едет вместе с ним. Фоновым и служебным сущностям в космосе ставьте `gridTraversal: false` в `Transform`.

## Windows

- Рабочая копия в CRLF (`core.autocrlf=true`). `sed -i` в Git Bash переписывает файл в LF — правьте через Edit или Python с `newline=''`.
- `.ftl` хранятся в CRLF с BOM.
- `.github/mapchecker/mapchecker.py` на Windows запускать с `PYTHONUTF8=1`.
- В ru-RU сообщение может ссылаться (`{ ent-X.desc }`) только на ru-ключи: en-US — отдельный бандл.
