# Native toast transport: isolated experiment

Not part of the AppShelf build or release. No .NET change, application data access, or runtime dependency introduced. CI compiles a standalone native Windows SDK executable and checks the COM callback through its class factory. It does NOT send notifications, register classes or create shortcuts in CI.

## Interactive check (only after explicit approval)

Run the standalone artifact from the separate workflow in a normal signed-in Windows desktop session with notifications enabled. `ToastProbe.exe --interactive` creates a unique temporary HKCU CLSID registration and Start-menu shortcut. The experiment sends two silent toasts with distinct launch payloads A/B. Click B first, then A from Notification Center, before 120 seconds. Expected callback order is B then A, with duplicate and foreign arguments rejected. The process attempts to clear its own toasts and remove its own shortcut and registry key on normal exit/error; forced termination can leave the printed temporary paths behind. No elevation. No changes to the real AppShelf registration or settings. Do not run as administrator. A failure or timeout is not proof of successful shell activation. The experiment intentionally has no cold-start support and does not open AppShelf.

Before any production integration: verify actual clicks on Windows 10/11, foreground/background/tray, stale notifications, portable move/update, single-instance activation and shutdown/cold-start policy. Any persistent registration, shortcut or new dependency must be agreed separately. Legacy NotifyIcon remains the production fallback. A green self-test is not equivalent to native click acceptance.

Microsoft references:
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/win32_tile_badge_notif/respond-to-toast-activations
- https://learn.microsoft.com/en-us/windows/win32/shell/enable-desktop-toast-with-appusermodelid
- https://learn.microsoft.com/en-us/windows/apps/develop/cpp-winrt/author-coclasses
