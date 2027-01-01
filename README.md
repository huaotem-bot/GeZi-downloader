# 鸽子下载（GeZi）

> 一个 Windows 桌面端的**八网盘下载器** —— 夸克 / UC / 阿里云盘 / 迅雷云盘 / 移动云盘 / 115 网盘 / 天翼云盘 / PikPak，
> 分享链接解析、免转存直链、高并发多连接下载、边下边播、多账号管理、深色模式。
> 基于 **.NET Framework 4.8 + WPF** 开发，第三方库固化随仓库分发（仅内嵌登录需还原 1 个 NuGet 包）。
>
> 当前版本 **v2.5.0** —— 新增移动云盘 / 115 / 天翼 / PikPak 四家，内嵌登录与账号稳定性全面修复，更新弹窗支持夸克下载 / GitHub 下载。
> 本版改了什么见 [RELEASE-2.5.0.md](RELEASE-2.5.0.md)。

<p align="center">
  <img src="src/GeZi/Resources/app-logo.png" width="120" alt="鸽子下载">
</p>
<p align="center">
  <img src="https://img.shields.io/github/repo-size/huaotem-bot/GeZi-downloader?style=social" alt="Repo Size">
  <img src="https://visitor-badge.laobi.icu/badge?page_id=huaotem-bot.GeZi-downloader&radius=12" alt="Visitors">
  <img src="https://img.shields.io/github/license/huaotem-bot/GeZi-downloader?style=social" alt="License">
  <img src="https://img.shields.io/github/stars/huaotem-bot/GeZi-downloader?style=social" alt="Stars">
</p>

---

## ✨ 功能特性

### 下载
- **统一共写落盘**：所有连接写同一个文件，自动适配固态盘与机械盘（机械盘走大批量写合并，磁头友好）
- **高并发多连接**：单文件最高 2048 条连接；分片按文件大小自适应切分（小文件少切、大文件多切）
- **八网盘连接预算**：夸克 / UC / 阿里云盘 / 迅雷云盘 / 移动云盘 / 115 网盘 / 天翼云盘 / PikPak 各 2048 连接预算；单任务软上限 = 本网盘预算 ÷ 同时在跑任务数 × 2（不超过预算本身）
- **默认并发按网盘区分**：夸克 512 / UC 256 / 阿里 64 / 迅雷 8 / 移动 64 / 115 32 / 天翼 32 / PikPak 32，设置页可逐家调整
- **三档性能模式**：标准 / 输出 / 超载，一键切换单文件并发上限（512 / 1024 / 2048）
- **断点续传**：中途暂停、软件重启、直链失效，都能接着下，不会从头重下（免转存任务不承诺续传）
- **续传不卡顿**：并发取链、日志异步写盘、`state.json` 后台合并写
- **暂停后不再建连**：暂停后不再发起新连接，不空耗网络与磁盘
- **长度不符不重试不判失败**：保留已下载文件并提示，不再反复重试
- **限速自适应**：被服务端限流时自动降并发并提示，恢复后自动升回
- **取消即清理**：取消任务会立刻删除本地残留（想保留进度请用「暂停」）
- **机械盘保护**：下载目录在机械盘上时连接上限默认 32、同时下载任务数锁 1、改走大批量合并写入，机械盘上不提供边下边播（会说明原因，不是点了没反应）
- **下载前空间检查**：目标盘放不下时先提示，不会下到一半才发现写不进
- **失败自动重试**：连接类失败 3 分钟后自动再来一轮，最多 2 轮，不用一直守着点重试

