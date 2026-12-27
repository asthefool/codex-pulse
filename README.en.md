<p align="center">
  <img src="assets/pulse.svg" width="100%" alt="Codex Pulse">
</p>

<p align="center"><strong>Watch speed, latency and context beside the Codex composer. Click to trace each request.</strong></p>

<p align="center">
  <a href="https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-win-x64.zip"><strong>↓ Download for Windows · v0.3.10</strong></a><br>
  <a href="https://github.com/asthefool/codex-pulse/releases/tag/v0.3.10">Release notes</a> ·
  <a href="https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/SHA256SUMS.txt">SHA-256</a> ·
  <a href="README.md">简体中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="assets/calls.png">
    <source media="(prefers-color-scheme: dark)" srcset="assets/demo-night.gif">
    <img src="assets/demo-day.gif" width="720" alt="Demo recording showing turn 13, step 51, agent filters and anomaly detection">
  </picture>
</p>

<p align="center">
  <sub>Synthetic data · <a href="assets/calls.png">Light still</a> · <a href="assets/steps-dark.png">Dark still</a> · <a href="src/CodexPulse/Demo.cs">Demo source</a></sub>
</p>

## Why did step 51 cost so much more?

Expand turn 13 in the demo. Two consecutive requests use the same model and reasoning effort, each with about 150,000 input tokens. The cache explains most of the difference.

| Main chat | [Step 51](assets/steps-dark.png) | [Step 52](assets/calls.png) |
| :--- | ---: | ---: |
| Input tokens | 151,410 | 154,027 |
| Cache hit | **0%** | **99.6%** |
| First token | 3.47 s | 1.28 s |
| Speed | 64.7 tok/s | 79.2 tok/s |
| Estimate | **$1.25** | **$0.088** |

Only **550 input tokens** were new in step 52. The other 153,477 were priced as cache reads. Select **仅异常** to find step 51, then click its row to see how the 11.11 seconds split into 3.47 seconds of waiting and 7.64 seconds of output.

