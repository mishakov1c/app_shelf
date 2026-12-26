# AppShelf — сторонние погодные данные, иконки и условия

Этот документ описывает **данные внешних сервисов и встроенные сторонние векторные иконки** AppShelf. Дополнительных сторонних библиотек в AppShelf нет. Собственный код AppShelf лицензирован по GNU GPL-3.0-only. Данные API, пользовательские фотографии и значки сторонних сайтов сохраняют свои условия.

## Lucide Icons

- Иконки компактного и мини-режимов: [Lucide](https://lucide.dev/) — `lucide-icons/lucide`, пакет `lucide-static` 1.93.0, коммит `4efd7845f98665cbc764c055fa90f3ac526ffc90`.
- Использованы оригинальные контуры: `bell`, `timer`, `music`, `folder-plus`, `dumbbell`, `grip-vertical`, `pin`, `pin-off`, `ellipsis`, `maximize-2`, `minus`, `skip-back`, `play`, `pause`, `skip-forward`, а также `cloud` и `arrow-up-right` для индикаторов и переходов плавающих режимов.
- Контуры преобразованы в общие ресурсы WPF `Geometry`/`Path` (`FluentUi.cs`, `LucideIcons`) без изменения пропорций: сетка 24×24, толщина линий 2, скруглённые окончания и соединения.
- Lucide распространяется по лицензии ISC. Иконки `music`, `minus` и `arrow-up-right` происходят из Feather и распространяются также по лицензии MIT.

```text
ISC License

Copyright (c) 2026 Lucide Icons and Contributors

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.
```

```text
The MIT License (MIT) (for Feather-derived icons)

Copyright (c) 2013-present Cole Bemis

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Open-Meteo

- Погода и геокодирование: [Open-Meteo](https://open-meteo.com/).
- Данные: [Creative Commons Attribution 4.0 International (CC BY 4.0)](https://creativecommons.org/licenses/by/4.0/); [условия и источники данных](https://open-meteo.com/en/license).
- Бесплатный endpoint Open-Meteo разрешён **для некоммерческого использования** в рамках [условий API](https://open-meteo.com/en/terms). Коммерческое использование сервиса требует соответствующего тарифа/соглашения. GNU GPL не меняет ограничения бесплатного API.
- Геокодирование городов может использовать базу GeoNames через Open-Meteo; Open-Meteo указывает [GeoNames как источник данных по CC BY](https://open-meteo.com/en/license).

## MET Norway

- Погода: [The Norwegian Meteorological Institute (MET Norway)](https://api.met.no/).
- Данные предоставляются согласно [политике лицензирования MET Norway](https://api.met.no/doc/License) под CC BY 4.0 / NLOD 2.0 (если не указано иное). [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- При использовании API соблюдать [Terms of Service](https://api.met.no/doc/TermsOfService), включая идентифицирующий User-Agent и контактный URL. AppShelf указывает канонический адрес проекта с GitHub Issues: `https://github.com/mishakov1c/app_shelf/issues`. Основной репозиторий публичный; анонимная доступность всех внешних ссылок не проверялась в текущей ревизии.
- Приложение не использует и не распространяет чужие погодные пиктограммы Yr.

## Как AppShelf обрабатывает данные

AppShelf извлекает прогнозы, форматирует значения и подписи на русском языке, рассчитывает доступные дневные диапазоны из точек прогноза, сохраняет локальный кеш и показывает результаты в главной панели и окне «Прогноз на 7 дней». Эти действия означают, что исходные данные **преобразуются/агрегируются**; ссылки и подписи не означают одобрения AppShelf со стороны провайдеров. Данные могут быть прогнозными, а не фактическими измерениями.

В окне недельного прогноза указаны соответствующий поставщик и активные ссылки на условия и лицензии, а главная панель показывает источник в подсказке.

Права на локальные пользовательские изображения и favicon сайтов определяются их правообладателями. Они не включены в распространяемые исходники AppShelf.

## История подготовки к публикации и дальнейшие проверки

Переименование `app_shelf_clean` в `app_shelf` завершено; перед Public остаётся проверить доступность ссылок для анонимного пользователя.

**Сжатие и перенаправления:** поддержка `Accept-Encoding: gzip, deflate`, автоматической распаковки и HTTPS-перенаправлений MET Norway принята после 5/5 ручных проверок на Windows и объединена в `main` (PR #7, 22.11.2026). Проверяется конечный HTTPS; переходов не более пяти. Open-Meteo оставлен с проверенным `identity`: его `deflate` ранее вызывал ошибку распаковки на .NET Framework. Лимит JSON 2 МиБ применяется к распакованному содержимому.

**HTTP-кэширование MET Norway — PR #8 объединён в `main` (22.11.2026):** оригинальный JSON с `Last-Modified` и `Expires` сохраняется в `met-http-cache.json` (до 6 местоположений, ограничение файла 20 МиБ). До `Expires` и консервативного интервала 3 часа одинаковый запрос обслуживается локально. После истечения срока используется `If-Modified-Since`; `304 Not Modified` повторно применяет сохранённый JSON. Принято 5/5 ручных сценариев на Windows и 5/5 изолированных HTTP-сценариев `200 → 304 → 200`. Реальный `304` от внешнего API отдельно не подтверждён. Open-Meteo и прежний кеш готового прогноза не изменены.

**Перед Public:** проверить доступность страницы Issues и ссылки на лицензии без авторизации. Владелец проекта подтвердил 22.11.2026, что лично ознакомился с [MET Norway Terms of Service](https://api.met.no/doc/TermsOfService) (редакция 05.11.2026) и принимает их. Это подтверждение дано владельцем, не ИИ. Проверить, что будущие EXE под GPL снабжены соответствующими исходниками.

### Additional AppShelf menu and dialog contours

- Source for the added vector contours: [Lucide](https://github.com/lucide-icons/lucide/tree/4efd7845f98665cbc764c055fa90f3ac526ffc90/icons), pinned to `4efd7845f98665cbc764c055fa90f3ac526ffc90`. The names `align-left` and `circle-help` use the upstream `text-align-start` and `circle-question-mark` contours respectively.
- `music-2`, `trash-2` and `history` use the [Lucide 0.468.0 source](https://github.com/lucide-icons/lucide/tree/f12b0de177fbc2a6795e99be065887e72b237123/icons), pinned to `f12b0de177fbc2a6795e99be065887e72b237123`.
- `github` uses the [Feather GitHub contour](https://github.com/feathericons/feather/blob/1b002399e8758fb2bccea4d07312dc9e0f43dcb8/icons/github.svg), pinned to `1b002399e8758fb2bccea4d07312dc9e0f43dcb8`. The brand remains its owner's mark.
- Path commands are normalized for WPF; rectangles, circles and lines retain their 24×24 coordinates. No assets are fetched at runtime.

Current Lucide source license (`4efd7845f98665cbc764c055fa90f3ac526ffc90`):

```text
ISC License

Copyright (c) 2026 Lucide Icons and Contributors

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

---

The following Lucide icons are derived from the Feather project:

airplay, alert-circle, alert-octagon, alert-triangle, aperture, arrow-down-circle, arrow-down-left, arrow-down-right, arrow-down, arrow-left-circle, arrow-left, arrow-right-circle, arrow-right, arrow-up-circle, arrow-up-left, arrow-up-right, arrow-up, at-sign, calendar, cast, check, chevron-down, chevron-left, chevron-right, chevron-up, chevrons-down, chevrons-left, chevrons-right, chevrons-up, circle, clipboard, clock, code, columns, command, compass, corner-down-left, corner-down-right, corner-left-down, corner-left-up, corner-right-down, corner-right-up, corner-up-left, corner-up-right, crosshair, database, divide-circle, divide-square, dollar-sign, download, external-link, feather, frown, hash, headphones, help-circle, info, italic, key, layout, life-buoy, link-2, link, loader, lock, log-in, log-out, maximize, meh, minimize, minimize-2, minus-circle, minus-square, minus, monitor, moon, more-horizontal, more-vertical, move, music, navigation-2, navigation, octagon, pause-circle, percent, plus-circle, plus-square, plus, power, radio, rss, search, server, share, shopping-bag, sidebar, smartphone, smile, square, table-2, tablet, target, terminal, trash-2, trash, triangle, tv, type, upload, x-circle, x-octagon, x-square, x, zoom-in, zoom-out

The MIT License (MIT) (for the icons listed above)

Copyright (c) 2013-present Cole Bemis

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Legacy Lucide source license (`f12b0de177fbc2a6795e99be065887e72b237123`):

```text
ISC License

Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT). All other copyright (c) for Lucide are held by Lucide Contributors 2022.

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.
```

Feather source license (`1b002399e8758fb2bccea4d07312dc9e0f43dcb8`):

```text
The MIT License (MIT)

Copyright (c) 2013-2023 Cole Bemis

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## PW-010 · QR pairing

The local pairing QR encoder contains the six MIT-licensed C# source files from [QrCodeGenerator 1.4.0](https://github.com/manuelbl/QrCodeGenerator/tree/aa5947f38216ee9fb3beeb4fb5c43524630e0737), with C#5 syntax compatibility changes only, derived from Project Nayuki. The standalone EXE embeds the MIT notice. See [source provenance and hashes](../ThirdParty/MediaQr/PROVENANCE.md). No network QR generation service or runtime dependency.

MIT License

Copyright (c) 2018 Manuel Bleichenbacher
Copyright (c) Project Nayuki

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.


