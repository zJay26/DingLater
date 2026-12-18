<div align="center">

<img src="src/DingLater.App/Assets/DingLaterMark.svg" width="112" height="112" alt="DingLater 图标：紫色圆角方块中的白色时钟">

<h1 align="center">DingLater<sub><sub><p align="right"><sup>by zJay</sup></p></sub></sub></h1>

**钉钉消息的「稍后回复箱」**

把需要回复的消息先收好，在合适的时候再处理。

[下载 Windows x64](https://github.com/zJay26/DingLater/releases/latest) · [查看界面](#界面预览) · [快速开始](#下载与运行) · [使用范围](#使用范围与免责声明) · [隐私与安全](docs/PRIVACY.md)

[![Windows CI](https://github.com/zJay26/DingLater/actions/workflows/windows.yml/badge.svg)](https://github.com/zJay26/DingLater/actions/workflows/windows.yml)
[![Release](https://img.shields.io/github/v/release/zJay26/DingLater?display_name=tag)](https://github.com/zJay26/DingLater/releases/latest)
[![累计下载量](https://img.shields.io/github/downloads/zJay26/DingLater/total?label=%E4%B8%8B%E8%BD%BD)](https://github.com/zJay26/DingLater/releases)
[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?logo=windows11&logoColor=white)](https://github.com/zJay26/DingLater/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)

</div>

Windows 版以只读方式解析当前用户的钉钉 V3 本地数据库，自动收好新消息，让你集中查看、设置稍后提醒并标记处理完成。它不会打开钉钉会话或发送消息。

Android 10 及以上也可使用独立的通知版。它在授权后收取钉钉系统通知，在手机上保存和提醒。安装和构建步骤见 [Android 使用说明](docs/ANDROID.md)。

> DingLater 的代码路径不会写入钉钉文件，也没有发送已读回执的网络或界面操作。发送方是否始终保持“未读”仍需用两个账号做最终验收，项目不会把静态保证描述成端到端保证。

## 使用范围与免责声明

- 仅限在本人设备上处理本人钉钉账号已接收的消息。请勿使用 DingLater 获取他人账号或设备上的数据，或未经授权收集、监控、披露他人信息。
- DingLater 是独立开发的第三方工具，与钉钉及阿里巴巴无关联，未获其授权或背书。文档提及钉钉仅用于说明兼容性。
- 使用公司账号前，请先核对公司关于第三方软件、聊天留存及保密的政策，并在需要时取得公司授权。
- DingLater 按现状提供。在适用法律允许的范围内，使用者自行承担使用风险与后果。

## 界面预览

![DingLater 待处理消息界面](docs/assets/dinglater-inbox.png)

<details>
<summary>查看托盘待处理列表</summary>

<img src="docs/assets/dinglater-tray-hover.png" width="392" alt="DingLater 托盘列表：按人归并、最近一条待处理内容、右下角全部已处理按钮">

合成消息的实际 WinUI 布局；截图使用实色背景，支持的桌面环境会使用 Acrylic 浮层材质。

</details>

<details>
<summary>查看稍后提醒与设置界面</summary>

### 稍后提醒

![DingLater 稍后提醒界面](docs/assets/dinglater-snoozed.png)

### 设置

![DingLater 设置界面](docs/assets/dinglater-settings.png)

</details>

## 从收到消息到处理完成

| 状态 | 你可以做什么 |
|---|---|
| **待处理** | 集中查看新消息，搜索会话，保留需要回复的内容。 |
| **稍后提醒** | 按分钟设置提醒时间，到期后回到待处理列表。 |
| **已处理** | 回复后自行标记完成，清楚区分尚未处理的消息。 |
| **本地保存** | 消息留在当前 Windows 用户的本地加密存储中；没有钉钉网络连接、云同步或遥测。 |

> 已在 Windows x64 钉钉 `8.3.45.260720005` 和 `9.0.10.261117008` 上验证 V3 捕获。首次启用从之后的新消息开始记录。[兼容性与验收](docs/COMPATIBILITY.md)

## 下载与运行

便携包自带第三方运行时。使用包内 Microsoft 组件须同意 [第三方许可声明](THIRD-PARTY-NOTICES.md) 列出的适用条款。

普通用户只需要下面几步：

1. 打开 [GitHub Releases](https://github.com/zJay26/DingLater/releases)，进入最新版本。
2. 下载名称类似 `DingLater-2.7.3-win-x64-portable.zip` 的 ZIP 文件。
3. 把 ZIP **完整解压到一个新文件夹**，等待解压结束，然后双击里面的 `DingLater.exe`。不能直接在压缩包内运行。
4. 第一次启动时，允许 DingLater 只读读取本机钉钉数据；它只会从此刻开始记录新消息。

便携版不用安装，也不需要管理员权限。最好先用 `SHA256SUMS.txt` 校验下载文件，再运行程序。Windows 如果弹出 SmartScreen 提示，这是因为程序暂未签名。

v2.7.3 修复了 Windows 登录后或关闭主窗口后，点击托盘图标可能无法打开界面的问题。v2.4.0 及以上用户可在“设置 → 软件更新”中更新，更早版本请手动下载并完整解压。[本次更新说明](docs/releases/v2.7.3.md)

如果无法启动，在解压目录打开 PowerShell，运行 `powershell -NoProfile -ExecutionPolicy Bypass -File .\Verify-Portable.ps1`。它会逐文件检查完整性，报告缺失或损坏的依赖；需要保留 ZIP 内全部文件，不能只复制 EXE。

校验方法：把 ZIP 和 `SHA256SUMS.txt` 放在同一个文件夹，在该文件夹打开 PowerShell，运行下面的命令（文件名不同时请替换第一行）：

```powershell
$zip = ".\DingLater-2.7.3-win-x64-portable.zip"
$expected = (Get-Content .\SHA256SUMS.txt).Trim().Split()[0].ToLower()
$actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
if ($actual -eq $expected) { "校验通过，可以解压运行" } else { "校验失败，请重新下载" }
```

## 工作原理

1. 自动发现 `%APPDATA%\DingTalk\*_v3` 中当前活动账号。
2. 从 `user_config` 和日志中的严格 `real_uid=` 字段在内存中推导数据库密钥。
3. 以 `FileAccess.Read` 和共享读写方式读取 `dingtalk.db`、`dingtalk.db-wal`。
4. 校验 WAL header、salt、checksum 和最后一个完整提交，在内存中构造只读 SQLite 快照。
5. 以 128 个 `tbmsg_000`–`tbmsg_127` 表的自增 `primaryKey` 作为增量进度。
6. DingLater 消息和 checkpoint 在同一个事务中提交，崩溃重放通过 HMAC 来源指纹去重。

第一次启用以当前 128 个分表的最大 `primaryKey` 为捕获起点。收到的私聊消息会进入待处理，群聊默认收取 `@我` 和 `@所有人`，可在设置中改为全部。自己发出的消息仅在钉钉的 `@` 选择器中选中了自己的账号时才会进入待处理。

## 功能与边界

- 普通文字保存完整 `text` 字段，支持长文本、emoji、换行和同一分钟内多条相同消息。
- 富文本、引用和卡片从钉钉本地记录中提取可见文字字段。
- 图片、语音和文件只保存类型及本地记录已有的文件名占位，不读取或下载附件。
- `待处理 / 稍后提醒 / 已处理` 都是 DingLater 本地状态，不会写回钉钉。
- 使用 WinUI 3 的会话列表＋消息详情布局，支持搜索、分钟级稍后时间、托盘运行、清晰的待处理数量角标、全透明到完整显示的闪烁、按人归并的悬停列表、批量处理、暂停捕获和当前用户登录启动。
- 顶部状态标签显示捕获状态，点开可查看来源详情并暂停或恢复；暂停期间页面顶部持续提示。快捷键：`Ctrl + 1/2/3` 切换待处理、稍后提醒、已处理，`Ctrl + F` 搜索，`Ctrl + C` 复制所选消息正文（也可右键消息复制）。
- 悬停托盘图标可查看每个人的待处理数量和最近一条待处理消息；鼠标移入浮层后可滚动、打开保存的消息，或点击右下角“全部已处理”。批量操作覆盖整个待处理分类，不受搜索条件影响；关闭消息预览时，联系人和正文也会隐藏。
- 搜索复用已加载的会话，输入有 180 毫秒延迟，刷新保留未变化的会话与选择。“稍后提醒”按下次提醒时间排列；提醒必须早于消息清理时间。
- 界面字号提供小、标准、大、特大四档，默认标准；仍遵循 Windows 系统文字缩放和 High Contrast。
- 捕获和稍后到期提醒依赖 DingLater 在前台或托盘中运行；点击窗口右上角“×”只会隐藏界面并继续在托盘运行，只有右键托盘图标选择“退出 DingLater”才会真正结束进程。
- 窗口置顶复用 DingLater 常驻进程：按 `Ctrl + Win + T` 置顶当前应用窗口，再按一次取消，可同时置顶多个窗口。置顶时显示鼠标可穿透的系统高亮色描边，不播放音效；移动、缩放、最小化和恢复时自动同步。可在“设置 → 窗口置顶”关闭功能或调整退出恢复行为；默认正常退出时取消本次由 DingLater 设置的置顶，关闭功能开关则立即取消。
- 如果 PowerToys 等程序已占用该快捷键，设置中会提示冲突；释放快捷键后重新开启功能即可。普通权限的 DingLater 无法更改部分管理员窗口；置顶也不保证覆盖其他置顶窗口或独占全屏应用。
- Windows 通知可按设置显示会话、发送者和正文预览，但操作系统可能截断长预览；点击通知只打开 DingLater 中保存的完整项目，不打开钉钉。
- 默认留存 7 天，可设置 1–365 天；正文、联系人、会话名和来源标识逐记录 AES-256-GCM 加密，主密钥由 DPAPI `CurrentUser` 保护。
- 更新检查仅通过 HTTPS 读取本项目 GitHub 正式 Release；下载必须由用户点击，校验通过后仍需确认才会退出并应用更新。可在“设置 → 软件更新”关闭定时检查、手动检查、跳过版本或更改下载目录。
- 默认下载到 `%USERPROFILE%\Downloads\DingLater`，每次使用独立子目录保存 ZIP 与完整解压文件。更新前备份旧程序到程序目录下的 `.dinglater-backup`，保留原程序路径、快捷方式、登录启动项和本地消息设置；应用文件替换失败会尝试恢复旧程序。
- 不连接钉钉网络，没有机器人/OpenAPI、遥测或云同步；更新请求不包含消息、账号、诊断或设备标识。

每次捕获均按 V3 格式进行探测。加密、WAL 和 schema 检查均通过时继续运行，检查失败时停止捕获并显示诊断。[兼容性与验收](docs/COMPATIBILITY.md)

随 Windows 登录启动使用当前用户 `HKCU\...\Run` 中唯一的 `DingLater` 值；关闭设置会删除该值。卸载时退出应用并删除解压目录即可；本地数据位于 `%LOCALAPPDATA%\DingLater`，可先在应用设置中选择“删除全部本地消息”。

旧的自签名 MSIX 用户首次运行便携版时，DingLater 会从 `DingLater.Local_*\LocalState` 做一次只读 SQLite backup 迁移，成功前不会改动旧数据。之后可从 Windows“已安装的应用”卸载旧 MSIX。

## 本地开发

要求 Windows 10 `19041` 或更新版本；界面基于 WinUI 3，仓库通过 `global.json` 固定 .NET SDK `10.0.302`。便携发布同时自包含 .NET 与 Windows App Runtime，开发机只需按锁文件恢复 NuGet 依赖。

```powershell
.\scripts\Install-Dotnet.ps1
$env:DOTNET_CLI_HOME="$PWD\.tools\cli-home"
$env:NUGET_PACKAGES="$PWD\.tools\nuget-packages"
.\.tools\dotnet\dotnet.exe restore .\DingLater.slnx --locked-mode
.\.tools\dotnet\dotnet.exe test .\DingLater.slnx -c Release
.\scripts\Build-Portable.ps1 -Version 2.7.3
```

最新本地测试版始终位于 `BuildOutput\DingLater.exe`，也可以直接双击仓库根目录的 `启动最新版本.cmd`。每次执行构建脚本都会覆盖这个固定目录，不再创建按日期变化的发布目录；ZIP 和 `SHA256SUMS.txt` 也放在同一目录。只有明确设置 `DINGLATER_DEMO=1` 或传入 `--demo` 的 Debug 运行才使用合成消息；普通 Debug/Release 都使用真实只读 V3 来源，Release 会忽略这两个测试入口。

更多说明：

- [隐私与安全](docs/PRIVACY.md)
- [兼容性与验收](docs/COMPATIBILITY.md)
- [测试](docs/TESTING.md)
- [便携发布](docs/DISTRIBUTION.md)

参考实现与格式研究：[dingwave-V3](https://github.com/E2ern1ty/dingwave-V3)。DingLater 的 .NET 实现独立编写，不复制其应用代码。

DingLater 自身代码按 [MIT 许可证](LICENSE) 提供。便携发布包附带第三方组件的许可及声明，见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