### 解析与登录
- **分享链接解析**：支持八网盘分享链接（含带口令的链接），按域名自动判断网盘
- **文件排序**：分享链接和我的网盘均可按名称、大小、修改时间升降序排列，目录始终置顶；未返回修改时间的条目显示「—」
- **口令解析**：支持 UC 字母数字口令（`~U_C…~`）与 115 口令形式（`115.com/{code}-{pwd}/`）
- **免转存直链**：夸克 / UC / 移动 / 115 分享文件右键可选「免转存下载」，不占用网盘空间（阿里 / 迅雷 / 天翼 / PikPak 需先转存）
- **二维码识别**：分享页只给二维码图片时，可截图识别（Ctrl+V / 选文件 / 拖拽）
- **内嵌登录**：内置 WebView2 打开网盘官方登录页，自动获取 Cookie；窗口 960×740，页面自动缩放适配
- **扫码登录**：夸克支持扫码登录（内置 BoringSSL 通道完成扫码与账号信息获取），其余网盘走内嵌登录
- **多账号**：可保存多个账号，一键切换；账号档案按网盘隔离，列表里显示账号头像与昵称
- **账号身份按真实 ID 识别**：以网盘自己的账号 ID 为准（不是昵称，也不是设备号）——同名不同号不会串，同一账号也不会重复建档
- **登录态八家分批校验**：启动与切换网盘时按批校验，不再依次等待
- **「需续期」状态**：令牌型网盘（阿里 / 迅雷 / PikPak）授权到期时，「当前状态」显示「需续期」并在「切换」旁给出「续期」按钮，续期成功自动恢复为已登录；Cookie 型网盘（夸克 / UC / 移动 / 115 / 天翼）过期时显示「登录已过期」，请重新登录
- **续期成功静默**：续期成功不打扰，仅失败和失效时提示
- **按域名分代理**：PikPak 始终走系统代理，其他网盘默认直连（「跟随 Windows 系统代理」默认关）
- **扫码登录不依赖 Python**：夸克扫码走内置 BoringSSL 通道，失败时按真实原因提示

### 多网盘
统一在 `IPanProvider` 之下，新增网盘不影响下载引擎：

| 网盘 | 免转存 | 状态 |
|---|---|---|
| 夸克网盘 | ✅ | 已上线 |
| UC 网盘 | ✅ | 已上线 |
| 阿里云盘 | ❌ | 已上线 |
| 迅雷云盘 | ❌ | 已上线 |
| 移动云盘 | ✅ | 已上线 |
| 115 网盘 | ✅ | 已上线 |
| 天翼云盘 | ❌ | 已上线 |
| PikPak | ❌ | 已上线 |

**怎么用**：设置页「网盘线程设置」可分别调八家并发；主界面粘分享链接 → 解析。
程序按域名自动判断网盘。

> 详见 [docs/MULTI-PAN.md](docs/MULTI-PAN.md) —— 含**实测数据**（UC 的 CSRF 机制、
> 阿里协议验证、三域名 TLS 可达性）以及如何用你自己的账号一键验证。

### 体验
- **边下边播**：未下完也能用 VLC 播放已下载部分
- **深色模式**：亮色 / 深色 / 跟随系统
- **托盘常驻 + 悬浮小窗**：关掉主窗口也继续下载
- **导出直链**：纯直链 / curl / aria2c 三种格式，导出时弹保存对话框自选位置
- **获取直链**：文件列表以卡片展示（文件类型图标 + 文件名 + 大小），弹窗高度自适应
- **二维码识别窗口**：支持 Ctrl+V 粘贴、选文件、拖拽图片识别
- **小贴士**：侧栏底部常驻卡片，12 秒自动轮换一条使用提示，右侧箭头可手动看下一条
- **灵动岛提示**：解析、入队、登录等结果在窗口顶部以岛状提示反馈，不打断当前操作
- **统一的弹窗样式**：续传、获取直链、下载历史、账号列表、网盘连接数、识别二维码等窗口按同一套样式重做（整窗一色、按钮分主次、危险操作靠右）
- **连接数横向滚轮**：中心高亮、两侧透视、松手吸附，支持键盘与点选，带轻微选择音
- **设置页一屏全展示**：下载目录可更改（文件夹 + 铅笔图标）、磁盘缓存可调、代理开关按域名生效
- **更新提示与更新弹窗**：启动检查新版本；弹窗支持「GitHub下载」「夸克下载」；更新包独立下载，弹窗与灵动岛显示进度，完成后可「查看」
- **网盘切换不卡死**：锁等待 8 秒超时 + 持锁期间不等目录 / 容量 + 容量刷新总超时 15 秒