Cost estimates use built-in API rates and may differ from subscription billing. Per-step timing requires [matching local codex-lb records](#reading-the-dashboard). Usage, cache hits and estimates work without them.

## Getting started

Codex Pulse is an independent **Windows 11 x64** tool, unaffiliated with OpenAI. The interface is in **Simplified Chinese**. All processing is local. No API key is required.

1. Download [`CodexPulse-0.3.10-win-x64.zip`](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-win-x64.zip) and check its SHA-256 against [SHA256SUMS.txt](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/SHA256SUMS.txt). The executable is unsigned. Verify the source before running it.
2. Extract the whole folder to a user-writable location. Launch `CodexPulse.exe` as a regular user. The portable build includes the .NET desktop runtime.
3. Choose **体验演示** for a synthetic demo, **本地记录** for local history or **连接 Codex** to attach to an open local chat. Hold the status bar for about 0.2 seconds, then drag it horizontally. Release to save its position. Right-click it for settings or to exit.

<p align="center">
  <img src="assets/welcome.png" width="474" alt="First launch with demo, history and connect options">
</p>

**Connected but the bar is invisible?** Run `.\CodexPulse.exe --welcome` in PowerShell from the extracted folder to reopen setup. Enable **兼容显示** (compatibility mode) and click **连接 Codex**.

The default is an embedded bar. Compatibility mode uses an overlay owned by Codex for both the bar and the panel. It hides when Codex is minimized or another app takes focus. A successful connection saves your choice. Changes in **设置** apply on the next connection.

Exit the old version before upgrading. If its bar is missing, run `.\CodexPulse.exe --exit`. Keep `preferences.json` beside the new executable to retain settings. The app creates no startup task. To remove it, exit the app and remove its folder.

| Option | Purpose |
| --- | --- |
| `--demo` | Explore sample data without reading real sessions. |
| `--window` | Browse local sessions without launching Codex. Standalone settings last until the window closes. |
| `--welcome` | Open setup. If the monitor is already running, it disconnects and returns to setup. |
| `--follow` | Wait up to 60 seconds for the desktop window. |
| `--details` | Request the embedded dashboard after the composer is available. |
| `--exit` | Ask the embedded instance or welcome screen to exit. |
| `--self-test` | Run offline regression checks. Exit code 0 indicates success. |
| `--demo-shots <directory>` | Render synthetic screenshots for sharing. |

## Reading the dashboard

| Tab | What it shows |
| --- | --- |
| 概览 | Recent output speed, context breakdown and available quota information. |
| 调用明细 | Expand a turn, inspect individual steps or compare model and effort totals across all matching pages. Filter by source, model, effort and anomalies. |
| 用量统计 | Today or the last 7, 14 or 30 days, with usage, cost and rankings. |
| 代理与会话 | Inspect another local session without navigating away from the current chat. |
| 设置 | Theme, bar layout, hover previews and live estimation. |

**Development build (`main`)** lets you filter the list by main session or subagent. In the standalone window, press `Ctrl+F` to search by session title, project, model, reasoning effort, parent title or session ID. Separate terms with spaces to match all of them, such as `cache Astra`. Press Enter to open the first match, ↓ to navigate results or Esc to clear the search field. Returning from a session restores your filters and scroll position.

| Individual steps | Cost by model and effort |
| :---: | :---: |
| ![Steps in a task with multiple agents](assets/calls.png) | ![Totals across matching calls](assets/summary.png) |

**Incomplete records.** A step keeps its recorded token total even when the breakdown is missing. A dash means unknown, zero means measured zero and ≥ marks a lower bound based on available totals. Steps without enough information for a cost estimate show 未定价.

**Late records.** Usage is credited to the original turn. Requests explicitly attributed to separate sessions count separately. When a child record has no session ID, the app checks the response ID, model and usage against ancestor sessions to avoid counting a replay on a later date.

**Timing.** Individual steps need matching successful requests from the optional local `%USERPROFILE%\.codex-lb\store.db`. The app checks response IDs, ownership, model and token counts. Speed divides non-reasoning output tokens by the time after the first token. Missing values appear as a dash. If no steps match, the timing columns collapse. Turn duration covers the entire turn, even with filters applied.

**Tokens and cost.** Input includes cached input. Non-reasoning output can include tool arguments. Reasoning effort comes from recorded turn settings. The [offline price table](src/CodexPulse/UsageCost.cs) estimates USD cost using standard [API text prices](https://developers.openai.com/api/docs/pricing). Unknown prices are excluded from cost totals. Tool charges, special service tiers and subscription billing may differ. Anomalies include a cache hit rate below 60%, an estimated step cost of at least $0.30 or a first token taking over 8 seconds. A fresh conversation can legitimately have low cache usage.

| Session overview | Seven-day history |
| :---: | :---: |
| ![Output speed and context breakdown](assets/overview.png) | ![Daily usage and cache reads](assets/usage-demo.png) |

## Local data and troubleshooting

The app reads the newest numbered `state_*.sqlite` index and indexed JSONL files in `sessions` and `archived_sessions` under `%USERPROFILE%\.codex` or an absolute local `CODEX_HOME`. Context estimates process message and tool content in memory. History depends on files present on this machine.

Attached mode uses desktop logs to identify the current local chat and Windows UI Automation to locate the composer. Live speed estimates read visible replies in memory and can be disabled in settings. While the attached details panel is open, the app listens for mouse presses to dismiss it on outside clicks. It does not store those clicks, modify Codex files, send telemetry or upload sessions. No API key is required.

If the bar is missing, restore the desktop window, open a local conversation and check that both apps run at normal privilege. Desktop layout, log and database changes can affect detection. Try `--window` to check history independently.

When reporting issues, include the versions, display scaling, steps and whether the demo reproduces the problem. Keep real session data, `pulse-error.log`, local paths and `--check` reports private. Use demo screenshots for public reports.

## Build on Windows

[![Windows build and portable self-test](https://github.com/asthefool/codex-pulse/actions/workflows/ci.yml/badge.svg)](https://github.com/asthefool/codex-pulse/actions/workflows/ci.yml)
[.NET 10 · WPF](src/CodexPulse/CodexPulse.csproj) · [MIT](LICENSE)

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7.2 or later. Run from the project root.

```powershell
dotnet build CodexPulse.sln -c Release
dotnet run --project src/CodexPulse -c Release -- --demo
dotnet run --project src/CodexPulse -c Release -- --self-test
pwsh -File ./scripts/package.ps1
```

The [packaging script](scripts/package.ps1) builds from an extracted source archive, verifies both ZIPs and runs the portable executable's offline self-test. The first publish restores runtime packs from NuGet. Outputs appear in `artifacts/release-*/dist/`. Update the allowlist when adding source files or public assets. [Windows CI](.github/workflows/ci.yml) runs the same script.

To build the published version, use the [v0.3.10 WPF source archive](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-source.zip). The `main` branch may include unreleased changes.

## License

Thanks to [fei142982-a11y in issue #1](https://github.com/asthefool/codex-pulse/issues/1) for reproduction steps, comparison screenshots and the overlay approach.

[MIT](LICENSE) © Codex Pulse contributors. Retain the licenses for [Google Sans Flex](src/CodexPulse/GoogleSansFlex-OFL.txt) and [tiktoken](src/CodexPulse/tiktoken-LICENSE.txt). The portable archive also includes .NET notices in `licenses/`. See [credits and resources](README.md#许可与致谢).
