# Запуск и проверки

Для серверной разработки см. [организацию C#-кода, тестов и саморевью](backend-style.md).

Команды выполняются из корня репозитория, если не указан другой каталог.

## Локальный запуск через Docker

Скопируйте `.env.example` в `.env` и запустите Docker с Linux-контейнерами. В PowerShell файл можно скопировать командой `Copy-Item .env.example .env`. В Linux — `cp .env.example .env`.

```sh
docker compose up --build -d
docker compose ps -a
```

Откройте [MusX в браузере](http://localhost:8080). По умолчанию запрос к [проверке API через веб-клиент](http://localhost:8080/api/health) возвращает `{"status":"ok"}`. API напрямую доступен на порту 8081, PostgreSQL — на 5432. Изменить порты можно в `.env`. Для проверки с iPhone в одной сети откройте адрес компьютера с портом веб-клиента.

Сервис `worker` запускается после миграций. В [руководстве по распознаванию](recording-operations.md) описаны режимы, доступ администратора, контроль качества и остановка автоматики. Для проверки реального декодирования без площадок выполните `python backend/tools/worker_smoke.py`. Для тестов .NET с аудио задайте пути к FFmpeg и fpcalc в `MUSX_PILOT_FFMPEG` и `MUSX_PILOT_FPCALC`.

Сервис `migrate` завершает работу после применения миграций. Его вывод доступен через `docker compose logs migrate`. Команда `docker compose down` останавливает окружение с сохранением тома базы. Для ранее созданной базы оставьте прежние имя Compose-проекта, пользователя, пароль и имя БД, чтобы подключить тот же том.

## Яндекс Музыка

Для личного тестового стенда установите `MUSX_YANDEX_ENABLED=true` в `.env` и выполните `docker compose up --build -d`. При запуске API без контейнера используйте `YandexMusic__Enabled=true`. Войдите в MusX, затем подключите Яндекс Музыку через профиль. Если API перезапустился, подключитесь заново. [Проверка двух площадок, подписки и трея](yandex-music.md).

## Письма для смены пароля

При локальном запуске через Compose письма остаются в [Mailpit](http://localhost:8025). Порт веб-интерфейса задаёт `MAILPIT_PORT`. По умолчанию ссылка откроет клиент на `http://localhost:${WEB_PORT}/`. Для теста на другом устройстве используйте доступный ему HTTPS-адрес в `MUSX_WEB_URL`. Веб-интерфейс Mailpit привязан к loopback, поскольку в письмах есть действующие ссылки.

Для развёртывания с одним `compose.yaml` задайте `MUSX_WEB_URL` с адресом веб-клиента, `SMTP_HOST`, `SMTP_PORT` (обычно 587), `SMTP_FROM` и при необходимости пару `SMTP_USERNAME`, `SMTP_PASSWORD`. Для внешнего реле нужен STARTTLS. Если `SMTP_HOST` пуст, API продолжает работать и возвращает 503 при запросе письма. Параметры приложения без Docker перечислены в [PasswordResetSettings](../backend/src/Musx.Infrastructure/Mail/PasswordResetSettings.cs), секция `PasswordReset`.

## Разработка без пересборки контейнеров

**Сервер.** Требуется .NET SDK 10. Для YouTube вне Docker установите Node.js 24 и `yt-dlp` с [компонентами для JavaScript](https://github.com/yt-dlp/yt-dlp/wiki/EJS), например `python -m pip install "yt-dlp[default]==2026.12.6"` в виртуальном окружении. Убедитесь, что `node` и `yt-dlp` доступны в PATH у процесса API. Путь к исполняемому файлу можно указать в `YouTube__Executable`. Контейнер API уже содержит эти зависимости. При работе с отдельной БД укажите `ConnectionStrings__Musx` или переменные `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` в окружении процесса. Compose читает `.env` сам.

```sh
dotnet test backend/Musx.slnx
dotnet run --project backend/src/Musx.Api -- --migrate
dotnet run --project backend/src/Musx.Api -- --urls http://localhost:8081
```

Для выборочной проверки запустите одну из команд.

| Что проверяем | Команда |
| --- | --- |
| Правила предметной области | `dotnet test backend/tests/Musx.Core.Tests` |
| Адаптер YouTube, MP4 и настройки подключения | `dotnet test backend/tests/Musx.Infrastructure.Tests` |
| HTTP API с подменой внешнего источника | `dotnet test backend/tests/Musx.Api.IntegrationTests` |

Для интеграционных тестов аккаунтов и истории укажите строку подключения к отдельной тестовой базе PostgreSQL в `MUSX_TEST_POSTGRES`. Эти команды PowerShell подходят для PostgreSQL из Compose с настройками `.env.example`.

```powershell
$env:MUSX_TEST_POSTGRES = 'Host=127.0.0.1;Database=musx_tests;Username=postgres;Password=musx-local-only'
dotnet test backend/Musx.slnx
```

Тесты применяют миграции и создают слушателей со случайными адресами. При первом запуске нужны права на создание БД, если её ещё нет. Без этой переменной проверки, которым нужен PostgreSQL, пропускаются. В CI для них запускается отдельный PostgreSQL 16.

Для [проверки паузы Worker](../backend/tests/Musx.Api.IntegrationTests/Recording/AnalysisWorkerTests.cs) нужна своя пустая очередь. Тест создаёт временную базу на том же сервере и удаляет её после прогона. Если тестовой роли недоступен `CREATEDB`, только эта проверка пропускается. [Как повторить проверку с нагрузкой в Docker](recording-benchmark.md#пауза-и-очерёдность-заданий).

**Веб.** Требуется Node.js 24 с npm. Для разработки с Vite и запуска компонентных тестов используйте команды ниже.

```sh
npm ci --prefix web
npm --prefix web run dev
npm --prefix web test
npm --prefix web run build
```

Пакет `@musx/design` устанавливается из соседнего каталога `design/`. После правок компонентов или ассетов повторите `npm ci --prefix web`, чтобы обновить копию в клиенте. Для отдельной проверки контейнера собирайте веб-образ из корня командой `docker build -f web/Dockerfile .`.

**Браузерные тесты.** В каталоге `web/` выполните `npx playwright install chromium webkit`, затем `npm run test:e2e` и `npm run test:e2e -- --browser=webkit`. Для установленного Chrome можно задать `PLAYWRIGHT_CHANNEL=chrome` перед первым запуском и убрать перед проверкой WebKit. Чтобы проверить уже запущенный Compose вместе с API, задайте `PLAYWRIGHT_BASE_URL=http://localhost:8080` в окружении перед запуском тестов.

**Настольное приложение.** Установите Rust и зависимости вашей ОС, затем выполните команды ниже. Tauri запускает общий Vite в режиме разработки. Для сборки установщика используйте `npm --prefix desktop run build -- --bundles nsis` на Windows или `--bundles deb` на Linux. [Системные зависимости Tauri](https://v2.tauri.app/start/prerequisites/)

```sh
npm ci --prefix web
npm ci --prefix desktop
npm --prefix desktop run dev
```

Собранный Tauri обращается к `http://127.0.0.1:8081`. Для другого сервера перед сборкой задайте `VITE_MUSX_API_URL`, например `https://musx.example/api`. В браузере и режиме разработки Tauri используется прокси `/api`. При внешнем HTTPS укажите в `.env` публичный адрес API с префиксом в `MUSX_PUBLIC_API_URL`, чтобы сервер возвращал правильные ссылки на аудио. Без Compose ту же настройку задаёт `Playback__PublicBaseUrl`. Поиск и воспроизведение доступны гостям. Для передачи паролей и токенов за пределами локального компьютера используйте HTTPS.

Для проверки [волны](wave.md), [поиска](youtube-search.md) и [живой подборки](youtube.md) запустите Compose, задайте `PLAYWRIGHT_BASE_URL=http://localhost:8080`, `MUSX_LIVE_YOUTUBE=1` и `PLAYWRIGHT_CHANNEL=chrome`. Выполните `npm --prefix web run test:e2e -- --workers=1 wave.spec.ts search.spec.ts youtube.spec.ts`. Понадобится браузер с поддержкой AAC. Без явного включения тесты с реальным источником пропускаются, чтобы CI не зависел от YouTube.

Для проверки входа и истории на тестовом Compose задайте `PLAYWRIGHT_BASE_URL` и `MUSX_TEST_ACCOUNTS=1`, выполните `npm --prefix web run test:e2e -- accounts.spec.ts`. Проверка создаёт аккаунты в базе этого стенда. С `MUSX_LIVE_YOUTUBE=1` второй сценарий воспроизводит трек, меняет аккаунт и проверяет историю после повторного входа.

Для тестов профиля и коллекции укажите `PLAYWRIGHT_BASE_URL=http://localhost:8080`, `MUSX_TEST_ACCOUNTS=1` и `MUSX_MAILPIT_URL=http://localhost:8025`. Тесты создают отдельных слушателей. Адрес клиента должен совпадать с адресом в письме. Для дополнительных проверок импорта альбома и автоперехода включите `MUSX_LIVE_YOUTUBE=1` и используйте браузер с поддержкой AAC.

```sh
npm --prefix web run test:e2e -- --workers=1 accounts.spec.ts collection.spec.ts preload.spec.ts
```

Чтобы повторить замер [MX-017](youtube.md#предзагрузка-следующего-трека), при включённом `MUSX_LIVE_YOUTUBE=1` запустите `npm --prefix web run test:e2e -- --workers=1 preload.spec.ts`. В одном сценарии тест дожидается готовых буферов. В другом нажимает «Дальше» через 5, 3 и 3 секунды воспроизведения независимо от готовности очереди. В выводе указаны время от клика до события `playing` и состояние буфера на момент клика. Сетевые задержки зависят от источника и нагрузки на стенд.

## Как проверить продолжение на другом устройстве

Сценарий [двух сеансов](../web/e2e/resume.spec.ts) с подменой API и звука запускается командой `npm --prefix web run test:e2e -- resume.spec.ts`. [Серверные тесты](../backend/tests/Musx.Api.IntegrationTests/Controllers/PlaybackResumeTests.cs) используют два независимых хоста и общую тестовую PostgreSQL.

Для ручной проверки понадобится отдельный Compose и два независимых браузерных сеанса.

1. В первом браузере войдите в аккаунт и запустите подборку YouTube из поиска. Дождитесь звука, поставьте на паузу и перемотайте на 0:37. Дождитесь ответа 204 на `PUT /history/{playId}`.
2. На тестовом стенде выполните `docker compose restart api`. Дождитесь готовности `/api/health`. Во втором браузере войдите в тот же аккаунт. Сверьте трек, позицию и пять следующих записей. До нажатия «Воспроизвести» звук не должен загружаться.
3. Продолжите с 0:37, дайте треку прозвучать несколько секунд и поставьте на паузу. Обновите первую страницу. Плеер должен показать новую позицию и прежний порядок записей.

## Как проверить загрузки без сети

Запустите Compose и укажите `PLAYWRIGHT_BASE_URL=http://localhost:8080`. Команда `npm --prefix web run test:e2e -- downloads.spec.ts offline-shell.spec.ts` проверит загрузки с тестовой аудиодорожкой и запуск собранного клиента без сети. Для WebKit добавьте `--browser=webkit`. В Playwright WebKit на Windows системный проигрыватель не открывает локальный `blob:`, поэтому там проверяем сохранённые данные и интерфейс. На iPhone нужно отдельно проверить воспроизведение в Safari и с домашнего экрана по HTTPS.

1. Сохраните трек через его меню. Добавьте тот же трек и ещё один в личный альбом, затем сохраните весь альбом. В разделе «На устройстве» должно быть два файла.
2. Закройте приложение, отключите сеть и откройте его в том же профиле. Включите альбом с устройства. Проверьте звук, паузу, перемотку и переход ко второй песне.
3. Верните сеть и при необходимости войдите в тот же аккаунт. Сверьте исходное время запусков, отсутствие дублей после перезагрузки и неизменность общей очереди.
4. Удалите альбом с устройства. Первый трек останется в отдельных загрузках. Удалите и его. В хранилище `musx.offline` в разделе `audio` не должно остаться файлов этого аккаунта.

## Общий музыкальный каталог

Миграция создаёт схему `catalog` и расширение PostgreSQL `pg_trgm`. Нужны права на создание схемы и установку расширения либо уже установленное расширение. К обычному запуску можно переходить без начального файла. [Пример загрузки и исправления связей](music-catalog.md#загрузка-проверенных-пар) и [замеры на отдельной локальной БД](catalog-benchmark.md).

## Контракт HTTP API

Для проектирования используем [черновик OpenAPI](contracts/openapi.draft.yaml) и [блок-схемы сценариев](contracts/README.md). В [openapi.json](contracts/openapi.json) попадают только реализованные операции.

После изменения API запустите его на порту 8081 и обновите снимок документа по адресу `/openapi/v1.json`. В PowerShell команда — `curl.exe -fsS http://localhost:8081/openapi/v1.json -o docs/contracts/openapi.json`. В Linux используйте `curl`. CI сравнивает содержимое JSON со снимком, который отдаёт собранный контейнер.

## Развёртывание релиза

Тег релиза должен совпадать с версией установщика. Например, для версии `0.2.0` в `desktop/src-tauri/tauri.conf.json` публикуется тег `v0.2.0`. Workflow проверяет это до публикации образов и сборки пакетов.

На сервере нужны `compose.yaml` и `.env` с паролем PostgreSQL и общим тегом образов API, Worker и веб-клиента в `MUSX_VERSION`. Для закрытых образов потребуется вход в GHCR с правом чтения пакетов. Каноническая конфигурация публикует только порт веб-клиента. Для внешнего HTTPS направьте существующий TLS-прокси на этот порт.

```sh
docker compose -f compose.yaml pull
docker compose -f compose.yaml up -d
docker compose -f compose.yaml ps -a
```
