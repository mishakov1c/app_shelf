# AppShelf

[![Stable release](https://img.shields.io/github/v/release/mishakov1c/app_shelf)](https://github.com/mishakov1c/app_shelf/releases/latest)
[![Windows CI](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

[English documentation](README.en.md) · [Мониторинг сборок](BUILD_STATUS.md)

AppShelf — панель быстрого запуска приложений и сайтов для Windows (C# / WPF). Объединяет ярлыки, группы, напоминания, «Подборки», погоду и дополнительные инструменты в одном окне; поддерживает работу из системного трея.

<img src="Assets/AppShelf.png" alt="AppShelf" width="96">

**Рабочее пространство Windows, которое можно настроить под себя.**

[**Скачать стабильную версию**](https://github.com/mishakov1c/app_shelf/releases/latest) · [Все выпуски и беты](https://github.com/mishakov1c/app_shelf/releases) · [Документация](docs/user-guide.md)

Windows 10/11 · .NET Framework 4.8 · [GPL-3.0-only](LICENSE)

## Возможности

| | |
| --- | --- |
| **Приложения, сайты и папки** | Плитки, группы, быстрый поиск, перетаскивание и запуск. |
| **Свободное полотно** | Настраиваемое размещение, индивидуальные раскладки мониторов и адаптация окна. |
| **Оформление** | Тёмный интерфейс, пользовательские фоны, прозрачность и масштаб плиток. |
| **Напоминания и таймеры** | Повторения, тихие часы, отложенные уведомления, таймер и Pomodoro. |
| **Подборки** | Списки покупок, вишлисты, книги, игры и собственные шаблоны; обложки, теги и JSON-обмен. |
| **Погода** | Недельный прогноз с MET Norway или Open-Meteo. |
| **Плагины** | Отдельные пакеты, собственные инструменты, виджеты и индикаторы. |
| **Данные и обновления** | Локальные настройки, выборочные ZIP-копии, опциональные фоновые проверки обновлений. |

## Начало работы

1. Скачайте `AppShelf.exe` из [последнего стабильного релиза](https://github.com/mishakov1c/app_shelf/releases/latest).
2. Запустите в Windows 10/11 с .NET Framework 4.8.
3. Добавьте ярлыки, папки или сайты через «+ Добавить» либо перетаскиванием.
4. Настройте группы, оформление и нижнюю панель.

Настройки хранятся отдельно от EXE в `%APPDATA%\AppShelf`. Для обновления откройте «⋯ → Обновления»: вкладки AppShelf, «Плагины» и «Автопроверка». «О программе» содержит сведения об установленной версии и лицензии. Предварительные каналы ядра и плагинов включаются отдельно; установка всегда выполняется вручную. Начиная с 2.26.0 доступны русский и английский интерфейс, а также выбор языка Windows. Смена языка требует полного перезапуска; пользовательские данные не переводятся.

## Горячие клавиши

| Сочетание | Действие |
| --- | --- |
| Ctrl+O | Добавить приложение |
| Ctrl+F | Поиск |
| Ctrl+Alt+Space | Показать или скрыть AppShelf |

Полностью завершить приложение можно через «Выход» в системном трее.

## Плагины

| Плагин | Назначение | Статус |
| --- | --- | --- |
| [NetworkPlugin](https://github.com/mishakov1c/app_shelf_network) | Сетевые проверки и диагностика | [Скачать](https://github.com/mishakov1c/app_shelf_network/releases) |
| [ClipboardPlugin](https://github.com/mishakov1c/app_shelf_clipboard) | История буфера обмена | [Предварительные выпуски](https://github.com/mishakov1c/app_shelf_clipboard/releases); стабильной версии пока нет |
| Notes / Stocks | Примеры API, котировки демонстрационные | [Демонстрационные пакеты](https://github.com/mishakov1c/app_shelf/releases/latest) |

Откройте «⋯ → Менеджер плагинов», установите доверенный `.asplugin` и явно включите его. Плагины работают с правами пользователя, не в песочнице. История ClipboardPlugin локальная и не зашифрована; не записывайте секреты.

[Каталог плагинов и установка](docs/plugins.md) · [Архитектура и API](docs/plugin-architecture.md)

## Документация и разработка

| Документ | Описание |
| --- | --- |
| [Руководство пользователя](docs/user-guide.md) | Настройки, данные, резервное копирование и ограничения |
| [Обновления](docs/github-updates.md) | Каналы, проверка и установка |
| [Подборки JSON](docs/collections-json.md) | Формат обмена |
| [Архитектура плагинов](docs/plugin-architecture.md) | API v1, пакеты и жизненный цикл |
| [CHANGELOG](CHANGELOG.md) | История версий |
| [ROADMAP](ROADMAP.md) | Планы и приоритеты |
| [CONTRIBUTING](CONTRIBUTING.md) | Сборка, тесты и предложения |

```cmd
git clone https://github.com/mishakov1c/app_shelf.git
cd app_shelf
Build-AppShelf.cmd --no-start --no-pause
```

GitHub Actions выполняет Windows-сборку; релизные сценарии требуют полной регрессии и проверки EXE и пакетов перед публикацией. Обычная сборка использует .NET Framework; альтернативная self-contained публикация требует .NET 8 SDK.

## Приватность и лицензия

Основные данные локальные. Погодные сервисы, получение иконок сайтов и проверка обновлений могут обращаться к сети. Резервные ZIP-архивы не зашифрованы; не публикуйте рабочие данные и логи с персональными путями.

Исходный код распространяется под [GPL-3.0-only](LICENSE). [Уведомления о сторонних данных](docs/THIRD-PARTY-NOTICES.md).

[Сообщить об ошибке](https://github.com/mishakov1c/app_shelf/issues/new/choose) · [Предложить функцию](https://github.com/mishakov1c/app_shelf/issues/new/choose)
