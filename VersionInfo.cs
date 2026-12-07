// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.33.1.0")]
[assembly: AssemblyFileVersion("2.33.1.0")]
[assembly: AssemblyInformationalVersion("2.33.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.33.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Устойчивость плагинов после сна Windows: рабочие дедлайны IPC не истекают во сне, ограниченная автоматическая перезагрузка включённых плагинов после пробуждения, запуск из индикатора ошибки и диагностический журнал жизненного цикла. Совместимость с NetworkPlugin 1.2.4 и MyDayPlugin 0.2.3. Ручная приёмка на реальном ноутбуке после сна пройдена.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Plugin resilience after Windows sleep: IPC deadlines count working time only, one bounded automatic restart of enabled plugins after wake, Start from the error indicator, and lifecycle diagnostics. NetworkPlugin 1.2.4 and MyDayPlugin 0.2.3 compatible. Real-laptop acceptance after sleep passed.")]
