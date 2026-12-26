// 共用画布只接收展示文本。候选池用于等待画面，揭晓结果必须由宿主另行传入。
globalThis.SecRandomThemes = (() => {
    'use strict';
    const themes = new Map();
    const tau = Math.PI * 2;
    const clamp = x => Math.min(1, Math.max(0, x));
    const mix = (a, b, t) => a + (b - a) * t;
    const smooth = (a, b, t) => {
        const p = clamp((t - a) / (b - a));
        return p * p * (3 - 2 * p);
    };

    // 固定种子让星尘、山纹等装饰在调整窗口大小时保持原位。
    function noise(seed) {
        return () => ((seed = Math.imul(seed, 1664525) + 1013904223 >>> 0) / 4294967296);
    }

    function layer(w, h, paint) {
        const canvas = typeof document === 'undefined' ? new OffscreenCanvas(1, 1) : document.createElement('canvas');
        canvas.width = Math.ceil(w);
        canvas.height = Math.ceil(h);
        paint(canvas.getContext('2d'), w, h);
        return canvas;
    }

    function glow(c, x, y, radius, color) {
        const fill = c.createRadialGradient(x, y, 0, x, y, radius);
        fill.addColorStop(0, color);
        fill.addColorStop(1, 'transparent');
        c.fillStyle = fill;
        c.fillRect(x - radius, y - radius, radius * 2, radius * 2);
    }

    function stroke(c, points, color, width = 1) {
        c.beginPath();
        c.moveTo(points[0], points[1]);
        for (let i = 2; i < points.length; i += 2) c.lineTo(points[i], points[i + 1]);
        c.strokeStyle = color;
        c.lineWidth = width;
        c.stroke();
    }

    function type(c, text, x, y, size, maxWidth, font, color) {
        c.font = size + 'px ' + font;
        c.textAlign = 'center';
        c.textBaseline = 'middle';
        c.fillStyle = color;
        const width = c.measureText(text).width;
        if (width > maxWidth) c.font = size * maxWidth / width + 'px ' + font;
        c.fillText(text, x, y, maxWidth);
    }

    function grid(count, width, height, proportion, draw, preferredColumns = 0) {
        const columns = Math.min(count, preferredColumns || Math.max(1, Math.round(Math.sqrt(count * width / height / proportion))));
        const rows = Math.ceil(count / columns);
        const w = width / columns, h = height / rows;
        for (let i = 0; i < count; i++) {
            const row = Math.floor(i / columns);
            const length = Math.min(columns, count - row * columns);
            draw(i, (i % columns - (length - 1) / 2) * w, (row - (rows - 1) / 2) * h, w, h);
        }
    }

    function mount(canvas, id, { pool = [], label = '', reducedMotion = false } = {}) {
        const build = themes.get(id);
        if (!build) throw new Error('Unknown theme ' + id);
        const c = canvas.getContext('2d', { alpha: false });
        const candidates = pool.map(String);
        const start = performance.now();
        let scene, frame, revealTime, duration, finish, disposed = false, results = [];
        function paint(now) {
            if (!scene || disposed) return;
            const t = reducedMotion ? 0 : Math.max(0, now - start) / 1000;
            const p = !results.length ? 0 : duration ? clamp((now - revealTime) / duration) : 1;
            c.save();
            scene(c, t, p, results);
            c.restore();
            if (p === 1 && finish) {
                finish(true);
                finish = null;
            }
        }
        function resize(w = canvas.clientWidth, h = canvas.clientHeight, ratio = globalThis.devicePixelRatio || 1) {
            if (disposed) return;
            if (!w || !h) return;
            const scale = Math.min(ratio, 2560 / w, 1600 / h);
            const width = Math.round(w * scale), height = Math.round(h * scale);
            if (scene && canvas.width === width && canvas.height === height) return;
            canvas.width = width;
            canvas.height = height;
            scene = build(width, height, candidates, label);
            paint(performance.now());
        }
        function tick(now) {
            paint(now);
            if (!disposed && !reducedMotion && (!results.length || finish)) frame = requestAnimationFrame(tick);
        }
        const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => resize());
        observer?.observe(canvas);
        if (observer) resize();
        if (!reducedMotion) frame = requestAnimationFrame(tick);
        return {
            resize,
            reveal(items, milliseconds = 2700) {
                if (disposed || results.length || !items.length) return Promise.resolve(false);
                results = items.map(String);
                duration = reducedMotion ? 0 : Math.max(0, milliseconds);
                revealTime = performance.now();
                return new Promise(resolve => {
                    finish = resolve;
                    paint(revealTime);
                });
            },
            dispose() {
                disposed = true;
                cancelAnimationFrame(frame);
                observer?.disconnect();
                finish?.(false);
                scene = null;
            }
        };
    }
    return { register: (id, factory) => themes.set(id, factory), mount, tau, clamp, mix, smooth, noise, layer, glow, stroke, type, grid };
})();
