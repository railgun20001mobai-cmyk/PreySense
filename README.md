# PreySense（个人改版 · Rust）

本仓库是 [hammadzaigham/PreySense](https://github.com/hammadzaigham/PreySense) 的个人改版，面向中文使用环境，并对模式切换、模式键、OEM 控制台共存和启动行为做了调整。

- **基础版本**：hammadzaigham/PreySense **v4.0.6.5**（Rust 版，提交 `644a590d`）
- **当前版本**：v4.1.0（`docs/releases/v4.1.0.md`）
- 旧分支 `custom` 是基于上游 v3.1.0 的 C# 改版（至 v3.1.12），现已由本 Rust 版替代

## 相比原作者项目的改动

### 按供电方式限制性能模式

- 插电只提供 安静 / 平衡 / 性能 / 极速；电池只提供 平衡 / 节能
- 主板页模式磁贴、电池页默认模式下拉框都按当前供电方式过滤
- 物理模式键与快捷键只在可用模式间循环（电池下为 平衡 ⇄ 节能）
- 切换供电、启动恢复、游戏会话恢复时，不可用模式自动回退（电池优先节能，其次平衡；插电优先平衡）
- 电池下直接请求不可用模式会被拒绝并提示
- USB-C PD 供电仍按电池语义处理模式

### Windows 电源模式同步改为可选

- 设置页新增「同步 Windows 电源模式」开关，默认关闭
- 关闭时切换性能模式不再改写 Windows 电源叠加层，避免平衡档引起的音频卡顿 / 爆音
- 打开后恢复旧行为，操作界面时立即生效

### 与 Predator Sense / Nitro Sense 共存

- 检测品牌控制台进程，每 10 秒复查
- 控制台运行中时物理模式键让位；约 3.2 秒后复核固件模式：控制台已切换则采纳，未响应则由 PreySense 代为切换
- 控制台运行期间每 2 秒轮询固件模式并与界面同步
- 开机 / 唤醒恢复时若控制台正在运行，则采纳固件当前模式而不强行写回
- 启动后延迟 4 秒再做一次复核

### 更新检查

- 更新检查指向本 fork 的 Releases
- 兼容本 fork 的资产名 `PreySense-vX.Y.Z.exe`（同时接受 `PreySense.exe`）

### 开机自启

- 登录触发的 `\PreySense` 任务增加 10 秒延迟，等待 Explorer 就绪
- 任务校验 / 修复同步要求该延迟，程序路径变化时会自动重建

### 简体中文用词

- Balanced 统一为「平衡」
- 灯效名称对齐 Predator Sense 习惯：波形、蛇行、行波、波纹、定点曝光、星星、雪景、霓虹等

## 说明

- 版本号使用个人改版自己的序列（当前 `v4.1.0`），与上游同号版本不是同一份代码
- 其余功能说明、截图与构建方式以上游项目文档为准（`docs/`）
- 与原作者项目不同，本改版可与 Predator Sense / Nitro Sense 同时运行

## 构建

需要 Rust 1.100.0 与 MSVC 工具链，在仓库根目录执行：

```powershell
.\scripts\Invoke-Cargo.ps1 -ArgsLine "build --release --locked -p preysense-app"
```

产物为 `target/release/PreySense.exe`。

## 许可

[GPL-3.0-or-later](LICENSE)。PreySense 是独立项目，与 Acer 无关。
