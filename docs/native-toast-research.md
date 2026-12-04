# Native toast research — C# only

The C++ experiment was retired. Its green build did not prove real shell activation. The replacement is a test-only C# / Windows PowerShell 5.1 experiment in tests/NativeToastProbe.Tests.ps1, executed by the existing full Windows regression workflow. No new workflow, executable in the release, NuGet package or AppShelf runtime code.

The test checks (1) managed COM callback exposed through IUnknown and called via the native vtable, with distinct payloads, reversed order, duplicate/invalid rejection; (2) .NET Framework reflection-based Windows Runtime projection and toast object construction, using two distinct launch payloads. It deliberately does not call Show, register COM, install a shortcut or modify AppShelf.

Production integration remains blocked until a real notification click is demonstrated. Windows needs an identity and a means to activate the process (e.g. classic AUMID + shortcut + COM local server). A successful test here proves neither Windows shell delivery nor activation from Notification Center. Any changes to registration, startup, packaging, dependencies or the alternate .NET 8 build must be designed and agreed before integration. Keep the legacy transport until verified.

References:
- https://learn.microsoft.com/en-us/windows/win32/api/notificationactivationcallback/nn-notificationactivationcallback-inotificationactivationcallback
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/win32_tile_badge_notif/respond-to-toast-activations
- https://learn.microsoft.com/en-us/windows/win32/shell/enable-desktop-toast-with-appusermodelid
- https://learn.microsoft.com/en-us/dotnet/api/microsoft.toolkit.uwp.notifications.desktopnotificationmanagercompat?view=win-comm-toolkit-dotnet-7.1

## Opt-in real desktop experiment (not CI)

On Windows 10/11, after approval, run from the repository using non-elevated 64-bit Windows PowerShell 5.1:

```powershell
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\tests\NativeToastProbe.Tests.ps1 -Interactive
```

The ordinary test has no registry writes. The interactive flag adds two GUID-scoped temporary keys under HKCU Software\\Classes (AppUserModelId and CLSID), uses the in-process managed class factory, and sends two silent notifications. This registry-only identity strategy is based on the archived Windows Community Toolkit implementation, not a guarantee for all Windows versions. No shortcut, additional executable, elevation, AppShelf data or production registration is used. Click B then A in Notification Center. Success requires both native payloads in order and cleanup. If the process is killed, the two printed temporary registry paths and possibly its own notification history may remain; remove only those unique keys. Cold start is intentionally unsupported (the temporary LocalServer32 command exits without doing work). Do not reuse this registration for production. Real shell behavior is unverified until this check passes.

Reference: https://github.com/CommunityToolkit/WindowsCommunityToolkit/blob/main/Microsoft.Toolkit.Uwp.Notifications/Toasts/Compat/ToastNotificationManagerCompat.cs

If interactive delivery fails, retain the entire console output, including `STEP`, `FAIL stage`, nested exception types and hexadecimal HRESULTs. The diagnostic prints the original failure before cleanup. Removal of each temporary key is logged; verify the two printed GUID-scoped keys are absent if cleanup fails. No change to registration or delivery semantics is made by this diagnostic revision.

Manual result 04.12.2026: registration and CreateToastNotifier succeeded, but the first read of Setting failed with 0x80070490; both keys were removed. The archived Toolkit explicitly initializes an unpackaged notification identity by sending a suppressed, short-lived toast before reading Setting. The probe now creates such a silent bootstrap toast, clears only its unique AUMID history, then checks Setting before sending A and B. The setting check is retained, no Windows restrictions are changed. The ordinary CI constructs and verifies the bootstrap object without sending it. References: ToastNotifierCompat.cs (Setting) and ToastNotificationManagerCompat.cs (PreRegisterIdentityLessApp) in the archived Windows Community Toolkit.

## Manual acceptance and production integration

On 04.12.2026 the user reported `Received: probe:B, probe:A` and `PASS real shell callback, reverse order, temporary registration removed`. Both unique registry keys were removed. This validates the running-process, C# WinRT/COM registry-only experiment on the user's machine, not the production transport, Windows cold start, other Windows versions or update/move scenarios.

Stage 3d introduces a thread-safe production activation-ticket ledger (not yet connected to native delivery): opaque random IDs, one-time consumption, explicit send-failure discard, max 128 live requests, 24-hour expiry, process-local state only and shutdown invalidation. No request fields in the OS activation argument. Unit/regression tests cover reverse order, duplicate/foreign/stale IDs, capacity, expiry, failed send, disposal and concurrent consumption. Production registration and lifecycle remain a separate integration step; no system registration has been added to AppShelf yet.

