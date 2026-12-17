// Renders the SDK guide PDF: node build-guide.js <guide.html filled in> <out.pdf> <sdk version>
const { chromium } = require('playwright');
const [html, out, ver] = process.argv.slice(2);
(async () => {
  const b = await chromium.launch(); const p = await b.newPage();
  await p.goto('file://' + require('path').resolve(html)); await p.waitForLoadState('networkidle');
  await p.pdf({ path: out, format: 'A4', printBackground: true, displayHeaderFooter: true, headerTemplate: '<span></span>',
    footerTemplate: `<div style="font-size:8px;width:100%;text-align:center;color:#777">TABTAK Plugin SDK ${ver} · MIT licence · page <span class="pageNumber"></span> of <span class="totalPages"></span></div>`,
    margin: { top: '14mm', bottom: '16mm', left: '14mm', right: '14mm' } });
  await b.close(); console.log('wrote', out);
})();
