# Участие в разработке / Contributing

Please use Russian or English for issues and pull requests. Do not attach real profiles, credentials, clipboard contents, tokens or sensitive logs.

## Сборка / Build

```cmd
Build-AppShelf.cmd --no-start --no-pause
```

Windows 10/11, .NET Framework 4.8. Build and run automated checks in GitHub Actions; local runs require explicit approval from the project owner. Run the regression scripts with Windows PowerShell 5.1 in STA mode, on an isolated test profile. Do not run destructive restore or update tests on your only copy of real data.

```powershell
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File tests\Package6Ui.Tests.ps1
```

For a release candidate, all test scripts must pass. The regular build workflow does not publish a release; designated release commits trigger the approved full Windows regression and publication workflows. See [update documentation](docs/github-updates.md). Report which tests were run and which manual checks remain. Separate feature branches and reviewable pull requests are preferred. Do not change the version or trigger release publication in ordinary feature PRs.

## Branch responsibility and integration

- Each developer is responsible for fixing CI failures in their own working branch until CI succeeds.
- Ed owns integration, the final regression run, builds, releases and shared project documentation. For the exact scope of branch pushes and release authorization, see [AGENTS.md](AGENTS.md).
- Do not weaken tests to make CI pass.
- Do not fix failures in another developer's working branch without agreement.
- Report a defect in another implementation to its owner, or fix it in the integration branch when required for correct integration.
- A green CI run for an individual branch does not replace the mandatory CI run of the integrated version.

See [ROADMAP](ROADMAP.md), [plugin architecture](docs/plugin-architecture.md), and [LICENSE](LICENSE).