Stage 3e: production `NativeNotificationSession` connects the ticket ledger to an injected sender and dispatcher-posting callback. The sender distinguishes unavailable before submission (legacy fallback permitted), OS suppression (handled, no fallback), and submitted (retain the ticket). Unknown results and thrown ambiguous submissions propagate; their tickets are discarded. Reverse order, suppression, unavailable, failed send, invalid result and disposal are covered by regression. Native registration, actual WinRT sending and WPF wiring are still not implemented in this stage. The production dispatcher must recheck shutdown when executing posted navigation.

Stage 3f: `WinRtNotificationSender` uses the verified .NET Framework projection to construct and submit safe XML. Only opaque ticket is used as launch argument; display text is XML escaped and bounded. Timer/reminder sounds retain the existing explicit audio path, other toast types use Windows default audio. `Setting` is read each time; a first-use 0x80070490 can trigger one suppressed bootstrap with tag-specific removal. No retry via legacy after a native submission exception. The WPF session attachment point now routes accepted callbacks through the dispatcher and disposes the session on close. Tests build actual WinRT toast objects without delivery and exercise real WPF routing with an injected sender. Nothing attaches the native session in production startup yet. COM registration, identity lifetime and live AppShelf manual acceptance are still pending.

Stage 3g.1: AppShelf now has the production managed COM callback and class factory implementing the same ABI as the manually accepted probe. The callback validates AUMID, arguments and absence of unsupported user-input data, returns HRESULTs without leaking exceptions, and closes its delegate on revocation. `NativeToastClassRegistration` registers only the in-process class object using a caller-supplied CLSID, and revokes it on the owning apartment. The regression exercises production callback identity/reverse order/duplicates, QueryInterface and real CoRegisterClassObject/CoRevokeClassObject with a fresh GUID, without any persistent registry writes. The production startup still does not attach the transport; the next step is scoped identity registration and startup/shutdown wiring. Cold start is not implemented.

Stage 3g.2 provides opt-in `AppShelf.exe --native-toast-trial`. It registers a GUID-scoped temporary AUMID/CLSID, attaches WinRT delivery to MainWindow, and clears only its own history and marked keys on normal shutdown. The LocalServer32 command `--native-toast-inactive` exits before data access or the mutex, including with extra COM arguments. Ordinary startup still uses NotifyIcon. The integrated COM registration is on the WPF STA, not the manually accepted MTA probe. Actual shell activation and cleanup require live acceptance. Killed processes or denied cleanup may leave unique trial keys. This is not the final stable product identity. CI tests startup argument policy, not registry or real shell behavior. Accept zero user-input count as in the accepted probe, irrespective of the unused pointer.

## Acceptance gate for the integrated trial

Build 9d908b6 passed CI 47393936512 (31 scripts, StartupSound 54/54, Package6Ui 96/96). The trial is ready for real desktop acceptance; this CI does not establish shell activation of AppShelf itself.

1. Back up the current profile, exit AppShelf via its tray Exit command, extract the CI artifact to a separate directory, and launch with `--native-toast-trial`. Do not overwrite the stable executable.
2. Turn off session mute, allow AppShelf notifications in Windows, trigger countdown and Pomodoro notifications, and inspect the Windows notification center. Activate B then A. Each must route to its own window. Retained notifications must not be misrouted to the most recent request.
3. Enable mute and trigger another notification. No new native toast, legacy balloon or application-owned sound should be produced. After unmute, new notifications should work.
4. Exit using the tray Exit command. The trial's unique AUMID/CLSID keys and history should be removed. A stale activation must not start or modify the profile. CI additionally tests the real entry-point behavior of the inactive COM command both with and without an existing owner.
5. Restart normally and confirm the legacy transport remains available. If trial startup or delivery fails, report the relevant new entries from %APPDATA%\AppShelf\error.log and the exact visible behavior.

## Proposed durable identity policy (not implemented or approved)

Use a fixed product AUMID and fixed CLSID, owned by AppShelf and shared across compatible versions and moves of the single EXE. Avoid new per-launch Windows identities, which cannot preserve OS notification preferences. Keep the single-profile mutex and do not modify system-wide registry keys or notification settings. Validate ownership and expected values before writing; refuse collisions with foreign keys. Make registry installation transactional with partial-write rollback and test moving the executable, failed writes, stale owned registration and foreign collisions. Keep per-process activation tickets, and do not start AppShelf from a stale click. The stable registration's lifetime must be decided explicitly, including how removal works for a portable executable and how to preserve Windows notification preferences across exit and restart. No stable default activation before the live trial passes and this lifecycle policy is accepted.
