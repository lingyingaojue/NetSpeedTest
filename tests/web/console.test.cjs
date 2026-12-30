// node --test tests/web/console.test.cjs — offline, executes the embedded console script.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const script = new vm.Script(fs.readFileSync(path.join(__dirname, '../../src/NetSpeedTest/wwwroot/assets/web.js'), 'utf8'));
const tick = () => new Promise(resolve => setImmediate(resolve));

async function consolePage(respond, preferences = {}, fields = []) {
  const calls = [], elements = new Map();
  const element = id => {
    if (!elements.has(id)) {
      elements.set(id, {
        id, dataset: {}, classList: { toggle() {}, add() {} },
        addEventListener(type, handler) { this[type] = handler; },
        querySelectorAll() { return []; }, querySelector: element,
      });
    }
    return elements.get(id);
  };
  element('settingsForm').querySelectorAll = () => fields;
  const settings = element('settings');
  settings.dataset.view = 'settings';
  let poll, confirmed = true;
  script.runInNewContext({
    window: { addEventListener() {}, matchMedia: () => ({ matches: true }) },
    document: {
      documentElement: element('html'), getElementById: element,
      createTreeWalker: () => ({ nextNode: () => null }), addEventListener() {},
      querySelector: () => null,
      querySelectorAll(selector) {
        if (selector === '#settingsForm [data-key]') return fields;
        if (selector === '.nav-btn') return [settings];
        if (selector === '#adapterList input:checked') return [{ dataset: { id: 'nic1' } }];
        return [];
      },
    },
    NodeFilter: { SHOW_TEXT: 4 },
    localStorage: { getItem: k => preferences[k], setItem: (k, v) => { preferences[k] = v; } },
    setInterval: fn => { poll = fn; }, setTimeout() {}, clearTimeout() {}, confirm: () => confirmed,
    async fetch(url, opts) {
      const method = opts.method || 'GET';
      calls.push(`${method} ${url}`);
      const data = await respond(url, method, opts) ?? (url === '/api/adapters' ? [] : {});
      const { preparing, ...payload } = data;
      return { ok: !data.error, status: data.error ? 409 : 200,
        headers: { get: name => name === 'X-NST-Preparing' && preparing ? '1' : null },
        text: async () => JSON.stringify(Array.isArray(data) ? data : payload) };
    },
  });
  await tick();
  return { element, calls, poll, confirm: value => { confirmed = value; } };
}

test('clearing history is opt-in and sends the explicit API flag', async () => {
  const page = await consolePage(() => null);
  page.confirm(false);
  await page.element('historyClearBtn').click();
  assert.equal(page.calls.some(x => x.startsWith('DELETE')), false);
  page.confirm(true);
  await page.element('historyClearBtn').click();
  assert.deepEqual(page.calls.filter(x => x.startsWith('DELETE')), ['DELETE /api/history?all=true']);
  assert.equal(page.calls.at(-1), 'GET /api/history?page=1&pageSize=10');
});

test('deleting the only record on the last page returns to the last valid page', async () => {
  let total = 11;
  const page = await consolePage((url, method) => {
    if (method === 'DELETE') { total--; return {}; }
    if (url.startsWith('/api/history?')) return { total, records: [{ id: total }] };
  });
  page.element('historyNext').click();
  await tick();
  assert.equal(page.element('historyPageInfo').textContent, '2 / 2');
  await page.element('historyBody').click({ target: { closest: () => ({ dataset: { id: '11' } }) } });
  await tick();
  assert.ok(page.calls.includes('DELETE /api/history?id=11'));
  assert.equal(page.element('historyPageInfo').textContent, '1 / 1');
  assert.equal(page.element('historyPrev').disabled, true);
});

test('a slow previous history request cannot repaint a cleared page', async () => {
  let finish;
  const page = await consolePage(url => url.includes('page=2&') ? new Promise(resolve => { finish = resolve; }) : null);
  page.element('historyNext').click();
  await page.element('historyClearBtn').click();
  await tick();
  finish({ total: 11, records: [{ id: 5, nodeName: 'stale' }] });
  await tick();
  assert.doesNotMatch(page.element('historyBody').innerHTML, /stale/);
  assert.equal(page.element('historyPageInfo').textContent, '1 / 1');
});

