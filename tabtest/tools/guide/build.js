// Builds the TABTEST PDF guide: node build.js <release-check out>/ui <version> <out.pdf>
const fs = require('fs'), path = require('path');
const { chromium } = require('playwright');
const [shots, version, out] = process.argv.slice(2);
const S = path.resolve(shots);
const readme = fs.readFileSync(path.join(__dirname, '../../README.md'), 'utf8');
const example = readme.split('```\nname')[1].split('```')[0];
const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
let html = fs.readFileSync(path.join(__dirname, 'guide.html'), 'utf8')
  .replace(/{{VERSION}}/g, 'v' + version).replace(/{{SHOTS}}/g, 'file://' + S)
  .replace('{{DATE}}', new Date().toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }))
  .replace('{{EXAMPLE}}', esc('name' + example));
const tmp = path.join(S, 'guide.html'); fs.writeFileSync(tmp, html);
(async () => {
  const b = await chromium.launch(); const p = await b.newPage();
  await p.goto('file://' + tmp); await p.waitForLoadState('networkidle');
  await p.pdf({ path: out, format: 'A4', printBackground: true, displayHeaderFooter: true,
    headerTemplate: '<span></span>',
    footerTemplate: `<div style="font-size:8px;width:100%;text-align:center;color:#777">TABTEST v${version} · page <span class="pageNumber"></span> of <span class="totalPages"></span></div>`,
    margin: { top: '14mm', bottom: '16mm', left: '14mm', right: '14mm' } });
  await b.close(); console.log('wrote', out);
})();
