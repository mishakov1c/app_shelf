# Участие в разработке / Contributing

Please use Russian or English for issues and pull requests. Do not attach real profiles, credentials, clipboard contents, tokens or sensitive logs.

## Сборка / Build

```cmd
Build-AppShelf.cmd --no-start --no-pause
```

Windows 10/11, .NET Framework 4.8. Run the regression scripts with Windows PowerShell 5.1 in STA mode, on an isolated test profile. Do not run destructive restore or update tests on your only copy of real data.

```powershell
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File tests\Package6Ui.Tests.ps1
```

For a release candidate, all test scripts must pass. The regular build workflow does not publish a release; designated release commits trigger the approved full Windows regression and publication workflows. See [update documentation](docs/github-updates.md). Report which tests were run and which manual checks remain. Separate feature branches and reviewable pull requests are preferred. Do not change the version or trigger release publication in ordinary feature PRs.

See [ROADMAP](ROADMAP.md), [plugin architecture](docs/plugin-architecture.md), and [LICENSE](LICENSE).
