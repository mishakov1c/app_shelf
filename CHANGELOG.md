# История изменений

Проект использует версионирование `MAJOR.MINOR.PATCH`. История версий приложения в этом CHANGELOG начинается с 2.6.1. Git-история нового чистого репозитория начинается с переноса исходников 2.19.0: прежние коммиты и обсуждения PR остались в приватном архивном репозитории и не реконструируются.


## [2.36.0-beta.14] — 2026-12-17

### Русский
- Дневник тренировок: повторы и необязательный вес теперь редактируются для каждого подхода. При добавлении подставляется вес предыдущего подхода. Доступны запятая и точка, до трёх знаков после разделителя. Повторение сохраняет каждый вес, а удаление подхода не сдвигает вес на соседний.
- «Прогресс»: график максимального веса по дням, рекорд за всё время с датой и объём по упражнению за тренировку и за 30 дней. Подходы без веса учитываются только в повторах.
- Существующий дневник v1 не конвертируется. Перед первой записью поверх непустой истории сохраняется её точная локальная копия. Для совместной проверки обмена установите PocketHub 0.50.0-beta.23.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- The workout diary now edits reps and optional weight per set. Adding a set suggests the previous weight. Use a comma or a dot and up to three decimal places. Repeat keeps each weight; removing a set keeps the rest paired correctly.
- Progress includes daily peak loads, a dated all-time record and exercise volume per session and over 30 days. Unweighted sets count towards reps only.
- The v1 journal needs no conversion. An exact local snapshot precedes the first write to existing history. For paired testing install PocketHub 0.50.0-beta.23.
- Compact and Mini mode icons now use original Lucide vector contours: reminders (`bell`), timers (`timer`), music (`music`), collections (`folder-plus`), workout journal (`dumbbell`), window drag (`grip-vertical`), pinning (`pin`/`pin-off`), more menu (`ellipsis`), main mode (`maximize-2`), hide to tray (`minus`), and music controls (`skip-back`, `play`, `pause`, `skip-forward`). Added `cloud` and `arrow-up-right` for indicators and navigation.
- Shared WPF `Geometry`/`Path` resources use one 24×24 grid, stroke width 2, and rounded caps and joins; icons are monochrome and follow light and dark themes. Tool hit targets are at least 32×32 DIP and window buttons at least 24×24 DIP.
- Hover and press show a soft rounded surface instead of a bright fill; active pinning and keyboard focus remain distinct, and disabled buttons are muted. Added Lucide (ISC) and Feather (MIT) license notices.
- Button functionality, element composition and order, mode switching, rectangular window contours, data and synchronization are unchanged.

## [2.36.0-beta.12] — 2026-12-17

### Русский
- Основной, компактный и мини-режимы теперь взаимоисключающие. Переключение доступно в меню «Вид» основного окна, в меню значка в трее и в меню управления компактным или мини-окном; текущий режим отмечен. При перезапуске и восстановлении из трея открывается последний выбранный режим.
- Компактный и мини-режимы используют обычные прямоугольные непрозрачные окна без внешнего скругления. Положение, размеры, тема, состав, порядок и закрепление сохраняются для каждого режима независимо; при смене мониторов окно возвращается в доступную область.
- Настройки прежнего отдельного виджета переходят в компактный режим без потери данных. Если раньше одновременно были открыты основное окно и виджет, при первом запуске выбирается основной режим, а настройки компактного режима сохраняются. Миграция повторяемая.
- Переключение режимов не перезапускает фоновые службы, таймеры, музыку, напоминания и плагины: все режимы используют общее состояние приложения.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Main, Compact and Mini modes are now mutually exclusive. Switch from the main window's View menu, the tray icon menu, or the floating window's management menu; the current mode is checked. Restart and restore from the tray open the last selected mode.
- Compact and Mini modes use ordinary rectangular, opaque windows without outer corner rounding. Position, size, theme, composition, order and pinning are saved independently; monitor changes keep the window inside the available area.
- Former separate-widget settings become Compact-mode settings without data loss. If the main window and widget were both open, the first launch selects Main mode and keeps Compact settings. Migration is repeatable.
- Switching modes does not restart background services, timers, music, reminders or plugins: every mode shares the same application state.

## [2.36.0-beta.11] — 2026-12-16

### Русский
- Убрали Acrylic из основного, мини- и компактного режимов. Компактный и мини-режимы снова используют обычный фон своей темы.
- Сохранили исходные обои и их автоматическую смену, обычную непрозрачность панелей, режимы окон и настройки. Старые параметры Acrylic больше не применяются.
- Кнопки, включая «Добавить», сохраняют читаемость при наведении и нажатии. Фокус с клавиатуры лучше виден, напоминания подсвечиваются всей строкой, а подсказки и меню плавающих окон следуют их теме.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Removed Acrylic from Main, Mini and Compact modes. The two floating windows now use their normal theme backgrounds.
- Kept unmodified wallpapers and rotation, standard panel opacity, window modes, and existing preferences. Previous Acrylic settings no longer apply.
- Buttons, including Add, stay readable on hover and press. Keyboard focus is clearer, reminder hover covers the whole row, and floating tooltips and menus follow their own window theme.

## [2.36.0-beta.10] — 2026-12-16

### Русский
- В дневнике тренировок можно удалить любой подход через меню ячейки или Ctrl+Shift+Delete. Остальные подходы этой строки сдвигаются, а после удаления единственного подхода исчезает пустая строка в черновике. История меняется только после сохранения.
- У отжиманий, подтягиваний и приседаний одинаковые стандартные идентификаторы на ПК и телефоне. Свои упражнения с одинаковым названием могут оставаться разными.
- Справочник дневника позволяет явно связать два сохранённых представления одного упражнения. Тренировки, подходы, веса и даты не меняются; до изменения сохраняется локальная копия.
- Прогресс учитывает подтверждённые связи, а спорные варианты сохраняет отдельно до решения.
- Для ручной проверки новых связей между ПК и телефоном нужна совместимая бета PocketHub.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- In Workout Journal, right-click a set or press Ctrl+Shift+Delete to remove it. Remaining sets shift in that row only; removing its last set removes the empty draft row. History changes only after saving.
- Push-ups, pull-ups and squats use the same standard exercise identities on PC and phone. Custom exercises can stay independent even when their labels match.
- Explicitly link duplicate entries through the workout catalog. Original workouts, sets, loads and dates stay intact, with a local recovery copy.
- Progress follows confirmed links. Competing links remain separate until resolved.
- Testing new exercise links between PC and phone requires a compatible PocketHub beta.

## [2.36.0-beta.9] — 2026-12-16

### Русский
- Сработавшие, но не выполненные напоминания идут перед будущими. История и расписания остаются прежними.
- Экспериментальный быстрый сигнал через ntfy удалён. Обычный облачный обмен продолжает работать.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Fired but unfinished reminders precede upcoming reminders. History and schedules are unchanged.
- Removed the experimental ntfy wake. Normal cloud sync remains available.

## [2.36.0-beta.8] — 2026-12-16

### Русский
- В главном окне теперь размываются только обои, и под панелями, и в свободном пространстве между ними.
- Панели, кнопки, надписи и значки остаются чёткими. Плотность оттенка панелей и силу размытия обоев можно изменить отдельно в настройках главного окна.
- Выбранные обои и настройки сохраняются при обновлении. Мини- и компактный режимы не менялись.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- In the main window, only the wallpaper is blurred, continuously beneath panels and through the gaps between them.
- Panels, buttons, text and icons stay sharp. Adjust panel tint and wallpaper blur independently in the main-window settings.
- The selected wallpaper and saved appearance settings are kept on upgrade. Mini and Compact modes are unchanged.

## [2.36.0-beta.7] — 2026-12-16

### Русский
- Основной и мини-режимы переключаются через «Вид» и трей. Компактный режим открывается и закрывается отдельно. Режим и расположение каждого окна сохраняются на этом ПК.
- F11 или «Вид → Полноэкранный режим» разворачивает главное окно на текущий монитор без принудительного закрепления. Повторное нажатие восстанавливает рамку, положение, размеры и прежнюю максимизацию.
- Для панелей, групп и виджетов главного окна можно включить Acrylic и настроить плотность и размытие. Случайный фон умеет брать уже добавленные изображения из коллекции AppShelf.
- У мини- и компактного режима разные настройки оттенка. Размытие задаёт Windows; если эффект недоступен, используется обычный фон.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Switch between Main and Mini modes from View or the tray. Compact mode opens and closes separately. The selected view and window positions are remembered on this PC.
- F11 or View → Fullscreen fills the current monitor without forcing the window on top. Toggle again to restore the frame, placement, size, and maximized state.
- Enable Acrylic and adjust tint and blur for the main window panels, groups and widgets. Random wallpaper can use the existing AppShelf collection without reimporting files.
- Mini and Compact modes have independent tint controls. Windows controls their blur; unsupported sessions use a solid background.

## [2.36.0-beta.6] — 2026-12-16

### Русский
- В «Вид» появились независимые мини- и компактный режимы. Они используют те же напоминания, погоду, таймеры и музыку, что основной режим.
- У каждого окна отдельный состав, порядок, тема и положение. Acrylic доступен там, где его позволяет Windows, иначе остаётся обычный фон.
- В «Внешний вид → Фон главного окна» можно сохранить статический фон или случайно менять его при запуске и по интервалу. Источник: локальная папка или свой список JPG/PNG. Есть предпросмотр и команда «Следующий фон»; недоступные изображения пропускаются. Старые настройки сохраняются.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- The View menu now offers Mini and resizable Compact modes. Both share reminders, weather, timer and music state with Main mode.
- Each has its own layout, order, theme and position. Acrylic falls back to a solid background where Windows does not support it.
- Appearance → Main window background now offers a static wallpaper, a random image on startup, or timed rotation. Choose a local folder or a list of JPG/PNG files, preview without saving, or use Next background. Unavailable images are skipped and existing settings stay intact.

## [2.36.0-beta.5] — 2026-12-16

### Русский
- В компактном виджете напоминаний название и время помещаются в одну строку. Полное название доступно в подсказке.
- AppShelf может отправить совместимой бете PocketHub зашифрованный сигнал через ntfy после успешной записи напоминаний в облако. Сигнал выключен по умолчанию, требует отдельной привязки и не содержит данных напоминаний. Обычный обмен продолжает работать без него.
- Обновление поверх beta.4 и совместимость формата сигнала проверяются на синтетическом профиле. Доставку с выключенным экраном после настройки нужно проверить на своём телефоне.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Compact reminder widget rows keep the title and time on a single line. Hover to read the full title.
- AppShelf can wake a compatible PocketHub beta through ntfy after successfully uploading reminder changes. Encrypted wake is off by default, requires explicit pairing and contains no reminder data. Normal cloud sync still works without it.
- Updates from beta.4 and signal interoperability are checked with synthetic fixtures. After pairing, test screen-off delivery on your phone.

## [2.36.0-beta.4] — 2026-12-15

### Русский
- Компактный список «Сегодня» и боковой календарь недели. Из выбранного дня можно добавить напоминание, перенести или пропустить одно срабатывание, не меняя серию.
- Виджет напоминаний компактнее: закреплённая шапка с прогрессом и быстрое добавление. Индикатор нижней панели показывает краткую сводку и ближайшее напоминание.
- Первое подключение и управление текущим облаком теперь в отдельных компактных окнах. «Проверить подключение» проверяет только чтение, отдельно от обмена.
- Яндекс Диск поддерживает вход через браузер с зарегистрированным публичным Client ID. Прежние подключения и токены сохранены.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Today uses a compact list and Week has a side calendar. Add a reminder to the selected day, or move or skip a single occurrence without changing its series.
- The Reminders widget has a pinned progress header and quick add. The footer indicator shows a short summary and the next reminder.
- Cloud setup and management now have compact, separate dialogs. Check connection only tests read access; it does not run sync.
- Yandex Disk supports browser sign-in with a registered public Client ID. Existing connections and legacy tokens remain compatible.

## [2.36.0-beta.3] — 2026-12-15

### Русский
- В «Настройки → Синхронизация» для облака Mail.ru теперь достаточно имени папки, например AppShelf. Существующая папка и сохранённый пароль не меняются.
- Кнопка «Создать пароль приложения» открывает официальную страницу Mail.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- For Mail.ru Cloud in Settings → Sync, enter a folder name such as AppShelf. Existing connections keep their folder and saved password.
- Create an app password opens the official Mail page.

## [2.36.0-beta.2] — 2026-12-15

### Русский
- На вкладке «Неделя» выберите день в полосе из семи дат. Кольца и счётчики показывают прогресс за каждый день.
- Просроченное дело можно перенести на выбранные дату и время. У повтора меняется только одно срабатывание.
- В меню «Добавить → Встроенный виджет» появились «Напоминания»: дела на сегодня, прогресс, просроченные дела и быстрое добавление.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Select a day in the seven-day strip on the Week tab. Rings and counters show each day’s progress.
- Move an overdue task to a new date and time. For a recurring reminder, only that occurrence moves.
- Add → Built-in widget now includes Reminders, with today’s unfinished tasks, progress, an overdue count and quick add.

## [2.36.0-beta.1] — 2026-12-15

### Русский
- Облачный обмен напоминаниями и дневником тренировок теперь на странице «Настройки → Синхронизация». Подключение к облаку и отдельные переключатели сохраняются при обновлении.
- В окне «Напоминания» появились вкладки «Сегодня» и «Неделя»: можно отметить задачи и увидеть процент выполнения.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Manage cloud sync for reminders and the workout journal in Settings → Sync. Updates preserve the cloud connection and each module’s setting.
- Reminders now has Today and Week tabs for checking off tasks and seeing completion progress.

## [2.35.0] — 2026-12-15

### Русский
- Дневник тренировок: повтор предыдущей тренировки, отдых между подходами и вкладка «Прогресс». Обмен с PocketHub 0.50.0-beta.12 или новее через личное облако включается отдельно. Перед первым изменением непустого дневника из облака сохраняется локальная копия.
- Повторяющиеся напоминания отмечены двумя стрелками. Действия над отдельными срабатываниями синхронизируются с совместимым PocketHub.
- Обычный таймер, Помодоро и Табата доступны как виджеты. В окне таймера кольцо, цифры и кнопки масштабируются вместе; в Табате можно назвать упражнения в раундах.
- Управление музыкой Windows доступно с панели и в трёх вариантах виджета. Фон виджетов регулируется отдельно от текста; в заголовке погоды отображается населённый пункт.
- Если синхронизация включена, удаление тренировки передаётся на другие устройства. Перед обновлением рекомендуем сделать резервную копию.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Workout Journal can repeat a previous session, record rest between sets and show progress. Enable sync with PocketHub 0.50.0-beta.12 or later through your personal cloud separately. AppShelf keeps a local copy before the first cloud change to a nonempty journal.
- Recurring reminders show a repeat icon. Actions on individual occurrences sync with a compatible PocketHub version.
- Countdown, Pomodoro and Tabata are available as widgets. In the timer window, the ring, digits and controls scale together; Tabata supports named rounds.
- Control Windows playback from the bottom panel or one of three Music widgets. Widget backgrounds can be adjusted without fading the text; the Weather heading shows the location.
- When sync is on, deleting a workout also removes it from other devices. Back up your data before updating.

## [2.34.1-beta.16] — 2026-12-14

### Русский
- В «Дневнике тренировок» откройте «Обмен → Подключить», чтобы синхронизировать записи с PocketHub 0.50.0-beta.12 через выбранное облако. По умолчанию обмен выключен.
- Перед первым изменением непустого дневника из облака AppShelf сохранит копию на ПК. Введённые отдельно тренировки останутся разными записями. При включённом обмене удаление передаётся на другие устройства.
- При увеличении окна таймеров кольцо, цифры, подписи и кнопки растут вместе. Это работает в обычном таймере, Табате и Помодоро.
- Две стрелки перед временем напоминания означают, что оно повторяется. Наведите на них курсор, чтобы увидеть расписание.
- Встроенный виджет «Гифка» убран. Остальные виджеты и сам GIF-файл сохраняются.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Open Workout Journal → Sync → Connect to sync your history with PocketHub 0.50.0-beta.12 through your selected cloud. Sync is off by default.
- AppShelf keeps a local copy before the first cloud change to a nonempty journal. Separately entered workouts remain distinct. When sync is on, deleting a workout also removes it from other devices.
- The ring, digits, labels and buttons scale together as you enlarge the timer window. This works in Countdown, Tabata and Pomodoro.
- Two arrows before the reminder time indicate a repeating reminder. Hover over the arrows to see its schedule.
- The built-in GIF widget has been removed. Other widgets and the original GIF file are preserved.

## [2.34.1-beta.15] — 2026-12-14

### Русский
- В Табате и Помодоро оставшееся время видно на кольце. Окно таймеров можно развернуть и вернуть к прежнему размеру. У каждого таймера своя иконка.
- В «Добавить → Встроенный виджет» появились «Обычный таймер», «Помодоро» и «Табата». С карточки можно запустить, приостановить или сбросить тот же таймер, что открыт в окне.
- В Дневнике тренировок можно записать отдых между подходами, например 1:30. При повторе тренировки он копируется. На вкладке «Прогресс» видны результаты за 30 дней.
- В заголовке Погоды теперь название населённого пункта. Узкая карточка использует свободную высоту группы. Если виджет один, рядом с названием группы больше нет счётчика.
- Виджет «Гифка» показывает выбранный на компьютере GIF. В меню правой кнопки можно поставить анимацию на паузу, заменить файл или забыть выбор.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Tabata and Pomodoro show time remaining on a ring. You can maximize the timer window and restore its previous size. Each timer has its own icon.
- Add → Built-in widget now includes Countdown, Pomodoro and Tabata. Start, pause or reset the same timer from its card or the timer window.
- Record rest between sets in the workout journal, for example 1:30. Repeating a workout copies this value. The Progress tab shows the last 30 days.
- Weather uses the location as its heading. A narrow card makes use of spare group height. Groups with a single widget no longer show an extra count.
- The GIF widget displays a local GIF. Right-click it to pause playback, replace the file or clear the selection.

## [2.34.1-beta.14] — 2026-12-14

### Русский
- В «Добавить → Встроенный виджет» появились три варианта: «Музыка — строка», «Музыка — карточка» и «Музыка — с обложкой». Можно разместить по одному каждого вида. Прежняя «Музыка» останется на своём месте как карточка.
- В строке кнопки находятся справа от названия и исполнителя, а при нехватке места переходят вниз. В карточке они расположены под треком. Полное название можно посмотреть в подсказке.
- Если проигрыватель передаёт обложку в Windows, виджет показывает её рядом с треком. Без обложки он выглядит как обычная карточка. Все три варианта управляют одним активным источником.
- Включить управление можно в «Настройки → Внешний вид → Панели → Управление музыкой Windows».

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Add → Built-in widget now offers Music — row, Music — card and Music — with artwork. Add one of each if you like. Your existing Music widget stays in place as a card.
- The row puts playback controls to the right of the title and artist, moving them below when space is tight. The card centers the controls below the track. Hover over the title to read it in full.
- The artwork widget uses the cover supplied by the player through Windows. It looks like a regular card when no cover is available. All three layouts control the same active source.
- Enable controls under Settings → Appearance → Panels → Windows media controls.

## [2.34.1-beta.13] — 2026-12-14

### Русский
- Название трека и кнопки управления музыкой доступны на нижней панели и в виджете «Музыка». Включите «Настройки → Внешний вид → Панели → Управление музыкой Windows». Виджет добавляется отдельно через «Добавить → Встроенный виджет».
- Ползунок непрозрачности панелей теперь меняет и фон виджетов. Текст и значки остаются чёткими.
- Щёлкните правой кнопкой по виджету «Погода», чтобы открыть прогноз на неделю, обновить данные, сменить город или источник прогноза.
- Новый логотип AppShelf виден в окне приложения, в трее и на значке EXE.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- See the current track and control playback from the bottom panel or the Music widget. Turn on Settings → Appearance → Panels → Windows media controls. Add the widget separately via Add → Built-in widget.
- The panel opacity slider now adjusts widget backgrounds too. Text and icons stay sharp.
- Right-click the Weather widget to see the weekly forecast, refresh data, change the city or switch weather providers.
- The app window, system tray and EXE icon now use the new AppShelf logo.

## [2.34.1-beta.12] — 2026-12-14

### Русский
- «Дневник тренировок» по умолчанию выключен. Включите его в «Настройки → Встроенные модули», сохраните настройки и откройте «… → Дневник тренировок».
- Введите название упражнения или выберите его из истории. Для каждого подхода есть отдельная ячейка повторов. Вес в килограммах указывать необязательно.
- «Повторить прошлую» копирует упражнения, повторы и вес в черновик на сегодня. Исходная тренировка не меняется. В истории можно исправить или удалить запись.
- Записи хранятся только на этом ПК. Отключение модуля их не удаляет. Синхронизации с PocketHub и резервного копирования дневника в AppShelf пока нет.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Workout Journal is off by default. Enable it in Settings → Built-in modules, save your settings, then open … → Workout Journal.
- Enter an exercise name or choose one from your history. Each set has its own cell for repetitions. Weight in kilograms is optional.
- Repeat last workout copies exercises, repetitions and weights into a draft for today without changing the original. You can edit or delete saved workouts in History.
- Entries stay on this PC even if you disable the module. PocketHub sync and AppShelf backups do not include the journal yet.

## [2.34.1-beta.11] — 2026-12-14

### Русский
- В «Таймеры → Табата → Упражнения» введите, например, «Приседания» и «Отжимания», затем нажмите «Повторить последовательность». Заполнятся только пустые раунды.
- Список упражнений подстраивается под высоту окна. Управление таймером и сохранение пресетов остаются под рукой, пока вы прокручиваете список.
- При включённой группировке приложений выберите «Добавить → Встроенный виджет → Погода». У карточки четыре размера. Нажмите «Прогноз», чтобы открыть подробности.
- В окне обновлений двуязычные списки изменений теперь показываются на языке AppShelf. Старые заметки без отдельных языковых разделов остались как есть.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- In Timers → Tabata → Exercises, enter Squats and Push-ups, then choose Repeat sequence. Only blank rounds are filled in.
- The exercise list adapts to the window height. Timer controls and preset actions stay in reach while you scroll through the list.
- With application grouping enabled, choose Add → Built-in widget → Weather. The card supports four sizes. Choose Forecast for more details.
- The update center now shows bilingual release notes in the language selected in AppShelf. Earlier notes without separate language sections remain unchanged.

