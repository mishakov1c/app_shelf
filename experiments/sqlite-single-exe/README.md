# SQLite single-EXE feasibility experiment

No production code changed. This standalone C# probe uses the same .NET Framework csc toolchain as AppShelf and the Windows inbox winsqlite3.dll through a small P/Invoke wrapper restricted to the system directory. No NuGet package, external redistributable DLL, .NET 8, extraction or installer is required.

Run on Windows x64 with .NET Framework 4.8: powershell.exe -NoProfile -ExecutionPolicy Bypass -File experiments/sqlite-single-exe/Run-Probe.ps1.

CI: Windows Server 2022/2025, AnyCPU, x86, x64. Tests 100,000 synthetic rows, UTF-8 data and filename, indexed monthly range, single-row update, rollback, competing connection, reopening, integrity and SQLite online backup. The isolated database is a data file in TEMP, not part of the distributed executable. It is deleted after each run.

Limitations: these are Windows Server CI runners, not an actual Windows 10/11 desktop acceptance. The system SQLite version varies with OS updates. This is a disposable probe, not a production SQLite store; migration, error handling, data access contracts, performance on user hardware and full AppShelf integration remain separate tasks. If native SQLite is absent/incompatible, do not migrate or overwrite JSON. Reference: https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions
