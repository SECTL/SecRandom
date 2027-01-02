<div align="center">

<img src="resources/secrandom-icon-paper.png" width="128" height="128" alt="SecRandom" />

# SecRandom

**跨平台的开源抽取软件**

[![GitHub Issues](https://img.shields.io/github/issues-search/SECTL/SecRandom?query=is%3Aopen&style=for-the-badge&color=00b4ab&logo=github&label=问题)](https://github.com/SECTL/SecRandom/issues)
[![最后更新](https://img.shields.io/github/last-commit/SECTL/SecRandom?style=for-the-badge&color=00b4ab&label=最后更新时间)](https://github.com/SECTL/SecRandom/commits/master)
[![累计下载](https://img.shields.io/github/downloads/SECTL/SecRandom/total?style=for-the-badge&color=00b4ab&label=累计下载)](https://github.com/SECTL/SecRandom/releases)

[![QQ群](https://img.shields.io/badge/-QQ%E7%BE%A4%20%7C%20833875216-blue?style=for-the-badge&logo=QQ)](https://qm.qq.com/q/iWcfaPHn7W)
[![Bilibili](https://img.shields.io/badge/-Bilibili%20%7C%20%E9%BB%8E%E6%B3%BD%E6%87%BF-%23FB7299?style=for-the-badge&logo=bilibili)](https://space.bilibili.com/520571577)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=for-the-badge)](LICENSE)

**语言** [ **简体中文** | [English](resources/README_EN.md) | [日本語](resources/README_JA.md) ]

</div>

> [!NOTE]
> SecRandom 以 GNU GPLv3 协议发布！您可以修改和再发布源代码，但再发布的衍生作品也必须遵循 GNU GPLv3。角色形象素材与软件内的角色台词文本不在该授权范围内，详见下方「许可证与第三方声明」

## SecRandom

SecRandom 是一款开源抽取软件。你可以从名单中抽取人员、岗位或物品，也可以在指定范围内抽取随机数。每份名单都能单独设置抽取规则。

[v3.3.1 正式版更新日志](https://github.com/SECTL/SecRandom/releases/tag/v3.3.1) · 宣传片 [更新近两年，从点名到通用抽取｜重新认识 SecRandom V3.3.0](https://www.bilibili.com/video/BV1EgmgzAEdh/)

![桌面抽取结果与手机端「远程抽取」回执](resources/ScreenShots/preview-zh.webp)

演示使用[思拓创联团队 25 人示例名单](resources/sectl-team.csv)，[成员昵称和头像](resources/ScreenShots/sectl-team.webp)按名单顺序展示。主开发者为黎泽懿_Aionflux。

## 下载与开始使用

- 从 [GitHub Releases](https://github.com/SECTL/SecRandom/releases) 或 [官方下载页面](https://sectl.cn/download/SecRandom) 获取发行包，查看安装说明和支持的架构。
- 桌面端提供 Windows、macOS 和 Linux 发行包；移动端提供 Android 和 iOS 构建。各平台的界面和功能有所不同，具体以发行包及其说明为准。
- 在「设置 → 名单管理」中新建或导入名单，回到「抽取」页，选好名单和数量，点击「开始」。
- 也可以[体验网页版](https://sr.sectl.cn/)，或查看 [SecRandom 官方文档](https://secrandom.sectl.cn/doc/overview.html)和[视频教程](https://space.bilibili.com/3546966199897009/lists/9732805)。

## 主要功能

### 抽取与闪抽

- **名单抽取**　可从一份名单中抽取，也可用「多选」配对。例如，同时选中「志愿者」和「岗位」，每张结果卡上就会显示一名志愿者和一个岗位。
- **闪抽**　在桌面端通过悬浮窗快速发起抽取。
- **抽取规则**　每份名单可选择随机、公平、库存或加权抽取，也可以预先编排顺序、设置是否允许重复。

### 名单、历史与结果展示

- 管理多份名单，桌面端支持导入 `.xlsx`、`.xls` 和 `.csv` 文件，并提供列映射与预览。
- 查询、分组和导出抽取历史，使用稳定的内部标识关联条目和记录。随机数抽取单独统计，不写入名单历史。
- 桌面端可设置抽取动画、语音和音乐，也可通过浮窗或全屏通知展示结果。
- Windows、Linux 和 macOS 版均可按需安装全屏通知动画包。可在[动画包市场](https://secrandom.sectl.cn/animations/)预览效果，或参考[动画包示例](https://github.com/SECTL/SecRandom-AnimationPacks)制作主题。

### 联动与扩展

- 桌面端可通过课程表或 ClassIsland 按课程切换名单。
- 电脑接入[集控](https://secrandom.sectl.cn/control/)并启用远程控制后，在手机端的[远程抽取页](resources/ScreenShots/zh-cn/remote.webp)选择地点、年级、班级和名单。确认占班电脑在线后即可发起抽取，结果会返回手机。
- 桌面端支持插件、[集成 SDK](https://github.com/SECTL/SecRandom-Integration-SDK) 和自动化接口，方便扩展功能和连接其他应用。

### 数据与安全

- 支持备份和恢复设置、名单、历史及相关数据；备份不包含密码等安全凭据。
- 可使用密码、TOTP 或 U 盘保护重要操作，并选择需要验证的操作。

## 公平与结果验证

公平抽取使用历史记录和候选过滤策略，帮助减少重复、改善长期分布，但不保证每次结果完全均匀。选择编排抽取时，结果由预设规则影响，不应视作随机抽取。

桌面端支持保存抽取证明并在本地验证、回放；离线证明可在后台提交服务端认证，并请求第三方时间戳，网络不可用时认证可能延后或失败。另有可选择的在线见证流程，由服务端参与并锁定抽取过程。具体可用性和验证方式以软件内说明为准。

证明用于复查所记录的过程，不能证明抽取前名单真实、完整或未被筛选，也不能排除离线抽取前反复试验。软件无法替代对名单、规则和活动流程的管理。

## 技术演进

| 版本 | 技术栈 | 阶段 |
| --- | --- | --- |
| v1 | Python + PyQt5 + qfluentwidgets | 初代桌面实现 |
| v2 | Python + PySide6 + qfluentwidgets | Qt 技术栈演进 |
| **v3** | **C# + Avalonia + FluentAvalonia** | 支持桌面端和移动端 |

## 许可证与第三方声明

- SecRandom 使用 [GNU GPLv3](LICENSE) 协议发布
- **角色素材例外**：引导教学中的看板娘「黎悠」是思拓创联（SECTL）的原创角色。其形象素材（`SecRandom/Assets/Guides/liyou-avatar.png` 等立绘与图像），以及**软件内引导教学、教程文案中以该角色口吻写成的台词文本**（含这些文本所体现的性格、语气与说话风格），**不包含在 GPLv3 授权范围内**，版权归思拓创联所有，不授予任何 GPLv3 权利。二次分发本项目或其衍生作品时，请移除或替换上述形象素材与角色台词，或另行取得思拓创联的授权。本仓库并不附带独立的人设提示词文档，该例外只涉及随软件分发的形象素材与软件内的角色台词文本。
- 第三方组件、版权和分发审查信息见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- SecRandom 通过历史平衡的权重与候选过滤策略帮助降低重复抽取、改善长期分布；它不替代对现实名单、规则或组织流程的管理，也不对这些现实条件作出软件无法验证的保证

## 贡献者和特别感谢

<a href="https://github.com/SECTL/SecRandom/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=SECTL/SecRandom" alt="SecRandom contributors" />
</a>

感谢每一位为 SecRandom 提交代码、报告问题、完善文档和提供反馈的贡献者。头像由 GitHub 贡献者数据动态生成，点击可前往 [GitHub 贡献者页面](https://github.com/SECTL/SecRandom/graphs/contributors) 查看完整统计

感谢 Dubi906w 提供的 UIAccess 任务栏图标修复方法。代码来自 [LegacyIsland / UIAccessX](https://github.com/segf4ultk1nger/dubiisland)。

## 支持与社区

- [爱发电支持](https://afdian.com/a/lzy0983)
- [邮箱](mailto:lzy.12@foxmail.com)
- [QQ群 833875216](https://qm.qq.com/q/iWcfaPHn7W)
- [QQ 频道](https://pd.qq.com/s/4x5dafd34?b=9)
- [Bilibili 主页](https://space.bilibili.com/520571577)
- [问题反馈](https://github.com/SECTL/SecRandom/issues)
- [SecRandom 官方文档](https://secrandom.sectl.cn/doc/overview.html)
- [![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/SECTL/SecRandom)
- [简体中文贡献指南](CONTRIBUTING.md)

## Star History

<a href="https://www.star-history.com/?repos=SECTL%2FSecRandom&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=SECTL/SecRandom&type=date&theme=dark&legend=top-left&sealed_token=ugfdzW7iXV4wxuvKJoxpW6akarha_ogPhHQL86oTVzn8VT5lUiEMRTg8xxLjViyNUEax2PY2wSEeiYHOeJAGJfNRfLdtLGGihK9G5H-0WWX1rWT1YPBBVg" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=SECTL/SecRandom&type=date&legend=top-left&sealed_token=ugfdzW7iXV4wxuvKJoxpW6akarha_ogPhHQL86oTVzn8VT5lUiEMRTg8xxLjViyNUEax2PY2wSEeiYHOeJAGJfNRfLdtLGGihK9G5H-0WWX1rWT1YPBBVg" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=SECTL/SecRandom&type=date&legend=top-left&sealed_token=ugfdzW7iXV4wxuvKJoxpW6akarha_ogPhHQL86oTVzn8VT5lUiEMRTg8xxLjViyNUEax2PY2wSEeiYHOeJAGJfNRfLdtLGGihK9G5H-0WWX1rWT1YPBBVg" />
 </picture>
</a>

**Copyright © 2025-2026 SECTL**