## [2.34.1-beta.10] — 2026-12-14

### Русский
- Откройте «Таймеры → Табата → Упражнения» и задайте названия раундов. Например, первый раунд — «Приседания», второй — «Отжимания».
- Во время работы таймер показывает текущее упражнение, на отдыхе — подсказку «Далее». Между циклами она показывает первое упражнение следующего цикла.
- Нажмите «Сохранить интервалы» или сохраните названия в пресете. Старые пресеты работают как раньше, а поля без названий можно оставить пустыми.
- Изменения не затронут уже начатую тренировку, даже на паузе. Прежде чем убрать раунды с названиями, AppShelf попросит подтверждение.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Open Timers → Tabata → Exercises to name each round. For example, enter Squats for the first round and Push-ups for the second.
- The timer shows the current exercise during work and a Next hint during rest. Between cycles, the hint shows the first exercise of the next cycle.
- Choose Save intervals or save the names in a preset. Existing presets still work, and any round can be left unnamed.
- Edits do not affect a workout already in progress, even when paused. AppShelf asks before removing rounds that have exercise names.

## [2.34.1-beta.9] — 2026-12-14

- Убраны длинные линии под верхней и над нижней панелью. Рамки поиска и кнопок сохранены.
- Выровнены отступы над и под индикаторами нижней панели, включая индикаторы плагинов. Высота индикаторов не изменилась.

## [2.34.1-beta.8] — 2026-12-14

- Бегунок «Непрозрачность панелей, поиска и кнопок» теперь меняет подложку кликабельных индикаторов плагинов. Настройка сохраняется, когда индикатор обновляет данные.
- Текст и значки не тускнеют. Формат данных и правила синхронизации не менялись.

## [2.34.1-beta.7] — 2026-12-14

- Тот же бегунок в «Настройки → Внешний вид → Панели» теперь регулирует фон поиска, кнопок и нижних индикаторов, включая плагинные. Подложка не исчезает полностью, а текст, курсор и значки не тускнеют.
- «Разрешить конфликты» становится доступной после завершения обмена, если есть нерешённые конфликты. Переоткрывать окно синхронизации не нужно.
- Формат облака и данных не изменился. Для обмена по-прежнему нужен PocketHub 0.50.0-beta.5 или новее.

## [2.34.1-beta.6] — 2026-12-14

- В «Настройки → Внешний вид → Панели» один ползунок меняет непрозрачность фона обеих панелей. Верхняя панель использует прежнее значение нижней. Поиск, кнопки и индикаторы остаются чёткими.
- Если вы оставили удалённую в облаке серию только на этом ПК, она остаётся локальной после правок в AppShelf, изменений через плагин и повторного подключения облака. При отключении облака AppShelf очищает список его конфликтов и сохраняет сами напоминания.
- Если вы переименовали напоминание на ПК, а на другом устройстве изменили расписание, можно принять новое расписание и сохранить местное название. Раньше приложение могло повторно отклонять решение как устаревшее.
- При подключённой синхронизации AppShelf блокирует импорт напоминаний из JSON и замену напоминаний из ZIP. Это защищает от случайного возврата удалённых записей. Восстановление отсутствующей или повреждённой базы остаётся доступным.
- Перед совместным обменом обновите PocketHub до 0.50.0-beta.5 или новее. Версия 0.50.0-beta.4 не поддерживает новые поля действий.

## [2.34.1-beta.5] — 2026-12-13

- Если отложить сегодняшнюю «Книгу» с 08:00 на 21:04, после обмена второе устройство покажет 21:04. Завтра напоминание снова появится в 08:00. Выполнение, перенос и пропуск тоже передаются.
- Перед первым обменом с новой версией AppShelf сохраняет копию базы. Если на двух устройствах одно срабатывание изменили по-разному, обмен не выбирает вариант молча: оба действия сохраняются, а в окне синхронизации появляется «Разрешить конфликты».
- Для конфликта показаны название напоминания, исходное время, местное и облачное действие с результатом, устройство и время обнаружения. Кнопки «Оставить мой вариант» и «Принять облачный вариант» отправляют решение всем устройствам; «Решить позже» ничего не меняет. Серия, расписание и история не удаляются.
- Если за время выбора запись изменилась, решение не применяется и показывается актуальный конфликт. Неразрешённый конфликт не блокирует остальные напоминания. Индикатор в настройках синхронизации остаётся без всплывающих уведомлений.
- Конфликт и выбранный вариант сохраняются после перезапуска; без сети разрешение недоступно и ничего не теряется.
- Каждое действие хранит ревизию-основу, из которой оно создано, и местное время автора. Обмен отличает последовательные изменения от независимых: ответ на известное действие применяется, две ветви от одной основы или равные счётчики разных устройств дают конфликт, даже если счётчик одной стороны больше. Время устройства не разрешает конфликты.
- Изменение расписания или удаление серии, которое затронуло бы незавершённые срабатывания, исключения или историю, тоже становится конфликтом. «Оставить местное» сохраняет расписание и историю и отправляет его другим устройствам; для удаления серия остаётся только на этом ПК. «Принять облачное» показывает последствия и применяет облачное расписание, сохраняя закрытую историю.
- В карточке конфликта показано время изменения обеих сторон (для старых записей — «время не указано»).
- Обновите все устройства до beta.5: прежние версии не понимают дополнительные поля действий.
- Решение конфликта не применяется, если фоновая синхронизация обновила запись: показывается актуальный конфликт. Действия для исходного слота принимаются и при сдвинутом курсоре серии, одноразовые напоминания находятся по серии, а конфликтующие записи больше не занимают очередь отправки.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Snoozing today's 08:00 reminder to 21:04 now shows 21:04 on the other device, and tomorrow returns to 08:00. Completion, moves and skips are transferred too.
- The first exchange still creates a verified database backup. When the same occurrence was changed on two devices, the exchange no longer picks a variant silently: both actions are kept and the sync window offers "Resolve conflicts".
- A conflict shows the reminder title, original time, local and cloud actions with their result, the other device and the detection time. "Keep mine" and "Accept cloud" send the decision to every device; "Decide later" changes nothing. The series, its schedule and history are never deleted.
- If the record changed while the dialog was open, the decision is refused and the current conflict is shown. An unresolved conflict does not block other reminders. The settings indicator stays quiet, without intrusive notifications.
- The conflict and the chosen variant survive an application restart; without a network the decision is unavailable and nothing is lost.
- Every action records the revision it was created from and the author's local time. The exchange distinguishes sequential edits from independent ones: a reply to a known action is applied, while two branches from one base or equal counters from different devices conflict even when one counter is higher. Device clocks never resolve conflicts.
- A schedule change or series deletion that would affect unfinished occurrences, exclusions or history is a conflict too. "Keep local" preserves and publishes the local schedule and history; for a deletion the series stays only on this PC. "Accept cloud" explains the consequences and applies the cloud schedule while keeping closed history.
- The conflict card shows the change time of both sides (legacy records show "time not recorded").
- Update every device to beta.5: older versions do not understand the additional action fields.
- A conflict decision is refused when a background sync refreshed the record, and the current conflict is shown. Actions for the original slot are accepted even after the series cursor moved, one-off reminders are located by their series, and conflicting rows no longer consume the upload queue.

## [2.34.1-beta.4] — 2026-12-13

- Звезда у серии синхронизируется независимо от названия, расписания и включения. До первого использования обновите все клиенты до beta.4: beta.3 отклонит расширенную запись.
- Пауза автоматического обмена в текущем профиле, время полного успеха, пять последних обезличенных ошибок.
- Отключение с подтверждением сохраняет локальные напоминания и удалённые файлы. Сначала отправьте накопленные изменения. Для другой папки заново проверьте предварительный просмотр.



## [2.34.1-beta.3] — 2026-12-13

- Автоматический обмен напоминаниями: изменения отправляются после короткой задержки, проверка облака при активном приложении — раз в минуту, в фоновом режиме — раз в 15 минут; повтор при восстановлении связи.
- Ручной и автоматический обмен используют единый контроллер; сетевые операции не удерживают локальную блокировку, устаревшие снимки не перезаписывают изменения облака.
- Компактные квадратные иконки редактирования, включения/выключения и удаления с подсказками; отдельные варианты Mail.ru, Nextcloud и WebDAV, понятный статус обмена.
- Независимые логические ревизии названия, расписания и явного включения; удаление окончательное. Сохранены локальные исключения и история, несовместимое изменение расписания не уничтожает незавершённое срабатывание.
- Старые облачные записи читаются без изменения; перед обменом обновите оба приложения до beta.3. Локальный Obsidian недоступен из GitHub-среды.

## [2.34.1-beta.2] — 2026-12-12

### Изменения
- Исправлена потеря локальных исключений при синхронизации: серии с `ExcludedSlots` передают название, расписание и явное включение/выключение, а сами исключения остаются локальными. Конфликтующее изменение расписания или удалённая серия с локальными срабатываниями не применяется: запись сохраняется, пользователь видит причину конфликта, независимые записи синхронизируются, ревизия конфликта не подтверждается до разрешения.
- Изменение расписания сохраняет закрытую историю срабатываний (выполненные и пропущенные записи). Конфликт создаётся только при незавершённом локальном срабатывании, потому что его действие относится к старому расписанию.
- AppShelf принимает стандартный WebDAV `propstat/status`, используемый Mail.ru Облаком и Nextcloud; локальный стенд выявил несовместимость старого разбора.
- Добавлен запуск с изолированным каталогом `--data-dir`: настройки, БД, журналы, резервные копии, плагины, кеш обновлений и временные данные не пересекаются с рабочим профилем. Тестовый экземпляр использует отдельный mutex, не регистрирует глобальную горячую клавишу и нативную COM-регистрацию, не меняет автозапуск и не устанавливает обновления. Резервные копии разрешены только внутри `<data-dir>\Backups`; внешние пути и junction/символические ссылки отклоняются при загрузке и сохранении настроек. Корневой каталог профиля проверяется отдельно: завершающие разделители нормализуются, а путь с junction или символической ссылкой отклоняется, чтобы два экземпляра не открыли один физический каталог с разными mutex.
- Подтверждён реальный первый обмен CI-сборки с локальным HTTPS WebDAV, повторная синхронизация не создаёт дублей, рабочий профиль не затронут; per-record конфликты и изоляция профиля покрыты регрессионными тестами.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Fixed loss of local occurrence exclusions: series with `ExcludedSlots` now sync title, schedule and explicit enablement while the exclusions stay local. A conflicting schedule change or a remote deletion with local occurrence actions is not applied: the record is preserved, the user sees the conflict reason, independent records still sync, and the conflicting revision stays unconfirmed until resolution.
- A schedule change now preserves closed occurrence history (completed and skipped rows). A conflict is reported only for an unfinished local occurrence, whose pending action belongs to the old schedule.
- AppShelf now accepts the standard WebDAV `propstat/status` used by Mail.ru Cloud and Nextcloud; the local lab exposed the old parser incompatibility.
- Added the isolated `--data-dir`: settings, database, logs, backups, plugins, update cache and temporary data do not overlap the normal profile. The test instance uses a separate mutex, does not register a global hotkey or native COM integration, leaves autostart unchanged and refuses self-updates. Backups are limited to `<data-dir>\Backups`; external paths and junctions/symlinks are rejected on load and save. The profile root itself is validated too: trailing separators are normalized and any junction or symbolic-link component is rejected, so two instances cannot open the same physical directory under different mutexes.
- Verified a real first exchange of the CI build with the local HTTPS WebDAV, repeated sync without duplicates, and no changes to the normal profile; per-record conflicts and profile isolation are covered by regression tests.

## [2.34.1-beta.1] — 2026-12-12

### Изменения
- Добавлена безопасная синхронизация напоминаний с PocketHub через личную папку WebDAV (Mail.ru Облако, Nextcloud, другой WebDAV) или Яндекс Диск. Собственный сервер и регистрация не используются.
- Перед первым объединением создаётся проверенная резервная копия базы и показывается предварительный просмотр: добавления на ПК, отправка в облако, удаления и конфликты. Без явного подтверждения живые данные не меняются.
- Добавлен выключатель напоминания, отдельный от выполнения, удаления и пропуска. Выключенное напоминание сохраняет расписание, не показывает уведомлений и синхронизируется как явное намерение.
- Синхронизируются название, расписание, включение/выключение и удаление. Повторный обмен без изменений не создаёт дублей; сбой или потеря соединения не удаляют локальные данные.
- Пароль приложения или токен хранится локально и защищён Windows DPAPI. Старые неактивные записи, отложенные разовые срабатывания, дочерние строки и исключения остаются на устройстве и не блокируют первый обмен.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Added safe reminder synchronization with PocketHub through a personal WebDAV folder (Mail.ru Cloud, Nextcloud, another WebDAV) or Yandex Disk. No developer server or registration is used.
- The first merge creates a verified database backup and shows a preview with local additions, uploads, remote deletions and conflicts. Live data does not change without explicit confirmation.
- Added an explicit reminder switch separate from completion, deletion and skip. A disabled reminder keeps its schedule, posts no notifications and synchronizes as user intent.
- Title, schedule, explicit enable/disable and deletion are synchronized. Repeating an exchange without changes creates no duplicates; failures and lost connections keep local data.
- The app password or token is stored locally and protected by Windows DPAPI. Ambiguous inactive rows, snoozed one-off occurrences, child rows and exclusions stay local and do not block the first merge.


## [2.34.0]

### Русский
- В окне «Таймеры» появилась Табата с подготовкой, интервалами работы и отдыха, раундами и циклами. Доступны встроенный пресет 20/10 × 8 и именованные пользовательские пресеты.
- Табата, Таймер и Помодоро работают независимо и отображаются в общем индикаторе. Вкладки можно переставлять перетаскиванием, их порядок сохраняется. Сигналы этапов различаются и учитывают Mute; итоговое уведомление открывает Табату. Отсчёт учитывает сон Windows, пропущенные сигналы не проигрываются.
- AppShelf проверяет плагины до возобновления фонового обмена после сна, даже если Windows присылает `Resume` с опозданием или не присылает его. Для отказавшего при пробуждении плагина предусмотрена одна попытка восстановления. Журнал фиксирует источник пробуждения, границы IPC-таймаута и решение о восстановлении.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Timers now includes Tabata with a warm-up, work and rest intervals, rounds, and cycles. Use the built-in 20/10 × 8 preset or save named presets.
- Tabata, Countdown, and Pomodoro run independently and share a footer indicator. Drag their tabs to change the saved order. Tabata plays distinct stage cues subject to Mute, and the completion notification opens its tab. Time spent in Windows sleep counts toward the workout; missed cues are not replayed.
- AppShelf checks plugins before resuming background requests after sleep, even if the Windows resume event is late or missing. A plugin that fails during wake gets one recovery attempt. The log records how wake was detected, IPC timeout timing, and the recovery decision.

## [2.34.0-beta.1] — 2026-12-08

### Русский
- Добавлена вкладка «Табата» в окне «Таймеры»: подготовка, интервалы работы и отдыха, раунды и циклы, прогресс, пауза, продолжение и сброс. Встроенный пресет 20/10 × 8 и именованные пользовательские пресеты.
- Табата работает независимо от обычного таймера и Помодоро. Общий индикатор показывает все активные таймеры и при одновременной работе Табаты с другим таймером предлагает выбрать вкладку.
- Порядок вкладок можно менять перетаскиванием за заголовки. Видна позиция вставки; порядок запоминается, выбранная вкладка и отсчёт сохраняются.
- После последнего рабочего интервала тренировка завершается сразу. Между циклами используется только отдельный межцикловый отдых. Время сна Windows учитывается в отсчёте; пропущенные сигналы не проигрываются.
- Различимые звуки начала работы, отдыха, нового цикла и финиша используют настройки звука обычного таймера и общий Mute. Только уведомление о финише открывает вкладку «Табата» по нажатию.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Added Tabata to Timers: preparation, work and rest intervals, rounds and cycles, progress, pause, resume and reset. Includes the built-in 20/10 × 8 preset and named user presets.
- Tabata runs independently of Countdown and Pomodoro. The shared footer shows all active timers and offers a tab picker when Tabata is active alongside another timer.
- Drag the tab headers to reorder them. An insertion marker shows the drop position; your order is saved without changing the selected tab or interrupting any timer.
- A workout ends immediately after its last work interval. Between cycles, only the dedicated cycle rest applies. Time spent in Windows sleep counts toward the workout; missed sounds are not replayed.
- Distinct work, rest, new-cycle and finish cues use Countdown sound preferences and global mute. The completion notification opens the Tabata tab when clicked.

## [2.33.2-beta.1] — 2026-12-08

### Русский
- Исправлена проверка плагинов после сна Windows при задержанном или отсутствующем `Resume`: фоновый обмен возобновляется после проверки, отказавшие при пробуждении плагины получают одну попытку восстановления.
- Диагностика дополнена источником пробуждения, дубликатами Resume, ID и временем IPC-запроса, состоянием плагина и решением о восстановлении.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Fixed plugin checks after Windows sleep when the resume event is late or missing. Background requests resume after the checks, and plugins that fail during wake get one recovery attempt.
- Diagnostics now record the wake source, duplicate resume events, IPC request ID and timing, plugin state, and recovery decisions.

## [2.33.1] — 2026-12-07

### Русский
- Устойчивость плагинов после сна Windows: дедлайны IPC считают только рабочее время, поэтому относительные таймеры, истёкшие во сне, больше не убивают живой плагин; после пробуждения допускается ограниченная пауза на замедленный ответ.
- После пробуждения ядро проверяет ранее запущенные плагины и делает одну ограниченную попытку автоматического восстановления при транзиентном отказе IPC. Восстанавливаются только включённые пользователем плагины; ошибки до сна, отключённые плагины и обновления не перезапускаются автоматически.
- Индикатор в состоянии «Ошибка» стал действием «Запустить»: показывает причину, запускает плагин по нажатию и открывает менеджер плагинов из контекстного меню. Повторные одновременные запуски блокируются, нижняя панель остаётся компактной.
- Диагностический журнал жизненного цикла плагинов `plugin-diagnostics.log` (ограничен 256 КиБ с одной предыдущей копией): время, ID/версия, PID, метод и длительность IPC, тип исключения, связь со сном, результат восстановления и ограниченные токены stderr без пользовательских данных. Штатные запросы не журналируются.
- Тексты ошибок локализованы для RU/EN. Основной сценарий проверен на реальном ноутбуке после сна: плагины работают, исходная ошибка не воспроизводится. Остальные сценарии покрыты автоматическими тестами.
- Совместимость с NetworkPlugin 1.2.4 и MyDayPlugin 0.2.3. Перед обновлением рекомендуется резервная копия.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Plugin resilience after Windows sleep: IPC deadlines count working time only, so relative timers that expired during sleep no longer kill a live plugin; a bounded post-wake grace covers a slow reply.
- After wake, the host checks previously running plugins and makes one bounded automatic recovery attempt for a transient IPC failure. Only user-enabled plugins are recovered; pre-sleep errors, disabled plugins and updates are never restarted automatically.
- The Error indicator is now a Start action: it shows the reason, starts the plugin on click and opens the plugin manager from its context menu. Concurrent starts are blocked and the footer stays compact.
- A bounded `plugin-diagnostics.log` (256 KiB plus one previous copy) records lifecycle events: time, ID/version, PID, IPC method and duration, exception type, sleep relation, recovery result and limited stderr exception tokens without user data. Routine requests are not logged.
- User-facing error messages are localized RU/EN. The main scenario was accepted on a real laptop after sleep: plugins keep working and the original failure is not reproduced. Other scenarios are covered by automated tests.
- NetworkPlugin 1.2.4 and MyDayPlugin 0.2.3 compatible. Backing up before updating is recommended.

## [2.33.1-beta.1] — 2026-12-07

### Русский
- Устойчивость плагинов после сна Windows: дедлайны IPC считают только рабочее время, поэтому относительные таймеры, истёкшие во сне, больше не убивают живой плагин; после пробуждения допускается ограниченная пауза на замедленный ответ.
- После пробуждения ядро проверяет ранее запущенные плагины и делает одну ограниченную попытку автоматического восстановления при транзиентном отказе IPC. Восстанавливаются только включённые пользователем плагины; ошибки до сна, отключённые плагины и обновления не перезапускаются автоматически.
- Индикатор в состоянии «Ошибка» стал действием «Запустить»: показывает причину, запускает плагин по нажатию и открывает менеджер плагинов из контекстного меню. Повторные одновременные запуски блокируются, нижняя панель остаётся компактной.
- Диагностический журнал жизненного цикла плагинов `plugin-diagnostics.log` (ограничен 256 КиБ с одной предыдущей копией): время, ID/версия, PID, метод и длительность IPC, тип исключения, связь со сном, результат восстановления и ограниченные токены stderr без пользовательских данных. Штатные запросы не журналируются.
- Тексты ошибок локализованы для RU/EN. Добавлены управляемые по времени тесты сна/пробуждения, медленного ответа, реального зависания, успешного и неуспешного восстановления, нескольких плагинов и циклов, отключённого плагина, ошибки до сна, сна во время обновления, ручного запуска, восстановления индикаторов, напоминаний и диагностического журнала.
- Совместимость с NetworkPlugin 1.2.4 и MyDayPlugin 0.2.3. Требуется ручная приёмка beta.1; стабильный выпуск не публикуется до неё. Перед обновлением рекомендуется резервная копия.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Plugin resilience after Windows sleep: IPC deadlines count working time only, so relative timers that expired during sleep no longer kill a live plugin; a bounded post-wake grace covers a slow reply.
- After wake, the host checks previously running plugins and makes one bounded automatic recovery attempt for a transient IPC failure. Only user-enabled plugins are recovered; pre-sleep errors, disabled plugins and updates are never restarted automatically.
- The Error indicator is now a Start action: it shows the reason, starts the plugin on click and opens the plugin manager from its context menu. Concurrent starts are blocked and the footer stays compact.
- A bounded `plugin-diagnostics.log` (256 KiB plus one previous copy) records lifecycle events: time, ID/version, PID, IPC method and duration, exception type, sleep relation, recovery result and limited stderr exception tokens without user data. Routine requests are not logged.
- User-facing error messages are localized RU/EN. Time-controlled tests cover sleep/wake, slow replies, real hangs, successful and failed recovery, multiple plugins and cycles, disabled plugins, pre-sleep errors, sleep during an update, manual start, indicator restoration, reminders and diagnostics.
- NetworkPlugin 1.2.4 and MyDayPlugin 0.2.3 compatible. Beta.1 requires desktop acceptance; no stable release before it. Backing up before updating is recommended.