---

## 🖥 系统要求

| 项 | 要求 |
|---|---|
| 操作系统 | **Windows 10 1903+ / Windows 11**（推荐）<br>Windows 8.1 / Windows 7 SP1 理论可用，需自行安装 .NET Framework 4.8 |
| 运行时 | **.NET Framework 4.8**（Win10 1903 起系统内置） |
| 播放器（可选） | **VLC** —— 仅边下边播功能需要 |
| 架构 | x64 |

> ⚠️ **本软件仅支持 Windows**，不支持 Linux / macOS。
> （UI 基于 WPF、运行时为 .NET Framework，两者均为 Windows 独占。）

---

## 🚀 使用

### 方式一：下载发行版（推荐）

1. 从 [Releases](https://github.com/huaotem-bot/GeZi-downloader/releases) 下载 `GeZi-v2.5.0-win-x64.zip` 并解压到任意目录
2. 双击 `GeZi-download.exe` 即可运行
3. 若系统缺少 .NET Framework 4.8，Windows 会弹窗提示，按引导安装即可

> 无需安装 Python —— 内置 BoringSSL 通道（`src/GeZi.Core/lib/OpenSSL/`）。
> 下载完成后可以对照包内 `SHA256SUMS.txt` 校验文件完整性。

### 方式二：从源码构建

```bash
# 1. 克隆仓库
git clone <仓库地址>
cd GeZi

# 2. 构建（Release）
dotnet build GeZi.slnx -c Release

# 3. 运行
src/GeZi/bin/Release/net48/GeZi-download.exe
```

**依赖说明** —— 除一个包外，其余第三方库均以固化 DLL 形式随仓库分发：

| 依赖 | 形式 | 说明 |
|---|---|---|
| ZXing.Net / BoringSSL / LiteDB | 固化 DLL（`lib/`） | 无需还原 |
| **Microsoft.Web.WebView2** | **NuGet 包** | 多网盘内嵌登录用，`dotnet build` 会自动还原（需联网一次） |

> 自 2.4.0 起不再是「零 NuGet」：引入 WebView2 是为了在程序内打开网盘官方登录页、
> 自动获取 Cookie（UC/阿里/迅雷没有可用的扫码登录接口）。
> 代价是构建时需要能还原这一个包；**运行时**不打包 WebView2 Runtime，
> 机器上缺失时内嵌登录会自动降级为手动粘贴，程序照常可用。

### 方式三：开发、测试与打包

```bash
# 1. 全量重建（要求 0 警告 / 0 错误）
dotnet build GeZi.slnx -c Release -t:Rebuild

# 2. 跑自测（零额外依赖的控制台断言，退出码 0 = 全过）
dotnet run --project tests/GeZi.SelfTest/GeZi.SelfTest.csproj -c Release

# 3. 打包发布产物（含 LICENSE / SHA256SUMS.txt / sbom.json）
python tools/package_release.py --from-build --out artifacts
```

- `tests/GeZi.SelfTest`：1100+ 条控制台断言，覆盖八网盘链接解析、连接预算、分片、续传、限速、重试、账号身份、诊断包等。
- `.github/workflows/build.yml`：CI 门禁 = 0 警告 0 错误 + 自测全过 + 可打包。
- 详细说明见 [docs/TESTING.md](docs/TESTING.md) 与 [docs/RELEASE-CHECKLIST.md](docs/RELEASE-CHECKLIST.md)。

---

## 🧱 项目结构

```
GeZi/
├── src/
│   ├── GeZi/                     # 主程序（WPF 界面层）
│   │   ├── MainWindow.xaml(.cs)  # 主窗口
│   │   ├── Resources/            # 主题色、样式、图标
│   │   │   ├── Colors.Light.xaml # 亮色配色（36 个键）
│   │   │   ├── Colors.Dark.xaml  # 深色配色（与亮色键一一对应）
│   │   │   └── ...
│   │   └── ...
│   ├── GeZi.Application/         # 应用服务层
│   ├── GeZi.DownloadEngine/      # 下载引擎（调度、并发、落盘、续传）
│   ├── GeZi.Providers/           # 八网盘 Provider（Aliyun / C139 / Pan115 / PikPak / Quark / Tianyi / Uc / Xunlei / Qr）
│   │   └── lib/ZXing/            # 固化的 ZXing DLL（二维码解码）
│   └── GeZi.Core/                # 核心逻辑（无 UI 依赖，可单独复用）
│       ├── Api/                  # 网盘公共模型与异常
│       ├── Support/              # 连接预算、慢连接看门狗、二维码等工具
│       └── lib/OpenSSL/          # 固化的 BoringSSL（TLS 通道）
├── tests/GeZi.SelfTest/          # 零 NuGet 自测宿主（控制台断言 + 退出码）
├── tools/package_release.py      # 发布打包：白名单 + LICENSE + 校验和 + SBOM
├── docs/                         # 测试说明 / 发布清单 / 多网盘实测
├── .github/workflows/build.yml   # CI 门禁（构建 + 自测 + 打包）
├── LICENSE                       # AGPL-3.0
├── THIRD-PARTY-NOTICES.md        # 第三方组件声明
└── RELEASE-2.5.0.md              # 本版发布说明
```

---

## 📜 许可证

本项目以 **GNU Affero General Public License v3.0** 发布，详见 [LICENSE](LICENSE)。

```
Copyright (C) 2026  Yi Yuan

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU Affero General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU Affero General Public License for more details.
```

这意味着：你可以自由使用、修改、分发本软件，
但**任何分发（含修改版）都必须同样以 AGPL-3.0 开源**，并提供完整源代码。

> ⚠️ AGPL-3.0 比 GPL-3.0 多一条：**如果你把修改版部署成网络服务供他人使用，
> 也必须向这些使用者提供完整源代码**（第 13 条）。桌面软件通常不触发这条，
> 但自建在线解析服务会触发。

### 为什么是 AGPL-3.0

GeZi 的多网盘协议实现参考了同样以 AGPL-3.0 发布的开源项目
（[LinkSwift](https://github.com/hmjz100/LinkSwift)、
[YunX](https://github.com/CYQawa/YunX)、
[wenxi](https://github.com/z7786/wenxi)）。
AGPL-3.0 与 GPL-3.0 是**单向兼容**的：GPL 代码可以并入 AGPL 工程，反之不行。
把许可证统一切到 AGPL-3.0，才能合法地复用这些项目的实现经验。

### 第三方组件

本项目使用了以下第三方开源组件，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)：

| 组件 | 许可证 |
|---|---|
| ZXing.Net | Apache-2.0 |
| BoringSSL | Apache-2.0 |
| Microsoft.Web.WebView2 | MIT |
| LiteDB | MIT |

---

## ⚠️ 免责声明

1. 本项目**仅供学习与技术研究**使用。
2. 本项目通过调用**网盘的非公开接口**实现功能，可能随服务端变更而失效。
3. 请勿将本软件用于**商业用途**，或用于**侵犯他人版权 / 违反服务条款**的行为。
4. 使用者应自行承担因使用本软件产生的一切后果，作者不承担任何责任。
5. 下载的内容版权归原权利人所有，请遵守相关法律法规。

---

## 🙏 致谢
感谢 [ZXing.Net](https://github.com/micjahn/ZXing.Net/) 提供的二维码解码能力，
以及 BoringSSL、Microsoft.Web.WebView2、LiteDB 等开源组件。

开发过程中参考了若干开源下载器的公开文档与设计思路（未复制其源代码），
在此一并致谢，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 第 5 节。

---

## ☕ 赞赏支持

如果这个项目对你有帮助，欢迎请作者喝杯咖啡 ☕

<p align="center">
  <img src="GeZi.png" width="260" alt="赞赏码">
</p>
