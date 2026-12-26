# SecRandom 全屏高级动画与动画包

在桌面版中以全功能模式打开 **设置 → 通知设置 → 全屏通知渠道 → 播放**，把 **动画样式** 切换为 **高级动画**。点击 **浏览在线动画包**，在右侧抽屉查看静态封面并点击 **获取**。也可点击 **从本地导入**，选择本目录的 [极光雪夜](aurora.sranim)。导入后会自动选中主题。页面底部的小预览会按屏幕比例展示效果，可用 1、2、4、9 条示例结果重播，或点击 **预览全屏效果**。要在真实抽取时播放，请为相应的抽取方式启用全屏通知渠道，并在显示内容里保留至少一项文字。

同一个动画包可在 Windows、Linux 和 macOS 上使用。Windows 使用 WebView2，macOS 使用系统自带的 WKWebView。Linux 的 X11 会话推荐安装 WebKitGTK 4.1，也可使用 WPE WebKit。播放需要引擎支持在 Worker 中使用离屏画布。

主题自带背景。纯图片继续使用图片墙。动画结束后保留主题的最后一帧，直到倒计时结束或手动关闭。图文混排时，客户端在画面顶部叠加头像，脚本只能读取展示文字。低配模式、运行时不可用、缺包或播放出错时，软件直接展示结果。按 Esc 或快速连点三次可提前关闭。

**仅安装可信来源的动画包。** 每套外部主题都有可执行的 JavaScript，可读取本次候选与结果的展示文字。软件检查包结构和大小，不认证作者身份。确认导入后，软件将包保存在数据目录的 `resources/animations/` 下。再次导入相同 `collectionId` 需要确认整包替换。选中外部主题后点击 **移除动画包** 会删除整个包并清空选择，未选择主题时直接显示结果。

## 制作动画包

复制 [example](example/) 目录，修改 [清单](example/manifest.json) 与 [绘制脚本](example/aurora.js)。在仓库根目录运行下面的命令可用 Python 3 生成示例包。

```powershell
python scripts/FullscreenThemes/pack.py scripts/FullscreenThemes/example scripts/FullscreenThemes/aurora.sranim
```

也可以把源文件直接压缩为 ZIP，扩展名可用 `.sranim` 或 `.zip`。打开压缩包时应直接看到 `manifest.json` 和每个主题各自的一个 JS 文件。不要包含外层文件夹、子目录、图片、HTML 或额外文件。所有文件使用 UTF-8。压缩包和解压后总大小各不超过 1 MiB，清单不超过 16 KiB，每个脚本不超过 256 KiB。

```json
{
  "formatVersion": 1,
  "collectionId": "example.festival",
  "themes": [
    {
      "id": "example.festival.aurora",
      "name": "极光雪夜",
      "version": "1.0.0",
      "description": "雪峰之上，极光随风掠过夜空，星光聚拢后揭晓结果",
      "renderer": "aurora.js"
    }
  ]
}
```

- `formatVersion` 固定为数字 1。`themes` 可含 1 至 12 个主题。
- `collectionId` 最多 80 个字符，至少两段，以点分隔。每段以小写英文字母开头，仅含小写英文字母、数字和连字符，每段最多 31 个字符。首段避开保留名 `secrandom` 和 Windows 设备名（例如 `con`、`nul`、`com1`、`lpt1`）。
- `id` 是包 ID 加一个点和一个主题段。每个主题 ID 必须唯一，升级时保持稳定。`name` 最长 60，`version` 最长 24，可选的 `description` 最长 180，均使用单行文字。
- `renderer` 是脚本文件名，扩展名为 `.js`，主文件名由 1 至 64 个英文字母、数字、下划线或连字符组成。同一包内的文件名忽略大小写后也要唯一。

## 绘制接口

脚本在独立 Worker 中运行，用 OffscreenCanvas 的 2D 上下文绘制，不依赖 DOM、外部页面或网络。注册名是主题 ID 最后一段。下面是一份可替换 `aurora.js` 的最小示例。

```js
SecRandomThemes.register('aurora', (width, height, pool, label) => {
    const { grid, type, smooth } = SecRandomThemes;
    return (ctx, t, p, results) => {
        ctx.fillStyle = '#09233c';
        ctx.fillRect(0, 0, width, height);
        ctx.translate(width / 2, height / 2);
        const font = '"Microsoft YaHei", sans-serif';
        if (!results.length) {
            const candidate = pool[Math.floor(t * 3) % Math.max(1, pool.length)] || label;
            type(ctx, candidate, 0, 0, height * .1, width * .8, font, '#8ceaff');
            return;
        }
        ctx.globalAlpha = smooth(0, .7, p);
        grid(results.length, width * .86, height * .62, 3, (i, x, y, w, h) => {
            type(ctx, results[i], x, y, Math.min(h * .55, height * .15), w * .9, font, '#fff');
        });
    };
});
```

画布尺寸变化时会重新调用工厂。`width` 和 `height` 是画布像素尺寸，`pool` 是最多 256 条候选展示文字，可能为空，`label` 是抽取类型文案。每帧从左上角原点开始绘制，宿主负责保存和恢复绘图状态。

`t` 是场景开始后的秒数。等待时 `p = 0`，`results` 为空。真实抽取提交成功后，宿主才传入完整结果文字数组，`p` 从 0 增至 1。按数组原顺序显示所有结果，保留同名项。最后一帧必须显示完整结果。减少动态效果时进度可直接跳到 1。画布顶部和底部要给倒计时、剩余数量和关闭提示留出空间。

[stage.js](../../SecRandom/Assets/FullscreenThemes/stage.js) 提供 `grid` 居中排版、`type` 自适应文字、`smooth` 缓动、`noise` 固定种子装饰和 `layer` 缓存静态图层等工具。宿主管理帧循环、关闭和超时，主题无需自行创建定时器。

## 离线预览开发示例

双击 [index.html](index.html) 预览「极光雪夜」。选择 1、3、6 或 12 人，按空格播放，按 F 切换全屏。预览使用固定名单，直接加载 [示例脚本](example/aurora.js)。要检查打包文件，请在软件内导入并预览。

[动画包示例仓库](https://github.com/SECTL/SecRandom-AnimationPacks) 提供独立的预览页、完整源码和打包工具。示例仅供开发使用，软件不预装动画包。