## [2.33.0] — 2026-12-06

### Русский
- Единая система уведомлений: типизированные события с безопасной маршрутизацией клика, глобальный режим «Не беспокоить» на сеанс (кнопка в нижней панели и меню трея), звуковые профили с выбором, предпросмотром и громкостью, уведомления о новых плагинах каталога.
- Нативные уведомления Windows включены по умолчанию: постоянная идентичность AUMID/CLSID работающего приложения, переход к конкретному источнику. Для диагностики доступен `--legacy-notifications`; запуск завершённого приложения из старого уведомления не поддерживается.
- Одно окно «Таймеры» с вкладками обычного таймера и Помодоро и одним индикатором нижней панели. Отсчёты независимы; уведомления открывают соответствующую вкладку. Обычный таймер: ЧЧ:ММ:СС с клавиатурой, вставкой, стрелками, колесом и пресетами.
- Помодоро: числовые поля, пресеты, «Сброс этапа», «Следующий этап», «Начать заново» и явные состояния; сохранение интервалов не прерывает текущий отсчёт.
- Кнопки-стрелки полей времени переработаны: векторные шевроны, общая палитра AppShelf, удобная область нажатия, состояния наведения, нажатия, недоступности и акцентная рамка активного разряда. Блок интервалов Помодоро выделен в карточку с выровненными полями и компактным пояснением.
- Обновление плагина сохраняет пользовательское состояние «включён»: включённый плагин запускается автоматически, выключенные остаются выключенными, первая установка без изменений. При ошибке запуска — уведомление и доступный ручной запуск. Индикаторы при перезапуске показывают компактные статусы «Запуск…»/«Ошибка» с подробностями в подсказке и восстанавливают данные автоматически.
- Совместимость с NetworkPlugin 1.2.4 (стабильный). Бета-версии прошли ручную приёмку; полная автоматическая регрессия и релизный CI повторяют проверки перед публикацией. Перед обновлением рекомендуется резервная копия.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Unified notification system: typed events with safe click routing, session-wide Do not disturb (footer button and tray menu), sound profiles with selection, preview and volume, and notifications about new catalog plugins.
- Native Windows notifications are enabled by default with a durable AUMID/CLSID identity while the app is running and source-specific activation. Diagnostic `--legacy-notifications` is available; stale notifications cannot launch an exited app.
- A single Timers window with Countdown and Pomodoro tabs and one footer indicator. Both timers run independently; notifications select the corresponding tab. Countdown: HH:MM:SS with keyboard, paste, arrows, wheel and presets.
- Pomodoro: numeric fields, presets, Reset phase, Next phase, Restart cycle and explicit states; saving intervals does not interrupt the current countdown.
- Restyled time steppers: vector chevrons, the shared AppShelf palette, a comfortable hit area, hover, press, disabled and focused-part states. Pomodoro intervals moved into a separate card with aligned fields and a compact explanation.
- Plugin updates keep the user's enabled state: an enabled plugin starts automatically, disabled plugins stay disabled and first installs are unchanged. A failed start shows a notification and keeps manual start available. Footer indicators show compact Starting/Error states with details in the tooltip and restore live data automatically.
- NetworkPlugin 1.2.4 (stable) compatible. Beta versions passed desktop acceptance; full automated regression and release CI repeat validation before publication. Backing up before updating is recommended.

## [2.33.0-beta.3] — 2026-12-06

### Русский
- Кнопки увеличения и уменьшения полей времени переработаны: векторные шевроны вместо текстовых треугольников, единая палитра AppShelf, удобная область нажатия, состояния наведения, нажатия, недоступности и акцентная рамка активного разряда. Управление клавиатурой, мышью и колесом сохранено.
- Блок интервалов Помодоро выделен в отдельную карточку с подзаголовком «Интервалы, минуты», увеличенными отступами подписей «Работа», «Короткий», «Длинный», выровненными полями и компактным пояснением. Управление этапом и настройки интервалов визуально разделены; поведение таймеров и правила применения интервалов не изменились.
- Обновление плагина сохраняет пользовательское состояние «включён» отдельно от временной остановки для замены пакета. Включённый плагин запускается автоматически после успешного обновления; выключенные остаются выключенными, первая установка — без изменений. Ошибка запуска показывает уведомление, плагин остаётся доступен для ручного запуска; повторных экземпляров и автоматических перезапусков нет.
- Нижняя панель при остановке и перезапуске плагина показывает компактные статусы: «Запуск…» во время обновления, «Ошибка» с подробностями в подсказке. Актуальные данные индикаторов восстанавливаются автоматически; высота строки и вместимость панели не меняются, длинный текст недоступности в панель не выводится.
- Полная автоматическая регрессия: 31 скрипт, Countdown 45/45, Package6Ui 98/98, PluginPackages 166, PluginRuntime 92, StartupSound 56/56, аудит 36/36, UI218 26/26; совместимость NetworkPlugin подтверждена. Релизный CI повторяет проверки. Перед обновлением сохраните резервную копию; требуется ручная приёмка beta.3.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Restyled time steppers: vector chevrons instead of text triangles, the shared AppShelf palette, a comfortable hit area, distinct hover, press, disabled and focused-part states. Keyboard, mouse and wheel behavior is unchanged.
- Pomodoro intervals moved into a separate card with an "Intervals, minutes" caption, wider gaps above the Work, Short and Long labels, aligned fields and a compact explanation. Phase controls and interval settings are visually separated; timer behavior and interval rules are unchanged.
- Plugin updates keep the user's enabled state separately from the temporary stop for the package swap. An enabled plugin starts automatically after a successful update; disabled plugins stay disabled and first installs are unchanged. A failed start shows a notification and the plugin remains manually startable; no duplicate processes and no automatic retry loops.
- The footer shows compact states while a plugin is stopped or restarting: "Starting…" during updates and "Error" with details in the tooltip. Live indicator data is restored automatically; the row height and panel capacity are unchanged and long unavailability text never enters the strip.
- Full automated regression passed: 31 scripts, Countdown 45/45, Package6Ui 98/98, PluginPackages 166, PluginRuntime 92, StartupSound 56/56, independent audit 36/36 and UI218 26/26; NetworkPlugin compatibility verified. Release CI repeats validation. Back up before updating; beta.3 requires desktop acceptance.

## [2.33.0-beta.2] — 2026-12-05

### Русский
- Одно окно «Таймеры» с вкладками обычного таймера и Помодоро, один индикатор в нижней панели. Отсчёты независимы, переключение вкладок и закрытие окна не останавливают их. Переход из уведомления выбирает соответствующую вкладку.
- Обычный таймер: поле ЧЧ:ММ:СС, ввод и вставка с клавиатуры, стрелки и колесо мыши, быстрые интервалы 10 с/1/5/10/15/30 мин.
- Помодоро: числовые поля и пресеты, «Сброс этапа», «Следующий этап», «Начать заново» и явные состояния запуска, паузы и готовности. Сохранение интервалов обновляет незапущенный этап; текущий запущенный или приостановленный отсчёт сохраняется.
- Нативные уведомления Windows по умолчанию используют постоянную идентичность AUMID/CLSID работающего приложения. Для диагностики доступен `--legacy-notifications`; запуск завершённого приложения из старого уведомления не поддерживается. Проверка на ПК пользователя обязательна.
- Поддержка явного флага плагина для скрытия заголовка простого индикатора при наличии значения, для NetworkPlugin 1.2.4 Preview. Заголовок сохраняется в подсказке, доступности и меню переполнения; старые плагины совместимы.
- Полная автоматическая регрессия: 31 скрипт, Countdown 44/44, Package6Ui 97/97, StartupSound 56/56, аудит 36/36, UI218 26/26. Релизный CI повторяет проверки. Перед обновлением сохраните резервную копию; требуется ручная приёмка beta.2.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- A single Timers window with Countdown and Pomodoro tabs and one footer indicator. Both timers run independently when switching tabs or closing the window. Notifications select the corresponding tab.
- Countdown: HH:MM:SS editor with keyboard and paste input, arrow and mouse-wheel controls, quick presets of 10 sec/1/5/10/15/30 min.
- Pomodoro: numeric fields and presets, Reset phase, Next phase, Restart cycle and explicit ready, running and paused states. Saving intervals updates an idle phase and preserves a running or paused countdown.
- Native Windows notifications use a durable AUMID/CLSID identity by default while the app is running. Diagnostic `--legacy-notifications` is available; stale notifications cannot launch an exited app. Desktop acceptance is required.
- Supports an opt-in compact indicator title flag for NetworkPlugin 1.2.4 Preview. Titles remain available in tooltips, accessibility and overflow; existing plugins remain compatible.
- Full automated regression passed 31 scripts, Countdown 44/44, Package6Ui 97/97, StartupSound 56/56, independent audit 36/36 and UI218 26/26. Release CI repeats validation. Back up before updating; beta.2 requires desktop acceptance.


## [2.33.0-beta.1] — 2026-12-05

### Русский
- Единая служба уведомлений, типизированные действия, глобальный режим «Не беспокоить» на текущий сеанс, звуковые профили с выбором звука, предпросмотром и громкостью; уведомления о появлении новых плагинов.
- Экспериментальные системные уведомления Windows с переходом к конкретному источнику доступны только при запуске `AppShelf.exe --native-toast-trial`. Для проверки полностью завершите AppShelf через трей, затем запустите установленный EXE с этим аргументом. Обычный запуск сохраняет прежний транспорт NotifyIcon.
- Временная регистрация COM/AUMID принадлежит только пробному сеансу; при штатном завершении удаляются собственные ключи и история. Принудительное завершение может оставить временные ключи. Активация после выхода не запускает приложение. Постоянная идентичность и нативный транспорт по умолчанию не входят в бету.
- Полная регрессия предыдущего функционально идентичного коммита: 31 скрипт, StartupSound 55/55, Package6Ui 96/96, аудит 36/36; процессный тест устаревшей активации прошёл. Релизный CI повторно проверяет сборку и обновления. Ручная проверка реальной активации Windows остаётся обязательной. Перед обновлением сохраните резервную копию.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Unified notification service, typed actions, session-wide mute, sound profiles with sound selection, preview and volume, and notifications about newly available plugins.
- Experimental native Windows notifications with source-specific activation are opt-in via `AppShelf.exe --native-toast-trial`. Exit AppShelf via its tray menu before starting the installed EXE with this argument. Normal startup retains the legacy NotifyIcon transport.
- The COM/AUMID registration belongs to the trial session only; normal shutdown removes its own keys and history. Forced termination may leave temporary keys. Stale activation does not launch the application. Durable identity and default native delivery are excluded from this beta.
- The preceding functionally identical commit passed 31 regression scripts, StartupSound 55/55, Package6Ui 96/96 and independent audit 36/36, including the stale activation process test. Release CI repeats validation and update checks. Real Windows activation requires desktop acceptance. Back up before updating.


## [2.32.0] — 2026-12-04

### Русский
- В менеджере плагинов появился каталог официальных публичных плагинов: «Сеть», «Буфер обмена» и «Мой день». Поиск, описания RU/EN, состояние установки, выбор стабильных и предварительных версий, ссылки на репозитории.
- Каталог загружается по запросу; при отсутствии сети используются локальный кеш или встроенный список с явным уведомлением. Новые официальные записи можно добавлять без пересборки приложения.
- Скачивание и установка используют существующую проверку пакетов, идентификатора, совместимости и целостности. Новые плагины не включаются автоматически; обновления установленных плагинов выполняются прежним способом.
- Интерфейс: текстовые вкладки с подчёркиванием, компактные карточки и пиктограммы, подсказка поиска, контролы высотой 32 DIP, адаптивное размещение действий.
- Beta.2 прошла автоматическую регрессию и принята пользователем. Перед обновлением рекомендуется резервная копия. Новая система уведомлений, Mute, звуковые профили и новые виджеты не входят в этот выпуск.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Added an official public plugin catalog to the plugin manager: Network, Clipboard and My Day. Search, bilingual descriptions, installation status, stable/preview version selection and repository links.
- Catalog loads on demand, with explicit cached or bundled fallback when offline. New official entries can be added without rebuilding the application.
- Downloads and installations reuse existing package, identity, compatibility and integrity validation. Newly installed plugins are not enabled automatically; existing plugin updates retain their previous workflow.
- Underlined tabs, compact cards and icons, search placeholder, 32 DIP controls and adaptive action layout.
- Beta.2 passed automated regression and was accepted by the user. Back up before updating. New notification system, mute mode, sound profiles and new widgets are not included.

## [2.32.0-beta.2] — 2026-12-04

### Русский
- По замечаниям к первой бете переработан внешний вид менеджера: текстовые вкладки с подчёркиванием активной вкладки, компактные карточки каталога с пиктограммами, поиск с подсказкой.
- Поля и кнопки каталога высотой 32 DIP, промежутки между действиями 8 DIP; выбор версии и действия выровнены в одну строку, в узком окне кнопки переносятся ниже.
- Сохранены функции каталога из beta.1, правила проверки пакетов, скачивания, установки и обновлений. Полная автоматическая регрессия с проверками геометрии прошла; требуется ручная приёмка внешнего вида и функций каталога. Перед обновлением сохраните резервную копию.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Refined plugin manager following beta.1 feedback: underlined text tabs, compact catalog cards with icons and a search placeholder.
- Catalog controls are 32 DIP high with 8 DIP spacing between actions; the version selector and actions share a row, with actions moving below in narrow windows.
- Preserves beta.1 catalog functionality, validation, downloads, installation and updates. Automated regression including layout checks passed; visual and functional desktop acceptance remains required. Back up before updating.

## [2.32.0-beta.1] — 2026-12-04

### Русский
- В менеджере плагинов добавлена вкладка «Каталог»: Сеть, Буфер обмена, Мой день. Двуязычные описания, поиск, состояние установки, версии и переход к репозиторию.
- Официальный JSON загружается при открытии каталога; при недоступности источника используется сохранённый или встроенный список с явным уведомлением. Стабильные версии предпочтительны, Preview обозначены отдельно.
- Скачивание и явная установка через общий проверенный механизм пакетов, с проверкой идентификатора, совместимости и целостности. Новые плагины не включаются автоматически; установленные обновляются прежним способом.
- Полная автоматическая регрессия пройдена. Требуется ручная проверка онлайн-загрузки в приложении, скачивания и установки. Перед обновлением сохраните резервную копию. Новые виджеты не входят в выпуск.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Added a Catalog tab to the plugin manager: Network, Clipboard and My Day. Bilingual descriptions, search, installation status, release versions and repository links.
- Official JSON is fetched on catalog opening; cached or bundled entries are explicitly marked when the source is unavailable. Stable versions are preferred and previews clearly marked.
- Download and explicit installation reuse the existing validated package acquisition path with identity, compatibility and integrity checks. New plugins are not enabled automatically; existing plugins retain their update path.
- Automated regression passed. Desktop acceptance of live catalog loading, downloads and installation remains required. Back up before updating. New widgets are not included.

## [2.31.0] — 2026-12-04

### Русский
- Единая компактная однострочная нижняя панель с автоматическим расчётом вместимости. Кнопка «Ещё N» появляется при переполнении, скрытые индикаторы сохраняют порядок, текущие значения и команды и возвращаются при расширении окна.
- Удалены старые режимы, кнопка «Подробнее», строка состояния и её настройка; сокращены вертикальные отступы. Настройки прежних профилей мигрируют в новую панель.
- В меню переполнения отображаются актуальные значения индикаторов плагинов, включая страну выхода и показатели сети, без дополнительных запросов к плагинам. Недоступность не маскируется прежним значением.
- Сохранены изменения 2.30.0. Новые виджеты отложены. Перед обновлением рекомендуется резервная копия.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Single adaptive one-row footer with measured capacity and More N only when needed. Hidden indicators retain order, live values and actions and return when the window grows.
- Removed legacy modes, Details button and status row/settings; reduced vertical spacing. Existing profiles migrate their preferences.
- Overflow displays current plugin indicator values, including exit country and network metrics, without extra plugin requests. Unavailable indicators do not retain stale values.
- Includes all 2.30.0 fixes. New widgets are deferred. Back up before updating.

## [2.31.0-beta.1] — 2026-12-04

### Русский
- Единая компактная однострочная нижняя панель с автоматическим расчётом вместимости. Кнопка «Ещё N» появляется только при переполнении; скрытые индикаторы сохраняют команды и порядок и возвращаются при расширении окна.
- Удалены старые режимы, кнопка «Подробнее», строка состояния и соответствующая настройка; сокращены вертикальные отступы. Прежние настройки видимости и порядка мигрируют в новую панель.
- Включены все исправления стабильной 2.30.0, включая SQLite, историю и активацию окон плагинов. Новые виджеты не входят в выпуск. Перед обновлением сохраните резервную копию; требуется ручная приёмка панели.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Single adaptive one-row footer with measured capacity. More N appears only when needed; hidden indicators retain their actions and order and return as the window grows.
- Removed legacy modes, Details button and status row/settings; reduced vertical spacing. Existing visibility and order preferences migrate to the new panel.
- Includes all AppShelf 2.30.0 stable fixes, including SQLite history and plugin window activation. New widgets are deferred. Back up before updating; desktop footer acceptance is pending.

## [2.30.0] — 2026-12-04

### Русский
- SQLite по умолчанию с безопасной миграцией прежнего JSON, сохранением исходника и поддержкой резервного копирования/восстановления. История выполненных и пропущенных дел, учёт прошедших суток и API статистики для «Моего дня».
- Обновлены вкладки и действия окна напоминаний; удалён устаревший раздел сетевых настроек. Исправлена активация окон плагинов и дата перенесённых пропусков, в том числе накопленных записей.
- Перед обновлением сохраните резервную копию. Новая адаптивная нижняя панель и виджеты не входят в выпуск.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- SQLite by default with safe legacy JSON migration, preservation of the original file, backup and restore. Completed/skipped history, past-day reconciliation and MyDay statistics API.
- Updated reminder tabs and actions, removed obsolete Network settings section. Fixed plugin window activation and postponed skip dates, including existing history.
- Back up before updating. The adaptive footer and new widgets are not included.

## [2.30.0-beta.5] — 2026-12-04

### Русский
- Пропущенное перенесённое дело учитывается по исходному дню. Активные и выполненные дела сохраняют перенесённый срок. Исправление накопленной истории при запуске, без изменения идентификаторов и дублей; фактический срок сохраняется для восстановления.
- Полная регрессия SQLite, снимков API и восстановления прошла. Перед обновлением сохраните резервную копию. Ручная проверка ещё требуется.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Forward-moved skipped tasks are counted on their original day. Active and completed tasks retain their scheduled date. Existing skips are corrected on startup without duplicate IDs; postponed deadlines are retained for restore.
- Full regression passed, including SQLite history, API snapshots and restore. Back up before updating. Desktop verification pending.

## [2.30.0-beta.4] — 2026-12-04

### Русский
- Вторая попытка исправить открытие окон плагинов за ядром: после успешной интерактивной команды выполняется адресная активация окна проверенного процесса, только если ядро всё ещё владеет foreground. Неоднозначные кандидаты и отказ Windows не блокируют команду.
- Требуется ручная проверка окон «Сеть» и «Мой день». API и хранилище не менялись.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Second attempt to fix plugin windows opening behind AppShelf: after a successful interactive command, activate the validated process window only if the host still owns the foreground. Ambiguous candidates and Windows denial do not block the command.
- Desktop verification with Network and MyDay remains required. API and storage unchanged.

## [2.30.0-beta.3] — 2026-12-04

### Русский
- При явной команде пользователя ядро передаёт разрешение Windows на активацию окна проверенному процессу плагина, если ядро находится на переднем плане. Фоновые операции не запрашивают разрешение; отказ Windows не блокирует команду.
- Первый этап исправления открытия окон плагинов за ядром. Требуется ручная проверка «Сети» и «Моего дня», включая режим поверх остальных окон.
- API, SQLite и данные напоминаний не изменены. Перед обновлением сохраните резервную копию.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Hand off Windows foreground permission to the validated plugin process on interactive window, settings or widget commands while AppShelf owns the foreground. Background polling is unchanged; denial does not block the command.
- First attempt to address plugin windows opening behind AppShelf; desktop verification with Network and MyDay remains necessary, including always-on-top mode.
- Plugin API, SQLite and reminder data unchanged. Back up before updating.

## [2.30.0-beta.2] — 2026-12-03

### Русский
- Компактная верхняя панель напоминаний: вкладки «Активные» и «История» с подчёркиванием выбранного раздела вместо заблокированной кнопки, действия справа, компактная кнопка обновления с подсказкой.
- При узком окне действия переносятся ниже вкладок. Уменьшены лишние отступы; фильтр истории и все прежние операции сохранены.
- Удалён устаревший раздел «Сеть — плагин» из настроек ядра; управление через «Плагины». Старое направление навигации перенаправляется в «Плагины», миграция сетевых настроек сохранена.
- Хранилище SQLite, исторический API и правила напоминаний не изменены. Ручная визуальная приёмка требуется.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Compact reminders toolbar: underlined Active and History navigation instead of a disabled selected button, right-aligned actions and an icon refresh button with tooltip.
- Actions move below tabs in narrow windows. Reduced spacing, with existing history filters and operations preserved.
- Removed the redundant Network plugin section from core settings; manage it via Plugins. Legacy navigation redirects to Plugins; settings migration is preserved.
- SQLite storage, historical API and reminder rules unchanged. Desktop visual acceptance pending.

