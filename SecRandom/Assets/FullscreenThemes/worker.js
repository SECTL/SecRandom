// 每次展示创建独立的 Worker，只有它会加载动画包脚本，不提供 DOM 或 WebView 宿主对象。
(() => {
    'use strict';
    // 部分 WebKit 版本支持离屏画布，但没有 Worker 帧回调。
    if (typeof self.requestAnimationFrame !== 'function') {
        self.requestAnimationFrame = callback => setTimeout(() => callback(performance.now()), 16);
        self.cancelAnimationFrame = id => clearTimeout(id);
    }
    self.addEventListener('unhandledrejection', () => postMessage('failed'));
    let stage, previewCanvas, source, captureFinal;
    function present() {
        if (!previewCanvas) return;
        previewCanvas.getContext('2d').drawImage(source, 0, 0, previewCanvas.width, previewCanvas.height);
        const frame = previewCanvas.transferToImageBitmap();
        postMessage(frame, [frame]);
    }
    self.onmessage = async ({ data }) => {
        try {
            switch (data.type) {
                case 'begin':
                    source = data.canvas;
                    captureFinal = data.captureFinal;
                    if (data.preview) {
                        // 隐藏窗口的帧回调可能暂停。仅在小预览播放期间以 24 帧采样，不依赖窗口可见性。
                        previewCanvas = new OffscreenCanvas(...data.preview);
                        self.requestAnimationFrame = callback => setTimeout(() => {
                            callback(performance.now());
                            present();
                        }, 1000 / 24);
                        self.cancelAnimationFrame = id => clearTimeout(id);
                    }
                    stage = SecRandomThemes.mount(data.canvas, data.renderer, data);
                    stage.resize(...data.size);
                    postMessage('ready');
                    break;
                case 'resize':
                    if (!previewCanvas) stage.resize(...data.size);
                    break;
                case 'reveal':
                    if (!await stage.reveal(data.results, data.duration)) throw new Error('Reveal failed');
                    if (captureFinal) previewCanvas = new OffscreenCanvas(source.width, source.height);
                    present();
                    postMessage('done');
                    break;
            }
        } catch {
            postMessage('failed');
        }
    };
})();
