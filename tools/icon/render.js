// Renders tools/icon/*.svg to PNGs with the pre-installed Playwright Chromium.
// usage: node render.js <svg> <outdir> <size>...
const { chromium } = require('playwright'); const fs = require('fs'); const path = require('path');
(async () => {
  const [svg, out, ...sizes] = process.argv.slice(2); const src = fs.readFileSync(svg, 'utf8');
  const b = await chromium.launch();
  for (const s of sizes.map(Number)) {
    const p = await b.newPage({ viewport: { width: s, height: s }, deviceScaleFactor: 1 });
    await p.setContent(`<html><body style="margin:0;background:transparent">${src.replace('<svg ', `<svg width="${s}" height="${s}" `)}</body></html>`);
    await p.screenshot({ path: path.join(out, `tabtak-${s}.png`), omitBackground: true, clip: { x: 0, y: 0, width: s, height: s } });
    await p.close();
  }
  await b.close();
})();
