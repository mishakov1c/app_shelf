// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.33.2.0")]
[assembly: AssemblyFileVersion("2.33.2.0")]
[assembly: AssemblyInformationalVersion("2.33.2-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.33.2-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Устойчивость плагинов после сна Windows: фактическое пробуждение определяется по монотонному разрыву времени, Resume и альтернативное обнаружение объединены в один поток восстановления, фоновые IPC-запросы не возобновляются раньше проверки плагинов. Совместимость с MyDayPlugin 0.2.4, NetworkPlugin 1.2.4. Бета требует ручной приёмки.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Plugin resilience after Windows sleep: actual wake is detected from the monotonic time gap, Resume and the alternative detector share one recovery flow, and background IPC requests never resume before plugins are checked. MyDayPlugin 0.2.4 and NetworkPlugin 1.2.4 compatible. Beta requires desktop acceptance.")]
