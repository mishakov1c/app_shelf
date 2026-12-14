// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.34.1.0")]
[assembly: AssemblyFileVersion("2.34.1.0")]
[assembly: AssemblyInformationalVersion("2.34.1-beta.12")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.34.1-beta.12")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "«Дневник тренировок» по умолчанию выключен. Включите его в «Настройки → Встроенные модули», сохраните настройки и откройте «… → Дневник тренировок».\n" +
    "Введите название упражнения или выберите его из истории. Для каждого подхода есть отдельная ячейка повторов. Вес в килограммах указывать необязательно.\n" +
    "«Повторить прошлую» копирует упражнения, повторы и вес в черновик на сегодня. Исходная тренировка не меняется. В истории можно исправить или удалить запись.\n" +
    "Записи хранятся только на этом ПК. Отключение модуля их не удаляет. Синхронизации с PocketHub и резервного копирования дневника в AppShelf пока нет.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Workout Journal is off by default. Enable it in Settings → Built-in modules, save your settings, then open … → Workout Journal.\n" +
    "Enter an exercise name or choose one from your history. Each set has its own cell for repetitions. Weight in kilograms is optional.\n" +
    "Repeat last workout copies exercises, repetitions and weights into a draft for today without changing the original. You can edit or delete saved workouts in History.\n" +
    "Entries stay on this PC even if you disable the module. PocketHub sync and AppShelf backups do not include the journal yet.")]