test('a late status or connection error cannot undo a newer response', async () => {
  let slow;
  const page = await consolePage(url => url === '/api/status' && slow
    ? new Promise((resolve, reject) => { slow = { resolve, reject }; })
    : { running: false, status: 'complete' });
  for (const fail of [false, true]) {
    slow = true;
    const older = page.poll();
    const pending = slow;
    slow = null;
    await page.poll();
    if (fail) pending.reject(new Error('stale'));
    else pending.resolve({ running: true, status: 'running' });
    await older;
    assert.equal(page.element('statusText').textContent, 'complete');
    assert.equal(page.element('startBtn').disabled, false);
  }
});

test('first visit inherits server appearance without overwriting a local choice', async () => {
  for (const local of [false, true]) {
    const prefs = local ? { 'nst-web-theme': 'dark', 'nst-web-lang': 'zh' } : {};
    const page = await consolePage(url => url === '/api/settings' ? { theme: 'Light', language: 'EnUS' } : null, prefs);
    assert.equal(page.element('html').lang, local ? 'zh-CN' : 'en');
    assert.equal(page.element('themeToggle').textContent, local ? '🌙' : '☀️');
    assert.equal(prefs['nst-web-theme'], local ? 'dark' : 'light');
    assert.equal(prefs['nst-web-lang'], local ? 'zh' : 'en');
    assert.ok(page.calls.every(x => x.startsWith('GET ')));
  }
});

test('offline defaults do not prevent a future initial sync', async () => {
  const prefs = {};
  await consolePage(() => { throw new Error('offline'); }, prefs);
  assert.deepEqual(prefs, {});
});

test('preparation permits stopping but not a second start, even after a poll', async () => {
  let finish;
  const page = await consolePage(url => {
    if (url === '/api/test/start') return new Promise(resolve => { finish = resolve; });
    if (url === '/api/status') return { running: false };
  });
  const pending = page.element('startBtn').click();
  await page.poll();
  assert.ok(page.element('startBtn').disabled);
  assert.equal(page.element('stopBtn').disabled, false);
  const duplicate = page.element('startBtn').click();
  assert.equal(page.calls.filter(x => x === 'POST /api/test/start').length, 1);
  await page.element('stopBtn').click();
  assert.ok(page.calls.includes('POST /api/test/stop'));
  finish({ error: 'test did not start' });
  await Promise.all([pending, duplicate]);
  await tick();
  assert.equal(page.element('startBtn').disabled, false);
  assert.equal(page.element('stopBtn').disabled, true);
  assert.doesNotMatch(page.element('toast').textContent, /启动失败/);
});

test('another tab can cancel the preparation without reporting a running test', async () => {
  const page = await consolePage(url => url === '/api/status' ? { running: false, preparing: true } : null);
  assert.equal(page.element('startBtn').disabled, true);
  assert.equal(page.element('stopBtn').disabled, false);
});

test('a refused start releases the pending command and shows the failure', async () => {
  const page = await consolePage(url => url === '/api/test/start' ? { error: 'rejected' } : null);
  await page.element('startBtn').click();
  await tick();
  assert.match(page.element('toast').textContent, /rejected/);
  assert.equal(page.element('startBtn').disabled, false);
  assert.equal(page.element('stopBtn').disabled, true);
});

test('settings use desktop limits and only supported keys, then read back the committed state', async () => {
  let saved, threads = 1024;
  const field = { type: 'number', dataset: { key: 'threadCount' } };
  const page = await consolePage((url, method, opts) => {
    if (url !== '/api/settings') return null;
    if (method === 'POST') { saved = JSON.parse(opts.body); threads = 32; return { ok: true }; }
    return { threadCount: threads, includeVirtualAdapters: true };
  }, {}, [field]);
  page.element('settings').click();
  await tick();
  const form = page.element('settingsForm').innerHTML;
  assert.match(form, /data-key="threadCount" min="2" max="1024"/);
  assert.match(form, /data-key="testTimeoutSec" min="10" max="600"/);
  assert.match(form, /data-key="threadRampUpMs" min="0" max="2000"/);
  assert.match(form, /data-key="includeVirtualAdapters"/);
  assert.doesNotMatch(form, /compensationExtraThreads/);
  assert.equal(field.value, 1024);
  field.value = '64';
  await page.element('settingsSaveBtn').click();
  await tick();
  assert.deepEqual(saved, { threadCount: 64 });
  assert.equal(field.value, 32);
});

test('blank or invalid numeric edits never submit an accidental zero', async () => {
  const field = { type: 'number', dataset: { key: 'threadCount' }, value: '', reportValidity: () => false };
  const page = await consolePage(() => null, {}, [field]);
  page.element('settings').click();
  await tick();
  await page.element('settingsSaveBtn').click();
  assert.ok(!page.calls.includes('POST /api/settings'));
});
