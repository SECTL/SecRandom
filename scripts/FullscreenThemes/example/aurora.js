// 演示一个仅使用 Canvas 2D 与宿主工具函数的第三方主题。
SecRandomThemes.register('aurora', (w, h, pool, label) => {
    const { noise, smooth, layer, type, glow, grid, tau } = SecRandomThemes;
    const rand = noise(61), unit = Math.min(w, h);
    const font = '"Microsoft YaHei", sans-serif';
    const sky = layer(w, h, c => {
        const night = c.createLinearGradient(0, 0, 0, h);
        night.addColorStop(0, '#080d30');
        night.addColorStop(.6, '#0b3556');
        night.addColorStop(.85, '#389b9a');
        night.addColorStop(1, '#c1a8e6');
        c.fillStyle = night;
        c.fillRect(0, 0, w, h);
        for (let i = 0; i < 1200; i++) {
            const r = rand() ** 5 * .002 * unit + .3;
            c.fillStyle = 'rgba(210,250,255,' + (.12 + rand() * .75) + ')';
            c.fillRect(rand() * w, rand() * h, r, r);
        }
    });
    const peaks = layer(w, h, c => {
        for (let j = 0; j < 4; j++) {
            const color = ['#488caa', '#235676', '#103551', '#071e35'][j];
            let x = -w * .15;
            while (x < w) {
                const size = (.08 + rand() * .27) * unit;
                const y = h * (.95 + j * .045) - (.2 + rand() * .5) * size;
                const summit = x + size * .65;
                c.beginPath();
                c.moveTo(x - size, h); c.lineTo(summit, y); c.lineTo(summit + size, h);
                c.fillStyle = color; c.fill();
                c.beginPath();
                c.moveTo(summit, y); c.lineTo(summit + .1 * size, y + .028 * h);
                c.lineTo(summit + size, h); c.lineTo(summit - .09 * size, y + .074 * h);
                c.lineTo(summit + .035 * size, y + .052 * h);
                c.fillStyle = j === 0 ? '#ace4ed85' : '#050b2a46'; c.fill();
                x += size * .84;
            }
        }
    });
    const snow = Array.from({length: 100}, () => [rand(), rand(), rand()]);
    return (c, t, p, results) => {
        c.drawImage(sky, 0, 0);
        c.globalCompositeOperation = 'screen';
        for (let band = 0; band < 2; band++) {
            const curtain = c.createLinearGradient(0, -.38 * h, 0, .032 * h);
            const rgb = band ? '169,114,247' : '50,255,176';
            for (const [stop, alpha] of [[0,0], [.6,.1], [.91,.72], [1,0]])
                curtain.addColorStop(stop, 'rgba(' + rgb + ',' + alpha + ')');
            c.fillStyle = curtain;
            const step = Math.max(1, w / 700);
            for (let x = 0; x < w; x += step) {
                const u = x / w, wave = tau * u + t * .34 + band * 1.3;
                const y = h * (.39 + .14 * Math.sin(wave) + .046 * Math.cos(wave * 3 - t) - p * .18);
                c.globalAlpha = (.58 + .26 * Math.sin(wave * 5) + .12 * Math.sin(113 * wave)) * (band ? .58 : 1);
                c.save(); c.translate(x, y); c.transform(1, 0, -.15, 1, 0, 0);
                c.fillRect(0, -.38 * h, step + .46, .414 * h); c.restore();
            }
        }
        c.globalCompositeOperation = 'source-over'; c.globalAlpha = 1;
        c.drawImage(peaks, 0, 0);
        c.translate(w / 2, h * .49);
        const charge = smooth(0, .46, p), reveal = smooth(.39, .83, p);
        for (const [x, y, speed] of snow) {
            const slide = 1 - charge + reveal;
            c.fillStyle = '#efffffab';
            const r = (.0009 + speed * .0022) * unit;
            c.beginPath(); c.arc(((x + t * .012) % 1 - .5) * w * slide,
                ((y + t * .04 * (speed + .4)) % 1 - .5) * h * slide, r, 0, tau); c.fill();
        }
        if (charge < 1 && pool.length) {
            c.globalAlpha = 1 - charge;
            type(c, pool[Math.floor(t * 3) % pool.length], 0, 0, unit * .086, .68 * w, font, '#e9fff8');
        }
        c.globalAlpha = charge * (1 - reveal);
        glow(c, 0, 0, unit * .38, '#acfff3');
        if (!reveal) return;
        c.globalAlpha = reveal;
        glow(c, 0, 0, unit * .56, '#03072cdd');
        type(c, label, 0, -.281 * unit, unit * .034, w * .6, font, '#a9ffed');
        c.shadowColor = '#8cfff0'; c.shadowBlur = .016 * unit;
        grid(results.length, w * .83, h * .42, 3, (i, x, y, cw, ch) => {
            type(c, results[i], x, y + unit * .1 * (1 - reveal), Math.min(.15 * unit, ch * .6), cw * .9, font, '#fff');
        });
    };
});
