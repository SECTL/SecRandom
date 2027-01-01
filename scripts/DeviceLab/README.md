# 在电脑上测试 SecRandom 多端布局

Windows 双击仓库根目录的 `DeviceLab.cmd`。启动器优先使用 PATH 里的 PowerShell 7，找不到时自动使用 Windows 自带的 PowerShell 5.1。开发机需要 .NET 10 SDK 和主项目依赖，`SECTL.Sdk` 默认由 NuGet 自动还原。预览和页面巡检不依赖 Android SDK、Xcode 或模拟器。

| 编号 | 用途 |
| --- | --- |
| 1 / 2 | 打开 Android 手机或 iPhone 布局，使用底部五个页签 |
| 3 / 4 | 打开 Android 平板或 iPad 布局，使用侧栏和移动端设置 |
| 5 | 无窗口巡检上述四种布局，生成截图和报告 |
| 6 | 先构建本机桌面端并运行 Core 和 Mobile 两个测试项目，再做四种布局巡检 |
| 7 | 在 6 的基础上运行同级 `SecRandom-Web` 的 `pnpm test`，需已安装 Web 依赖 |

预览窗口的下拉框选择逻辑尺寸。点 **旋转** 或 **明暗切换** 会保留当前页面。调整电脑窗口大小只改变显示比例。**截图** 按逻辑尺寸保存当前页面，工具栏不入图。**返回** 请求移动宿主回退。关窗后可以重新选设备。

每次启动都建立独立的数据目录，内含 12 人的示例班级。工具不启动常驻后台服务，也不模拟真实系统权限。预览里无法使用相机、打开外部浏览器或完成账号登录。手动打开联网功能仍可能产生网络请求，建议只用示例数据。

## 自动运行

从仓库根目录运行以下任一命令。加 `-OpenReport` 可在测试结束后打开报告。

```powershell
.\DeviceLab.cmd -Mode Preview -Device phone
.\DeviceLab.cmd -Mode Preview -Device iphone
.\DeviceLab.cmd -Mode Preview -Device tablet
.\DeviceLab.cmd -Mode Preview -Device ipad
.\DeviceLab.cmd -Mode Check
.\DeviceLab.cmd -Mode Full -IncludeWeb
```

每个移动布局独占一个进程，使用实际的 `App`、`MobileViewHost`、页面和抽取服务。巡检会点击开始，核对结果和历史，旋转并切换深色主题，确认结果仍在可见区域，再访问历史、手机概览、远程抽取、设置和基本设置。返回抽取页前，还会检查调试页已隐藏桌面专用窗口操作。远程抽取只检查未登录页面。设备进程超时或失败时，其他设备继续执行。

要验证桌面预览窗口本身，先运行一次布局巡检，再用下面的命令让窗口自动切换尺寸、完成巡检并关窗。设备名可换为 `iphone`、`tablet` 或 `ipad`。

```powershell
dotnet scripts/DeviceLab/bin/Release/net10.0/SecRandom.DeviceLab.dll phone window-check
```

结果位于 `artifacts/DeviceLab/<运行目录>/`，已由仓库忽略。打开 `index.html` 查看汇总、日志和截图，自动化读取 `results.json`。全量模式还保留 .NET 的 TRX。任一步失败时命令返回非零。测试有跳过时单独标黄，按原测试进程的退出码处理。市场测试优先使用已有的 `SECRANDOM_TEST_*` 环境变量，缺失时检测同级官网构建产物。需要复查报告时保留整个目录，过期的独立运行目录可自行清理。

## 发布前还需要验证的内容

电脑渲染可以发现页面遮挡、导航断开、数据不一致等问题。桌面端仍需验证实际安装和升级、系统托盘、浮窗和快捷键。移动端应在真机验证安装升级、权限、相机扫码、软键盘、安全区与前后台切换。联网账号、集控和 ClassIsland 需用相应环境联调。
