// Shared assembly metadata for .NET Framework and .NET 8 build paths.
// At release preparation, update the version AND the matching release notes below.
// The About dialog reads only metadata embedded in the compiled executable.
using System.Reflection;
[assembly: AssemblyVersion("2.26.0.0")]
[assembly: AssemblyFileVersion("2.26.0.0")]
[assembly: AssemblyInformationalVersion("2.26.0-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.26.0-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Русский и английский интерфейс AppShelf: выбор языка в настройках, применение после полного перезапуска.\n" +
    "Переведены настройки, нижняя панель, погода, таймеры, напоминания, подборки, резервные копии и менеджер плагинов.\n" +
    "Сохранены пользовательские данные, прежний API плагинов и идентификаторы размеров окон. Плагины переводятся отдельно.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Russian and English AppShelf interface: select a language in Settings and restart AppShelf completely.\n" +
    "Localized settings, bottom panel, weather, timers, reminders, collections, backups and plugin manager.\n" +
    "User data, the existing plugin API and window-size identities are preserved. Plugins are localized separately.")]
