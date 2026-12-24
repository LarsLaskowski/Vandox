// Usage: node axis-check.cjs <wwwroot> ; exit 1 when a tick label of a drawn axis leaves the canvas (issue #543).
const { chromium } = require('/opt/node22/lib/node_modules/playwright');
const http = require('http'), fs = require('fs'), path = require('path');
const root = path.resolve(process.argv[2]);
const exe = '/opt/pw-browsers/chromium_headless_shell-1243/chrome-headless-shell-linux64/chrome-headless-shell';
const srv = http.createServer((q, r) => {
  if (q.url === '/i.html') { r.setHeader('content-type', 'text/html'); return r.end('<!doctype html><link rel=stylesheet href=/app.css><link rel=stylesheet href=/lib/uplot/uPlot.min.css><main><div id=c class=history-chart></div></main>'); }
  const p = path.join(root, q.url);
  if (!p.startsWith(root) || !fs.existsSync(p)) { r.statusCode = 404; return r.end(); }
  r.setHeader('content-type', p.endsWith('.js') ? 'text/javascript' : 'text/css'); fs.createReadStream(p).pipe(r);
});
const cases = [['AC1', 'history', 2e9], ['AC1', 'history', 3.4e13], ['AC1', 'stackedhist', 2e9], ['AC1', 'stackedhist', 3.4e13], ['AC3', 'create', 16384], ['AC3', 'createStacked', 16384], ['AC3', 'create', 2e9], ['AC4', 'history', 5], ['AC4', 'create', 5]];
// Plot widths of main (b1db39e) for small values: [history, create] per viewport.
const small = { 360: [223, 253], 520: [328, 413], 1100: [768, 853] };
srv.listen(0, async () => {
  const url = `http://localhost:${srv.address().port}/i.html`; let bad = 0;
  const b = await chromium.launch({ executablePath: exe });
  for (const vp of [360, 520, 1100]) for (const dpr of [1, 1.5, 2]) for (const [ac, kind, base] of cases) {
    const pg = await b.newPage({ viewport: { width: vp, height: 800 }, deviceScaleFactor: dpr }); const errs = [];
    pg.on('pageerror', e => errs.push(e.message));
    await pg.addInitScript(() => {
      window.T = []; const f = CanvasRenderingContext2D.prototype.fillText;
      CanvasRenderingContext2D.prototype.fillText = function (t, x, y) {
        const m = this.measureText(t);
        if (this.getTransform().b === 0) window.T.push({ t, l: x - m.actualBoundingBoxLeft, r: x + m.actualBoundingBoxRight, w: this.canvas.width, a: this.textAlign });
        return f.apply(this, arguments);
      };
      window.look = () => new Promise(r => setTimeout(() => r({
        cut: [...new Set(T.filter(q => q.l < -0.01 || q.r > q.w + 0.01).map(q => q.t))], left: T.filter(q => q.a === 'right').length,
        right: T.filter(q => q.a === 'left').length, plot: document.querySelector('.u-over').getBoundingClientRect().width,
        scroll: document.documentElement.scrollWidth > innerWidth }), 150));
    });
    await pg.goto(url);
    const first = await pg.evaluate(async ([kind, base]) => {
      const m = await import('/js/charts.js'), el = document.getElementById('c');
      const x = [...Array(60)].map((_, i) => 1766500000 + i * 60), y = k => x.map((_, i) => base * (1 + 0.2 * Math.sin(i / 9 + k)));
      const L = (l, s) => ({ label: l, scale: s, color: s, dashed: false, bridges: [], minimums: [], maximums: [] });
      window.X = x;
      window.C = kind.startsWith('create') ? m[kind](el, 'T', ['a', 'b'], [x, y(0), y(1)], [])
        : m.createHistory(el, { axes: ['src mem', 'src other'], lines: [L('a', 0), L('b', 1)], marks: [], moment: null, stacked: kind === 'stackedhist' }, [x, y(0), y(1)], null);
      return look();
    }, [kind, base]);
    const later = [];
    if (kind.startsWith('create')) later.push(await pg.evaluate(() => { T.length = 0; C.update([X, X.map((_, i) => 7e9 + i * 1e7), X.map(() => 7e9)], []); return look(); }));
    await pg.evaluate(() => { T.length = 0; });
    await pg.setViewportSize({ width: vp === 1100 ? 360 : 1100, height: 800 });
    later.push(await pg.evaluate(() => look()));
    const wrong = [];
    for (const o of [first, ...later]) { if (o.cut.length) wrong.push('cut ' + o.cut.slice(0, 2).join(' ')); if (o.scroll) wrong.push('scroll'); if (!o.left) wrong.push('no left labels'); }
    if (kind === 'history' && (first.right > 0) !== (vp >= 520)) wrong.push('right axis');
    if (ac === 'AC4' && Math.abs(first.plot - small[vp][kind === 'history' ? 0 : 1]) > 0.5) wrong.push('plot width ' + first.plot);
    if (errs.length) wrong.push(errs[0]);
    if (wrong.length) bad++;
    console.log(wrong.length ? 'FAIL' : 'ok  ', vp === 360 && ac !== 'AC4' ? ac + '/AC2' : ac, vp, 'dpr' + dpr, kind, base, 'plot', first.plot, wrong.join('; '));
    await pg.close();
  }
  await b.close(); srv.close(); console.log(`failed: ${bad}`); process.exitCode = bad ? 1 : 0;
});
