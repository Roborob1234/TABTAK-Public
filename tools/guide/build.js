// Builds the PDF button guide: node build.js <shots dir> <version> <out.pdf> [changes.html]
// <shots dir> is <release-check out>/feature-check/guide: the release check takes the screenshots.
const fs = require('fs'), path = require('path'), { execFileSync } = require('child_process');
const { chromium } = require('playwright');
const [shots, version, out, changesFile, chatFile] = process.argv.slice(2);
const S = path.resolve(shots);
execFileSync('convert', [path.join(S, 'nineline-context.png'), '-crop', '460x260+440+260', '+repage', path.join(S, 'nineline-context-crop.png')]);
execFileSync('convert', [path.join(S, 'plugin-context.png'), '-crop', '460x300+440+240', '+repage', path.join(S, 'plugin-context-crop.png')]);
// Panel crops: the side panel is the right 36% of a 1200x760 shot; keep some map for context.
for (const n of ['menu', 'edit', 'maps', 'packages', 'import-choice', 'contacts', 'details', 'network', 'takserver', 'settings', 'chat', 'conversation', 'marker', 'shapes', 'shape-details', 'maps-terrain', 'maps-start-satellite', 'maps-advanced', 'spi-details', 'radios', 'harris', 'harris-channels', 'waverelay', 'waverelay-mesh', 'nineline', 'nineline-mark', 'nineline-munition', 'nineline-details', 'nineline-received', 'bearings', 'mark-remove', 'bugreport', 'bugreport-done', 'iconpacks', 'plugins', 'plugin-info', 'plugin-page', 'layer-filter', 'emergency-send', 'emergency-confirm', 'emergency-active', 'emergency', 'medevac', 'medevac-zmist', 'medevac-details', 'medevac-received', 'goto', 'video-details', 'update'])
  execFileSync('convert', [path.join(S, n + '.png'), '-crop', '432x760+768+0', '+repage', path.join(S, n + '-crop.png')]);
// Map close-ups.
execFileSync('convert', [path.join(S, 'emergency-alert.png'), '-crop', '768x380+0+0', '+repage', path.join(S, 'emergency-alert-crop.png')]);
execFileSync('convert', [path.join(S, '..', 'tactical-graphics.png'), '-crop', '560x620+340+90', '+repage', path.join(S, 'graphics-crop.png')]);
execFileSync('convert', [path.join(S, 'spi.png'), '-crop', '640x400+280+180', '+repage', path.join(S, 'spi-crop.png')]);
execFileSync('convert', [path.join(S, 'arma-markers.png'), '-crop', '440x260+360+250', '+repage', path.join(S, 'arma-markers-crop.png')]);
let html = fs.readFileSync(path.join(__dirname, 'guide.html'), 'utf8')
  .replace(/{{VERSION}}/g, 'v' + version).replace('{{ICON}}', 'file://' + path.join(__dirname, '..', 'icon', 'png', 'tabtak-128.png')).replace(/{{SHOTS}}/g, 'file://' + S)
  .replace('{{DATE}}', new Date().toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }))
  .replace('{{CHANGES}}', changesFile ? fs.readFileSync(changesFile, 'utf8') : '')
  .replace('{{CHAT}}', chatFile ? fs.readFileSync(chatFile, 'utf8') : '');
// Chat is off until its route is decided: leave its sections out unless a chat description is given.
if (!chatFile) html = html.replace(/<!--chat:start-->[\s\S]*?<!--chat:end-->/g, '');
const tmp = path.join(S, 'guide.html'); fs.writeFileSync(tmp, html);
(async () => {
  const b = await chromium.launch(); const p = await b.newPage();
  await p.goto('file://' + tmp); await p.waitForLoadState('networkidle');
  await p.pdf({ path: out, format: 'A4', printBackground: true, displayHeaderFooter: true,
    headerTemplate: '<span></span>',
    footerTemplate: `<div style="font-size:8px;width:100%;text-align:center;color:#777">TABTAK v${version} · page <span class="pageNumber"></span> of <span class="totalPages"></span></div>`,
    margin: { top: '14mm', bottom: '16mm', left: '14mm', right: '14mm' } });
  await b.close(); console.log('wrote', out);
})();
