# AppShelf plugins / Плагины AppShelf

[README RU](../README.md) · [README EN](../README.en.md)

Current public packages / Актуальные публичные пакеты (03.12.2026).

| Plugin / Плагин | Purpose / Назначение | Downloads / Скачать |
| --- | --- | --- |
| [My Day / Мой день (MyDayPlugin)](https://github.com/mishakov1c/app_shelf_myday) | Today's tasks: create, complete, reschedule, skip and restore; remaining-task indicator. / Дела на сегодня: создание, выполнение, перенос, пропуск и восстановление; индикатор оставшихся дел. | [Stable 0.1.5 / Стабильная](https://github.com/mishakov1c/app_shelf_myday/releases/download/v0.1.5/MyDayPlugin-0.1.5.asplugin) · [All releases / Все версии](https://github.com/mishakov1c/app_shelf_myday/releases) |
| [Clipboard / Буфер обмена (ClipboardPlugin)](https://github.com/mishakov1c/app_shelf_clipboard) | Local text and image history, search, favorites, pins and quick paste; Windows x64. / Локальная история текста и изображений, поиск, избранное, закрепление и быстрая вставка; Windows x64. | [Stable 0.5.6 / Стабильная](https://github.com/mishakov1c/app_shelf_clipboard/releases/download/v0.5.6/ClipboardPlugin-0.5.6.asplugin) · [All releases / Все версии](https://github.com/mishakov1c/app_shelf_clipboard/releases) |
| [Network / Сеть (NetworkPlugin)](https://github.com/mishakov1c/app_shelf_network) | Reachability, latency and network diagnostics; Preview also adds VPN/TUN, exit country and public IP. / Проверки доступности, задержки и диагностика сети; в Preview также VPN/TUN, страна выхода и внешний IP. | [Stable 1.0.3 / Стабильная](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.0.3/NetworkPlugin-1.0.3.asplugin) · [Preview 1.2.1](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.2.1/NetworkPlugin-1.2.1.asplugin) · [All releases / Все версии](https://github.com/mishakov1c/app_shelf_network/releases) |

My Day 0.1.5 supports skip/restore with a compatible AppShelf host; AppShelf 2.29.0 is the tested stable host. / «Мой день» 0.1.5 поддерживает пропуск и восстановление с совместимым ядром; проверенная стабильная версия ядра — 2.29.0.

ClipboardPlugin requires Windows x64. / Для ClipboardPlugin необходима Windows x64.

NetworkPlugin 1.0.3 is stable; VPN/TUN and exit-country features are optional preview features in 1.2.1. Exit-country lookup is opt-in, measured via Cloudflare; a measured route does not guarantee all traffic uses VPN. / NetworkPlugin 1.0.3 — стабильный; функции VPN/TUN и страны выхода доступны в предварительной 1.2.1. Определение страны включается отдельно и использует Cloudflare; измеренный маршрут не гарантирует прохождение всего трафика через VPN.

### API examples / Примеры API

| Plugin | Purpose / Назначение | Distribution / Распространение |
| --- | --- | --- |
| Notes | API example / Пример API | [AppShelf demo packages](https://github.com/mishakov1c/app_shelf/releases/latest) |
| Stocks | API example with simulated quotes / Пример API с демонстрационными котировками | [AppShelf demo packages](https://github.com/mishakov1c/app_shelf/releases/latest) |

## Installation / Установка

1. Download an `.asplugin` package from a trusted source. / Скачайте пакет из доверенного источника.
2. Open ⋯ → Plugin manager (or Settings → Plugins → Manage plugins), install the package and review its source and capabilities. / Откройте «⋯ → Менеджер плагинов» (либо «Настройки → Плагины → Управление плагинами»), установите пакет и проверьте его источник и возможности.
3. Explicitly enable the plugin. / Явно включите плагин.
4. Add the desired indicators or widgets if the plugin supports them. / Добавьте нужные индикаторы или виджеты, если они поддерживаются.

Plugins are separate processes, not a security sandbox. They run with your Windows user privileges. Plugin data backup is opt-in. / Плагины работают в отдельных процессах с правами пользователя, не в песочнице. Резервирование данных плагинов включается отдельно.

## Updates / Обновления

Open ⋯ → Updates → Plugins → Details for a package with a declared source. Enable plugin previews under Automatic checks and save settings to see pre-releases. Installation remains manual; explicitly enable an updated package. Official Network and Clipboard use public JSON feeds. Packages without a declared source are updated from a file.

«⋯ → Обновления → Плагины → Подробнее» открывает проверку и действия с версиями пакета. Для предварительных версий включите соответствующий канал в «Автопроверке» и сохраните настройки. Установка ручная; обновлённый пакет включается явно. Официальные Network и Clipboard используют публичные JSON-манифесты; пакеты без источника обновляются из файла.

Clipboard history is local and unencrypted; do not record secrets. The canonical stable package is ClipboardPlugin 0.5.6; older experimental packages are not recommended for new installations.

История ClipboardPlugin локальная и не зашифрована; не записывайте секреты. Основной стабильный пакет — ClipboardPlugin 0.5.6; старые экспериментальные пакеты не рекомендуются для новых установок.

[Update documentation / Обновления](github-updates.md) · [API v1](plugin-architecture.md)
