// Renders every 2525C letter-SIDC that milsymbol knows (air, ground, equipment, installations,
// sea surface, subsurface, SOF, and the single-point tactical graphics such as decision points)
// for friend/hostile/neutral/unknown to PNG via Chromium.
const fs = require('fs'), path = require('path');
const { chromium } = require('playwright');
const [out, size] = [process.argv[2], +(process.argv[3] || 64)];
const src = path.dirname(require.resolve('milsymbol/package.json'));
const ids = new Set();
for (const f of ['air','ground','equipment','installations','sea','subsurface','sof'])
  for (const m of fs.readFileSync(path.join(src,'src/lettersidc/sidc',f+'.js'),'utf8').matchAll(/sId\["(S-[A-Z]-[A-Z0-9-]{6})"\]/g)) ids.add(m[1]);
for (const m of fs.readFileSync(path.join(src,'src/lettersidc/sidc/tactical-points-2525.js'),'utf8').matchAll(/sidc\["(G-[A-Z]-[A-Z0-9-]{6})"\]/g)) ids.add(m[1]);
(async () => {
  const b = await chromium.launch(); const p = await b.newPage();
  await p.addScriptTag({ path: path.join(src, 'dist/milsymbol.js') });
  const res = await p.evaluate(({ ids, size }) => {
    const r = {};
    for (const id of ids) for (const a of 'FHNU') {
      const sidc = id[0] + a + id[2] + 'P' + id.slice(4);
      const s = new ms.Symbol(sidc, { size: size * 0.55, fill: true, frame: true, outlineWidth: 3, outlineColor: 'white' });
      if (!s.isValid()) continue;
      const c = s.asCanvas(); const o = s.getAnchor();
      r[a.toLowerCase() + '|' + id] = [c.toDataURL('image/png').split(',')[1], o.x, o.y, c.width, c.height];
    }
    return r;
  }, { ids: [...ids], size });
  await b.close();
  fs.mkdirSync(out, { recursive: true });
  fs.writeFileSync(path.join(out, 'symbols.json'), JSON.stringify(res));
  console.log(ids.size, 'function ids,', Object.keys(res).length, 'symbols');
})();
