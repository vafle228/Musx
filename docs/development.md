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

Сервис `migrate` завершает работу после применения миграций. Его вывод доступен через `docker compose logs migrate`. Команда `docker compose down` останавливает окружение с сохранением тома базы. Для ранее созданной базы оставьте прежние имя Compose-проекта, пользователя, пароль и имя БД, чтобы подключить тот же том.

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

Собранный Tauri обращается к `http://127.0.0.1:8081`. Для другого сервера перед сборкой задайте `VITE_MUSX_API_URL`, например `https://musx.example/api`. В браузере и режиме разработки Tauri используется прокси `/api`. При внешнем HTTPS укажите в `.env` публичный адрес API с префиксом в `MUSX_PUBLIC_API_URL`, чтобы сервер возвращал правильные ссылки на аудио. Без Compose ту же настройку задаёт `Playback__PublicBaseUrl`. Прототип предназначен для доверенной сети. До появления аккаунтов идентификатор сеанса разделяет очереди, но не ограничивает доступ к сервису.

Для проверки [поиска](youtube-search.md) и [живой подборки](youtube.md) запустите Compose, задайте `PLAYWRIGHT_BASE_URL=http://localhost:8080`, `MUSX_LIVE_YOUTUBE=1` и `PLAYWRIGHT_CHANNEL=chrome`. Выполните `npm --prefix web run test:e2e -- search.spec.ts youtube.spec.ts`. Понадобится Chrome с поддержкой AAC. Без явного включения два теста с реальным источником пропускаются, чтобы CI не зависел от YouTube.

## Контракт HTTP API

Для проектирования используем [черновик OpenAPI](contracts/openapi.draft.yaml) и [блок-схемы сценариев](contracts/README.md). В [openapi.json](contracts/openapi.json) попадают только реализованные операции.

После изменения API запустите его на порту 8081 и обновите снимок документа по адресу `/openapi/v1.json`. В PowerShell команда — `curl.exe -fsS http://localhost:8081/openapi/v1.json -o docs/contracts/openapi.json`. В Linux используйте `curl`. CI сравнивает содержимое JSON со снимком, который отдаёт собранный контейнер.

## Развёртывание релиза

Тег релиза должен совпадать с версией установщика. Например, для версии `0.2.0` в `desktop/src-tauri/tauri.conf.json` публикуется тег `v0.2.0`. Workflow проверяет это до публикации образов и сборки пакетов.

На сервере нужны `compose.yaml` и `.env` с паролем PostgreSQL и тегом опубликованных образов в `MUSX_VERSION`. Для закрытых образов потребуется вход в GHCR с правом чтения пакетов. Каноническая конфигурация публикует только порт веб-клиента. Для внешнего HTTPS направьте существующий TLS-прокси на этот порт.

```sh
docker compose -f compose.yaml pull
docker compose -f compose.yaml up -d
docker compose -f compose.yaml ps -a
```
