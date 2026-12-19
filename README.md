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

## Что нового в [2.36.0](https://github.com/mishakov1c/app_shelf/releases/tag/2.36.0)

В режиме свободного размещения откройте меню заголовка группы и выберите **Привязка группы → По вертикали → Снизу**. При нажатии F11 группа сохранит отступ от нижней панели, если хватает места. Для правого нижнего угла дополнительно выберите **По горизонтали → Справа**.

В быстрых настройках можно выбрать **Общая раскладка** или **Своя для этого экрана**. При переключении индивидуальная раскладка сохраняется. Существующие группы останутся на прежних местах, пока вы не зададите привязки.

[Все изменения](CHANGELOG.md) · [Планы и ограничения](ROADMAP.md)

## Возможности

| | |
| --- | --- |
| **Приложения, сайты и папки** | Плитки, группы, быстрый поиск, перетаскивание и запуск. |
| **Свободное полотно** | Настраиваемое размещение, индивидуальные раскладки мониторов и адаптация окна. |
| **Оформление** | Тёмный интерфейс, пользовательские фоны, прозрачность и масштаб плиток. |
| **Напоминания и таймеры** | Повторения, тихие часы, отложенные уведомления, таймер, Помодоро и Табата. |
| **Личные списки** | Количество, ручная сортировка и отметки без интернета. Для обмена между своими устройствами через Облако Mail.ru нужен совместимый [PocketHub](https://github.com/mishakov1c/PocketHub/releases). Обмен между разными аккаунтами пока недоступен. |
| **Дневник тренировок** | Повторы и вес для каждого подхода, история и прогресс. |
| **Облачный обмен (бета)** | [Настройка облака](docs/cloud-connection.md) для напоминаний и дневника: Облако Mail.ru, WebDAV и <img src="Assets/YandexDisk.png" alt="" width="24"> Яндекс Диск. |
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
| F11 | Войти в полноэкранный режим или выйти из него |
| Esc | Закрыть поиск и сбросить фильтр |
| Ctrl+Alt+Space | Показать или скрыть AppShelf |

Полностью завершить приложение можно через «Выход» в системном трее.

## Плагины

Устанавливайте только нужные инструменты. Все перечисленные ниже основные плагины бесплатны, имеют открытый исходный код и распространяются отдельными пакетами `.asplugin`.

| Плагин / исходный код | Назначение | Скачать пакет |
| --- | --- | --- |
| [Мой день (MyDayPlugin)](https://github.com/mishakov1c/app_shelf_myday) | Дела на сегодня: создание, выполнение, перенос, пропуск и восстановление; индикатор оставшихся дел. | [Стабильная 0.1.5](https://github.com/mishakov1c/app_shelf_myday/releases/download/v0.1.5/MyDayPlugin-0.1.5.asplugin) · [Все версии](https://github.com/mishakov1c/app_shelf_myday/releases) |
| [Буфер обмена (ClipboardPlugin)](https://github.com/mishakov1c/app_shelf_clipboard) | Локальная история текста и изображений, поиск, избранное, закрепление и быстрая вставка; Windows x64. | [Стабильная 0.5.6](https://github.com/mishakov1c/app_shelf_clipboard/releases/download/v0.5.6/ClipboardPlugin-0.5.6.asplugin) · [Все версии](https://github.com/mishakov1c/app_shelf_clipboard/releases) |
| [Сеть (NetworkPlugin)](https://github.com/mishakov1c/app_shelf_network) | Проверки доступности, задержки и диагностика сети; в Preview также VPN/TUN, страна выхода и внешний IP. | [Стабильная 1.0.3](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.0.3/NetworkPlugin-1.0.3.asplugin) · [Preview 1.2.1](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.2.1/NetworkPlugin-1.2.1.asplugin) · [Все версии](https://github.com/mishakov1c/app_shelf_network/releases) |

Демонстрационные пакеты Notes / Stocks — [примеры API в выпусках AppShelf](https://github.com/mishakov1c/app_shelf/releases/latest); котировки в Stocks имитируются.

Скачайте нужный `.asplugin`, откройте «⋯ → Менеджер плагинов», установите доверенный пакет и явно включите его. При необходимости добавьте его индикатор на нижнюю панель. Последующие обновления доступны в центре обновлений AppShelf. Предварительные версии — отдельный необязательный канал.

Плагины работают с правами пользователя, не в песочнице. История ClipboardPlugin локальная и не зашифрована; не записывайте секреты.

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

Исходный код распространяется под [GPL-3.0-only](LICENSE). [Уведомления о сторонних данных и иконках Lucide](docs/THIRD-PARTY-NOTICES.md).

[Сообщить об ошибке](https://github.com/mishakov1c/app_shelf/issues/new/choose) · [Предложить функцию](https://github.com/mishakov1c/app_shelf/issues/new/choose)
