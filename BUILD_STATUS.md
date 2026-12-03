# Мониторинг сборок AppShelf — фактические запуски

Обновите страницу браузера. Сводка обновляется отдельным workflow каждые 10 минут и после завершения CI ядра; возможна задержка GitHub Actions.
Пропущенные и нейтральные запуски не маскируют ошибки. Активная попытка показана отдельно от последнего завершённого запуска.

| Компонент | Активная попытка | Последний завершённый запуск | История |
|---|---|---|---|
| AppShelf — beta | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47031384576) · release-beta: AppShelf 2.29.0-beta.2 · 2026-12-03 03:55 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — stable | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47033306250) · release: AppShelf 2.29.0 · 2026-12-03 04:10 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — сборка main | [🟡 Выполняется](https://github.com/mishakov1c/app_shelf/actions/runs/47091463176) · docs: plan workspace widgets and consider RDP plugin · 2026-12-03 10:59 UTC | [🟢 Успешно](https://github.com/mishakov1c/app_shelf/actions/runs/47075681250) · docs: defer modern .NET migration research to long-term backlog · 2026-12-03 09:24 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| AppShelf — сборка разработки | [🟡 Выполняется](https://github.com/mishakov1c/app_shelf/actions/runs/47090768159) · test: run full regression - preflight SQLite recovery before safety r… · 2026-12-03 10:54 UTC | [🔴 Ошибка](https://github.com/mishakov1c/app_shelf/actions/runs/47089858026) · test: run full regression - explicit recovery of missing or corrupt S… · 2026-12-03 10:49 UTC | [Actions](https://github.com/mishakov1c/app_shelf/actions) |
| Мой день — релиз | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_myday/actions/runs/47035491280) · release: MyDayPlugin 0.1.5 · 2026-12-03 04:28 UTC | [Actions](https://github.com/mishakov1c/app_shelf_myday/actions) |
| Мой день — CI | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_myday/actions/runs/47068652717) · docs: prioritize plugin discovery and defer future planning · 2026-12-03 08:40 UTC | [Actions](https://github.com/mishakov1c/app_shelf_myday/actions) |
| Буфер обмена — публикация stable | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_clipboard/actions/runs/46901617418) · release: ClipboardPlugin 0.5.6 stable · 2026-12-02 14:21 UTC | [Actions](https://github.com/mishakov1c/app_shelf_clipboard/actions) |
| Буфер обмена — CI | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_clipboard/actions/runs/46901617781) · release: ClipboardPlugin 0.5.6 stable · 2026-12-02 14:21 UTC | [Actions](https://github.com/mishakov1c/app_shelf_clipboard/actions) |
| Сеть — релиз | — | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_network/actions/runs/47073263520) · release: NetworkPlugin 1.2.2 · 2026-12-03 09:09 UTC | [Actions](https://github.com/mishakov1c/app_shelf_network/actions) |
| Сеть — CI | [🟡 Выполняется](https://github.com/mishakov1c/app_shelf_network/actions/runs/47091485190) · docs: plan workspace widgets · 2026-12-03 10:59 UTC | [🟢 Успешно](https://github.com/mishakov1c/app_shelf_network/actions/runs/47073263520) · release: NetworkPlugin 1.2.2 · 2026-12-03 09:09 UTC | [Actions](https://github.com/mishakov1c/app_shelf_network/actions) |

Источник: последние 100 запусков каждого публичного репозитория. «—» означает отсутствие подходящего запуска в этом окне, а не успех. Статус релизного workflow не заменяет проверку опубликованного файла.

[Стандартные индикаторы и ссылки](https://github.com/mishakov1c/app_shelf/blob/main/BUILD_STATUS.md)
