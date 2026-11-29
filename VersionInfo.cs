// Shared assembly metadata for .NET Framework and .NET 8 build paths.
// At release preparation, update the version AND the matching release notes below.
// The About dialog reads only metadata embedded in the compiled executable.
using System.Reflection;
[assembly: AssemblyVersion("2.25.1.0")]
[assembly: AssemblyFileVersion("2.25.1.0")]
[assembly: AssemblyInformationalVersion("2.25.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.25.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Индикатор доступных обновлений в нижней панели: количество новых версий ядра и плагинов, подсказка с версиями, открытие общего центра обновлений.\n" +
    "Работает во всех режимах панели, скрывается при отсутствии обновлений и не зависит от всплывающих уведомлений.")]

[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Available updates indicator in the bottom panel: number of new core and plugin versions, version tooltip and a link to the update center.\n" +
    "Works in every panel mode, hides when no updates are available and does not depend on pop-up notifications.")]
