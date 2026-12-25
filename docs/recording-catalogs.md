# Название, версия и жанр записи в независимом каталоге

Исследование для [MX-031](wave-filters.md), 19 декабря 2026 года. **MusicBrainz подходит для проверки названия и версии. Даже у точно найденной записи жанр может отсутствовать.** Если сделать совпадение с каталогом и наличие жанра обязательными для всей волны, из подбора выпадут и известные песни. Локальная копия убирает зависимость от доступности сайта, но сохраняет пробелы в данных.

## Что видно на примере Numb

В [выборке MusX](wave-filters.md#проверка-на-youtube-и-в-яндекс-музыке) текст «(Official Music Video) [4K UPGRADE] – Linkin Park» после названия песни помешал сопоставить клип с треком Яндекса. В MusicBrainz можно начать с самой ссылки на YouTube.

| Карточка MusicBrainz | Как её узнать | Жанры в карточке |
| --- | --- | --- |
| [Клип Linkin Park — Numb](https://musicbrainz.org/recording/eb485a8d-0a81-43cb-896a-9cc8ea452983) | Ссылка на видео `kXYiU_JCYtU`, ISRC `USWBV0300206` | Не указаны |
| [Связанная аудиозапись Numb](https://musicbrainz.org/recording/352dd518-23cd-4c5a-9551-ba02097b177b) | Три ISRC, среди них `USWB10300474` | Есть alternative rock и nu metal |

Связь [music video for](https://musicbrainz.org/relationship/ce3de655-7451-44d1-9224-87eb948c205d) указывает на ту же версию песни, хотя в клипе могут быть дополнительные звуковые эффекты. Жанры аудиозаписи можно предложить для клипа с пометкой об источнике. Совпадение с конкретной публикацией Яндекса ещё нужно проверить.

## Как искать в MusicBrainz

1. **По ссылке.** [API](https://musicbrainz.org/doc/MusicBrainz_API) принимает до 100 параметров `resource` в запросе `/ws/2/url`. С параметром `inc=recording-rels` можно найти связанные записи. В групповом ответе неизвестные ссылки пропускаются.
2. **По ISRC.** Запрос `/ws/2/isrc/{код}` возвращает [список записей](https://musicbrainz.org/doc/MusicBrainz_API#isrc). По [статистике за 18 декабря](https://musicbrainz.org/statistics) ISRC указан у 6 547 814 из 41 454 979 записей MusicBrainz (15,8 %). Это доля по всей базе. В [проверенной выдаче MusX](wave-filters.md) код не пришёл ни разу.
3. **По исполнителю и названию.** Например, [поиск записей](https://musicbrainz.org/doc/MusicBrainz_API/Search/RecordingSearch) допускает запрос `artist:"Linkin Park" AND recording:"Numb"`. Поле `recording` охватывает и названия треков на разных изданиях. Дополнительно доступны длительность в миллисекундах (`dur`), пояснение к версии (`comment`) и признак видео (`video`).

У [записи](https://musicbrainz.org/doc/Recording) свой идентификатор MBID. По [правилам каталога](https://musicbrainz.org/doc/Style/Recording) ремикс, другое исполнение и клип получают отдельные карточки. Обычный ремастер сохраняет исходную. Пометка о концерте может быть только в пояснении.

В [каталоге MusX](recording-matching.md#версии-и-исходники) оригинал и ремастер всегда храним раздельно. Поэтому совпадения MBID недостаточно, чтобы объединить публикации.

Для найденного MBID [параметр `inc=genres`](https://musicbrainz.org/doc/MusicBrainz_API) возвращает пользовательские метки из жанрового словаря. Жанры исполнителя, альбома и конкретной записи стоит учитывать раздельно. Если после [сверки версии и длительности](wave.md#как-сопоставляем-записи) остаётся несколько кандидатов, лучше сохранить исходное название площадки и оставить жанр неизвестным.

## Что потребуется общему серверу

Для небольшой проверки подойдёт [публичный API](https://musicbrainz.org/doc/MusicBrainz_API). В `User-Agent` нужно указать приложение. Для коммерческого использования предусмотрены отдельные условия. [Лимит](https://musicbrainz.org/doc/MusicBrainz_API/Rate_Limiting) составляет в среднем один запрос в секунду с IP. Его делят все слушатели сервера, поэтому поиск лучше выполнять в фоне.

Для массового поиска можно развернуть [копию базы MusicBrainz](https://musicbrainz.org/doc/MusicBrainz_Database/Download) в PostgreSQL. Основной архив `mbdump.tar.bz2` (CC0) содержит [записи и справочник жанров](https://musicbrainz.org/doc/MusicBrainz_Database). Для привязки жанров к записям нужны пользовательские теги из `mbdump-derived.tar.bz2` с [другой лицензией](https://musicbrainz.org/doc/About/Data_License) (CC BY-NC-SA 3.0).

## Другие каталоги

- **Discogs** помогает сверить [название версии в списке треков](https://support.discogs.com/hc/en-us/articles/360005055373-Database-Guidelines-12-Tracklisting). [Жанры и стили](https://support.discogs.com/hc/en-us/articles/360005055773-Submission-Form-Help-Sections) указывают для издания. На сборнике они могут относиться к разным песням. [Условия API](https://support.discogs.com/hc/en-us/articles/360009334593-API-Terms-of-Use) ограничивают хранение ответов и требуют ссылки на источник рядом с данными.
- **Apple Music** даёт [поиск по ISRC](https://developer.apple.com/documentation/applemusicapi/get-multiple-catalog-songs-by-isrc) и [жанры песни](https://developer.apple.com/documentation/applemusicapi/songs/attributes-data.dictionary) в `genreNames`. [Условия MusicKit](https://developer.apple.com/support/terms/apple-developer-program-license-agreement/) связывают использование API с доступом слушателя к подписке Apple Music. Для независимого справочника MusX этот вариант стоит исключить.

Для сравнения каталогов на одной выборке стоит отдельно посчитать, сколько публикаций удалось связать с правильной версией, сколько получили жанр самой записи и сколько пришлось бы исключить при строгом фильтре. Мэшапы и длинные сеты стоит проверить отдельно от студийных песен.
