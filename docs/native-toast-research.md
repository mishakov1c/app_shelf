# Native toast research — C# only

The C++ experiment was retired. Its green build did not prove real shell activation. The replacement is a test-only C# / Windows PowerShell 5.1 experiment in tests/NativeToastProbe.Tests.ps1, executed by the existing full Windows regression workflow. No new workflow, executable in the release, NuGet package or AppShelf runtime code.

The test checks (1) managed COM callback exposed through IUnknown and called via the native vtable, with distinct payloads, reversed order, duplicate/invalid rejection; (2) .NET Framework reflection-based Windows Runtime projection and toast object construction, using two distinct launch payloads. It deliberately does not call Show, register COM, install a shortcut or modify AppShelf.

Production integration remains blocked until a real notification click is demonstrated. Windows needs an identity and a means to activate the process (e.g. classic AUMID + shortcut + COM local server). A successful test here proves neither Windows shell delivery nor activation from Notification Center. Any changes to registration, startup, packaging, dependencies or the alternate .NET 8 build must be designed and agreed before integration. Keep the legacy transport until verified.

References:
- https://learn.microsoft.com/en-us/windows/win32/api/notificationactivationcallback/nn-notificationactivationcallback-inotificationactivationcallback
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/win32_tile_badge_notif/respond-to-toast-activations
- https://learn.microsoft.com/en-us/windows/win32/shell/enable-desktop-toast-with-appusermodelid
- https://learn.microsoft.com/en-us/dotnet/api/microsoft.toolkit.uwp.notifications.desktopnotificationmanagercompat?view=win-comm-toolkit-dotnet-7.1