## [2.30.0-beta.1] — 2026-12-03

### Русский
- Напоминания и история разделены на вкладки; выполненные и пропущенные дела остаются в истории, без автоматического удаления. Фильтры и порционное отображение.
- Автоматический учёт незавершённых дел за прошедшие сутки и допустимых пропущенных срабатываний за время выключенного ПК. Сохраняются идентификаторы, известные сроки, причины пропуска и время выполнения; неполная старая история не выдаётся за достоверную.
- При штатном запуске используется системная SQLite без дополнительных DLL в поставке. Миграция сохраняет исходный JSON, действующая база становится источником истины. Переносимые JSON/ZIP, резервирование и транзакционное восстановление поддерживаются.
- Исторический API с отдельным разрешением плагина: статистика по дням, периодам и сериям, постраничное чтение, контроль ревизии и границы учёта. Интерфейс статистики MyDay 0.2.0 будет отдельным выпуском.
- **Перед обновлением сделайте резервную копию.** Не запускайте старый EXE на уже мигрировавшем профиле для обычной работы: прежний JSON не содержит новых изменений. Для возврата используйте подготовленный комплект передачи актуальных напоминаний старой версии и инструкцию из этого комплекта; сохраняйте копию профиля.
- Предрелизная полная регрессия 29/29, резервирование 70/70; 100 тыс. синтетических строк: запрос годовой статистики 16 мс, полная загрузка 1,61 с. Реальная пользовательская приёмка Windows 10/11, длительная нагрузка и проверка перехода на собственном профиле ещё не выполнены. Это бета, не стабильный выпуск.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Separate active reminders and history tabs; retain completed and skipped tasks without automatic deletion, with filters and incremental display.
- Account for unfinished tasks from past local days and eligible missed recurrence slots while the PC was offline. Preserve identities and known timestamps and reasons; incomplete legacy history is not represented as complete.
- Use system SQLite at normal startup without shipping additional DLLs. Preserve original JSON during migration; the activated database is authoritative. Portable JSON/ZIP backups and transactional restoration remain supported.
- Opt-in plugin history API with period, day and series statistics, paging, revisions and coverage boundaries. The MyDay 0.2.0 statistics UI is a separate release.
- **Back up before updating.** Do not resume normal work in an older EXE against a migrated profile: the original JSON lacks subsequent changes. For downgrade, export the current reminder handoff bundle and follow its instructions, retaining a profile backup.
- Pre-release full regression 29/29, backup 70/70; synthetic 100k rows: annual query 16 ms, full load 1.61 s. Real Windows 10/11 desktop acceptance, extended load and personal-profile transition testing remain pending. This is a beta, not a stable release.

## [2.29.0] — 2026-12-03

### Русский
- Перестановка встроенных и плагинных индикаторов нижней панели мышью и стрелками с подсветкой места вставки, сохранением порядка, отменой и сбросом; режим категорий сохраняет группировку.
- Удобный TimePicker напоминаний ядра: ввод и вставка ЧЧ:ММ, стрелки, колесо, быстрый выбор времени и относительные интервалы с переходом суток.
- Выделение значимых изменений недельного прогноза у обоих поставщиков: сводка, причины акцентов и отключаемая подсветка. Это эвристики, не официальные предупреждения.
- Центр обновлений: порядок «Проверить» → «Обновить» → «Скачать»; скачивание без установки сохранено.
- Ручная приёмка beta.2 подтверждена 03.12.2026; CI beta.2: 29/29 наборов, Package6Ui 97/97. Функциональный код сохранён без изменений; отдельная ручная проверка стабильного EXE ещё не проводилась. TimePicker MyDayPlugin — отдельный выпуск.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Reorder built-in and plugin footer indicators by mouse or arrows, with insertion preview, persistence, cancel and reset. Category layout retains grouping.
- Improved core reminder time picker: HH:mm entry and paste, arrows, mouse wheel, clock presets and relative intervals with date rollover.
- Highlight notable weekly forecast changes for both providers, with a summary, explanations and optional highlights. Forecast heuristics, not official warnings.
- Update center actions ordered Check → Update → Download; standalone downloads remain available.
- Beta.2 desktop acceptance confirmed on 2026-12-03; beta.2 CI passed 29/29 suites and 97/97 Package6Ui cases. No functional changes from the accepted beta; separate stable EXE desktop acceptance is pending. MyDayPlugin time picker is a separate release.

## [2.29.0-beta.2] — 2026-12-03

### Русский
- Исправлена маршрутизация Drag & Drop индикаторов нижней панели: главное окно обрабатывает их отдельно от плиток, групп и внешних файлов. Встроенные и плагинные карточки можно перемещать до или после другой карточки; отображается место вставки.
- В центре обновлений поменяны местами «Скачать» и «Установить», кнопка «Установить» переименована в «Обновить».
- Добавлен тест маршрутизируемых WPF-событий. Реальное перетаскивание мышью требует повторной ручной приёмки.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Fix footer indicator drag and drop by routing it separately from tiles, groups and external files; support before/after insertion and show an insertion marker.
- Swap the Download and Install buttons in the update center and rename Install to Update.
- Add a routed WPF event regression test. Native mouse drag still requires desktop acceptance.

## [2.29.0-beta.1] — 2026-12-03

### Русский
- Порядок встроенных и плагинных индикаторов нижней панели: перетаскивание и стрелки, сохранение по ID, отмена и сброс. Режим категорий сохраняет группировку.
- TimePicker напоминаний ядра: колесо мыши, вставка ЧЧ:ММ, быстрые часы и относительные интервалы с переходом суток.
- Недельный прогноз: сводка значимых дней и причины акцентов — температурные изменения, ощущаемая температура, вероятность осадков, возможная гололедица и порывы при наличии данных. Опция отключения в настройках погоды. Это эвристики, не официальные предупреждения.
- Одна общая предварительная версия; ручная приёмка требуется. Редактор MyDayPlugin обновляется отдельно.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Reorder built-in and plugin footer indicators using drag and drop or arrows, with persistent IDs, cancel and reset. Category layout retains grouping.
- Core reminder time picker: mouse wheel, HH:mm paste, clock presets and relative intervals with date rollover.
- Weekly forecast: notable day summary and explanations for temperature changes, apparent temperature, precipitation chance, possible icing and available gust values. Optional highlights; forecast heuristics, not official warnings.
- Combined preview; desktop acceptance pending. MyDayPlugin editor is updated separately.

## [2.28.0] — 2026-12-02

### Русский
- Расширен API напоминаний: двусторонняя синхронизация, постраничное чтение, проверка ревизий, создание, выполнение, восстановление, редактирование, перенос и настройка повторов.
- Добавлено отдельное состояние «Пропущено», не равное выполнению; пропуск одного срабатывания или оставшихся срабатываний серии до конца дня. Следующее расписание сохраняется; второй вариант предлагается только при наличии других незавершённых срабатываний.
- После успешного обновления плагина доступна кнопка «Включить». Автоматического включения нет.
- Для официального плагина «Мой день» исправлена проверка обновлений через публичный JSON-манифест.
- Ручная приёмка ядра 6/6 и совместимого MyDayPlugin 0.1.3 — 7/7; полная регрессия beta.5 пройдена. Длительные замеры ресурсов и отдельная проверка стабильного EXE остаются открытыми.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Extended reminder API with two-way synchronization, paginated reads, revision checks, creation, completion, restoration, editing, rescheduling and recurrence editing.
- Separate skipped state; skip one occurrence or remaining occurrences for today without altering future schedules. Offer the second action only when other unfinished occurrences exist.
- Explicit Enable button after a successful plugin update; no automatic activation.
- Fixed update discovery for the official My Day plugin via its public JSON manifest.
- Core desktop acceptance 6/6 and compatible MyDayPlugin 0.1.3 acceptance 7/7; beta.5 full regression passed. Extended resource measurements and separate stable EXE desktop testing remain open.

## [2.28.0-beta.5] — 2026-12-02

### Русский
- Уведомления: «Пропустить до конца дня» только при наличии других незавершённых срабатываний серии в текущий день; иначе одна кнопка «Пропустить». Состояние обновляется при изменении дел в других окнах.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Notifications: show Skip for rest of today only when other unfinished occurrences of the same series exist today. Otherwise show a single Skip button. Refresh options after task mutations.

## [2.28.0-beta.4] — 2026-12-02

### Русский
- Отдельное состояние «Пропущено»: пропуск не считается выполнением; можно восстановить дело.
- В существующем уведомлении можно пропустить срабатывание или незавершённые срабатывания серии текущего дня без изменения следующих дней.
- Расширен API напоминаний: отдельное поле skipped, необязательное объявление supportsSkip, атомарные операции skip и skipDay. Для корректного отображения пропущенных в «Моём дне» требуется MyDayPlugin 0.1.2 или новее.
- Предварительный выпуск, ручная приёмка ещё требуется.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Separate skipped reminder state and restoration; skipped tasks are not completed.
- Skip one occurrence or today's remaining occurrences of a recurring series in the existing notification, without changing future days.
- Reminder API adds skipped, optional supportsSkip and atomic skip/skipDay. MyDayPlugin 0.1.2 or newer is required to display skipped tasks correctly.
- Preview; desktop acceptance pending.

## [2.28.0-beta.3] — 2026-12-02

### Русский
- После успешного обновления плагина в центре обновлений появляется кнопка «Включить» и состояние установленной версии. После ручного включения кнопка исчезает.
- Автоматического включения нет. При отмене или скачивании без установки кнопка не появляется. При ошибке включения предусмотрен возврат в отключённое состояние.
- Добавлены проверки ручного включения, отмены и скачивания без установки; полная регрессия пройдена на коммите 7d02532.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- The update center offers an Enable button and updated status after successful plugin installation. The button disappears after explicit enablement.
- No automatic enablement. Canceled and download-only operations do not grant the shortcut. Activation failure attempts to restore the disabled state.
- Added tests for manual enablement, cancel and download-only operations; full regression passed on commit 7d02532.

## [2.28.0-beta.2] — 2026-12-02

### Русский
- Исправлена проверка обновлений официального плагина «Мой день»: публичный JSON-манифест, независимый кеш и отсутствие зависимости от ограничений GitHub REST API.
- Добавлены регрессионные проверки выбора предварительных версий и реального скачивания проверенного пакета.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Fix update discovery for the official My Day plugin: public JSON feed, independent cache and no dependency on GitHub REST API limits.
- Add regression coverage for preview selection and real verified package downloads.

## [2.28.0-beta.1] — 2026-12-02

### Русский
- Расширен API плагинов: добавлены функции чтения и изменения напоминаний с проверкой ревизий и постраничной синхронизацией.
- Добавлены операции создания, выполнения, восстановления, редактирования и переноса дел, а также редактирования расписания повторов.
- Добавлена поддержка всех срабатываний текущего дня и переноса отдельного срабатывания без изменения серии.
- Реализована двусторонняя синхронизация напоминаний между ядром и плагинами.
- Предварительный выпуск: ручная приёмка и длительные замеры ресурсов ещё не завершены.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Extended the plugin API with reminder read/write capabilities, revision validation and paginated synchronization.
- Added task creation, completion, restoration, editing and rescheduling, as well as recurrence schedule editing.
- Added support for all occurrences for today and rescheduling an individual occurrence without changing its series.
- Implemented two-way reminder synchronization between the host and plugins.
- Preview: desktop acceptance and extended resource measurements remain pending.

## [2.27.1] — 2026-12-02

### Русский
- Убраны встроенные фоны «Классический» и «Полночь» из галереи и настроек; сохранённые старые значения безопасно заменяются стандартными «Синими дугами».
- Удаление пользовательского фона через единственный пункт контекстного меню галереи с подтверждением; оригинал не удаляется. При удалении активного фона сначала сохраняется и применяется стандартный фон, при ошибке сохранения файл не удаляется.
- Галерея открывается со встроенными фонами без ожидания перечисления и декодирования пользовательских изображений. Миниатюры до 320 пикселей загружаются последовательно в фоне, результат отменённой загрузки отбрасывается. Без предварительной загрузки при старте AppShelf и без постоянного кеша миниатюр.
- Добавлены проверки удаления, отмены, ошибки сохранения, отзывчивости окна при заблокированном декодере, повторного открытия и замеры. CI и ручная приёмка беты 02.12.2026 пройдены. Стабильная версия содержит тот же функциональный код; отдельная ручная приёмка стабильного EXE не проводилась.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Retire Classic and Midnight from the gallery and settings; legacy selections safely fall back to Blue arcs.
- Delete custom backgrounds using the gallery's single context-menu action with confirmation. Original files are untouched. An active background is replaced by the saved default before deletion; a failed save leaves the file intact.
- Show built-in backgrounds immediately, enumerate and decode custom thumbnails sequentially in the background after first render. Cancel remaining work on close; no startup preload or persistent thumbnail cache.
- Added deletion, cancellation, failed save, blocked-decoder responsiveness, reopen and timing regressions. Beta CI and desktop acceptance passed on 2026-12-02. Stable contains the same functional code; the stable EXE has not been separately desktop-tested.

## [2.27.1-beta.1] — 2026-12-02

### Русский
- Убраны встроенные фоны «Классический» и «Полночь» из галереи и настроек; сохранённые старые значения безопасно заменяются стандартными «Синими дугами».
- Удаление пользовательского фона через единственный пункт контекстного меню галереи с подтверждением; оригинал не удаляется. При удалении активного фона сначала сохраняется и применяется стандартный фон, при ошибке сохранения файл не удаляется.
- Галерея открывается со встроенными фонами без ожидания перечисления и декодирования пользовательских изображений. Миниатюры до 320 пикселей загружаются последовательно в фоне, результат отменённой загрузки отбрасывается. Без предварительной загрузки при старте AppShelf и без постоянного кеша миниатюр.
- Добавлены проверки удаления, отмены, ошибки сохранения, отзывчивости окна при заблокированном декодере, повторного открытия и замеры. CI и ручная приёмка 02.12.2026 пройдены.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Retire Classic and Midnight from the gallery and settings; legacy selections safely fall back to Blue arcs.
- Delete custom backgrounds using the gallery's single context-menu action with confirmation. Original files are untouched. An active background is replaced by the saved default before deletion; a failed save leaves the file intact.
- Show built-in backgrounds immediately, enumerate and decode custom thumbnails sequentially in the background after first render. Cancel remaining work on close; no startup preload or persistent thumbnail cache.
- Added deletion, cancellation, failed save, blocked-decoder responsiveness, reopen and timing regressions. CI and desktop acceptance passed on 2026-12-02.

## [2.27.0] — 2026-12-01

### Русский
- Единый центр обновлений AppShelf и плагинов с разделами AppShelf, Плагины и Автопроверка. Компактные карточки, состояния отдельных источников, список изменений и согласованные действия проверки, скачивания и установки.
- Карточки состояния, автоматической проверки, уведомлений и предварительных версий; переключатели и компактный выбор периодичности.
- Публичные JSON-манифесты ядра, ClipboardPlugin и NetworkPlugin без GitHub REST API, независимые кеши и ограничения источников; сторонние GitHub-плагины сохраняют REST API.
- Ручная проверка, отдельное и повторное скачивание, подтверждённая переустановка той же версии плагина, проверка HTTPS, размера и SHA-256, защита от отката и сохранение резервных копий.
- Локализованные названия плагинов RU/EN, совместимость старых пакетов, необязательные поля nameRu/nameEn без изменения ID и API v1.
- Прямой пункт менеджера плагинов, «Обновления» выше «О программе», независимая настройка видимости строки состояния и подсказок.
- Ручная приёмка всех четырёх бет: 64/64; автоматическая регрессия beta.4 прошла. Стабильный выпуск использует тот же функциональный код, что и принятая beta.4.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Unified AppShelf and plugin update center with core, plugins and automatic checks tabs. Compact cards, per-source status, release notes and consistent check, download and install actions.
- Status, automatic checks, notifications and pre-release cards with compact switches and interval selector.
- Public JSON manifests for AppShelf, ClipboardPlugin and NetworkPlugin without GitHub REST API requests; independent source caches and cooldowns. Third-party GitHub plugins retain REST API support.
- Manual fresh checks, separate and repeat downloads, confirmed same-version plugin reinstall, HTTPS/size/SHA-256 verification, downgrade protection and existing backup safeguards.
- RU/EN plugin display names, legacy package compatibility and optional nameRu/nameEn fields without changing IDs or API v1.
- Direct Plugin manager entry, Updates above About, and optional status and hints row.
- All four beta desktop acceptance checklists passed (64/64); full beta.4 CI regression passed. The stable release uses the accepted beta.4 functional code.

## [2.27.0-beta.4] — 2026-12-01

### Русский
- Вкладка «Автопроверка» оформлена в едином стиле центра обновлений: отдельная карточка состояния, три смысловые группы, переключатели справа, компактный выбор периодичности.
- Состояние последней проверки, ошибки, отложенные уведомления и доступные обновления показаны без ложного статуса актуальности; технические пояснения перенесены в подсказки.
- Сохранены значения настроек, ручное сохранение, расписание, каналы и все защитные механизмы. Визуальная приёмка ожидается.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Automatic checks uses the same update center design: a status card, three settings groups, right-aligned switches and a compact interval selector.
- Accurate check status, errors, snoozed notifications and available updates; technical details in tooltips.
- Existing settings, explicit save, schedules, channels and safeguards are unchanged. Desktop visual acceptance pending.

## [2.27.0-beta.3] — 2026-12-01

### Русский
- Центр обновлений: компактная карточка AppShelf, отдельный блок списка изменений, единый стиль вкладок и кнопок.
- Карточки плагинов с иконками, версией, состоянием и компактной кнопкой «Подробнее» вместо растянутых кнопок.
- Статусы проверки отдельных источников; отсутствие проверки и ошибки не выдаются за актуальную версию. Напоминание показывается только при доступных обновлениях.
- Сохранены прежние проверка, скачивание, установка, выбор каналов и защитные механизмы. Ручная визуальная приёмка ожидается.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Update center: compact AppShelf card, separate release notes panel and consistent tabs and buttons.
- Plugin cards with icons, installed version, status and compact Details action.
- Per-source check status; unchecked and failed sources are not shown as up to date. Snooze appears only when updates are available.
- Existing checking, downloading, installation, channels and safeguards remain unchanged. Desktop visual acceptance pending.

## [2.27.0-beta.2] — 2026-12-01

### Русский
- Локализованные отображаемые имена плагинов в менеджере, центре обновлений, подтверждениях установки и удаления, выборе виджетов и уведомлениях.
- Необязательные поля манифеста nameRu и nameEn; старые пакеты AppShelf, Clipboard, Network и демонстрационные плагины получают отображаемые имена без переустановки.
- При отсутствии перевода используется английское имя; технический суффикс Plugin скрывается в отображаемом имени. ID, API v1, версии, файлы, источники обновлений и пользовательские данные не меняются.
- Окна и содержимое самих плагинов остаются ответственностью их процессов. Ручная приёмка второй беты ожидается.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Localized plugin display names in the manager, update center, install/remove confirmations, widget picker and notifications.
- Optional manifest nameRu and nameEn fields; existing Clipboard, Network and demo packages receive friendly names without reinstalling.
- English fallback for missing translations and technical Plugin suffix removal; package IDs, API v1, versions, files, update sources and user data are unchanged.
- Plugin-owned windows and content remain the responsibility of plugin processes. Desktop acceptance is pending.

## [2.27.0-beta.1] — 2026-12-01

### Русский
- Единый центр обновлений: AppShelf, плагины и автоматические проверки в одном окне; действия проверки, скачивания и установки сохраняют прежние защитные механизмы.
- В главном меню «Обновления» с иконкой выше «О программе»; отдельное окно обновления ядра удалено.
- Прямой пункт «Менеджер плагинов» вместо автоматически создаваемых каскадных команд. Команды доступны в менеджере.
- Настройка видимости строки состояния и подсказок в «Внешний вид → Нижняя панель», по умолчанию видима.
- Локализованные имена плагинов и ручная приёмка — следующие этапы 2.27.0.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Unified core, plugin and automatic update sections in a single window, preserving existing download/install safeguards.
- Updates with a glyph above About; separate core update window removed.
- Direct Plugin manager entry replaces automatic cascading commands; commands remain available in the manager.
- Optional status and hints row in Appearance → Bottom panel, visible by default.
- Localized plugin names and desktop acceptance remain follow-up work.

## [2.26.2-beta.2] — 2026-12-01

### Русский
- Ядро, ClipboardPlugin и NetworkPlugin получают метаданные из публичных JSON-манифестов без REST API, токенов и общего API cooldown. Сторонние GitHub-плагины сохраняют REST API.
- Раздельные кеши/ограничения источников; ошибки одного публичного источника не блокируют остальные. Стабильный/предварительный каналы, повторное скачивание, SHA-256, HTTPS, размер и защита от отката сохранены.
- Автоматическая публикация метаданных при релизе; проверка на рабочем ПК после CI.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Core, ClipboardPlugin and NetworkPlugin read public JSON release manifests without REST API calls or user tokens. Third-party GitHub plugins retain REST API support.
- Per-source public caches/cooldowns, independent checks, unchanged channel selection, repeat downloads and integrity/downgrade safeguards.
- Release workflows refresh public metadata; desktop acceptance remains pending.

## [2.26.2-beta.1] — 2026-12-01

### Русский
- Ручная проверка обновлений без автоматического кеша, проверенные кешированные результаты с датой и предупреждением при недоступном GitHub.
- Отдельное/повторное скачивание ядра и плагинов без установки; защита от параллельных операций, реальные лимиты GitHub, HTTPS/размер/SHA-256 и защита от отката сохранены.
- Явно подтверждённая переустановка той же версии плагина с сохранением данных и прежней резервной копии.
- Версии плагинов остаются числовыми `X.Y.Z`; предварительные выпуски определяются флагом GitHub Pre-release. Для следующего предварительного выпуска увеличивается числовая версия.
- Полная регрессия и публикация предварительного релиза выполняются GitHub Actions только после релизного коммита и push пользователя. Реальные сетевые ограничения и пользовательская приёмка не считаются пройденными.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English
- Manual fresh update checks with dated, verified cached metadata as an offline fallback.
- Separate/repeat downloads without installation; single-flight operations, real GitHub rate limits, HTTPS/size/SHA-256 checks and downgrade protection retained.
- Explicitly confirmed same-version plugin reinstall preserving data and existing backups.
- Plugin versions remain numeric X.Y.Z; GitHub's prerelease flag identifies previews. Subsequent plugin previews increment the numeric version.
- Full regression and prerelease publication run in GitHub Actions only for an explicit release commit pushed by the user. Live network and desktop acceptance remain unverified.

