# AppShelf plugins / Плагины AppShelf

[README RU](../README.md) · [README EN](../README.en.md)

| Plugin | Purpose / Назначение | Distribution / Распространение |
| --- | --- | --- |
| [NetworkPlugin](https://github.com/mishakov1c/app_shelf_network) | Network checks, diagnostics / Сетевые проверки и диагностика | [Independent releases](https://github.com/mishakov1c/app_shelf_network/releases) |
| [ClipboardPlugin](https://github.com/mishakov1c/app_shelf_clipboard) | Clipboard history / История буфера | [Pre-releases / Предварительные выпуски](https://github.com/mishakov1c/app_shelf_clipboard/releases); no stable release / стабильной версии пока нет |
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

Clipboard history is local and unencrypted; do not record secrets. The experimental Rust Preview has a separate ID and data. Do not enable both simultaneously.

История ClipboardPlugin локальная и не зашифрована; не записывайте секреты. Экспериментальный Rust Preview имеет отдельный ID и данные. Не включайте обе версии одновременно.

[Update documentation / Обновления](github-updates.md) · [API v1](plugin-architecture.md)
