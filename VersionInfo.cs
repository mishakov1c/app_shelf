// Shared assembly metadata for .NET Framework and .NET 8 build paths.
// At release preparation, update the version AND the matching release notes below.
// The About dialog reads only metadata embedded in the compiled executable.
using System.Reflection;
[assembly: AssemblyVersion("2.25.0.0")]
[assembly: AssemblyFileVersion("2.25.0.0")]
[assembly: AssemblyInformationalVersion("2.25.0")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.25.0")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Автоматическая проверка обновлений AppShelf и установленных плагинов: раздельное включение, периодичность, проверка после запуска и выбор каналов.\n" +
    "Общее уведомление и список новых версий, ручная проверка, напоминание через 6 часов. Общий кэш и учёт ограничений GitHub API. Скачивание и установка только вручную.")]