## [2.26.1] — 2026-12-01

### Русский

- Простые индикаторы плагинов: название и значение в одной строке с переносом при необходимости, точные повторы заголовка удалены из отображения. Подсказка сохраняет исходную информацию и действие.
- Погода без названия города в строке; город и источник доступны в подсказке и прогнозе. Состояние сохранённых данных и ошибки остаются видимыми.
- API v1, сложные виджеты, команды и настройки размещения сохранены. Скрытие строки подсказок — отдельная будущая задача.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English

- Simple plugin indicators place title and value in a wrapping row and remove exact repeated title prefixes. Tooltips preserve original information and action.
- Weather displays temperature, feels-like and condition; city and provider remain in details. Cached status and errors remain visible.
- API v1, complex widgets, actions and placements unchanged. Hiding the hints bar is separate.

## [2.26.0] — 2026-11-29

### Русский

- RU/EN: выбор языка в настройках (русский, английский, язык Windows). Применяется после полного выхода и повторного запуска; для существующих профилей сохраняется русский по умолчанию.
- Переведены интерфейс, настройки, меню и трей, нижняя панель, таймеры, напоминания, погода, подборки, резервные копии, обновления, менеджер плагинов и виджеты.
- Форматы пользовательских данных, ключи размеров окон и контракт API v1 сохранены. Эффективный язык передаётся плагинам через hello.locale; независимые плагины переводятся отдельно.
- Английский README, двуязычные встроенные заметки и автоматический аудит переводов. Бета прошла 27/27 тестовых скриптов; стабильный выпуск согласован пользователем. Отдельная ручная приёмка всех окон не подтверждена.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English

- Russian and English interface with a Windows-language option. Select the language in Settings and restart AppShelf completely. Existing profiles default to Russian.
- Localized menus, settings, tray, bottom panel, timers, reminders, weather, collections, backups, updates, plugin manager and host widgets.
- User data formats, window-size identities and API v1 remain compatible. Plugins receive the effective locale via hello.locale and provide their own translations.
- English documentation, bilingual embedded release notes and automated translation auditing. The beta passed all 27 regression scripts; stable promotion was approved. Separate manual acceptance of all windows has not been confirmed.

## [2.26.0-beta.1] — 2026-11-29

### Русский

- RU/EN: выбор языка в настройках (русский, английский, язык Windows). Применяется после полного выхода и повторного запуска; для существующих профилей сохраняется русский по умолчанию.
- Переведены интерфейс, настройки, меню и трей, нижняя панель, таймеры, напоминания, погода, подборки, резервные копии, обновления, менеджер плагинов и виджеты.
- Форматы пользовательских данных, ключи размеров окон и контракт API v1 сохранены. Эффективный язык передаётся плагинам через hello.locale; независимые плагины переводятся отдельно.
- Английский README, двуязычные встроенные заметки и автоматический аудит переводов. Это предварительный выпуск; требуется проверка на реальном рабочем ПК.

- Иконки компактного и мини-режимов заменены на оригинальные векторные контуры Lucide: напоминания (`bell`), таймеры (`timer`), музыка (`music`), подборки (`folder-plus`), дневник тренировок (`dumbbell`), перемещение окна (`grip-vertical`), закрепление (`pin`/`pin-off`), дополнительное меню (`ellipsis`), основной режим (`maximize-2`), скрытие в трей (`minus`), управление музыкой (`skip-back`, `play`, `pause`, `skip-forward`). Для индикаторов и переходов добавлены `cloud` и `arrow-up-right`.
- Общие ресурсы WPF `Geometry`/`Path` используют единую сетку 24×24, толщину линий 2 и скруглённые окончания и соединения; иконки монохромные и следуют светлой и тёмной темам. Области нажатия инструментов — не менее 32×32 DIP, кнопок окна — не менее 24×24 DIP.
- Наведение и нажатие показывают мягкую скруглённую подложку вместо яркой заливки; активное закрепление и клавиатурный фокус остаются различимыми, недоступные кнопки приглушены. Добавлены уведомления о лицензиях Lucide (ISC) и Feather (MIT).
- Функциональность кнопок, состав и порядок элементов, переключение режимов, прямоугольные контуры окон, данные и синхронизация не изменены.

### English

- Russian and English interface with a Windows-language option. Select the language in Settings and restart AppShelf completely. Existing profiles default to Russian.
- Localized menus, settings, tray, bottom panel, timers, reminders, weather, collections, backups, updates, plugin manager and host widgets.
- User data formats, window-size identities and API v1 remain compatible. Plugins receive the effective locale via hello.locale and provide their own translations.
- English documentation, bilingual embedded release notes and automated translation auditing. This is a pre-release; manual validation on a real Windows desktop is still required.

## [2.25.1] — 2026-11-29

- Индикатор «Обновления (N)» в нижней панели, только при наличии доступных обновлений; общий центр по нажатию, подсказка с версиями, компактный, подробный и категорийный режимы. После изменения состава плагинов выполняется повторная фоновая проверка при включённой настройке и с учётом паузы GitHub API.
- Windows CI и дополнительная регрессия PR #56 успешны: Package6Ui 92/92, BetaChannel 57/57, StartupSound 39/39; совместимость независимого сетевого плагина подтверждена. Ручная приёмка на рабочем ПК не проводилась. Список обновлений между запусками не сохраняется.

## [2.25.0] — 2026-11-29

