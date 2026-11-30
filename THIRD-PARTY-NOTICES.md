# L-Mechrevo — Third-party notices / 第三方组件与开源许可清单

L-Mechrevo 以 **GPL-3.0-only** 分发。本文件列出随包或源码中使用的第三方组件、它们各自的许可，
以及每个许可对使用者的要求。安装包内另附面向最终用户的声明文件
（`{app}\THIRD_PARTY_NOTICES.txt`）。

许可证全文见仓库根目录 `LICENSES\`；应用内「关于 → 开源许可」窗口列出同样的条目。

---

## 1. 随包二进制与资源

| # | 组件 | 来源 | 许可 | 使用方式 | 是否随包 |
|---|---|---|---|---|---|
| B1 | PawnIO.Modules — `RyzenSMU.bin` | https://github.com/namazso/PawnIO.Modules | LGPL-2.1-or-later | 以托管资源形式嵌入 `L-Mechrevo.dll`，经 PawnIO 驱动执行 AMD SMU 命令 | 是（嵌入） |
| B4 | PawnIO.Modules — `IntelMSR.bin` | https://github.com/namazso/PawnIO.Modules | LGPL-2.1-or-later | 同上，用于 Intel 平台的 MSR 访问 | 是（嵌入） |
| B3 | PawnIO 内核驱动 | https://github.com/namazso/PawnIO | GPL-2.0 | 由用户显式点击后从上游下载安装，**不随包分发** | 否 |
| B2 | `Install-PawnIO.ps1` | 本项目自写脚本 | — | 下载并校验 PawnIO 驱动，固定上游版本与 SHA-256，并要求有效 Authenticode 签名 | 是 |

### 1.1 许可全文

- LGPL-2.1：`LICENSES\LGPL-2.1.txt`（即 namazso/PawnIO.Modules 的 `COPYING`）
- GPL-3.0：`LICENSES\GPL-3.0.txt`（本项目自身许可，见根目录 `LICENSE`）
- MIT（GaoXanSheng/JiaolongControl）：`LICENSES\MIT-JiaolongControl.txt`

---

## 2. 源码中派生或参考的组件

| 组件 | 来源 | 许可 | 关系 |
|---|---|---|---|
| G-Helper | https://github.com/seerge/g-helper | GPL-3.0 | AMD SMU 命令层派生自其 `app/Pawn/RyzenSmu.cs`；派生关系在对应源文件头部注明 |
| seerge/g-helper — `RyzenSmu.cs` | 同上 | GPL-3.0 | 见上 |
| irusanov/SMUDebugTool | https://github.com/irusanov/SMUDebugTool | GPL-3.0 | SMU 调试命令参考，派生表结构 |
| irusanov/ZenStates-Core | https://github.com/irusanov/ZenStates-Core | GPL-3.0 | SMU 命令表 id/打包/顺序参考 |
| leogx9r/ryzen_smu | https://github.com/leogx9r/ryzen_smu | GPL-2.0 | 仅协议参考，未复制表达 |
| kitsunyan/intel-undervolt | https://github.com/kitsunyan/intel-undervolt | GPL-3.0 | Intel OC 邮箱（MSR 0x150）协议参考，代码为自行实现 |
| JamesCJ60/Universal-x86-Tuning-Utility | https://github.com/JamesCJ60/Universal-x86-Tuning-Utility | GPL-3.0 | SMU 路由参考 |
| FlyGoat/RyzenAdj | https://github.com/FlyGoat/RyzenAdj | LGPL-3.0 | AMD SMU 数值与命令参考 |
| coreboot / torvalds-linux `bitland-mifs-wmi.c` | https://github.com/torvalds/linux | GPL-2.0 | 旧版 MICommonInterface 协议参考 |
| tomups/watercooler-manager | https://github.com/tomups/watercooler-manager | GPL-3.0 | BLE 水冷 GATT 布局参考 |
| IYATT-yx/NullSignal | https://github.com/IYATT-yx/NullSignal | MIT | 虚拟显示熄屏流程参考，已用 C# 重新实现 |
| Zcodeoooo/JiaoLong16Pro-Battery-threshold | https://github.com/Zcodeoooo/JiaoLong16Pro-Battery-threshold | 仓库未附许可文件 | 限充 EC 寄存器语义与开关时序参考，仅硬件事实 |
| GaoXanSheng/JiaolongControl | https://github.com/GaoXanSheng/JiaolongControl | MIT（Copyright (C) 2025 GaoXanSheng） | 宝龙达协议事实来源，MIT 声明随包分发 |
| KanzakiK/DOUZHANZHE-Control | https://github.com/KanzakiK/DOUZHANZHE-Control | GPL-3.0 | 工程实践与 NVAPI/EC 事实交叉核对 |
| faintonce/open-revo | https://github.com/faintonce/open-revo | GPL-3.0 | 声明式驱动、NUC/UMI EC 与 PL4 保护、UEFI NVRAM 显卡模式参考 |
| BetterRGB（Copyright (c) 2026 Arda Aycan） | https://github.com/EpicYamo/BetterRGB | MIT | ITE8291 灯效参考 |

以上「参考」类组件仅用于协议事实与流程理解，源码中不包含其表达；「派生」类已按对应许可标注来源。

---

## 3. 许可要求与本项目的落实

1. **署名与许可文本**：GPLv3 §5a/§5b、LGPL-2.1 §6(a)(b) 要求的显著声明与许可全文，分别由本文件、
   `LICENSES\` 和应用内「关于 → 开源许可」窗口提供，并随安装包分发。
2. **完整对应源码**：本项目为 GPL-3.0-only 开源项目，源码公开在仓库主页；每个发布版本对应的源码
   都可由该仓库的 tag 取得，满足 GPLv3 §6 对 Corresponding Source 的要求。
3. **嵌入模块的 LGPL 义务**：`RyzenSMU.bin` / `IntelMSR.bin` 为未经修改的上游二进制，本文件声明其
   名称、用途与许可，并给出上游源码地址；用户可自行从上游取得该模块源码，用于重新构建或替换。
4. **不随包的驱动**：PawnIO 内核驱动由用户主动下载安装，本项目不转分发，因此不承担该驱动的
   GPL-2.0 分发义务。
5. **UI 中的法律声明**：GPLv3 §0/§5d 要求的版权声明、免责声明与许可查看入口，由应用内
   「关于 → 开源许可」窗口提供，并在开始菜单保留 `开源许可 (GPL-3.0)` 快捷方式。

---

## 4. 许可兼容性说明

- 本项目整体以 GPL-3.0-only 分发，与上表中所有 GPL-3.0 组件兼容。
- `leogx9r/ryzen_smu`、PawnIO 驱动为 GPL-2.0：仅作协议参考，源码中未复制其表达；请勿将其实现在
  未确认的情况下并入本项目。
- LGPL-2.1 的嵌入模块属于静态包含，处理方式见 §3 第 3 条。
