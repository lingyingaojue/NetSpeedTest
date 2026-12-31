// Run with Node and playwright-core (see docs/design/DESIGN.md). No server or external requests.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright-core');

const docs = path.resolve(__dirname, '../../docs');
const base = 'https://site.test/NetSpeedTest/';
const views = ['home', 'running', 'history', 'settings', 'tools', 'server'];
const errors = [];

async function makePage(browser, options = {}) {
  const page = await browser.newPage({ locale: 'zh-CN', ...options });
  page.setDefaultTimeout(15000);
  page.on('pageerror', error => errors.push(error.message));
  // Model GitHub Pages, including a 404 served at a nested URL, without opening a port.
  await page.route('**/*', async route => {
    const url = route.request().url().split(/[?#]/)[0];
    const file = url.slice(base.length) || 'index.html';
    if (url.startsWith(base) && /^(?:index\.html|assets\/[\w./-]+)$/.test(file) && !file.includes('..')) {
      await route.fulfill({ path: path.join(docs, file) });
    } else if (url === base + 'missing/page') {
      await route.fulfill({ path: path.join(docs, '404.html'), status: 404 });
    } else {
      errors.push(url);
      await route.abort();
    }
  });
  return page;
}

async function layout(page, width) {
  await page.setViewportSize({ width, height: 820 });
  const sizes = await page.evaluate(() => {
    const box = s => document.querySelector(s).getBoundingClientRect();
    const shot = box('.hero-screen img');
    return {
      width: document.documentElement.scrollWidth,
      image: [shot.width, shot.height],
      menu: box('#navToggle').width > 0,
      nav: box('#siteNav').width > 0,
      tools: box('.header-tools').right,
      ratio: shot.width / shot.height
    };
  });
  assert.ok(sizes.width <= width && sizes.tools <= width, `${width}px: ${JSON.stringify(sizes)}`);
  assert.ok(Math.abs(sizes.ratio - 16 / 9) < 0.01, `stretched image: ${sizes.image}`);
  assert.equal(sizes.menu, width <= 1000);
  assert.equal(sizes.nav, !sizes.menu);
}

async function gallery(page, lang, theme) {
  const hero = page.locator('.hero-screen');
  const running = `assets/screenshots/running-${lang}-${theme}.png`;
  assert.equal(await hero.getAttribute('href'), running);
  assert.equal(await hero.locator('img').getAttribute('src'), running);
  const guide = decodeURI(await page.locator('[data-guide]').getAttribute('href'));
  assert.ok(guide.endsWith(lang === 'en' ? '/README.en.md' : '/docs/安装与使用说明.md'), guide);
  const readme = await page.locator('[data-readme]').getAttribute('href');
  assert.ok(readme.endsWith(lang === 'en' ? '/README.en.md' : '/README.md'), readme);
  for (const view of views) {
    const tab = page.locator('#tab-' + view);
    await tab.click();
    assert.equal(await tab.getAttribute('aria-selected'), 'true');
    const src = `assets/screenshots/${view}-${lang}-${theme}.png`;
    assert.equal(await tab.getAttribute('href'), src);
    const image = page.locator('.gallery-screen img');
    await image.evaluate(img => img.decode());
    assert.ok((await image.getAttribute('src')).endsWith(src));
    assert.equal(await image.getAttribute('alt'), await tab.textContent());
  }
}

// Opt in only: normal verification must never modify the published site.
async function updateCover(browser) {
  const page = await makePage(browser, { viewport: { width: 1200, height: 630 } });
  await page.goto(base + '?lang=zh&theme=light&motion=off&glass=off');
  await page.addStyleTag({ content: `
    .site-header, main > :not(.hero), .actions, .release, .magnify, .caption, footer { display: none; }
    .hero { padding: 36px 0 0; height: 630px; overflow: hidden; }
    .hero h1 { font-size: 72px; margin: 0 0 8px; }
    .requirements { margin-top: 12px; }
    .product { max-width: 930px; margin-top: 28px; }
  ` });
  await page.locator('.hero-screen img').evaluate(img => img.decode());
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({ path: path.join(docs, 'assets/og-cover.png') });
}

async function main() {
  const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge' });
  try {
    const page = await makePage(browser);
    await page.goto(base + '?lang=en&theme=light&motion=off&glass=off');
    for (const width of [1440, 1024, 1001, 1000, 768, 390, 320]) await layout(page, width);
    assert.equal(await page.locator('#navGlass').getAttribute('data-glass'), 'fallback');
    assert.equal(await page.evaluate(() => getComputedStyle(document.documentElement).scrollBehavior), 'auto');
    assert.equal(await page.locator('html').getAttribute('lang'), 'en');
    await page.click('#navToggle');
    await page.click('.nav-more summary');
    await page.click('#siteNav a[href="#api"]');
    assert.ok(await page.locator('#api table').isVisible());
    assert.ok(await page.locator('#siteNav').isHidden());
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 320);
    await page.click('#navToggle');
    await page.click('.nav-more summary');
    await page.keyboard.press('Escape');
    assert.ok(await page.locator('.nav-more summary:focus').isVisible());
    assert.equal(await page.locator('#navToggle').getAttribute('aria-expanded'), 'true');
    await page.keyboard.press('Escape');
    assert.equal(await page.locator('#navToggle').getAttribute('aria-expanded'), 'false');
    assert.ok(await page.locator('#navToggle:focus').isVisible());
    await gallery(page, 'en', 'light');
    await page.click('#themeToggle');
    await gallery(page, 'en', 'dark');
    await page.click('#languageToggle');
    await layout(page, 1280);
    await gallery(page, 'zh', 'dark');
    await page.click('#themeToggle');
    await gallery(page, 'zh', 'light');
    await page.keyboard.press('ArrowRight');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'tab-home');
    await page.click('.gallery-screen');
    await page.keyboard.press('ArrowLeft');
    assert.equal(await page.locator('#viewCount').textContent(), '6 / 6');
    await page.click('#zoom');
    assert.ok(await page.locator('.viewer-body').evaluate(el => el.scrollWidth > el.clientWidth));
    await page.click('#viewNext');
    assert.equal(await page.locator('#zoom').getAttribute('aria-pressed'), 'false');
    await page.keyboard.press('Escape');
    await page.waitForSelector('html:not(.viewing)');
    assert.equal(await page.evaluate(() => document.activeElement.classList.contains('gallery-screen')), true);
    await page.goto(base + 'missing/page?lang=en&theme=dark');
    assert.equal(await page.locator('h1').textContent(), 'Page not found');
    await Promise.all([
      page.waitForURL(base + 'index.html', { waitUntil: 'load' }),
      page.click('.error-page a.secondary')
    ]);
    await page.waitForSelector('html.js');
    assert.equal(await page.locator('html').getAttribute('lang'), 'zh-CN');
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'light');

    const privatePage = await makePage(browser, { colorScheme: 'dark' });
    await privatePage.addInitScript(() => Object.defineProperty(window, 'localStorage', {
      get() { throw new Error('Storage disabled'); }
    }));
    await privatePage.goto(base + '?lang=invalid&theme=invalid#reference');
    assert.ok(await privatePage.locator('#paramTable').isVisible());
    const root = privatePage.locator('html');
    assert.equal(await root.getAttribute('data-theme'), 'dark');
    await privatePage.emulateMedia({ colorScheme: 'light' });
    await privatePage.waitForSelector('html[data-theme=light]');
    await privatePage.click('#themeToggle');
    await privatePage.click('#languageToggle');
    assert.equal(await root.getAttribute('data-theme'), 'dark');
    assert.equal(await root.getAttribute('lang'), 'en');
    await privatePage.emulateMedia({ colorScheme: 'dark' });
    await privatePage.emulateMedia({ colorScheme: 'light' });
    await privatePage.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.equal(await root.getAttribute('data-theme'), 'dark');

    const plain = await makePage(browser, { javaScriptEnabled: false, viewport: { width: 320, height: 680 } });
    await plain.goto(base);
    assert.ok(await plain.locator('#themeToggle').isHidden());
    assert.ok(await plain.locator('#siteNav a[href="#features"]').isVisible());
    assert.ok(await plain.locator('#tab-server').isVisible());
    await plain.click('#toolbox summary');
    assert.ok(await plain.locator('#toolboxGrid').isVisible());
    assert.equal(await plain.evaluate(() => document.documentElement.scrollWidth), 320);
    if (process.argv.includes('--update-cover')) await updateCover(browser);
    assert.deepEqual(errors, []);
    console.log('PASS: responsive layout, 24 screenshots, navigation, keyboard, zoom, preferences, 404 and no JS.');
  } finally {
    await browser.close();
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
