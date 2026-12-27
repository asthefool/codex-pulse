<p align="center">
  <img src="assets/pulse.svg" width="100%" alt="Codex Pulse">
</p>

<p align="center"><strong>在 Codex 输入框旁看速度、首字延迟和上下文占用。点开状态栏，追到每一次调用。</strong></p>

<p align="center">
  <a href="https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-win-x64.zip"><strong>↓ 下载 Windows 便携版 · v0.3.10</strong></a><br>
  <a href="https://github.com/asthefool/codex-pulse/releases/tag/v0.3.10">版本说明</a> ·
  <a href="https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/SHA256SUMS.txt">SHA-256</a> ·
  <a href="README.en.md">English</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="assets/calls.png">
    <source media="(prefers-color-scheme: dark)" srcset="assets/demo-night.gif">
    <img src="assets/demo-day.gif" width="720" alt="演示录屏，展开第 13 轮，检查第 51 步，再筛选子代理与异常请求">
  </picture>
</p>

<p align="center">
  <sub>以上为模拟数据 · <a href="assets/calls.png">浅色静图</a> · <a href="assets/steps-dark.png">深色静图</a> · <a href="src/CodexPulse/Demo.cs">演示数据源码</a></sub>
</p>

## 第 51 步为什么贵了这么多？

展开演示中的第 13 轮，前后两次调用用的是同一模型、同一思考档位，输入都在 15 万 Token 左右。差别藏在缓存里。

| 主会话 | [第 51 步](assets/steps-dark.png) | [第 52 步](assets/calls.png) |
| :--- | ---: | ---: |
| 输入 Token | 151,410 | 154,027 |
| 缓存命中率 | **0%** | **99.6%** |
| 首字等待 | 3.47 秒 | 1.28 秒 |
| 输出速度 | 64.7 tok/s | 79.2 tok/s |
| 预估费用 | **$1.25** | **$0.088** |

第 52 步只新增了 **550 个输入 Token**，其余 153,477 个按缓存读取价估算。点「仅异常」就能找到第 51 步，再点这一行，可以看到 11.11 秒里，首字等了 3.47 秒，后续输出用了 7.64 秒。

