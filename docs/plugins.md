# AppShelf plugins / Плагины AppShelf

[README RU](../README.md) · [README EN](../README.en.md)

| Plugin | Purpose / Назначение | Distribution / Распространение |
| --- | --- | --- |
| [NetworkPlugin](https://github.com/mishakov1c/app_shelf_network) | Network checks, diagnostics / Сетевые проверки и диагностика | [Independent releases](https://github.com/mishakov1c/app_shelf_network/releases) |
| [ClipboardPlugin](https://github.com/mishakov1c/app_shelf_clipboard) | Clipboard history / История буфера | In development / В разработке; no release |
| Notes | API example / Пример API | [AppShelf demo packages](https://github.com/mishakov1c/app_shelf/releases/latest) |
| Stocks | API example with simulated quotes / Пример API с демонстрационными котировками | [AppShelf demo packages](https://github.com/mishakov1c/app_shelf/releases/latest) |

## Installation / Установка

1. Download an `.asplugin` package from a trusted source. / Скачайте пакет из доверенного источника.
2. Open Settings → Plugins → Manage plugins, install the package and review its source and capabilities. / Откройте «Настройки → Плагины → Управление плагинами», установите пакет и проверьте его источник и возможности.
3. Explicitly enable the plugin. / Явно включите плагин.
4. Add the desired indicators or widgets if the plugin supports them. / Добавьте нужные индикаторы или виджеты, если они поддерживаются.

Plugins are separate processes, not a security sandbox. They run with your Windows user privileges. Plugin data backup is opt-in. / Плагины работают в отдельных процессах с правами пользователя, не в песочнице. Резервирование данных плагинов включается отдельно.

For development, see [API v1](plugin-architecture.md).
