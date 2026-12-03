# Мониторинг сборок AppShelf — фактические запуски

Обновите страницу браузера. Сводка обновляется отдельным workflow каждые 10 минут и после завершения CI ядра; возможна задержка GitHub Actions.
Пропущенные и нейтральные запуски не маскируют ошибки. Активная попытка показана отдельно от последнего завершённого запуска.

| Компонент | Активная попытка | Последний завершённый запуск | История |
|---|---|---|---|
| AppShelf — beta | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47031384576) · release-beta: AppShelf 2.29.0-beta.2 · 2026-12-03 03:55 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — stable | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47033306250) · release: AppShelf 2.29.0 · 2026-12-03 04:10 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — сборка main | [🟡 Выполняется](https://github.com/mishakov1c/app_shelf/actions/runs/47068633258) · docs: prioritize plugin discovery and defer future planning · 2026-12-03 08:40 UTC | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47042446423) · docs: plan reminder history and MyDay statistics · 2026-12-03 05:25 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — сборка разработки | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47066617708) · test: run full regression - reconcile reminder history before delivery · 2026-12-03 08:27 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| Мой день — релиз | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_myday/actions/runs/47035491280) · release: MyDayPlugin 0.1.5 · 2026-12-03 04:28 UTC | [Actions](https://github.com/mishakov1c/app_shelf_myday/actions) |
| Мой день — CI | [🟡 Выполняется](https://github.com/mishakov1c/app_shelf_myday/actions/runs/47068652717) · docs: prioritize plugin discovery and defer future planning · 2026-12-03 08:40 UTC | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_myday/actions/runs/47058487077) · docs: finalize agreed MyDay statistics rules · 2026-12-03 07:30 UTC | [Actions](https://github.com/mishakov1c/app_shelf_myday/actions) |
| Буфер обмена — публикация stable | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_clipboard/actions/runs/46901617418) · release: ClipboardPlugin 0.5.6 stable · 2026-12-02 14:21 UTC | [Actions](https://github.com/mishakov1c/app_shelf_clipboard/actions) |
| Буфер обмена — CI | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_clipboard/actions/runs/46901617781) · release: ClipboardPlugin 0.5.6 stable · 2026-12-02 14:21 UTC | [Actions](https://github.com/mishakov1c/app_shelf_clipboard/actions) |
| Сеть — релиз | — | [🔴 Ошибка](https://github.com/mishakov1c/app_shelf_network/actions/runs/46923958393) · release-preview: NetworkPlugin 1.2.1 · 2026-12-02 16:16 UTC | [Actions](https://github.com/mishakov1c/app_shelf_network/actions) |
| Сеть — CI | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_network/actions/runs/46925222580) · fix: resolve freshly published tag when release listing lags · 2026-12-02 16:24 UTC | [Actions](https://github.com/mishakov1c/app_shelf_network/actions) |

Источник: последние 100 запусков каждого публичного репозитория. «—» означает отсутствие подходящего запуска в этом окне, а не успех. Статус релизного workflow не заменяет проверку опубликованного файла.

[Стандартные индикаторы и ссылки](https://github.com/mishakov1c/app_shelf/blob/main/BUILD_STATUS.md)