费用按内置 API 价格估算，与订阅账单可能不同。逐步计时需要本机有可匹配的 [codex-lb 记录](#数字怎么读)。没有这些记录也能看用量、缓存和估价。

## 快速开始

Codex Pulse 是面向 **Windows 11 x64** 的非官方工具，与 OpenAI 无隶属关系。界面为简体中文，数据在本地处理，无需 API 密钥。

1. 下载 [`CodexPulse-0.3.10-win-x64.zip`](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-win-x64.zip)，核对同一版本的 [SHA256SUMS.txt](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/SHA256SUMS.txt)。便携包已包含 .NET 桌面运行时。程序未签名，运行前请确认来源可信。
2. 将整个压缩包解压到个人可写目录，双击 `CodexPulse.exe`。使用普通用户权限即可。
3. 首次打开时，可以先用「体验演示」熟悉操作。已有记录可选「本地记录」。想看实时数据，请打开 Codex 桌面端的本地聊天，再点「连接 Codex」。

<p align="center">
  <img src="assets/welcome.png" alt="首次打开时的三个入口和状态栏位置示意" width="474">
</p>

连接后，鼠标悬停在状态栏数值上可看趋势，单击可展开面板。按住状态栏约 0.2 秒再左右拖动，松开后保存位置。右键可进入设置或退出。在设置中按点选顺序排列 1 至 6 个指标，输入框较窄时会优先保留前面的指标。

**连接后仍看不到状态栏？** 在解压目录打开 PowerShell，运行 `.\CodexPulse.exe --welcome` 返回启动页，开启「兼容显示」，再点「连接 Codex」。

默认使用嵌入模式。兼容模式把状态栏和详情放在跟随 Codex 的浮层上，切到其他应用或最小化时隐藏。连接成功后记住选择。在面板「设置」里更改时，下次连接生效。

升级前请先退出旧版。若找不到旧版状态栏，运行 `.\CodexPulse.exe --exit`。解压新版并保留原来的 `preferences.json` 即可沿用偏好。程序不会创建自启动任务。卸载时先退出程序，再移除便携目录即可。

## 从一轮追到一步

| 视图 | 可以看什么 |
| --- | --- |
| 按轮查看 | 展开每轮查看其中的步骤。主会话与子代理分别编号。筛选后用量和费用只加总匹配步骤，耗时仍为整轮时间。 |
| 按步查看 | 每个请求单列，点击一行展开精确用量、耗时与人民币估价。再点一次或按 Esc 收起。 |
| 总汇总 | 统计所有匹配页，按模型和思考等级比较用量、费用和占比。缓存命中率按总命中量除以总输入量计算。 |

三种视图共享来源、模型、思考等级和异常筛选。汇总范围包含所选会话及其在本机能识别的下级代理。切换到「代理与会话」可固定查看其他记录，Codex 当前聊天保持不变。

**开发版（`main`）** 支持按主会话或子代理筛选。独立窗口按 `Ctrl+F` 可搜索会话标题、项目、模型、思考档位、上级会话标题或会话 ID。用空格组合多个关键词，例如 `缓存 Astra`。按回车打开第一项，按 ↓ 进入结果列表，按 Esc 清空搜索框。查看详情后返回列表，筛选条件和阅读位置会保留。

| 展开一轮，对比各步计时 | 查看费用和用量构成 |
| :---: | :---: |
| ![深色主题下展开的一轮及一步耗时](assets/steps-dark.png) | ![总汇总按模型和思考档位分组](assets/summary.png) |

### 数字怎么读

- **用量不全时**，保留日志里的总量。单步详情中的「—」表示缺失，实测为零时显示「0」。汇总中的「≥」表示只加总了能确认的用量。缺少计价所需分项的步骤标为「未定价」。
- **迟到的记录**会补回原轮次。主会话和子代理各自明确记录的请求分别统计。缺少会话标识的继承副本会按祖先会话的响应 ID、模型和用量核对，避免跨日重计。
- **思考等级**按轮次 ID 关联记录中的模型设置。缺失时显示「未记录」，无法由思考 Token 数反推出档位。
- **输入**包含命中缓存的 Token。**正文**等于总输出减去思考，可能包含工具参数。缺少有效推理用量时，思考和正文显示「—」。
- **逐步计时**来自可选的 `%USERPROFILE%\.codex-lb\store.db`。按响应 ID 匹配成功的普通请求，并校验可用的会话、模型和用量。速度为正文 Token 数除以首字后的输出秒数。无可靠计时时显示「—」，整项任务都没有匹配时收起计时列。整轮速度和首字记录可在轮次提示中查看。
- **异常**包含缓存命中率低于 60%、单步估价达到 0.30 美元或本步首字超过 8 秒。命中率低于 30% 和高额步骤标红，0.15 美元起标橙。按舍入前的数值判断。首次请求命中率低很常见，提示只供排查。
- **费用**使用内置的 [OpenAI API 标准文本费率](https://developers.openai.com/api/docs/pricing)估算。每次分别计算新输入、缓存读取和总输出，思考已计入总输出。支持的模型单次输入含缓存超过 272,000 时按[长上下文费率](https://developers.openai.com/api/docs/pricing?context-length=long)计算。价格表和参考汇率见 [UsageCost.cs](src/CodexPulse/UsageCost.cs)。未知费用不参与金额与占比，仍计入用量。估算未覆盖工具、特殊服务档位和订阅结算，实际费用以服务方为准。

## 概览与历史

「概览」显示最近的输出、上下文分类和可用额度。悬停在曲线上可查看单段速度。「用量统计」支持今天、近 7、14 或 30 天，按模型或思考档位查看排行。只统计本机可读的记录。

| 当前会话 | 近七天用量 |
| :---: | :---: |
| ![速度曲线、上下文窗口和额度](assets/overview.png) | ![用量趋势及模型排行](assets/usage-demo.png) |

## 本地数据与隐私

- 会话来自 `%USERPROFILE%\.codex`，也支持将 `CODEX_HOME` 指向本机绝对路径。读取版本号最高的 `state_*.sqlite`、`sessions` 和 `archived_sessions` 中已索引的 JSONL。统计和会话列表会读取其他本地会话。用量分类可能在内存中处理消息和工具结果。
- 连接模式读取桌面端日志来识别当前本地聊天，通过 Windows UI Automation 定位输入框。默认开启的实时估速会在内存中对可见回复分词，可在「设置」关闭。程序只创建自己的窗口，不修改 Codex 的文件。
- 嵌入详情展开期间，程序接收鼠标按下通知，以便在点击面板外时收起。点击内容不保存。程序没有遥测、联网查询价格或上传会话的功能。
- 连接模式把偏好保存在程序旁的 `preferences.json`。错误信息可能写入 `pulse-error.log`。诊断报告、日志、路径和真实截图可能含有私人信息，提交问题前请脱敏。公开展示请使用 `--demo` 或 `--demo-shots`。

## 启动选项与排查

在解压目录的 PowerShell 中运行，例如 `.\CodexPulse.exe --window`。

| 选项 | 行为 |
| --- | --- |
| `--demo` | 独立演示，使用模拟数据，不读取真实会话。 |
| `--window` | 打开独立的本地记录窗口，无需启动 Codex。独立窗口中的设置仅本次有效。 |
| `--welcome` | 打开启动页。若程序正在运行，会断开当前连接并返回启动页。 |
| `--follow` | 等待 Codex 窗口出现，最长 60 秒，适合已有的启动脚本。 |
| `--details` | 请求在输入框就绪后展开详情。 |
| `--exit` | 通知嵌入监控器或启动页退出。独立窗口用右上角关闭。 |
| `--self-test` | 离线运行回归检查，成功时进程返回 0。 |
| `--demo-shots <目录>` | 生成模拟会话的截图和布局样本。 |

**状态栏没出现**时，先还原 Codex，确认正在查看本地聊天，两边都以普通权限运行，输入框右侧有足够空间。桌面端的界面、日志或数据库格式变动都可能影响识别。可先用 `--window` 检查本地会话，缺少逐步计时不影响其他统计。

**报告问题**时，请注明程序版本、Windows 版本、屏幕缩放、复现步骤以及演示模式能否复现。开发用的 `--check <报告路径>` 会读取真实会话并在报告旁生成截图，请只在本地检查。

## 从源码构建

[![Windows 构建与便携包自检](https://github.com/asthefool/codex-pulse/actions/workflows/ci.yml/badge.svg)](https://github.com/asthefool/codex-pulse/actions/workflows/ci.yml)
[.NET 10 · WPF](src/CodexPulse/CodexPulse.csproj) · [MIT](LICENSE)

需要 Windows 11 x64、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell 7.2 或更高版本。在仓库根目录执行以下命令。

```powershell
dotnet build CodexPulse.sln -c Release
dotnet run --project src/CodexPulse -c Release -- --demo
dotnet run --project src/CodexPulse -c Release -- --self-test
pwsh -File ./scripts/package.ps1
```

首次发布构建需要从 NuGet 还原运行时包。脚本只复制清单内的源码和资源，从解压的源码构建便携包，校验压缩包内文件，并对解压后的程序执行离线自检。产物位于 `artifacts/release-*/dist/`。新增源文件或公开资源时请同步更新[打包清单](scripts/package.ps1)。[Windows CI](.github/workflows/ci.yml) 使用同一脚本。

需要复现正式版时，请使用 [v0.3.10 的 WPF 源码包](https://github.com/asthefool/codex-pulse/releases/download/v0.3.10/CodexPulse-0.3.10-source.zip)。`main` 分支可能包含尚未发布的改动。

## 许可与致谢

项目代码按 [MIT](LICENSE) 授权，署名 Codex Pulse contributors。再分发时请保留对应许可。

感谢 [fei142982-a11y 在 Issue #1](https://github.com/asthefool/codex-pulse/issues/1) 提供状态栏不可见的复现步骤、对照截图和浮层修复思路。

- [Google Sans Flex](https://github.com/googlefonts/googlesans-flex) 随应用加载，附 [SIL Open Font License 1.1](src/CodexPulse/GoogleSansFlex-OFL.txt)。
- 离线分词使用 OpenAI 的 [o200k_base 词表](https://openaipublic.blob.core.windows.net/encodings/o200k_base.tiktoken)，校验值见 [tiktoken 编码定义](https://github.com/openai/tiktoken/blob/main/tiktoken_ext/openai_public.py)，附 [tiktoken 许可](src/CodexPulse/tiktoken-LICENSE.txt)。
- 便携包的 `licenses/` 包含上述许可、.NET 运行时许可及第三方声明。
- 界面和指标参考 [Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)、[codex-context-monitor](https://github.com/Cand1ePower/codex-context-monitor) 和 [codex-hud](https://github.com/ifelseboyxx/codex-hud)。
