# Мониторинг сборок AppShelf

**[Открыть актуальную сводку фактических запусков (включая ошибки публикации)](https://github.com/mishakov1c/app_shelf/blob/build-status/BUILD_STATUS.md)** — отдельная сводка, пропущенные запуски не скрывают предыдущие ошибки.

Одна страница для текущих публичных репозиториев проекта. Обновите страницу браузера, чтобы получить актуальные штатные индикаторы GitHub Actions. Нажатие на индикатор открывает историю конкретного workflow.

| Компонент | CI | Все сборки | Релизы |
|---|---|---|---|
| AppShelf — стабильная ветка | [![CI](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml?query=branch%3Amain) | [Actions](https://github.com/mishakov1c/app_shelf/actions) | [Releases](https://github.com/mishakov1c/app_shelf/releases) |
| AppShelf — разработка ядра | [![CI](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml/badge.svg?branch=feature%2Fmyday-reminder-core)](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml?query=branch%3Afeature%2Fmyday-reminder-core) | [Actions](https://github.com/mishakov1c/app_shelf/actions) | [Releases](https://github.com/mishakov1c/app_shelf/releases) |
| Мой день | [![CI](https://github.com/mishakov1c/app_shelf_myday/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf_myday/actions/workflows/build.yml?query=branch%3Amain) | [Actions](https://github.com/mishakov1c/app_shelf_myday/actions) | [Releases](https://github.com/mishakov1c/app_shelf_myday/releases) |
| Буфер обмена | [![CI](https://github.com/mishakov1c/app_shelf_clipboard/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf_clipboard/actions/workflows/build.yml?query=branch%3Amain) | [Actions](https://github.com/mishakov1c/app_shelf_clipboard/actions) | [Releases](https://github.com/mishakov1c/app_shelf_clipboard/releases) |
| Сеть | [![CI](https://github.com/mishakov1c/app_shelf_network/actions/workflows/build-windows.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf_network/actions/workflows/build-windows.yml?query=branch%3Amain) | [Actions](https://github.com/mishakov1c/app_shelf_network/actions) | [Releases](https://github.com/mishakov1c/app_shelf_network/releases) |

## Публикация ядра

- [![Публикация beta](https://github.com/mishakov1c/app_shelf/actions/workflows/release-beta.yml/badge.svg?branch=feature%2Fmyday-reminder-core)](https://github.com/mishakov1c/app_shelf/actions/workflows/release-beta.yml) — [история бета-релизов](https://github.com/mishakov1c/app_shelf/actions/workflows/release-beta.yml)
- [![Публикация stable](https://github.com/mishakov1c/app_shelf/actions/workflows/release-approved.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf/actions/workflows/release-approved.yml) — [история стабильных релизов](https://github.com/mishakov1c/app_shelf/actions/workflows/release-approved.yml)
- [Проверка канала обновлений](https://github.com/mishakov1c/app_shelf/actions/workflows/verify-update-channel.yml)

Индикатор отображает статус конкретного workflow/ветки, а не всех запусков или факт публикации релиза. Например, обычная сборка может быть пропущена для релизного коммита: в таком случае проверяйте соответствующий релизный workflow. GitHub может кешировать изображения, поэтому для окончательного результата открывайте журнал запуска. Эта страница не запускает сборки, не опрашивает API и не хранит токены.