- Автоматическая проверка обновлений AppShelf и установленных плагинов (#54): раздельное включение, периодичность, проверка после запуска, стабильные/предварительные каналы, общее уведомление и отложенное напоминание. Общий кэш и ограничение частоты GitHub API; скачивание и установка остаются ручными.
- Исправлена регрессия теста меню трея: команды имеют постоянные имена, тест выхода не зависит от порядка пунктов. Windows CI и дополнительная регрессия PR #55 успешны; BetaChannel 57/57, Package6Ui 91/91, StartupSound 39/39. Реальное отображение уведомлений на рабочем ПК отдельно не принималось.

## [2.24.4] — 2026-11-28

- Резервное копирование добровольное (#52): новые и ненастроенные профили выключены, действующие настройки сохранены. Отдельно управляются копии перед обновлением ядра и плагинов; ручной экспорт и восстановление доступны без выбранной общей папки. Внутренние страховочные механизмы не отключаются.

## [2.24.3] — 2026-11-27

- Исправлены лишние полосы прокрутки свободного полотна (#49). Каждая полоса появляется при фактическом переполнении, включая изменение размеров окна и перемещение групп. Пустая видимая область доступна для размещения; сохранённые координаты и индивидуальные раскладки не меняются.
- Встроенные и подключаемые индикаторы в одной строке нижней панели выровнены по высоте; ширина зависит от содержимого (#51). Общее меню доступно по правому клику на панели и по кнопке «⋯»; у индикаторов свои меню. Контракт плагинов API v1 не изменился.

## [2.24.2] — 2026-11-26

- Индивидуальные раскладки экранов (#47): «Быстрые настройки → Настроить раскладку для этого экрана» сохраняет текущую композицию отдельно по имени дисплея Windows, разрешению и эффективному DPI приложения. Переключение при переносе окна автоматическое, новые экраны используют общую раскладку до явной настройки.
- Индивидуальные раскладки позволяют перемещать группы приложений/виджетов и менять их размеры даже при уменьшении окна (с прокруткой). Сброс индивидуальной раскладки не меняет другие; общая раскладка остаётся fallback.
- Резервирование, выборочное восстановление геометрии приложений и виджетов, изменение шага сетки, переименование/удаление групп учитывают все сохранённые раскладки.

## [2.24.1] — 2026-11-26

- Исправлена слишком агрессивная адаптивная расстановка свободного полотна (#45). При горизонтальном переполнении сохраняются группы, которые помещаются в видимой области; остальные перемещаются в ближайшие свободные позиции без изменения размеров. Только если размещение не удалось, применяется прежняя вертикальная раскладка.
- Временные координаты не сохраняются и не редактируются; возврат к большому окну восстанавливает исходную композицию. Вертикальная прокрутка сама по себе не запускает адаптацию. Остальные три стратегии и самостоятельные плагины не изменены.

## [2.24.0] — 2026-11-26

Первый стабильный выпуск архитектуры плагинов и свободного полотна. Объединяет изменения четырёх бет 2.24.0. Пользовательская приёмка beta.4: 17/17, без замечаний. После приёмки исправлен дефект #44; новые функции не добавлены.

### Плагины
- Независимые пакеты .asplugin (API v1): установка, явное доверие, включение, отключение, отдельные процессы, команды, окна, настройки, уведомления и фоновая работа. Плагины не изолированы песочницей.
- Группы виджетов и индикаторы нижней панели; размещение через менеджер плагинов, единый клик по индикатору с одним действием.
- Ручное обновление пакетов из файла или GitHub Releases для манифестов с объявленным источником. Проверки размера, SHA-256, ID, версии, источника, совместимости и доверия; страховочная копия прежнего пакета. Автоматического каталога, фонового обновления и авторизации приватных репозиториев нет.
- NotesPlugin 1.0.1 и StocksPlugin 1.0.0 — демонстрационные пакеты, не встроены в EXE. Котировки имитируются.
- Встроенная диагностика сети заменена независимым [NetworkPlugin 1.0.0 Preview](https://github.com/mishakov1c/app_shelf_network/releases/tag/v1.0.0); при первом включении предлагается перенос прежних настроек. Happ выделен отдельно и не входит в публичную поставку. RDP остаётся в ядре.

### Свободное полотно
- Единственная раскладка групп приложений и виджетов: шаг сетки, перетаскивание, изменение размеров, проверка пересечений и сохранение геометрии.
- Четыре стратегии при уменьшении окна, без перезаписи исходной раскладки. Сохранены масштаб плиток и группировка. Старые раскладки мигрируют автоматически; доступен подтверждаемый сброс расположения.
- Исправлены свёрнутые группы, границы перемещения между мониторами и перестройка при перетаскивании за край.

### Резервирование и интерфейс
- Выбор состава ZIP: данные, напоминания, подборки, фоны, виджеты, EXE, пакеты и разрешённые данные плагинов. Выборочное восстановление; исполняемые файлы извлекаются отдельно без запуска и установки.
- Сохранены страховочные копии перед обновлением и восстановлением, восстановление прерванной замены пакета. Раздельные настройки плагинов в `plugins-settings.json`.
- Тёмное оформление выпадающих списков и прокрутки; раскрытие компактной нижней панели без повторных кнопок.
- Исправление #44 после приёмки beta.4: индикаторы плагинов используют свободное место общей строки подробной и компактной панели и переносятся при недостатке ширины. В режиме категорий остаётся отдельная область.

### Проверки и переход
- Beta.4: локальная приёмка агента, полный Windows CI, пользовательская приёмка 17/17. Проверена совместимость опубликованного NetworkPlugin и переход между реальными EXE 2.23.0 и beta.4. Проверка обновления опубликованного самостоятельного плагина через GitHub остаётся открытой; механизм проверен на тестовых пакетах. Реальный антипростой RDP и системное восстановление Happ не проверены.
- Перед обновлением сохраните полную резервную копию профиля. При возврате к 2.23.0 сохраните отдельную копию данных новой версии; старая версия не поддерживает плагины и свободное полотно.

## [2.24.0-beta.4] — 2026-11-26

Четвёртая бета 2.24.0: стабилизация ядра, без изменения стабильного канала и без новых версий самостоятельных плагинов.

### Свободное полотно
- Единственный режим размещения групп и виджетов. Старые профили и ZIP переносятся на полотно; сохранённая геометрия имеет приоритет. Старые поля сохранены для совместимости.
- Удалены переключатели прежних режимов и пять команд авторасстановки. В быстрых настройках оставлен сброс расположения групп с подтверждением.
- Исправлены лишняя высота свёрнутых групп, доступная область полотна при изменении размеров окна и перестройка групп при перетаскивании за край. Сохранены шаг сетки, масштаб плиток и четыре стратегии адаптации.

### Интерфейс
- Тёмные выпадающие списки автоматического резервирования.
- Подробная нижняя панель заменяет компактную без дублирования кнопок.
- Индикатор плагина с единственным действием открывает его обычным кликом по всей поверхности; многокомандные индикаторы сохраняют отдельные действия.

### Менеджер плагинов
- Добавление индикаторов и виджетов из менеджера.
- Ручная проверка GitHub Releases, выбор стабильного или предварительного выпуска, просмотр изменений, скачивание и проверка SHA-256 пакета. Проверяются ID, версия, источник и совместимость API; сохраняется прежний пакет и требуется подтверждение доверия.
- Для онлайн-обновления плагин должен объявлять источник в манифесте. Старые пакеты обновляются из файла. Фоновая проверка, автоматическая установка и приватная авторизация не включены. NetworkPlugin и HappPlugin выпускаются независимо.

### Приёмка
- Функциональный коммит `746c3300053508ea23e387dc101adb119dad27c0`: локальная приёмка и Windows CI успешны; проверен переход stable → beta → stable → beta на реальных EXE. Ручное перемещение между физическими мониторами с различным DPI и сквозное обновление опубликованного самостоятельного плагина остаются отдельными проверками.
- Перед обновлением сохраните резервную копию профиля. После beta.4 — только исправления подтверждённых дефектов до стабильного 2.24.0.

## [2.24.0-beta.3] — 2026-11-26

Третья бета 2.24.0. Стабильный канал не изменён.

### Независимые плагины
- [NetworkPlugin 1.0.0 Preview](https://github.com/mishakov1c/app_shelf_network/releases/tag/v1.0.0) устанавливается отдельно через менеджер плагинов. Встроенный сетевой монитор и диагностика удалены; сетевые индикаторы теперь размещаются в панели плагинов.
- При первом явном включении NetworkPlugin предлагается перенос прежних настроек и индикаторов. Существующие настройки плагина не перезаписываются; при отказе или ошибке исходные данные сохраняются.
- Happ вынесен в отдельный приватный плагин, не входит в публичные пакеты. RDP остаётся в ядре; прежняя категория «Сеть» называется RDP. Погода и таймеры не изменены.
- NotesPlugin и StocksPlugin остаются демонстрационными пакетами. Перед установкой доверяйте только известным источникам.

### Свободное полотно
- Исправлены перенос длинных заголовков, изменение размеров карточек по абсолютному перемещению указателя и захват мыши.

### Приёмка
- На предыдущем функционально идентичном коммите пройдены локальные проверки свободного полотна, релизного NetworkPlugin, восьми сценариев миграции, независимой сборки Happ и резервирования обоих пакетов. Реальный антипростой RDP и восстановление Happ с изменением сетевых настроек Windows не проверены.
- Перед обновлением сохраните резервную копию профиля. Для этой беты NetworkPlugin устанавливается отдельно; автоматического каталога плагинов пока нет.

## [2.24.0-beta.2] — 2026-11-26

Вторая бета 2.24.0. Прежние режимы размещения и стабильный канал остаются доступны.

### Свободное полотно
- Четвёртый режим размещения: общая сетка групп приложений и виджетов. Шаг 10, 20, 30 или 40 DIP, перемещение и изменение размеров групп с предпросмотром, проверкой пересечений и сохранением геометрии.
- При уменьшении окна: адаптивная расстановка (по умолчанию), масштабирование не ниже 75%, временное сворачивание групп с раскрытием по запросу или прокрутка. Временное отображение не меняет исходные координаты; редактировать геометрию можно в основной раскладке.
- Быстрые настройки → Расставить группы: вертикально, рядами, уплотнить, по левому/правому краю, сбросить расположение. После расстановки группы можно перемещать вручную.
- При первом переходе переносится доступная геометрия прежнего режима; при пересечениях группы получают свободные места. Три старых режима и их настройки сохраняются. Длинные заголовки групп на полотне переносятся на следующую строку.

### Данные и оформление
- Координаты полотна хранятся в `plugins-settings.json` отдельно от общих настроек. ZIP сохраняет геометрию; выборочное восстановление настроек приложений и виджетов не должно заменять невыбранную часть раскладки.
- Тёмные кнопки выбора состава резервной копии. Исправлен внешний вид окон NotesPlugin, новый пакет **NotesPlugin-1.0.1.asplugin** доступен отдельно; StocksPlugin остаётся 1.0.0.
- Сеть и Happ не изменены. API плагинов предварительный. Перед откатом сохраняйте копию профиля, включая расширенные настройки.

## [2.24.0-beta.1] — 2026-11-25

Первая публичная бета архитектуры плагинов. Стабильная версия 2.23.0 остаётся доступной. API плагинов предварительный, совместимость между бетами не гарантируется.

### Плагины
- Локальные пакеты `.asplugin` с проверкой структуры и версии API, явным подтверждением доверия и запуском в отдельных процессах. Плагины не изолированы песочницей: устанавливайте только доверенные пакеты.
- Менеджер плагинов: установка, включение, отключение, запуск, перезапуск, обновление и удаление с сохранением данных. Восстановление после прерванного обновления пакета.
- Команды, собственные окна, настройки, уведомления и фоновая работа плагинов.
- Демонстрационные пакеты **NotesPlugin-1.0.0.asplugin** («Заметки») и **StocksPlugin-1.0.0.asplugin** (виджеты с имитацией котировок, без реальных биржевых данных) доступны отдельно от AppShelf.exe. Онлайн-каталога пока нет.

### Виджеты и оформление
- Группы виджетов в свободной раскладке, четыре размера виджетов, перемещение мышью, сворачивание и автоматическое обновление видимых виджетов.
- Индикаторы плагинов в нижней панели, независимо от режима размещения групп.
- Независимая высота колонок свободной раскладки, компактные группы виджетов и единое тёмное оформление списков, выпадающих списков и полос прокрутки.

### Резервное копирование и совместимость
- Отдельный файл `plugins-settings.json` для раскладки виджетов, индикаторов и новых параметров резервирования. Общие настройки остаются в `apps.json`; прежние тестовые настройки переносятся при загрузке.
- Выбор состава ручных и автоматических ZIP-копий с оценкой размера: напоминания, подборки, обложки, пользовательские фоны, виджеты, EXE, пакеты и разрешённые данные плагинов.
- Выборочное восстановление данных; отсутствующие и невыбранные компоненты не заменяются. Программы и пакеты извлекаются отдельно, без автоматической установки или запуска.
- Полные страховочные копии перед обновлением и восстановлением читаемых данных. Для повреждённого профиля сохраняются доступные исходные файлы. Резервирование данных плагинов по-прежнему требует отдельного согласия.
- Предыдущий пакет сохраняется в `BeforePluginUpdate`; автоматической очистки этих пакетов пока нет.

### Установка и ограничения
- В версии 2.23.0 включите «О программе → Проверить обновления → Проверять бета-версии» и выберите бету. Стабильный канал по умолчанию её не предлагает.
- Перед ручным возвратом к 2.23.0 полностью закройте приложение и сохраните копию всего профиля. Стабильная версия не поддерживает плагины; архивы нового формата предназначены для беты.
- Публикация выполняется только после сборки и автоматической регрессии Windows. Полная ручная приёмка новой системы резервирования остаётся частью бета-тестирования.

## [2.23.0] — 2026-11-24

### Резервное копирование и восстановление
- Автоматические полные ZIP-копии пользовательских данных раз в сутки или раз в неделю, без повторного архивирования неизменных данных. Настраиваются количество архивов и ограничение занимаемого места.
- Единая выбираемая папка резервных копий, в том числе Dropbox и OneDrive. Ручной экспорт предлагает подпапку `Manual`.
- Перед обновлением сохраняются проверенный ZIP данных и предыдущий EXE в `BeforeUpdate`. Постоянный файл .previous рядом с приложением больше не создаётся новым обновлятором; предусмотрен перенос старого .previous.
- При изменении данных во время предобновительного копирования выполняется до трёх попыток. Комплекты копий в облачной папке публикуются без переименования каталога, с маркером завершённости.
- Перед восстановлением создаётся страховочная копия в `BeforeRestore`. После успешного импорта приложение полностью завершает работу, даже если включено закрытие в трей. Локальные настройки резервного копирования сохраняются.

### Обновления
- Необязательный бета-канал (по умолчанию выключен). Стабильные выпуски доступны независимо от его настройки; финальная версия новее своих бет.
- Обновление переименованного EXE с сохранением его имени и расположения. Проверки источника, целостности и версии скачанного файла сохранены.
- Кэш результатов GitHub API на 60 секунд с сохранением между запусками, отдельными каналами и отображением времени последней успешной проверки.
- Обработка подтверждённых ограничений API 403/429 с учётом заголовков ограничения и времени следующего запроса.
- Список изменений отображается с оформлением Markdown: заголовки, списки, жирный текст, курсив, код и безопасные HTTP(S)-ссылки.

### Настройки
- Три сворачиваемые группы в окне резервных копий. Папка и статус остаются видимыми.
- «Подборки» выделены в отдельный раздел настроек; справка о закрытии окна находится в «Поведении Windows».

### Проверка
- Бета.8 прошла полную Windows-регрессию: 20/20 изолированных тестовых скриптов, в том числе 82/82 сценария Package6 и 34 проверки бета-канала.
- Пользователь подтвердил обновление переименованного EXE, Markdown, резервное копирование в Dropbox и финальную приёмку 25/25, включая восстановление ZIP и сохранение локальных настроек.
- Отдельные ручные проверки аварийного отката и принудительного исчерпания лимита GitHub не выполнялись. Переход beta.8 → стабильная 2.23.0 проверяется после публикации.

## [2.23.0-beta.8] — 2026-11-24

### Оформление обновлений
- Список изменений отображается с форматированием Markdown: заголовки, маркированные и нумерованные списки, **жирный текст**, *курсив*, встроенный код и безопасные HTTP(S)-ссылки.
- Описание располагается сверху области прокрутки, сразу после результата проверки, без вертикального центрирования.
- HTML и XAML не исполняются. Системные сообщения остаются обычным текстом.
- Добавлены тесты оформления, безопасных ссылок и прокрутки длинного описания.

### Проверка
- Бета предназначена также для проверки обновления переименованного EXE с 2.23.0-beta.7. Логика установки и резервирования не изменена.

## [2.23.0-beta.7] — 2026-11-24

### Надёжность обновлений
- Установщик сохраняет имя и расположение переименованного EXE. Проверяются расширение, идентичность сборки AppShelf, совпадение хеша с исходным EXE и путь родительского процесса; проверки скачанного файла сохранены.
- При изменении исходных данных предобновительный бэкап выполняет до трёх попыток с задержками 1 и 2 секунды без повторного скачивания; прочие ошибки не маскируются.
- Результаты успешной проверки GitHub сохраняются в локальном кэше на 60 секунд отдельно для стабильного и бета-каналов, с временем последней проверки.
- Подтверждённые ограничения 403/429 учитывают Retry-After, X-RateLimit-Remaining и X-RateLimit-Reset. Срок ограничения сохраняется между запусками и применяется к обоим каналам; устаревшие результаты показываются только информационно.
- Добавлены тесты переименованного файла, повторов бэкапа, сохранения кэша и ограничений API. Ручная проверка ожидается.

## [2.23.0-beta.6] — 2026-11-24

Техническая бета для проверки исправленного предобновительного резервного копирования beta.5 → beta.6 в Dropbox. Функциональность идентична beta.5.

## [2.23.0-beta.5] — 2026-11-24

### Резервные копии
- Исправлена ошибка Directory.Move при создании предобновительного комплекта в Dropbox: проверенные ZIP и EXE сохраняются сразу в уникальный каталог, завершённость подтверждается маркером .complete без переименования каталога.
- Тот же механизм применяется при переносе старого .previous. Существующие комплекты прежнего формата сохраняют совместимость.
- Незавершённые комплекты исключаются из ротации; заблокированные остатки могут быть очищены после 24 часов. Проверки содержимого и SHA-256 сохранены.
- Добавлены регрессионные сценарии с открытым на чтение EXE без разрешения удаления и очисткой незавершённого комплекта. Реальная проверка Dropbox ожидается.

## [2.23.0-beta.4] — 2026-11-24

### Настройки
- Переключатель модуля «Подборки» перенесён в отдельный раздел «Подборки».
- «Данные и резервные копии» переименованы в «Резервные копии». Сохранена совместимость старого ключа навигации data.
- Справка о Ctrl+Alt+Space, крестике, Alt+F4 и полном выходе из трея перенесена в «Поведение Windows» и соответствует текущей логике закрытия.
- Сохранены все существующие настройки и действия. Обновлены тесты навигации и сворачиваемых разделов.

## [2.23.0-beta.3] — 2026-11-24

### Интерфейс резервного копирования
- Окно «Резервные копии» разделено на три сворачиваемые группы: «Автоматические копии», «Экспорт и восстановление», «Только напоминания». Используется оформление разделов «Внешний вид».
- При открытии все группы свёрнуты. Раскрытие одной сворачивает предыдущую; повторное нажатие сворачивает открытую группу. Несохранённые значения остаются при переключении групп.
- Выбранная папка, дата последней копии, ошибки и сведения о свободном месте остаются видимыми вне групп. Кнопка открытия папки данных также остаётся доступной.
- Логика резервирования, импорта, экспорта и обновления не изменена. Добавлены сценарии проверки нового интерфейса.

## [2.23.0-beta.2] — 2026-11-24

Техническая бета для проверки настоящего обновления 2.23.0-beta.1 → 2.23.0-beta.2 и создания предобновительного ZIP и копии EXE. Функциональность совпадает с beta.1; изменён только номер версии и запись в CHANGELOG. Стабильный выпуск не заменяется.

## [2.23.0-beta.1] — 2026-11-24

Предварительный выпуск для ручной проверки. Не заменяет стабильную 2.22.0.

### Резервное копирование
- Выбираемая папка для автоматических копий, копий перед обновлением и восстановлением, включая каталоги облачных клиентов.
- Ежедневное или еженедельное резервирование с пропуском одинаковых данных, ограничением числа копий и объёма.
- Перед обновлением сохраняются полный ZIP и прежний EXE; постоянный .previous рядом с приложением больше не создаётся новым обновлятором.
- Страховочная копия перед восстановлением; сохранение выбранной локальной папки при импорте.

### Бета-канал
- «О программе → Проверить обновления → Проверять бета-версии», по умолчанию выключено.
- Стабильные релизы остаются доступны при включённом флажке. Если доступны обе новые версии, можно выбрать любую.
- Поддержаны числовое сравнение beta.N, переход на финальную версию и проверка полной версии скачанного EXE.
- При отключении бета-канала автоматическое понижение версии не выполняется.
- Публикация prerelease из отдельной ветки только после Windows-сборки и полного набора автоматических тестов GitHub Actions.

### Приёмка
- Ручную проверку резервных копий, настроек канала и реального обновления beta.1 → beta.2 ещё предстоит провести. Отдельная проверка аварийного отката не заявлена.

## [2.22.0] — 2026-11-24

### Поведение окна и системного трея
- Кнопка «—» всегда сворачивает главное окно на панель задач Windows, не скрывая его в трей.
- Новая настройка **«При закрытии окна сворачивать в трей»** определяет поведение крестика и `Alt+F4`: при включённом флажке главное окно скрывается в трей и AppShelf продолжает работать, при выключенном приложение завершается.
- Команда **«Выход»** в трее всегда завершает приложение, включая фоновые таймеры. При недоступном значке трея закрытие окна завершает приложение, не оставляя пользователя без способа вернуть его на экран.
- Автозапуск скрытым в трее и горячая клавиша `Ctrl+Alt+Space` сохраняют независимую работу; завершение сеанса Windows не перехватывается.
- Настройка `closeToTray` необязательна. Для существующих `apps.json` до первого изменения используется прежнее значение `minimizeToTray`; старое поле сохраняется для совместимости.

### Контекстные переходы к настройкам
- «Изменить город» в меню погоды, окно прогноза и отсутствие выбранного города открывают сразу раздел **«Погода»**.
- Индикатор RDP ведёт в **«Поведение Windows»**, а «Настроить нижнюю панель…» — во вложенный раздел **«Нижняя панель»**.
- Обычная команда «Настройки…» по-прежнему восстанавливает последний выбранный раздел.

### Проверка
- Пользователь подтвердил работу изменений на своём ПК 24.11.2026.
- На Windows runner успешно выполнены сборка .NET Framework и полная регрессия **19/19** изолированных скриптов в Windows PowerShell 5.1 STA. `Package6Ui.Tests.ps1` — **80/80**, `StartupSound.Tests.ps1` — **39/39**, `CountdownTimer.Tests.ps1` — **39/39**.
- Добавлены сценарии сворачивания, закрытия, выхода из трея, миграции настройки и контекстных переходов. Старые тесты с моделированием настоящего завершения приложения адаптированы к новому поведению `Close()`; код таймера не менялся.
- Перед публикацией штатный релизный workflow повторно проверяет версию EXE и все тесты.

## [2.21.1] — 2026-11-23

### Исправление свободного размещения
- Устранена лишняя вертикальная прокрутка в режиме **«Свободное размещение»**, когда большая группа снизу смещалась за пределы небольшого экрана из-за заранее зарезервированной высоты верхних полос.
- Верхние и нижние зоны теперь занимают фактическую высоту содержимого. Минимальная высота средней зоны рассчитывается по оставшемуся месту рабочего поля, без ненадёжного растягивания `*` внутри вертикального `ScrollViewer`.
- При увеличении окна лишняя прокрутка исчезает; если группы действительно не помещаются, сохраняется вертикальная прокрутка и доступ ко всем плиткам.
- Сохранено размещение в девяти зонах, узкий вертикальный режим, перетаскивание групп, размеры плиток и прежний формат `apps.json`. Новых настроек нет.

### Проверка
- Пользователь подтвердил исправление на небольшом мониторе.
- На GitHub Actions Windows runner пройдены штатная сборка и полная регрессия **19/19** скриптов в Windows PowerShell 5.1 STA, включая **79/79** сценариев `Package6Ui.Tests.ps1`.
- Добавлен регрессионный сценарий на отсутствие лишней прокрутки, реальное переполнение, изменение высоты окна и переключение между узким и широким размещением. Временный тестовый шаг из CI удалён после проверки; исходный процесс сборки сохранён.
- Финальная сборка из релизного коммита и проверка номера версии выполняются штатным конвейером публикации.

## [2.21.0] — 2026-11-22

### Компоновка групп
- Добавлены три режима размещения групп: **«Список»**, **«Автоматическая сетка»** и **«Свободное размещение»** (девять зон). Прежняя вертикальная компоновка остаётся стандартным режимом для старых настроек.
- В режиме «Список» группы можно растягивать на всю доступную ширину или ограничивать шириной содержимого. Для компактной ширины доступны выравнивание по левому краю, по центру, по правому краю и чередование слева/справа; отдельная группа может переопределять выравнивание через меню заголовка.
- «Автоматическая сетка» располагает группы рядом с переносом на следующую строку по доступной ширине. Ширина компактных, пустых и свёрнутых групп учитывает фактически видимое содержимое.
- В свободном режиме группы распределяются по девяти зонам; зону можно задать для конкретной группы через заголовок или изменить перетаскиванием. Для общего правила предусмотрен визуальный выбор позиции сеткой 3×3.
- В настройках режимы выбираются радиокнопками. Отображаются только относящиеся к выбранному режиму параметры; при переключении скрытые настройки не сбрасываются. В **«⋯ → Быстрые настройки → Размещение групп»** можно сразу переключить режим, сохранить его и перестроить расположение.
- Старые `apps.json` не требуют миграции; новые поля компоновки необязательны. Индивидуальные настройки групп сохраняются при смене режимов, переименовании и удалении согласно действующим правилам.

### Проверка
- На функциональной ветке выполнена успешная штатная сборка .NET Framework и полный локальный прогон **19/19** изолированных тестовых скриптов в Windows PowerShell 5.1 STA. `Package6Ui.Tests.ps1` прошёл **78/78** сценариев, включая компоновку, drag/drop, параметры групп, быстрые переключатели и откат при ошибках сохранения.
- Пользователь вручную проверил три режима компоновки, изменение размеров окна, сохранение настроек и быстрый переключатель. Ошибок не обнаружено.
- При проверке скорректированы устаревшие ожидания видимости в UI-тесте; само приложение для исправления тестов не изменялось. GitHub Actions подтвердил сборку итогового функционального коммита.

## [2.20.0] — 2026-11-22

### Настройки и внешний вид
- Объединены основные разделы «Внешний вид» и «Нижняя панель»: теперь **шесть основных разделов**. Внутри «Внешнего вида» — сворачиваемые подразделы «Плитки и группы», «Фон главного окна» и «Нижняя панель».
- Настройки режима и непрозрачности нижней панели находятся вместе. Редактирование избранного показывается только в компактном режиме, выбор категорий — только в режиме «Категории»; значения скрытых параметров сохраняются.
- Сохранены отмена и предпросмотр изменений, быстрые настройки и навигация. Старое `SettingsLastSection = "panel"` открывает соответствующий вложенный подраздел; новые предпочтения навигации записываются в существующее поле без изменения схемы `apps.json`.

### Напоминания
- При нескольких одновременно сработавших напоминаниях каждое получает собственные действия «Готово» и отложить — быстрыми кнопками или через «Ещё…» с произвольным интервалом. Обработка одной карточки не меняет остальные.
- Закрытие общего окна больше не подтверждает оставшиеся напоминания: они сохраняются и показываются при следующем запуске. Уже подтверждённые не восстанавливаются.
- Для повторяющихся напоминаний сохраняется исходное расписание при отдельном отложении срабатывания; учитываются действующие тихие часы. Новых обязательных полей конфигурации не добавлено.

### Проверка
- Перед объединением обоих PR выполнены успешные локальные сборки и все **19 из 19** существующих тестовых скриптов для каждого набора изменений.
- Пользователь подтвердил **7 из 7** ручных сценариев настроек (PR #17) и **6 из 6** сценариев независимой обработки напоминаний (PR #15).
- Исправлен устаревший UI-тест, определявший режим панели по порядковому номеру `ComboBox`. Проверка метаданных версии 2.20.0 и итоговая сборка релизного кандидата — отдельный этап подготовки; на момент создания этих записей публикация не выполнена.

## [2.19.3] — 2026-11-22

### Интерфейс
- Обычные системные окна подтверждения, предупреждения, сообщения об ошибках и результатах действий заменены на единый тёмный диалог в стиле AppShelf; охвачены ярлыки, группы, настройки, таймер, напоминания, подборки, диагностика сети и подтверждение обновления.
- Сохранены тексты и смысл кнопок («Да/Нет», «ОК/Отмена»), клавиши Enter/Esc и безопасная отмена при закрытии окна. Для длинного текста предусмотрена прокрутка.
- Системные окна при невозможности запуска, ошибках установщика-помощника и критических сбоях WPF намеренно оставлены стандартными.
- Механизм проверки, загрузки и установки обновлений не менялся; форматы пользовательских данных и настройки не менялись.

### Проверка
- На сборке PR #14 пользователь вручную проверил четыре сценария: удаление группы, удаление ярлыка, предупреждение о некорректном времени таймера, операции с подборками — все прошли.
- Отдельный тест тёмного диалога подтверждения обновления не проводится по решению пользователя; успешный штатный переход 2.19.1 → 2.19.2 был подтверждён ранее. Аварийный откат отдельно не проверен.

## [2.19.2] — 2026-11-22

### Технический выпуск
- Обновлён номер версии и встроенные заметки о выпуске; функциональность AppShelf осталась такой же, как в 2.19.1.
- Этот выпуск предназначен для проверки настоящего обновления с **2.19.1 до 2.19.2** через встроенный механизм «О программе → Проверить обновления». Успешность обновления и отката не утверждается до отдельной проверки.

## [2.19.1] — 2026-11-22

### Обновления
- Добавлена ручная проверка стабильных выпусков GitHub Releases через «О программе → Проверить обновления», без токена доступа и автоматических проверок в фоне.
- Обновление скачивается из официального публичного репозитория; перед установкой проверяются размер файла, SHA-256 из GitHub API и версия сборки.
- Установка через отдельный процесс после закрытия AppShelf; предыдущий EXE сохраняется в `AppShelf.exe.previous`. Реальный переход между двумя опубликованными версиями и откат будут отдельно проверены на 2.19.1 → 2.19.2.
- Исторический EXE 2.19.0 не изменялся и обновлятора не содержит.

### Права и погодные сервисы
- Исходный код опубликован под GPL-3.0-only, добавлены сведения о лицензии и отказе от гарантий в «О программе».
- Добавлена атрибуция погодных данных и ссылки на условия их использования.
- Для MET Norway добавлены поддержка сжатия и HTTPS-перенаправлений, отдельное HTTP-кеширование и условные запросы с обработкой 304; работа Open-Meteo сохранена.

## [2.19.0] — 2026-11-21

### Нижняя панель
- Фон окна продолжен под нижней панелью, чтобы пользовательская фотография оставалась видимой при уменьшении непрозрачности подложки.
- Добавлен ползунок «Непрозрачность нижней панели» от 0% (прозрачная подложка) до 100% (исходный вид). При этом текст и карточки сохраняют полную непрозрачность.
- Значение сохраняется в `apps.json` как `bottomPanelOpacity`; при отсутствии поля по умолчанию используется 100%. При отмене настроек предпросмотр возвращается к сохранённому значению.
- Строка состояния имеет собственную полупрозрачную тёмную подложку и увеличенный светлый текст, независимо от выбранной непрозрачности панели.
- Краткие сообщения о действиях автоматически возвращаются к актуальным подсказкам через 5 секунд; обновление плиток больше не стирает их раньше времени. Предупреждение о занятой горячей клавише остаётся до следующего действия.
- В компактном режиме высота кнопки «Подробнее» соответствует самой высокой карточке индикаторов, включая многострочную погоду и напоминания.
- Добавлены изолированные WPF-проверки непрозрачности, отмены, сохранения с перезапуском, совместимости старого JSON, таймера сообщений и компактной панели. Актуализированы прежние проверки общего контейнера фона и метаданных.
- Приёмка готового EXE выполнена через Windows UI Automation и настоящий мышиный ввод: перетаскивание плиток и групп с сохранением после перезапуска, непрозрачность с сохранением и перезапуском, три режима панели, 30 сочетаний встроенных/пользовательских JPG/PNG-фонов и непрозрачности, длинные подписи на четырёх ширинах окна, «Подробнее»/«Свернуть» и временные сообщения. Рабочий профиль сохранён и возвращён с проверкой SHA-256 всех файлов.
- Стандартная Windows-сборка стабильной версии успешна; все 19 регрессионных скриптов повторно прошли в Windows PowerShell 5.1 STA, каждый с кодом 0. Подробности приёмки и финальных проверок — в [релизном отчёте](docs/RELEASE-2.19.0.md). Проверки системного DPI и разных мониторов остаются отдельно отложенными.

## [2.18.0] — 2026-11-20

### Интерфейс
- В режиме нижней панели «Категории» можно выбрать видимые карточки «Сеть», «Погода», «Время». Оставшиеся равномерно занимают всю ширину, последнюю категорию скрыть нельзя. Скрытие не выключает сам модуль.
- Изменённые пользователем размеры дополнительных окон сохраняются в `%APPDATA%\\AppShelf\\window-sizes.json` и восстанавливаются при повторном открытии. Положение окон не сохраняется; главное окно продолжает использовать прежнюю настройку геометрии.
- В меню `⋯` добавлена галерея встроенных и пользовательских фонов AppShelf с уменьшенными миниатюрами. Выбор фона сразу применяется и сохраняется; добавление и удаление остаются в настройках.

### Исправления и проверки
- Миниатюры портретных изображений ограничены по большей стороне до 320 пикселей; маленькие изображения не увеличиваются. Это устраняет чрезмерное потребление памяти при открытии галереи с узкими высокими фонами.
- Размеры дополнительных окон сохраняются и при закрытии в развёрнутом или свёрнутом состоянии: используются последние размеры обычного окна. Отмена закрытия не записывает размеры.
- Добавлены 24 изолированные WPF-регрессионные проверки категорий, размеров окон, перезапусков и галереи, включая библиотеку из 180 пользовательских фонов. Полный локальный прогон 18 тестовых скриптов выполнен в Windows PowerShell 5.1 STA; это не заменяет ручную проверку системного DPI и разных мониторов.
- Обновлены устаревшие тестовые ожидания версии и импорта больших изображений. Новых форматов пользовательских `apps.json` и `reminders.json` для выпуска не требуется.

## [2.17.0] — 2026-11-19

### Универсальные «Подборки»
- Отдельный локальный каталог для рецептов, кино, игр, книг, мест и собственных тем; создание пустой подборки или выбор одного из восьми шаблонов, включая список покупок и вишлист.
- Настраиваемые поля, теги, поиск и фильтрация, случайный выбор варианта, подтверждение результата и история.
- Обложки из файла или прямой ссылки сохраняются локально. Доступны импорт/экспорт JSON с предпросмотром совпадений; вишлистом можно поделиться файлом JSON, без облачной синхронизации и совместного редактирования.
- ZIP-резервная копия дополнена подборками, обложками и всей библиотекой пользовательских фонов; проверяются файлы изображений и предусмотрен откат после ошибок восстановления.
- Восстановление полного ZIP из открытых настроек заблокировано для предотвращения удаления временно добавленного фона. Экспорт остаётся доступным.

### Пользовательские фоны и диагностика
- Собственные JPG/PNG добавляются в настройках, отображаются под именами исходных файлов, сохраняются вне EXE в `%APPDATA%\AppShelf\Backgrounds` и включаются в ZIP-резервную копию.
- При импорте изображения крупнее 3840 × 2160 автоматически уменьшаются с сохранением пропорций; исходный файл остаётся без изменений. Проверка размера и содержимого итогового файла перед добавлением в библиотеку сохранена.

- Ожидаемые сетевые ошибки прогноза (таймауты, DNS, временные проблемы HTTPS) не создают подробных трассировок; устойчивые TLS-сбои фиксируются кратко и однократно за сеанс для сочетания город/источник/причина. Неожиданные исключения продолжают логироваться.
- При сбое потока рендеринга WPF `0x88980406` исключение регистрируется один раз, сообщается о необходимости перезапуска и приложение завершается вместо повторения диалогов.


### Периодические напоминания с тихими часами
- В редакторе доступно «Каждые N часов»: интервал от 1 до 24 часов, исходная дата и время задают первое срабатывание. Прежние записи с repeat=hourly и без repeatHours продолжают повторяться раз в час.
- Можно включить «Тихие часы» (по умолчанию 22:00–09:00) и выбрать час начала и окончания. Поддерживаются интервалы через полночь; граница начала входит в тихое время, граница окончания — нет. Тихие часы можно отключить.
- Срабатывания внутри тихих часов пропускаются без сдвига N-часовой периодичности. При позднем запуске показывается не больше одного актуального срабатывания, после чего расписание продолжается. Восстановленные и ожидающие в очереди почасовые уведомления не показываются ночью и не накапливаются до утра; явно отложенные события переносятся за пределы тихого периода.
- При первом запуске расписания внутри тихих часов поиск первого разрешённого срабатывания идёт шагами N, без изменения фазы. Если при данном интервале все возможные слоты попадают в тихие часы, редактор предупреждает и не сохраняет такое расписание.
- Новые необязательные поля repeatHours/quietHoursEnabled/quietStartHour/quietEndHour сохраняются в reminders.json, старые напоминания не меняются. Приложение версии 2.16.0 и старее не понимает repeat=hourly: перед возвратом на старую сборку сохраните копию %APPDATA%\AppShelf.


### Исправления по аудиту интеграции
- Восстановление ZIP учитывает профиль, в котором ещё нет каталога `Collections`; ошибки доступа не маскируются.
- Файл `collections.json` ограничен 16 МиБ при сохранении до замены рабочих данных; полные ZIP-архивы принимают тот же предел для документа подборок.
- Каталоги с именами, оканчивающимися на `.url` или `.lnk`, больше не копируются как файлы-ярлыки.
- Правило отбрасывания пропущенного N-часового напоминания после одного часа опоздания остаётся прежним до отдельного согласования.

## [2.16.0] — 2026-11-17

### Напоминания: расписание по дням недели
- Добавлены повторы «По будням» (понедельник–пятница), «По выходным» (суббота–воскресенье) и «По выбранным дням недели».
- В пользовательском расписании можно отметить один или несколько дней, например понедельник, среду и пятницу. В списке отображаются выбранные дни; при выборе одного дня показывается название «каждый понедельник», «каждую среду» и т. п.
- Выбранная дата и время задают начало действия расписания. Если день не входит в выбранный набор, первое срабатывание переносится на ближайший подходящий день. Праздники и официальные переносы рабочих дней не учитываются.
- После срабатывания сохраняется прежний механизм пропущенных напоминаний и откладывания; основное расписание повторяющейся записи не сдвигается. Если выбранный день выходит за диапазон допустимых дат, редактор показывает сообщение вместо необработанной ошибки.

### Исправления интерфейса
- В окне подтверждения удаления напоминаний кнопки «Удалить» и «Отмена» получили одинаковый размер.

### Совместимость
- Существующие записи `reminders.json` продолжают загружаться без миграции; добавлено только необязательное поле `repeatWeekdays` для выбора дней недели.
- Остальные типы повторов, сохранённые напоминания и пользовательские настройки не изменяются.

## [2.15.0] — 2026-11-16

### Погода: сохранённые прогнозы и переключение источника
- Последний успешный прогноз сохраняется в `%APPDATA%\AppShelf\weather-cache.json` на срок до 24 часов. Прогноз доступен после перезапуска без сети, с указанием времени получения; устаревшие данные не выдаются за актуальные.
- Для разных городов и источников MET Norway / Open-Meteo используются независимые записи кеша. Смена источника или города не показывает прогноз прежнего выбора. Сохранённое время MET Norway учитывается в ограничении повторных запросов после перезапуска.
- В контекстном меню погоды доступно переключение MET Norway / Open-Meteo с отметкой текущего источника. Меню открывается во всех трёх режимах нижней панели и не заменяется общим меню настроек панели. Прежние команды прогноза, обновления и настройки города сохранены.

### Оформление и исправления интерфейса
- Узкие тёмные полосы прокрутки используются в прогнозе, списке и редакторе напоминаний, их вспомогательных диалогах и окне резервных копий. Функции прокрутки колёсиком, клавиатурой и перетаскиванием сохранены.
- В подробном отчёте диагностики сети оформлены обе полосы прокрутки и угол на их пересечении; длинные строки по-прежнему доступны горизонтально.
- Минимальная высота окна списка напоминаний увеличена до 360 DIP, чтобы его содержимое не схлопывалось; минимальная ширина прогноза — до 700 DIP, чтобы столбец осадков оставался видимым.

### Проверки и совместимость
- Дополнены изолированные WPF-тесты погодного кеша, смены источника, работы контекстного меню и прокрутки в окнах; исправлен тест последовательной проверки обеих осей сетевого отчёта.
- Форматы пользовательских `apps.json` и `reminders.json` не изменены. Файл погодного кеша временный и не входит в резервные копии.


## [2.14.0] — 2026-11-15

### Универсальная диагностика сети
- В разделе «Сеть» доступны две заменяемые цели проверки с выбором метода ICMP, HTTPS или TCP и валидацией адресов. По умолчанию сохраняется прежняя проверка `1.1.1.1` и `ya.ru` (ICMP + HTTPS), старые файлы `apps.json` не требуют миграции. Настройки отменяются без записи, дополнительные фоновые цели не создаются.
- В окне диагностики при пользовательских целях запускаются именно выбранные проверки, а не старые фиксированные адреса. Если отдельная проверка DNS/интернета не выполнялась, её статус не выдаётся за успешный.
- Анализатор Happ преобразуется в общую панель диагностики Windows: карточки «Интернет», «DNS», «Прокси», сводка активных сетевых адаптеров, проверки подключения и сворачиваемый подробный отчёт.
- Предусмотрен дополнительный раздел восстановления и Happ с сохранением защищённых ручных действий; специфическое управление Happ отображается только при обнаружении соответствующего адаптера.
- В нижней панели и настройках сетевой модуль именуется «Сеть». В списке избранного два слота подписаны «Проверка сети 1/2», а не фиксированными адресами; выбранные адреса показываются в результатах проверки.
- После смены адресов во время выполняющегося запроса нижняя панель не показывает устаревший результат прежней цели: старое состояние сбрасывается, а после завершения запроса запускается проверка новых сохранённых адресов.
- Длинное пояснение к сетевым проверкам в настройках переносится по строкам вместо выхода за границы. Добавлен изолированный WPF-тест гонки сохранения и завершения сетевого запроса.

### Нижняя панель и напоминания
- Полный текст погоды и напоминаний в компактных кнопках и раскрытых категориях переносится по строкам без многоточия; высота кнопок подстраивается под содержимое. Подробные чипы погоды и напоминаний также поддерживают перенос текста.
- Кнопка напоминаний показывает название и дату/время ближайшего активного напоминания, а не количество записей. Если активных записей нет, отображается «Нет напоминаний». Порядок и даты срабатывания напоминаний не меняются.
- Добавлены отдельные WPF-регрессионные проверки текста и переноса, в CI сохраняется снимок компактной панели с длинными подписями.

## [2.13.0] — 2026-11-15

### Настройки оформления
- В настройках разделы собраны в один тёмный скруглённый контейнер (выбранный вариант B). Цвета, градиенты, толщины линий и отступы уточнены по исходному макету; вместо отдельных широких карточек — компактные строки с разделителями и мягкой подсветкой раскрытых разделов. Лишний заголовок «ПЛИТКИ И ОКНА» удалён, «Поверх остальных окон» перенесено в «Поведение Windows» без изменения значения.
- В «Внешний вид» добавлен тонкий ползунок непрозрачности фона групп (50–100%) с компактным предпросмотром прямо в настройках (реальные иконки приложений) и обратимой проверкой на группах главного окна. Текст и иконки остаются непрозрачными; старое оформление сохраняется при значении по умолчанию. Выбор хранится в `apps.json`; «Отмена» ничего не меняет.

### Плитки и значки
- Масштаб плиток теперь регулируется в «Внешний вид» от 75 до 125% без изменения выбранного режима плиток; исходный размер — 100%. Значение сохраняется в `apps.json`, старые настройки поддерживаются.
- Значки ярлыков Windows `.lnk` берутся из указанного источника иконки или цели ярлыка, чтобы не показывать системную стрелку-наложение поверх значков в AppShelf. Команды запуска ярлыков не изменяются; для необычных виртуальных ссылок сохраняется резервная обработка.

### Напоминания
- После сохранения срабатывания AppShelf сохраняет признак ещё не подтверждённого уведомления. Если приложение завершилось до закрытия окна напоминания, уведомление повторится при следующем запуске, не меняя дату очередного повторения и не создавая вторую запись истории. Закрытие окна пользователем или откладывание напоминания снимает этот признак после успешного сохранения; старые записи остаются совместимыми.
- Добавлен регрессионный сценарий позднего запуска на 40 минут и повторного запуска после закрытия AppShelf без подтверждения уведомления.

### Исправления интерфейса
- В главном окне список групп и плиток теперь использует узкую тёмную полосу прокрутки, как в настройках и окне «О программе». Прокрутка колесом, перетаскивание плиток и оформление групп не изменены.
- В окне «О программе» полоса прокрутки использует существующий узкий тёмный стиль из настроек вместо стандартной светлой полосы Windows. Внешний вид и поведение остальных окон не меняются.

## [2.12.0] — 2026-11-15

### Фоны главного окна
- Добавлены четыре выбираемых оформления центральной области: «Синие дуги», «Тёмная ночь», «Графит» и «Классический». Выбор находится в «Настройки → Внешний вид», сохраняется в `apps.json` и применяется без перезапуска.
- Векторный фон «Синие дуги» адаптируется к размерам окна, сохраняя пропорции фигур. Фоны и рамки групп согласованы с выбранным оформлением; классический вариант сохраняет прежние карточки.
- Изменения касаются главного окна: остальные диалоги и тёмная палитра элементов управления не перерабатываются.

### Логотип
- Заменён старый знак на выбранный логотип с тремя плитками и полкой.
- Единые ресурсы PNG и многоразмерный ICO применяются в шапке приложения, EXE, заголовке окна, панели задач и системном трее.

### Совместимость и проверки
- Существующие настройки, группы, плитки и пользовательские данные сохраняются.
- OpenCode подтвердил Windows-сборку, прохождение 15 тестовых файлов, визуальную проверку шапки, трея, панели задач и фонов при DPI 125%.
- Старый значок EXE в Проводнике оказался кешем Windows: после переименования EXE отображается новый. Пользователь подтвердил внешний вид и работу приложения.
- GitHub Actions выполняет дополнительную сборку и Windows-регрессионные тесты перед публикацией релиза.

## [2.11.0] — 2026-11-14

### Настройки и управление

- Семь сворачиваемых разделов настроек, кнопки «Развернуть всё» и «Свернуть всё», сохранение последнего использованного раздела. «Сохранить» и «Отмена» остаются доступны снизу окна.
- В разделе «Внешний вид» доступны группировка приложений, режим плиток и отображение поверх остальных окон. Резервные копии доступны из настроек.
- Обновлено меню «⋯»: «Напоминания», «Создать группу», «Быстрые настройки», «Инструменты», «Настройки…», «О программе». Переключатели группировки, режима плиток, нижней панели и звука доступны напрямую без отдельного сохранения.
- RDP-антипростой доступен и в инструментах, и в полной форме настроек. Оба пункта используют одно сохранённое состояние; включение требует подтверждения.
- Повторное нажатие на показатель нижней панели закрывает открытое окно соответствующего модуля, не останавливая таймеры и фоновые процессы.

### Оформление

- Контекстные меню WPF, вложенные пункты, галочки и разделители приведены к общему тёмному стилю приложения. Меню трея Windows не изменено.
- Узкая тёмная вертикальная полоса прокрутки в настройках.
- Список выбора погодного источника теперь соответствует тёмной теме.

### Совместимость и проверки

- Пользовательские настройки сохраняются в прежнем формате `apps.json`; предпочтение открытого раздела необязательное, старые конфигурации поддерживаются.
- Локальный аудит OpenCode: 14/14 файлов Windows-регрессионных тестов, 48/48 UI-сценариев, успешная сборка. Дополнительно выполняется полный GitHub Actions прогон.
- Масштабирование 100%, 125% и 150% проверялось на WPF-окнах программно; реальные изменения DPI Windows и ручная визуальная проверка остаются отдельными пользовательскими проверками.

## [2.10.0] — 2026-11-14

### Напоминания

- Исправлено откладывание без создания дубликатов: одноразовые напоминания переносятся, а повторяющиеся сохраняют основное расписание и отдельную запись фактического срабатывания. Повторное откладывание меняет ту же запись по идентификатору.
- Три настраиваемые быстрые кнопки, дополнительные предустановленные интервалы и произвольный интервал в минутах, часах или днях. Последний выбор запоминается.
- Выборочная очистка выполненных записей и массовая очистка всей истории либо записей старше 7 или 30 дней. Активные повторяющиеся напоминания не удаляются.

### Нижняя панель и интерфейс

- Три режима нижней панели: подробный (как раньше), компактный с избранными показателями и изменяемым порядком, а также группировка по категориям «Сеть», «Погода», «Время и напоминания».
- Для категорий добавлены карточки с иконками и текущими значениями, раскрывающие соответствующие инструменты. Улучшено размещение показателей при изменении ширины окна.
- Исправлены тёмное оформление и вертикальное выравнивание поля выбора режима, контраст подписей и флажков списка избранного, состояния выбранных и отключённых элементов.
- В окне «О программе» отображаются встроенные заметки именно установленной версии, без обращения к интернету. Устаревшие заметки не показываются при несовпадении версии.

### Проверки

- Ручная проверка пользователем четырёх групп сценариев завершена успешно 14.11.2026.
- После интеграции обеих функциональных веток пройдены 14/14 файлов Windows-регрессионных тестов; затем UI-хотфикс прошёл 14/14 наборов и 35/35 сценариев независимого аудита по отчёту OpenCode. Для кандидата релиза предусмотрен повторный прогон Windows-тестов.
- Версия пользовательского формата `apps.json` не менялась (5). Запланированные сворачиваемые настройки и новая структура меню «⋯» в 2.10.0 не входят.

## [2.9.0] — 2026-11-14

### Основные изменения

- Отдельный таймер обратного отсчёта, независимый от Помодоро, с паузой, сбросом и звуковым уведомлением.
- Диагностика Happ расширена проверками прокси, DNS и HTTPS; добавлено ручное пошаговое восстановление сети после сбоя VPN.

### Пакет №11 — обычный таймер

- Проверена ветка feature/package-11-countdown-timer относительно main (503376f). Исправлена ошибка сборки реализации e258e064: отсутствовал NotificationAudio.PlayCountdown. Добавлены PlayCountdown/ShouldPlayCountdown по существующему образцу, с учётом SoundsEnabled и CountdownSoundEnabled, без изменения звуков Помодоро/напоминаний.
- Реальное окно WPF подтвердило обрезание подсказки и, при минимальной высоте, нижней части полей длительности. Высота окна изменена с 350 до 380 DIP, минимальная — с 325 до 360 DIP; шрифты, цвета и расположение элементов сохранены. Проверки используют нативную клиентскую область окна, а не только его полную высоту с рамкой.
- Пройдены 338 прежних и 39 адресных сценариев (377 всего), стандартная сборка .NET Framework и git diff --check. Проверены границы 1–86399 секунд, неверный/нулевой ввод, часы/минуты/секунды, запуск/пауза/продолжение/сброс, повторный запуск и однократное завершение, запрет изменения длительности во время отсчёта/паузы, включение/отключение, ошибки записи настроек, JSON 2.8.0 и ZIP, независимость от Помодоро в обе стороны, работа в трее, закрытие/открытие окна и отсутствие дублирующихся DispatcherTimer. Отдельно выполнен настоящий отсчёт по UTC с искусственной блокировкой UI-потока; задержки тиков не накапливают погрешность.
- Созданы настоящие окна WPF и рендеры для обычного/минимального размера с программным масштабированием 1/1.25/1.5. Звуки и системные всплывающие уведомления в тестах заменены счётчиками; данные и ключ реестра изолированы. Физический ввод, реальные уведомления/звуки, сон/пробуждение и смена DPI/мониторов требуют ручной проверки. При перезапуске приложения восстанавливается длительность, но не активный/приостановленный отсчёт. Во время проверки версия оставалась 2.8.0, для релиза установлена 2.9.0; формат apps.json — 5; .NET 8 SDK отсутствует, эта цель не собиралась.

### Исправление — восстановление сети после зависания Happ

- Анализатор Happ показывает WinINET-прокси текущего пользователя, его адрес/PAC, DNS-серверы активных адаптеров и независимые проверки DNS, HTTPS напрямую и HTTPS через системный прокси.
- Добавлено ручное пошаговое восстановление: отдельное подтверждение принудительного завершения только процессов с именем Happ, отключения Happ TUN и временного выключения настроенного локального WinINET-прокси. Если прокси содержит сторонние адреса или PAC, приложение его не меняет.
- Добавлены проверка после действий, необязательная очистка DNS-кеша только при ошибке DNS и возврат временно отключённого прокси в текущем окне.
- Windows не подвергается массовому сбросу маршрутов, Winsock или настроек DNS. Приложение не утверждает, что выбранный маршрут подтверждает VPN-подключение или что успешный HTTPS-тест гарантирует работу браузера.
- Проверка защитного фильтра локального прокси: `tests/HappRecovery.Tests.ps1`. Ручная проверка на Windows с реальным Happ ещё требуется.

## [2.8.0] — 2026-11-12

### Пакет №8 — автозапуск Windows и общие звуковые уведомления

- В настройках добавлены включение автозапуска с Windows для текущего пользователя и отдельная опция запуска сразу в трее. Используется HKCU Run; сервис, планировщик и администратор не требуются. Автозапуск выключен до явного включения пользователем.
- Параметр `--tray` скрывает окно при запуске, но оставляет работающими уведомления и фоновые задачи. Обычный ручной запуск продолжает открывать главное окно.
- При изменении настроек автозапуска обновляется путь к текущему EXE. Состояние автозапуска хранится в Windows и не экспортируется в ZIP; при неудаче сохранения `apps.json` предусмотрен откат записи Run.
- Единые настройки звука управляют сигналом Помодоро и дополнительным сигналом напоминаний. Ранее существовавший звук Помодоро по умолчанию включён, дополнительный звук напоминаний — выключен. Отображение самих уведомлений не зависит от этих переключателей.
- Необязательные поля `soundsEnabled`, `pomodoroSoundEnabled`, `remindersSoundEnabled` совместимы с прежними `apps.json`; версия формата JSON не меняется. Используются системные звуки Windows, громкость отдельно не регулируется; ОС может дополнительно воспроизводить звук своих всплывающих уведомлений.
- Проверкой WPF воспроизведены и исправлены два случая недоступности окна при отказе трея: ExtractAssociatedIcon мог вернуть null без исключения, а частично созданный NotifyIcon мог скрывать окно при последующем сворачивании без рабочего значка. Добавлена резервная системная иконка; скрытие разрешено только при Visible и непустом Icon. Если создать значок нельзя, окно/панель задач остаются доступными.
- Пройдены все 306 прежних сценариев и 32 новых сценария пакета №8 (всего 338). Проверены команды автозапуска с пробелами и --tray, включение/отключение, обновление пути после перемещения EXE через подмену источника пути, отсутствие лишних записей, ошибки чтения/записи и частичной записи реестра, откат при отказе apps.json, отмена, скрытый/обычный запуск, сохранение обычной/максимизированной геометрии, таймеры и напоминания в фоне, открытие через обработчики трея/WM_HOTKEY и защита от повторного запуска в отдельных процессах.
- Реальный HKCU Run в тестах не изменяется: новые тесты используют уникальный ключ Software\AppShelf.Tests\Package8-<GUID>, затем удаляют его и тестовые JSON/ZIP/EXE. В старых регрессионных сборках отключены вызовы записи автозапуска и воспроизведения звука. В новых проверяются исходные условия звука и счётчики вместо Play/системных balloon-уведомлений; проверены все восемь комбинаций трёх переключателей, их сохранение, старый JSON, ZIP, отказ записи и сохранение визуальных уведомлений.
- Созданы настоящие окна WPF; проверены доступность переключателей, их взаимное включение/отключение, прокрутка, сохранение/отмена и кнопки при программном масштабировании 1/1.25/1.5. Стандартная сборка .NET Framework и git diff --check на версии исходников пакета №8 успешны. Для выпуска обновлены метаданные версии до 2.8.0. Фактический вход в Windows, запуск по записи Run, физические клики/глобальное сочетание клавиш, реальное звучание/громкость и смена DPI/мониторов требуют ручной проверки. Системные звуки Windows могут отличаться от дополнительных звуков AppShelf. Пакет №8 включён в версию 2.8.0.


## [2.7.0]

### Пакет №7 — сайты по URL

- Кнопка «+ Добавить» открывает выбор: существующий диалог приложения/ярлыка или новый диалог сайта с URL и изменяемым названием. Ctrl+O продолжает открывать выбор файла.
- URL принимаются только по HTTP(S); допускается ввод адреса без схемы (используется HTTPS), отклоняются управляющие символы и учётные данные в адресе.
- Для сайтов создаются собственные `.url` в `Shortcuts`: прежние запуск браузером, группы, удаление и ZIP-резервные копии работают без нового формата JSON. При отказе сохранения новая копия удаляется; дубликаты URL не добавляются.
- Перетаскивание HTTP(S)-ссылки поддерживает распространённые браузерные текстовые форматы; перенос файлов и внутренние drag/drop остаются приоритетными.
- Favicon запрашивается в фоне (`/favicon.ico`, затем HTML-ссылки на иконки, без сторонних сервисов поиска). Поддерживаются до четырёх HTTP-перенаправлений, предел иконки — 256 КиБ, читаемого HTML — 128 КиБ. Кеш `SiteIcons` не входит в ZIP и не требуется для восстановления. До загрузки или при недоступной иконке остаётся стандартная иконка Windows.
- Добавлены просмотр и копирование URL через контекстное меню, а также безопасное изменение адреса с созданием нового .url и сохранением через штатный механизм (старый остаётся доступен прежней .bak-копии). Подсказка плитки показывает адрес сайта вместо локального пути.
- Favicon теперь поддерживает HTTP-перенаправления, поиск <link rel="icon"> на главной странице и PNG/ICO из встроенного BitmapImage; перед кешированием выполняется проверка декодирования.
- Проверка локальным HTTP-сервером выявила и исправила пропуск следующих HTML-иконок после неудачной первой и неправильную базу относительного href после перенаправления страницы. Теперь проверяются до восьми различных подходящих ссылок. Чтение по байту больше не обходит таймаут: запрос принудительно прерывается через 4,5 с, общий сетевой бюджет поиска — 9 с.
- Поток браузерной ссылки больше не расходуется проверкой DragOver: позиция seekable-потока сохраняется и восстанавливается для Drop. Превышение 16 КиБ в non-seekable-потоке отвергается целиком, а не принимается по усечённому префиксу. В трёх новых полях добавления/просмотра сайта явно центрирован текст; геометрическое центрирование кнопки «Добавить» из коммита 962187c сохранено.
- На Windows для исходников пакета №7 пройдены все 262 прежних сценария и 44 новых (всего 306), стандартная сборка .NET Framework и `git diff --check`. Старые тесты подключают SiteLinks.cs; обращения favicon к реальным сайтам в них отключены только в тестовых сборках. Проверки меню адаптированы к выбору файла/сайта; действия администратора проверяются на программном ярлыке, а не на сайте. После проверки исходников для выпуска меняются только метаданные версии 2.7.0 и её тест.
- Новые сетевые тесты обращаются только к локальному HTTP-серверу: PNG/ICO, HTML и большие страницы, перенаправления, несколько иконок, повреждения, ошибки, таймауты, медленная передача, границы размеров, кеш и его загрузка отдельным процессом без сервера. На реальных окнах WPF проверены URL, собственные .url, дубликаты/неверные схемы, отказ записи, сохранение названия/группы, ZIP после смены адреса, старые ярлыки, браузерные форматы drag/drop, перенос файлов/плиток/групп, отклик интерфейса и замена стандартной иконки favicon. Копирование проверено до границы системного буфера обмена без изменения его содержимого. Масштабы 1/1.25/1.5 — программное масштабирование, не смена DPI Windows; физическая мышь, настоящий браузер, буфер обмена и разные мониторы требуют ручной проверки. Если загрузка favicon не удалась, повторная фоновая попытка для этого сайта выполняется после перезапуска приложения, а не при каждом рендере.


## [2.6.2] — 2026-11-12

### Пакет №6 — компактный интерфейс и сведения о версии

- Шапка переведена в одну строку: бренд, добавление, поиск и меню; горячая клавиша доступна в подсказке.
- Три режима плиток: компактный (78 DIP без подписей), обычный (100 DIP без подписей), обычный с подписями (124 × 123 DIP). У групп сокращены пустые отступы.
- Новый необязательный параметр `tileDisplayMode` обратно совместим с прежним `compact`. При загрузке старого JSON исходный файл не переписывается.
- Новый пункт «О программе» отображает версию из метаданных исполняемого файла. Общий `VersionInfo.cs` подключён в обе конфигурации сборки; в ветке подготовки 2.6.2 версия обновлена только в нём.
- При тестировании пакета №6 стандартная сборка .NET Framework была успешной; EXE тогда имел AssemblyVersion/FileVersion 2.6.1.0 и InformationalVersion 2.6.1. В ветке подготовки выпуска метаданные обновлены до 2.6.2.0 / 2.6.2 и требуют повторной проверки сборкой. В SDK-проекте автоматические assembly-атрибуты отключены; фактическая сборка .NET 8 не проверена (SDK в тестовой среде отсутствовал).
- Пройдены все 239 прежних сценариев и 23 новых сценария пакета №6 (всего 262). Прежний тест компактного режима адаптирован к SetTileDisplayMode с сохранением проверок отказа записи, повторной попытки и перезапуска; исходная ветка проходила сборку, но этот тест вызывал уже удалённый SetCompact. Дополнительные функциональные исправления не потребовались.
- Новые тесты создают реальные окна WPF на изолированных данных: проверены три режима и размеры плиток, меню, сохранение/повторное открытие, старый JSON, отказ записи и защищённые настройки, одно- и многорядные/пустые/свёрнутые группы, поиск и кнопка добавления до границы системного диалога, маршрутизированные события drag/drop, версия/автор/закрытие окна «О программе» и адрес GitHub до границы запуска браузера. Созданы рендеры; шапка проверена при минимальной логической ширине 510 DIP и программном масштабе 1/1.25/1.5 с соответствующим масштабированием окна. Это не переключение DPI Windows и не физический ввод: ручная проверка DPI 100/125/150%, разных мониторов, системного выбора файлов, открытия браузера и перетаскивания мышью остаётся необходимой. Пользовательские данные не использовались; `git diff --check` пройден.


Версия 2.6.2 опубликована 12.11.2026 с проверенным Windows EXE. Формат `apps.json` остался версии 5, формат напоминаний — 1.

### Исправлено после первоначальной публикации

- Восстановленные из ZIP настройки больше не перезаписываются старой конфигурацией при закрытии окна или отложенном сохранении геометрии. При неуспешном импорте прежние разрешения записи и состояния таймеров восстанавливаются.
- При ошибке записи во время срабатывания напоминания остаются просроченными для повторной попытки. После успешной записи уведомления ставятся в очередь без повторного добавления на следующих проверках.
- Создание, редактирование, откладывание и удаление напоминаний применяют изменения в памяти только после успешного сохранения. Ошибки записи и последующая отмена не оставляют скрытых правок или дубликатов.

### Пакет сохранности apps.json

- Добавление, удаление, переименование, перемещение, группировка и свойства плиток сохраняются до применения рабочего состояния. Ссылки на существующие `AppItem` сохраняются после успешной записи.
- Создание, переименование, удаление и порядок групп, включая перенос плитки в новую группу, не оставляют неподтверждённых изменений после отказа записи.
- Неудачное добавление или миграция ярлыков не закрепляет новые пути в памяти; неиспользуемые копии, созданные этой попыткой, удаляются. Оригиналы не удаляются, а используемая собственная копия удаляется только после успешного удаления последней связанной плитки.
- Интервалы Pomodoro применяются только после успешной записи; сообщение об успехе больше не появляется при ошибке. Механика таймера не изменена.
- Геометрия, переключатели оформления и основные настройки также записываются через подготовленное состояние, чтобы последующая операция не сохраняла отвергнутые правки.
- При отсутствии `apps.json` существующий `apps.json.bak` проверяется и загружается с предупреждением и блокировкой записи. Для повреждённого основного файла инструкция теперь требует сохранить его отдельно и скопировать `.bak` в `apps.json`, не перемещая резервную копию. Повреждённые файлы автоматически не заменяются.

### Пакет надёжности резервного копирования

- ZIP и отдельный JSON напоминаний записываются в уникальный временный файл рядом с назначением, проверяются и заменяют существующую копию через `File.Replace`, без предварительного удаления. Новое назначение создаётся через `File.Move`; временные файлы удаляются в `finally`.
- Перед заменой ZIP проходит ту же проверку, что импорт: состав, ссылки на ярлыки, корректность JSON, максимум 2000 записей, 10 МиБ на запись и 40 МиБ суммарно. Превышение лимитов не заменяет прежнюю копию.
- Страховочный каталог восстановления теперь содержит также прежние `apps.json.bak` и `reminders.json.bak`. Откат независимо пытается восстановить каждый документ и каждый затронутый ярлык; исходная ошибка импорта и ошибки отката сообщаются отдельно.
- После полного отката возвращаются прежние разрешения записи и состояния таймеров. После неполного отката сохранение старых данных из памяти остаётся заблокированным; страховочная копия сохраняется для повторного восстановления.
- Собственные ярлыки удерживаются, пока на них ссылается текущий `apps.json` или `apps.json.bak`. При следующей успешной смене `.bak` удаляются только известные копии из прежней резервной конфигурации, больше не используемые обоими JSON. Во время многофайлового восстановления очистка отложена до полного успеха.
- Неизвестные файлы в `Shortcuts` не удаляются. При нечитаемой конфигурации или ошибке удаления предпочтено удержание файлов; такие остатки и страховочные каталоги могут требовать ручной проверки. Новый формат данных и история версий файлов не вводились.

### Пакет стабильности запуска и погоды

- До чтения настроек, журналирования и запуска таймеров захватывается глобальный Mutex с SID пользователя. Он действует между сеансами одного пользователя, не объединяя независимые учётные записи. Повторный запуск показывает уведомление и не входит в рабочий код; при невозможности установить защиту запуск также прекращается без записи данных. Штатный выход освобождает Mutex; брошенный Mutex после аварии допускает новый запуск.
- Получение HTTP-ответа, чтение тела и разбор JSON погоды перенесены в фоновую задачу. Общий срок 9 секунд включает заголовки, тело и однократную попытку TLS 1.2. При истечении срока выполняется `Abort`; сетевые потоки, ответы и регистрация отмены освобождаются, позднее исключение фоновой задачи наблюдается.
- JSON ограничен 2 МиБ: проверяется заявленный размер и фактически прочитанные байты, в том числе без `Content-Length`. Неполное тело с известной длиной отклоняется. Сертификаты, HTTPS, диагностические сообщения HTTP, провайдеры и частота обновления не изменены.
- Добавлены 7 многопроцессных сценариев запуска и 11 сценариев локального HTTP-сервера с контролем Dispatcher. Тестовая сборка заменяет только границы запуска UI/уведомления, путь данных и имя Mutex; рабочие настройки и реальные погодные API не используются. На исходном `c104fc5` воспроизведены повторная запись вторым процессом и блокировка Dispatcher при медленном теле ответа.
- Пройдены все 18 новых, 6 заключительных и 80 прежних сценариев; сборка `Build-AppShelf.cmd --no-start --no-pause` успешна без предупреждений компилятора. В итоговом прогоне тайм-ауты занимали около 9 секунд, максимальный перерыв Dispatcher составил 116 мс. Сборка проекта .NET 8 не проверена: SDK в тестовой среде отсутствует.
- Заключительная проверка добавляет ещё 6 сценариев: отказ доступа к Mutex, ошибка определения SID, исключение запуска, исключение освобождения Mutex, медленная десериализация и повтор TLS в пределах общего срока. `Dispose()` Mutex выполняется во вложенном `finally`, даже если `ReleaseMutex()` выбросит исключение. Для этих тестов ошибки SID/освобождения/TLS и задержка десериализации вводятся только в изолированной тестовой сборке; отказ доступа проверяется настоящим запретом в DACL Mutex.
- Требуют ручной проверки: разные Windows-профили и сеансы, разные уровни повышения прав, реальные трей/горячая клавиша и TLS у провайдеров. Синхронный десериализатор нельзя принудительно остановить: по истечении срока ожидание завершается, а уже начатый разбор ограниченного буфера заканчивается в фоне с последующим освобождением ресурсов. Старые сборки без Mutex этой защитой не охватываются.

### Пакет достоверности погоды и удаления Яндекс Погоды

- Интеграция Яндекс Погоды полностью удалена: REST-запросы, заголовок API-ключа, модели ответов, DPAPI-класс, поле ключа и ссылки на сайт с фиксированным Кемеровом. Остались MET Norway и Open-Meteo, без ключа для личного некоммерческого использования. Старое `weatherProvider: "yandex"` нормализуется в `metno` при чтении основного JSON и `.bak`, в том числе после восстановления ZIP; остальные настройки и версия формата не меняются. Исходный JSON не переписывается самим чтением, нормализованное значение попадёт в следующее штатное сохранение. Ранее сохранённый `yandex-weather-key.dpapi` не читается, не изменяется и не удаляется.
- Отсутствующая ощущаемая температура MET Norway больше не подменяется обычной. `apparent_air_temperature` используется только при наличии; иначе текущий и дневной показатель — «н/д». Собственные формулы не вводились. При неполных точках соответствующий дневной диапазон остаётся недоступным, а не дополняется нулями.
- Числовые поля ответов и дневные массивы MET Norway/Open-Meteo различают отсутствие, JSON `null` и настоящий ноль. Обязательны текущая температура и корректные координаты города; дневные даты проверяются до использования. Отсутствующие необязательные температуры/погодные коды показываются как «н/д», вероятность осадков — прочерком. Работающая обработка отсутствия осадков, настоящего нуля и отрицательных температур сохранена.
- MET Norway отклоняет неверное время точки и отсутствие обязательного `instant.details` в отображаемом периоде: такие записи больше не исчезают молча с подстановкой более поздней точки вместо текущей погоды или показом неполного диапазона.
- MET Norway получает IANA ID зоны из уже используемого геокодера. На .NET Framework он сопоставляется с Windows ID через системную ICU, после чего каждая UTC-точка переводится через `TimeZoneInfo` с правилами DST. Встроенное Кемерово использует Windows-зону UTC+7. Неизвестная зона или недоступная системная ICU дают явную ошибку, без часового пояса компьютера и без нового сервиса, пакета или таблицы городов. Для IANA-сопоставления на Framework нужна Windows 10 1903+; .NET 8 может распознавать ID напрямую.
- Метки дневного прогноза показывают даты города вместо безусловного «Сегодня» у первой строки. Диапазоны MET Norway явно подписаны как диапазоны по точкам прогноза, не измеренные суточные экстремумы.
- Актуальность результата и ошибки проверяется по городу, провайдеру и ревизии погодных настроек. При изменении настроек устаревшие данные очищаются сразу; после завершения старого запроса выполняется одно обновление новых настроек, без бесконечного повтора при ошибке. Переключение A→B→A и отключение погоды также аннулируют старый результат.
- Для MET Norway сохраняются только отметки времени попыток по городу в текущем процессе, не погодные данные: повторный запрос не выполняется раньше 3 часов, включая ошибки и возврат к прежнему источнику. Эти отметки не сохраняются между запусками и не объединяют разные написания города. Частота Open-Meteo остаётся 30 минут; автоматического переключения источников и нового погодного кеша нет.
- Документация: [MET Norway](https://api.met.no/weatherapi/locationforecast/2.0/documentation), [модель MET](https://docs.api.met.no/doc/locationforecast/datamodel.html), [геокодер Open-Meteo](https://open-meteo.com/en/docs/geocoding-api), [системная ICU Windows](https://learn.microsoft.com/en-us/windows/win32/intl/international-components-for-unicode--icu-). В журнале MET заявлено добавление `apparent_air_temperature` в августе 2026, но опубликованная схема/страница модели ещё не перечисляют его: наличие поля не предполагается обязательным.
- Пройдены 61 новый сценарий (57 основных и 4 с отсутствующей ICU) на контролируемых JSON и отложенных задачах, включая границы суток, весенний/осенний DST, смену города/источника и совместимость старых JSON/ZIP без изменения файла ключа. Повторно пройдены все 104 прежних сценария; стандартная сборка .NET Framework и `git diff --check` успешны. Реальные погодные API и рабочие пользовательские данные в автоматических тестах не используются. .NET 8 SDK отсутствует, сборка этой цели не проверена; реальный интерфейс и работа на других версиях Windows требуют ручной проверки.
- Заключительная проверка на установленном .NET Framework 4.8.1 (Release 534296) подтвердила реальные сопоставления ICU: `Asia/Novokuznetsk` → `North Asia Standard Time`, `Europe/Berlin` → `W. Europe Standard Time`, `America/New_York` → `Eastern Standard Time`; проверены зимние/летние смещения и оба перехода DST Берлина/Нью-Йорка. Режим тестов `-WithoutIcu` вызывает настоящий отказ загрузки DLL только в тестовой сборке и проверяет явную ошибку для IANA ID при сохранении работы встроенной Windows-зоны. Отдельная среда с исходной .NET Framework 4.8 недоступна.
- Изменения `BackupManager.cs` ограничены двумя текстами, удаляющими упоминания интеграции с ключом. Дополнительные проверки ZIP с прежним `yandex` подтвердили побайтовое сохранение исходных документов и их `.bak` в страховочной копии, полный/неполный откат, сохранение исходной ошибки, повторное восстановление и неизменность файла старого ключа. Нормализация провайдера выполняется при чтении `ConfigStore`, не внутри алгоритма отката.

### Пакет интерфейса и календарных повторов напоминаний

- Подтверждено реальным рендером WPF: `PART_ContentHost` повторно применял `Padding` как внешний отступ, обрезая текст названия и уже заданное время. Убран лишний отступ в общем шаблоне TextBox; шаблон учитывает `BorderThickness` и `VerticalContentAlignment`. Ввод, выделение, замена и удаление текста оставлены стандартным WPF.
- Редактор остался 440 × 360 DIP, но поля размещены компактнее, дата и время — рядом. Кнопки закреплены снизу вне прокрутки; при уменьшении окна прокручиваются поля, а не кнопки. Поля и кнопки центрированы по вертикали. Только окна напоминаний получили тёмные шаблоны DatePicker, Calendar и ComboBox, включая дни, выбор месяца/года и раскрывающийся список; внешние UI-библиотеки не добавлялись.
- Время отображается в `HH:mm` с минутной точностью. Ошибки названия, даты, времени и прошедшей даты показываются внутри формы без закрытия и потери ввода. Неверная введённая дата больше не заменяется молча прежним значением DatePicker; исправление выбором той же даты календаря также проверено.
- После ручной проверки единое текстовое поле времени заменено компактным составным элементом: независимые часы 00–23 и минуты 00–59 с четырьмя стрелками, клавишами ↑/↓ и цифровым вводом. Минутный шаг — 1, границы останавливают изменение без переноса соседнего поля или даты. Одиночные цифры дополняются нулём при завершении ввода, неверные клавиатурный ввод и вставка не заменяют прежнее значение, пустое промежуточное поле не сохраняется и не сбрасывается стрелкой. Клик стрелки переводит фокус в соответствующее поле; Tab пропускает кнопки стрелок. Новая форма сохраняет начальное время +30 минут, редактирование — ранее сохранённое время. Внешние библиотеки и изменения календарной логики не потребовались.
- К `once`/`daily`/`weekly` добавлены `monthly` и `yearly`. Необязательные `repeatDay`/`repeatMonth` сохраняют календарный отсчёт: число 31 возвращается после короткого месяца, 29 февраля — после обычных лет, включая невисокосный 2100 год. Изменение только названия/времени сохраняет отсчёт; изменение даты/режима задаёт его заново. Версия документа напоминаний остаётся 1, существующие поля не менялись.
- Пропущенные повторы дают одно уведомление на напоминание и следующую строго будущую дату с прежним местным временем. Новые даты и календарные поля сначала рассчитываются на копиях и записываются; рабочие объекты и очередь уведомлений меняются только после успешного сохранения. Ошибка записи, отмена и перезапуск не закрепляют отвергнутые правки и не создают дубликатов после успешной обработки.
- JSON и ZIP используют общую проверку ReminderStore для прежних и новых режимов и календарных полей. Изменение BackupManager ограничено этой проверкой: алгоритмы безопасной замены, страховочных копий и отката сохранены. Старые напоминания без новых полей читаются; календарный отсчёт при их отсутствии берётся из имеющейся `dueLocal`, без попытки угадать утраченное число.
- Пройдены 74 сценария пакета №5 (59 основной части и 15 нового элемента времени) и все 165 прежних: всего 239. Старые UI-проверки адаптированы к двум числовым полям; однозначные часы/минуты теперь проверяются как нормализуемый ввод, а некорректная длина — отдельным случаем. Тестовые сборки .NET Framework и стандартная сборка `Build-AppShelf.cmd --no-start --no-pause` успешны; блокировка выходного EXE устранена штатным закрытием приложения. `git diff --check` пройден. Проверены реальные HWND, текстовые события и команды WPF, геометрия, рендер редактора/календаря/списка и программное масштабирование содержимого 1/1.25/1.5; нативный коэффициент устройства WPF в тестовой среде — 1.25. Это не изменение реального DPI Windows. Основную форму пользователь проверил вручную до добавления нового элемента времени; его ручная проверка ещё требуется, особенно OS DPI 100/125/150%, разные мониторы, мышь/клавиатура и экранный диктор. Старые сборки не поддерживают новые типы повторения; .NET 8 SDK отсутствует, сборка этой цели не проверена. Рабочие пользовательские данные и реальные погодные API при тестировании не использовались.

### Проверки и ограничения

- Все 23 сценария нового изолированного набора прошли: запись и отказы записи для приложений, ярлыков, групп, Pomodoro, геометрии, настроек, миграции и восстановления `.bak`, включая повторную попытку и повторное чтение данных.
- Исходные дефекты воспроизводятся на коммите `536effc`; на исправленных исходниках проверки проходят. Повторно пройдены 7 сценариев ZIP, 8 сценариев срабатывания напоминаний и 11 сценариев их редактирования. Реальная сборка Windows/.NET Framework завершилась без ошибок и предупреждений компилятора.
- Для резервного копирования добавлен 31 сценарий: замена ZIP/JSON, реальные блокировки файлов, управляемые сбои импорта и отката, повторное восстановление, точные границы лимитов и их превышение на одну запись/байт, проверки опасных ZIP-записей, удержание и очистка ярлыков `.bak`, сохранность пользовательских оригиналов. Все они и 49 существующих сценариев проходят на временных данных. Ожидание немедленного удаления общей копии в старом тесте уточнено: удаление разрешается после смены `.bak`.
- Проверка чтения после повторного создания окна не заменяет пользовательское тестирование отдельного EXE. Сбои питания и завершение процесса между записью и показом уведомления этими исправлениями не устраняются. Конкуренция экземпляров новых сборок закрыта отдельной защитой запуска, описанной выше.

### Отдельно проверить перед выпуском

- Неполный откат после перезапуска процесса: блокировка записи хранится только в памяти. После перезапуска приложение не определяет автоматически незавершённое восстановление; необходимо проверить сценарий ручного восстановления из сохранённого страховочного каталога.
- Совместимость `File.Replace` с другими файловыми системами и сетевыми/съёмными носителями: переносимость и гарантии замены на них не подтверждены. Проверить успешную замену и сохранность прежнего файла при отказе; небезопасный запасной вариант с предварительным удалением назначения не используется.

## [2.6.1] — 2026-11-10

### Исходная версия приложения

- Зафиксирован исходный код AppShelf WPF 2.6.1 из архива `AppShelf-WPF-2.6.1.zip`.
- Исправлена ошибка компиляции `CS0136` в `BackupManager.cs`: внутренняя локальная переменная получила имя `shortcutFileName`.
- `Build-AppShelf.cmd` сохранён без UTF-8 BOM, мешавшего `cmd.exe` обработать первую строку.
- Метод поиска визуального родителя называется `FindVisualAncestor`, поэтому предупреждение `CS0108` о скрытии `DependencyObject.VisualParent` устранено.
- По сравнению с 2.6 сохранено автоматическое восстановление размеров, положения и состояния главного окна, включая возврат на основной монитор при недоступности сохранённого экрана.

### Организация репозитория

- Добавлены `.gitignore`, документация проекта, план развития и правила работы агентов.
- В `Build-AppShelf.cmd` добавлены необязательные флаги `--no-start` и `--no-pause` для автоматической сборки; без флагов прежнее поведение сохранено.
- Добавлен GitHub Actions workflow для компиляции Windows EXE и загрузки его как artifact без автоматического Release.

### Проверка

- Локальная сборка на Windows компилятором .NET Framework завершилась успешно, код возврата `0`; ошибок и предупреждений компилятора не выведено.
- Пользовательское тестирование интерфейса, запуска ярлыков, сетевых сервисов и резервного копирования в рамках первоначальной публикации не выполнялось.
