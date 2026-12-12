# Дизайн-система MusX

Откройте [MusX.fig](MusX.fig) в OpenPencil. Экраны на страницах «Компьютер · MusX», «iPhone · MusX» и «macOS · MusX» приняты для вёрстки. «Карта и решения · MusX» описывает переходы, адаптацию и правила воспроизведения. На странице «Дизайн-система · Стекло» собраны обе темы и оба материала. Исходные мини-плееры и переходы из пустой истории находятся на странице «Компоненты прототипа».

| Задача | Что использовать |
| --- | --- |
| Цвета, размеры и шрифт | [tokens.css](system/tokens.css), переменные коллекции «MusX · Стекло» |
| Знак «Винил» и площадки | [MusXLogo, SourceMark](system/Brand.tsx) |
| Основные действия, обложки и поиск | [WaveButton, Button, IconButton, FilterChip, Artwork, SearchField](system/components.tsx) |
| Трек и выбор источника | [TrackRow](system/TrackRow.tsx) |
| Воспроизведение | [MiniPlayer, PlaybackControls, SeekBar, PlaybackNotice](system/playback.tsx) |
| Оформление и параметры | [Appearance, SegmentedControl, Switch](system/settings.tsx) |
| Графика | [Обложки, пластинка и два размера волны](assets/) |

## Подключение

`@musx/design` экспортирует [TypeScript для Vite](system/index.ts). Пакет можно проверять отдельно от приложения. После подключения пакета импортируйте стили один раз. Клиент передаёт выбранные параметры и обработчики действий.

```tsx
import { useState } from 'react'
import { Appearance, WaveButton, type AppearanceValue } from '@musx/design'
import '@musx/design/styles.css'

export function Preview({ onStart }: { onStart: () => void }) {
  const [style, setStyle] = useState<AppearanceValue>({
    theme: 'system', material: 'auto', accent: 'wave',
  })

  return (
    <main className="mx-theme" data-musx-platform="ios"
      data-musx-theme={style.theme} data-musx-material={style.material} data-musx-accent={style.accent}>
      <WaveButton onClick={onStart} />
      <Appearance value={style} onChange={setStyle} />
    </main>
  )
}
```

## Тема и материалы

- `data-musx-theme` принимает `system`, `light` и `dark`. При системном выборе цвет зависит от настроек устройства.
- `data-musx-material` принимает `auto`, `solid` и `glass`. В режиме `auto` передайте `ios` или `macos` в `data-musx-platform` для стеклянных панелей. На Windows и Linux, при уменьшенной прозрачности и без поддержки размытия панели сплошные.
- `data-musx-accent` принимает `wave`, `peach`, `pink`, `mint` и `blue`. У кнопки воспроизведения и шкалы времени свой тёплый акцент.
- Каждой переменной документа соответствует CSS-свойство с префиксом `--mx-`. Например, `track-height` соответствует `--mx-track-height`. Цвета заданы в порядке светлой и тёмной тем. Изменения в переменных и компонентах вносите одновременно в документ OpenPencil и пакет.

## Эфир и плеер

Единая кнопка «Своя волна» находится по центру волны. До первого запуска доступны подборки, после него появляется история. При перезапуске обновляется рекомендованная часть очереди. Добавленные слушателем треки сохраняют порядок.

`MiniPlayer` получает текущий трек и позицию от клиента. У телефона четыре кнопки — лайк, предыдущий трек, пауза или продолжение и следующий трек. На компьютере доступны перемотка и очередь. Выделенный значок очереди закрывает её при повторном нажатии. Для длинных сетов `formatMediaTime` показывает часы. У кнопок область нажатия от 44 × 44 px.

В `PlaybackControls` и `MiniPlayer` передайте `null` вместо обработчика `onPrevious` или `onNext`, если в этом направлении нет трека. Кнопка останется на месте и будет недоступна. В отдельном `PlaybackControls` пропущенный параметр скрывает кнопку.

## Поиск и загрузка

В компактной строке рядом с артистом указаны знак и имя площадки. При нескольких источниках передайте в `TrackRow` текущую площадку в `track.source`, остальные в `alternatives` и обработчик `onSourceChange`. Выбор источника и меню трека не запускают воспроизведение. Escape закрывает список и возвращает фокус на кнопку.

На время загрузки сохраняется текущая запись. При сбое в раскрытом плеере остаётся фон обложки. В `PlaybackNotice` можно передать повторную попытку и альтернативную площадку. Загрузка фотографии, проверка ключей, сохранение настроек и подключение музыкальных сервисов относятся к интеграции приложения.

## Проверка

Используйте Node.js 24. Из корня репозитория выполните

```sh
npm ci --prefix design
npm run check --prefix design
cd design
npx playwright install chromium webkit
npm test
npm test -- --browser=webkit
```

Браузерные тесты запускают локальный стенд из [tests/](tests/). Они проверяют ширины 320, 390, 768 и 1440 px, масштаб 200%, управление с клавиатуры, имитацию касаний и доступность в светлой и тёмной темах. Для установленного Chrome можно задать `PLAYWRIGHT_CHANNEL=chrome` и выполнить `npm test`. Проверка на физических устройствах выполняется отдельно в MX-002.
