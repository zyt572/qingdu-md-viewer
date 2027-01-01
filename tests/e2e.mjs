import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const projectRoot = path.resolve(here, '..');
const fixture = (name) => path.join(here, 'fixtures', name);
const previewDir = path.join(projectRoot, 'preview');
const artifactDir = path.join(here, 'artifacts');
mkdirSync(previewDir, { recursive: true });
mkdirSync(artifactDir, { recursive: true });

const edgeCandidates = [
  process.env.EDGE_PATH,
  'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
  'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
  'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe',
].filter(Boolean);
const browserPath = edgeCandidates.find((candidate) => existsSync(candidate));
assert.ok(browserPath, '未找到 Edge / Chrome，可用 EDGE_PATH 指定浏览器路径');

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function freePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

class CDP {
  constructor(socket) {
    this.socket = socket;
    this.nextId = 1;
    this.pending = new Map();
    this.listeners = new Map();
    socket.addEventListener('message', (event) => {
      const message = JSON.parse(String(event.data));
      if (message.id) {
        const waiter = this.pending.get(message.id);
        if (!waiter) return;
        this.pending.delete(message.id);
        if (message.error) waiter.reject(new Error(message.error.message || JSON.stringify(message.error)));
        else waiter.resolve(message.result);
        return;
      }
      if (!message.method) return;
      for (const listener of this.listeners.get(message.method) || []) listener(message.params);
    });
    socket.addEventListener('close', () => {
      for (const waiter of this.pending.values()) waiter.reject(new Error('CDP connection closed'));
      this.pending.clear();
    });
  }

  on(method, listener) {
    if (!this.listeners.has(method)) this.listeners.set(method, []);
    this.listeners.get(method).push(listener);
  }

  send(method, params = {}) {
    return new Promise((resolve, reject) => {
      const id = this.nextId++;
      this.pending.set(id, { resolve, reject });
      this.socket.send(JSON.stringify({ id, method, params }));
    });
  }
}

async function waitForHttp(url, timeout = 15000) {
  const started = Date.now();
  let lastError;
  while (Date.now() - started < timeout) {
    try {
      const response = await fetch(url);
      if (response.ok) return response;
      lastError = new Error('HTTP ' + response.status);
    } catch (error) {
      lastError = error;
    }
    await sleep(120);
  }
  throw new Error('等待浏览器 DevTools 端口超时：' + (lastError?.message || ''));
}

async function main() {
  const port = await freePort();
  const tempRoot = mkdtempSync(path.join(os.tmpdir(), 'qingdu-e2e-'));
  const profileDir = path.join(tempRoot, 'profile');
  const browserLog = [];
  const browser = spawn(browserPath, [
    '--headless=new',
    '--disable-gpu',
    '--hide-scrollbars',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-features=msEdgeWelcomePage',
    '--remote-debugging-port=' + port,
    '--user-data-dir=' + profileDir,
    '--window-size=1440,1000',
    'about:blank',
  ], { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  browser.stderr.on('data', (chunk) => {
    const text = chunk.toString();
    browserLog.push(text);
  });

  let socket;
  try {
    const targetsResponse = await waitForHttp(`http://127.0.0.1:${port}/json/list`);
    const targets = await targetsResponse.json();
    const pageTarget = targets.find((target) => target.type === 'page');
    assert.ok(pageTarget?.webSocketDebuggerUrl, '没有找到可调试的页面');
    socket = new WebSocket(pageTarget.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
      socket.addEventListener('open', resolve, { once: true });
      socket.addEventListener('error', () => reject(new Error('连接 DevTools WebSocket 失败')), { once: true });
    });
    const cdp = new CDP(socket);

    const consoleErrors = [];
    const logErrors = [];
    const networkRequests = [];
    cdp.on('Runtime.exceptionThrown', (params) => {
      consoleErrors.push(params.exceptionDetails?.exception?.description || params.exceptionDetails?.text || 'unknown exception');
    });
    cdp.on('Runtime.consoleAPICalled', (params) => {
      if (params.type === 'error') {
        consoleErrors.push(params.args.map((arg) => arg.value ?? arg.description ?? '').join(' '));
      }
    });
    cdp.on('Log.entryAdded', (params) => {
      const entry = params.entry;
      if (entry.level === 'error') logErrors.push(entry.text);
    });
    cdp.on('Network.requestWillBeSent', (params) => {
      const url = params.request?.url || '';
      if (/^https?:/i.test(url)) networkRequests.push(url);
    });

    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await cdp.send('DOM.enable');
    await cdp.send('Log.enable');
    await cdp.send('Network.enable');

    const evaluate = async (expression, { awaitPromise = true } = {}) => {
      const result = await cdp.send('Runtime.evaluate', {
        expression,
        awaitPromise,
        returnByValue: true,
        userGesture: true,
      });
      if (result.exceptionDetails) {
        throw new Error('页面脚本执行失败：' + (result.exceptionDetails.exception?.description || result.exceptionDetails.text));
      }
      return result.result.value;
    };
    const waitFor = async (expression, timeout = 8000, message = '等待页面状态超时') => {
      const startedAt = Date.now();
      while (Date.now() - startedAt < timeout) {
        try {
          if (await evaluate(expression)) return;
        } catch (error) {
          // The document may be between navigations; try again until the deadline.
        }
        await sleep(80);
      }
      throw new Error(message + '：' + expression);
    };
    const navigate = async (url = pathToFileURL(path.join(projectRoot, 'md-viewer.html')).href) => {
      await cdp.send('Page.navigate', { url });
      await waitFor("document.readyState === 'complete' && !!document.getElementById('welcomeView')", 10000, '页面加载超时');
      await sleep(120);
    };
    const setViewport = async (width, height, { mobile = false, deviceScaleFactor = 1 } = {}) => {
      await cdp.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor, mobile });
      await sleep(120);
    };
    const screenshot = async (fileName, isArtifact = false) => {
      const { data } = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
      writeFileSync(path.join(isArtifact ? artifactDir : previewDir, fileName), Buffer.from(data, 'base64'));
    };
    const chooseFile = async (absolutePath, expectedName) => {
      const { root } = await cdp.send('DOM.getDocument', { depth: -1 });
      const { nodeId } = await cdp.send('DOM.querySelector', { nodeId: root.nodeId, selector: '#fileInput' });
      assert.ok(nodeId, '找不到文件输入框');
      await cdp.send('DOM.setFileInputFiles', { files: [absolutePath], nodeId });
      await waitFor(`document.getElementById('docName').textContent === ${JSON.stringify(expectedName)}`, 5000, '文件没有成功载入');
      await sleep(100);
    };
    const clickById = async (id) => {
      await evaluate(`document.getElementById(${JSON.stringify(id)}).click()`);
      await sleep(120);
    };
    const resetScroll = () => evaluate("window.scrollTo({ top: 0, left: 0, behavior: 'instant' })");

    const pageUrl = pathToFileURL(path.join(projectRoot, 'md-viewer.html')).href;
    await setViewport(1440, 1000);
    await navigate();

    // ── Welcome page ───────────────────────────────────────────────────────────
    assert.equal(await evaluate("document.getElementById('welcomeView').hidden"), false);
    assert.equal(await evaluate("document.getElementById('readerView').hidden"), true);
    assert.match(await evaluate('document.title'), /^清读 ·/);
    const welcomeMetrics = await evaluate(`(() => {
      const doc = document.documentElement;
      return {
        width: window.innerWidth,
        overflow: doc.scrollWidth - window.innerWidth,
        artVisible: getComputedStyle(document.querySelector('.hero-art')).display !== 'none',
        h1: document.querySelector('h1').textContent.replace(/\\s+/g, ' ').trim(),
      };
    })()`);
    assert.equal(welcomeMetrics.width, 1440);
    assert.ok(welcomeMetrics.overflow <= 1, '首页出现横向溢出');
    assert.equal(welcomeMetrics.artVisible, true);
    assert.match(welcomeMetrics.h1, /读得轻一点/);
    await screenshot('welcome.png');
    console.log('✓ 桌面首页：布局、文案、装饰与标题正常');

    // ── Sample document ────────────────────────────────────────────────────────
    await clickById('sampleBtn');
    await waitFor("document.querySelector('#content h1')?.textContent === '欢迎使用清读'", 5000, '示例文档没有渲染');
    await sleep(350);
    let state = await evaluate(`(() => {
      const content = document.getElementById('content');
      const toc = document.getElementById('articleToc');
      const paper = document.getElementById('paper');
      return {
        reading: document.body.classList.contains('reading'),
        title: content.querySelector('h1').textContent,
        h2: content.querySelectorAll('h2').length,
        tocLinks: toc.querySelectorAll('.toc-link').length,
        tocHidden: toc.hidden,
        tocDisplay: getComputedStyle(toc).visibility,
        tocToggleDisplay: getComputedStyle(document.getElementById('tocToggle')).display,
        tocToggleHidden: document.getElementById('tocToggle').hidden,
        hasToc: document.getElementById('readerShell').classList.contains('has-toc'),
        tocLeft: toc.getBoundingClientRect().left,
        paperRight: paper.getBoundingClientRect().right,
        tableWrap: content.querySelectorAll('.table-wrap').length,
        tables: content.querySelectorAll('table').length,
        codeBlocks: content.querySelectorAll('.code-block').length,
        codeLabel: content.querySelector('.code-block')?.dataset.lang,
        checkboxes: content.querySelectorAll('input[type=checkbox]').length,
        checked: content.querySelectorAll('input[type=checkbox]:checked').length,
        taskItems: content.querySelectorAll('li.task-item').length,
        stats: document.getElementById('docMetaText').textContent,
        name: document.getElementById('docName').textContent,
        overflow: document.documentElement.scrollWidth - window.innerWidth,
        progressVisible: getComputedStyle(document.getElementById('progress')).opacity,
      };
    })()`);
    assert.equal(state.reading, true);
    assert.equal(state.h2, 6);
    assert.equal(state.tocLinks, 7);
    assert.equal(state.tocHidden, false);
    assert.equal(state.tocDisplay, 'visible');
    assert.equal(state.tocToggleDisplay, 'none');
    assert.equal(state.hasToc, true);
    assert.ok(state.tocLeft >= state.paperRight - 1, '桌面目录应在正文右侧');
    assert.equal(state.tableWrap, 1);
    assert.equal(state.tables, 1);
    assert.equal(state.codeBlocks, 1);
    assert.equal(state.codeLabel, 'js');
    assert.equal(state.checkboxes, 3);
    assert.equal(state.checked, 2);
    assert.equal(state.taskItems, 3);
    assert.match(state.stats, /字 · 约 \d+ 分钟$/);
    assert.equal(state.name, '清读 · 使用说明.md');
    assert.ok(state.overflow <= 1, '阅读页出现横向滚动');
    assert.equal(state.progressVisible, '1');
    assert.equal(networkRequests.length, 0, '打开示例时不应产生外部网络请求：' + networkRequests.join(', '));
    await screenshot('reader-light.png');
    console.log('✓ 示例文档：标题、目录、代码块、表格、任务清单全部正常，且无外部请求');

    // Copy button — use a real mouse click so the browser treats it as a user gesture.
    await cdp.send('Page.bringToFront');
    await evaluate("document.querySelector('.copy-code').scrollIntoView({ block: 'center', behavior: 'instant' })");
    await sleep(200);
    const copyRect = await evaluate("(() => { const r = document.querySelector('.copy-code').getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()");
    await cdp.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: copyRect.x, y: copyRect.y });
    await cdp.send('Input.dispatchMouseEvent', { type: 'mousePressed', x: copyRect.x, y: copyRect.y, button: 'left', clickCount: 1 });
    await cdp.send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: copyRect.x, y: copyRect.y, button: 'left', clickCount: 1 });
    await sleep(320);
    const copyState = await evaluate(`(() => {
      const button = document.querySelector('.copy-code');
      return { text: button.textContent, copied: button.classList.contains('copied'), toast: document.getElementById('toast').textContent };
    })()`);
    assert.equal(copyState.copied, true, '代码复制按钮没有进入已复制状态：' + JSON.stringify(copyState));
    assert.equal(copyState.text, '已复制');
    console.log('✓ 代码一键复制正常');
    await screenshot('reader-code.png', true);
    await evaluate("document.querySelectorAll('.markdown-body h2')[3].scrollIntoView({ block: 'start', behavior: 'instant' })");
    await sleep(200);
    await screenshot('reader-table.png', true);

    // TOC navigation + active state + progress
    const tocTarget = await evaluate("document.querySelectorAll('.toc-link')[3].dataset.target");
    await evaluate("document.querySelectorAll('.toc-link')[3].click()");
    await waitFor(`Math.abs(document.getElementById(${JSON.stringify(tocTarget)}).getBoundingClientRect().top - 96) < 12`, 4500, '目录没有滚动到目标章节');
    await sleep(160);
    const scrollState = await evaluate(`(() => {
      const target = document.getElementById(${JSON.stringify(tocTarget)});
      return {
        y: window.scrollY,
        targetTop: target.getBoundingClientRect().top,
        active: document.querySelector('.toc-link.is-active')?.dataset.target,
        current: document.querySelector('.toc-link[aria-current]')?.dataset.target,
        progress: document.getElementById('progress').style.transform,
      };
    })()`);
    assert.ok(scrollState.y > 150, '点击目录后页面没有滚动');
    assert.ok(Math.abs(scrollState.targetTop - 96) < 12, '目录定位没有避开吸顶导航：' + JSON.stringify(scrollState));
    assert.equal(scrollState.active, tocTarget);
    assert.equal(scrollState.current, tocTarget);
    assert.notEqual(scrollState.progress, 'scaleX(0)');
    console.log('✓ 目录跳转、当前位置高亮与阅读进度正常');

    // Table screenshot, then reset to top for theme checks
    await evaluate("window.scrollTo({ top: 0, left: 0, behavior: 'instant' })");
    await sleep(100);

    // Theme switch + persistence
    assert.equal(await evaluate("document.documentElement.getAttribute('data-theme')"), 'light');
    await clickById('themeToggle');
    assert.equal(await evaluate("document.documentElement.getAttribute('data-theme')"), 'dark');
    assert.equal(await evaluate("document.getElementById('themeToggle').getAttribute('aria-label')"), '切换到浅色模式');
    await sleep(300);
    await screenshot('reader-dark.png');
    await navigate();
    assert.equal(await evaluate("document.documentElement.getAttribute('data-theme')"), 'dark', '刷新后没有保留深色主题');
    assert.equal(await evaluate("document.getElementById('welcomeView').hidden"), false);
    await clickById('themeToggle');
    await navigate();
    assert.equal(await evaluate("document.documentElement.getAttribute('data-theme')"), 'light', '刷新后没有保留浅色主题');
    console.log('✓ 深浅色切换与刷新后持久化正常');

    // Print stylesheet sanity
    await clickById('sampleBtn');
    await waitFor("!document.getElementById('readerView').hidden");
    await cdp.send('Emulation.setEmulatedMedia', { media: 'print' });
    const printState = await evaluate(`(() => ({
      header: getComputedStyle(document.querySelector('.site-header')).display,
      toc: getComputedStyle(document.getElementById('articleToc')).display,
      paperShadow: getComputedStyle(document.getElementById('paper')).boxShadow,
      copyButton: getComputedStyle(document.querySelector('.copy-code')).display,
    }))()`);
    assert.equal(printState.header, 'none');
    assert.equal(printState.toc, 'none');
    assert.equal(printState.copyButton, 'none');
    assert.equal(printState.paperShadow, 'none');
    await cdp.send('Emulation.setEmulatedMedia', { media: '' });
    console.log('✓ 打印样式隐藏了导航、目录和复制按钮');

    // ── Mobile layout & drawer ─────────────────────────────────────────────────
    await setViewport(390, 844, { mobile: true, deviceScaleFactor: 2 });
    await resetScroll();
    await sleep(200);
    const mobileState = await evaluate(`(() => {
      const toc = document.getElementById('articleToc');
      const toggle = document.getElementById('tocToggle');
      return {
        width: window.innerWidth,
        overflow: document.documentElement.scrollWidth - window.innerWidth,
        tocPosition: getComputedStyle(toc).position,
        tocVisibility: getComputedStyle(toc).visibility,
        toggleDisplay: getComputedStyle(toggle).display,
        toggleHidden: toggle.hidden,
      };
    })()`);
    assert.equal(mobileState.width, 390);
    assert.ok(mobileState.overflow <= 1, '手机阅读页出现横向溢出');
    assert.equal(mobileState.tocPosition, 'fixed');
    assert.equal(mobileState.tocVisibility, 'hidden');
    assert.notEqual(mobileState.toggleDisplay, 'none');
    assert.equal(mobileState.toggleHidden, false);
    await screenshot('mobile-reader.png');
    await clickById('tocToggle');
    await sleep(360);
    const drawerOpen = await evaluate(`(() => ({
      open: document.getElementById('articleToc').classList.contains('open'),
      visible: getComputedStyle(document.getElementById('articleToc')).visibility,
      backdrop: document.getElementById('tocBackdrop').classList.contains('show'),
      expanded: document.getElementById('tocToggle').getAttribute('aria-expanded'),
      bodyLocked: getComputedStyle(document.body).overflow,
      focus: document.activeElement && document.activeElement.id,
      rect: document.getElementById('articleToc').getBoundingClientRect().toJSON(),
    }))()`);
    assert.equal(drawerOpen.open, true);
    assert.equal(drawerOpen.visible, 'visible');
    assert.equal(drawerOpen.backdrop, true);
    assert.equal(drawerOpen.expanded, 'true');
    assert.equal(drawerOpen.bodyLocked, 'hidden');
    assert.equal(drawerOpen.focus, 'tocClose');
    assert.ok(drawerOpen.rect.left < 390 && drawerOpen.rect.right <= 390.5, '目录抽屉没有放在视口内');
    await screenshot('mobile-toc.png', true);

    await cdp.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27, nativeVirtualKeyCode: 27 });
    await cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27, nativeVirtualKeyCode: 27 });
    await sleep(360);
    const drawerClosed = await evaluate(`(() => ({
      open: document.getElementById('articleToc').classList.contains('open'),
      visible: getComputedStyle(document.getElementById('articleToc')).visibility,
      backdrop: document.getElementById('tocBackdrop').classList.contains('show'),
      expanded: document.getElementById('tocToggle').getAttribute('aria-expanded'),
      focus: document.activeElement && document.activeElement.id,
    }))()`);
    assert.equal(drawerClosed.open, false);
    assert.equal(drawerClosed.visible, 'hidden');
    assert.equal(drawerClosed.backdrop, false);
    assert.equal(drawerClosed.expanded, 'false');
    assert.equal(drawerClosed.focus, 'tocToggle');
    console.log('✓ 手机宽度：无横向溢出，目录抽屉可打开、可用 Esc 关闭并恢复焦点');

    await clickById('tocToggle');
    await sleep(320);
    await evaluate("document.querySelectorAll('.toc-link')[2].click()");
    await sleep(1000);
    const mobileJump = await evaluate(`(() => ({
      y: window.scrollY,
      open: document.getElementById('articleToc').classList.contains('open'),
      expanded: document.getElementById('tocToggle').getAttribute('aria-expanded'),
      focusTag: document.activeElement && document.activeElement.tagName,
    }))()`);
    assert.ok(mobileJump.y > 120, '手机目录点击后没有滚动');
    assert.equal(mobileJump.open, false);
    assert.equal(mobileJump.expanded, 'false');
    assert.match(mobileJump.focusTag, /^H[23]$/);
    await resetScroll();
    await sleep(150);
    console.log('✓ 手机目录跳转到章节并关闭抽屉');

    // Very small phone: controls should stay inside the 320 px viewport.
    await setViewport(320, 720, { mobile: true, deviceScaleFactor: 2 });
    await resetScroll();
    await sleep(200);
    const smallPhoneState = await evaluate(`(() => ({
      width: window.innerWidth,
      overflow: document.documentElement.scrollWidth - window.innerWidth,
      tocToggleLabel: getComputedStyle(document.querySelector('#tocToggle span')).display,
      openRight: document.getElementById('openBtn').getBoundingClientRect().right,
      themeWidth: document.getElementById('themeToggle').getBoundingClientRect().width,
      tocWidth: document.getElementById('tocToggle').getBoundingClientRect().width,
    }))()`);
    assert.equal(smallPhoneState.width, 320);
    assert.ok(smallPhoneState.overflow <= 1, '320px 宽度下出现横向溢出');
    assert.equal(smallPhoneState.tocToggleLabel, 'none');
    assert.ok(smallPhoneState.openRight <= 320, '320px 宽度下“打开”按钮超出视口');
    assert.equal(smallPhoneState.tocWidth, 40);
    await screenshot('mobile-small.png', true);
    console.log('✓ 320px 极窄屏：头部按钮与正文仍不溢出');

    // Tablet welcome: two-column grid collapses and the artwork stays visible.
    await setViewport(768, 1024);
    await evaluate("localStorage.removeItem('qingdu-theme')");
    await navigate();
    const tabletWelcome = await evaluate(`(() => {
      const art = document.querySelector('.hero-art');
      const copy = document.querySelector('.hero-copy');
      return {
        width: window.innerWidth,
        overflow: document.documentElement.scrollWidth - window.innerWidth,
        artDisplay: getComputedStyle(art).display,
        artBelowCopy: art.getBoundingClientRect().top >= copy.getBoundingClientRect().bottom - 1,
      };
    })()`);
    assert.equal(tabletWelcome.width, 768);
    assert.ok(tabletWelcome.overflow <= 1, '平板首页出现横向溢出');
    assert.notEqual(tabletWelcome.artDisplay, 'none');
    assert.equal(tabletWelcome.artBelowCopy, true);
    await screenshot('tablet-welcome.png', true);
    console.log('✓ 768px 平板首页：单列居中、插画保留且无横向溢出');

    await setViewport(390, 844, { mobile: true, deviceScaleFactor: 2 });
    const phoneWelcome = await evaluate(`(() => ({
      width: window.innerWidth,
      overflow: document.documentElement.scrollWidth - window.innerWidth,
      artDisplay: getComputedStyle(document.querySelector('.hero-art')).display,
      actionsVisible: document.getElementById('pickBtn').getBoundingClientRect().width > 0 && document.getElementById('sampleBtn').getBoundingClientRect().width > 0,
    }))()`);
    assert.equal(phoneWelcome.width, 390);
    assert.ok(phoneWelcome.overflow <= 1, '手机首页出现横向溢出');
    assert.equal(phoneWelcome.artDisplay, 'none');
    assert.equal(phoneWelcome.actionsVisible, true);
    await screenshot('mobile-welcome.png', true);
    console.log('✓ 390px 手机首页：隐藏插画、保留双入口且无横向溢出');

    // ── Back to desktop; file loading and sanitizer ──────────────────────────
    await setViewport(1440, 1000);
    await resetScroll();
    await evaluate("localStorage.removeItem('qingdu-theme')");
    await navigate();
    await setViewport(1440, 1000);

    await chooseFile(fixture('unsafe.md'), 'unsafe.md');
    await sleep(350);
    const unsafeState = await evaluate(`(() => {
      const content = document.getElementById('content');
      const links = Array.from(content.querySelectorAll('a'));
      const imgs = Array.from(content.querySelectorAll('img'));
      const all = Array.from(content.querySelectorAll('*'));
      const inlineHandlers = [];
      for (const el of all) {
        for (const attr of Array.from(el.attributes)) {
          if (/^on/i.test(attr.name)) inlineHandlers.push(el.tagName + ':' + attr.name);
        }
      }
      return {
        xss: window.__xss,
        activeScripts: content.querySelectorAll('script, iframe, object, embed, form, style').length,
        inlineHandlers,
        blockedLinks: content.querySelectorAll('.link-blocked').length,
        blockedImages: content.querySelectorAll('.image-blocked').length,
        rawHtmlBlocks: content.querySelectorAll('.raw-html').length,
        rawText: content.textContent,
        hrefs: links.map((link) => link.getAttribute('href')),
        imgSrcs: imgs.map((img) => img.getAttribute('src') || ''),
        normalLink: (() => { const a = links.find((link) => link.textContent === '正常链接'); return a ? { href: a.href, target: a.target, rel: a.rel, title: a.title } : null; })(),
        goodImage: imgs.find((img) => img.alt === '好图')?.getAttribute('alt') || null,
        h2: content.querySelector('h2')?.id,
      };
    })()`);
    assert.equal(unsafeState.xss, undefined, 'XSS 测试触发：window.__xss 被赋值');
    assert.equal(unsafeState.activeScripts, 0, '存在被当作真实元素插入的脚本或嵌入内容');
    assert.deepEqual(unsafeState.inlineHandlers, [], '存在事件处理属性');
    assert.ok(unsafeState.blockedLinks >= 2, '危险链接没有被拦截：' + unsafeState.blockedLinks);
    assert.ok(unsafeState.blockedImages >= 2, '危险图片没有被拦截：' + unsafeState.blockedImages);
    assert.ok(unsafeState.rawHtmlBlocks >= 3, '原始 HTML 应仅作为文本显示');
    for (const href of unsafeState.hrefs) assert.ok(!/^(?:javascript|data|vbscript):/i.test(href || ''), '发现危险 href：' + href);
    for (const src of unsafeState.imgSrcs) assert.ok(!/^(?:javascript|data:image\/svg|vbscript):/i.test(src || ''), '发现危险 img src：' + src);
    assert.equal(unsafeState.normalLink?.target, '_blank');
    assert.match(unsafeState.normalLink?.rel || '', /noopener/);
    assert.match(unsafeState.normalLink?.rel || '', /noreferrer/);
    assert.equal(unsafeState.normalLink?.href, 'https://example.com/a?x=1&y=2');
    assert.equal(unsafeState.normalLink?.title, '正常标题');
    assert.equal(unsafeState.goodImage, '好图');
    assert.equal(unsafeState.h2, '到这里');
    assert.ok(unsafeState.hrefs.includes('./other.md'));
    assert.ok(unsafeState.rawText.includes('<img src=x onerror="window.__xss=1">'));
    console.log('✓ 本地文档：脚本、事件属性、危险链接和危险图片均被拦截');

    // Relative file link: prevented, friendly toast
    const relativeState = await evaluate(`(async () => {
      const link = Array.from(document.querySelectorAll('#content a')).find((a) => a.getAttribute('href') === './other.md');
      link.click();
      await new Promise((resolve) => setTimeout(resolve, 120));
      return {
        toast: document.getElementById('toast').textContent,
        shown: document.getElementById('toast').classList.contains('show'),
        stillHere: location.href === ${JSON.stringify(pageUrl.replace(/'/g, "\\'"))},
        doc: document.getElementById('docName').textContent,
      };
    })()`);
    assert.match(relativeState.toast, /本地相对链接/);
    assert.equal(relativeState.shown, true);
    assert.equal(relativeState.stillHere, true);
    assert.equal(relativeState.doc, 'unsafe.md');
    console.log('✓ 相对本地链接不会把页面带离阅读器，并给出提示');

    // Rich markdown, nesting, duplicate heading IDs
    await chooseFile(fixture('nested.md'), 'nested.md');
    const nestedState = await evaluate(`(() => {
      const content = document.getElementById('content');
      const code = content.querySelector('.code-block code');
      const raw = content.querySelector('.raw-html');
      return {
        h2: Array.from(content.querySelectorAll('h2')).map((h) => h.id),
        h3: content.querySelector('h3')?.id,
        toc: Array.from(document.querySelectorAll('.toc-link')).map((a) => a.textContent + '→' + a.dataset.target),
        nestedBlocks: content.querySelectorAll('blockquote blockquote').length,
        nestedUls: content.querySelectorAll('li ul li').length,
        nestedOls: content.querySelectorAll('li ol li').length,
        value: code?.textContent,
        tagsInsideCode: content.querySelectorAll('code b, code script').length,
        raw: raw?.textContent,
        rawElements: content.querySelectorAll('div[align]').length,
        alignAttrs: Array.from(content.querySelectorAll('th')).map((th) => th.getAttribute('align')),
        progress: document.getElementById('progress').style.transform,
        copyButtons: content.querySelectorAll('.copy-code').length,
      };
    })()`);
    assert.deepEqual(nestedState.h2, ['二级标题', '二级标题-2']);
    assert.equal(nestedState.h3, '三级标题');
    assert.equal(nestedState.toc.length, 3);
    assert.ok(nestedState.nestedBlocks >= 1);
    assert.ok(nestedState.nestedUls >= 2);
    assert.ok(nestedState.nestedOls >= 2);
    assert.equal(nestedState.value, '<b>代码里的标签会原样显示</b>');
    assert.equal(nestedState.tagsInsideCode, 0);
    assert.match(nestedState.raw || '', /<div align="center">/);
    assert.equal(nestedState.rawElements, 0);
    assert.ok(nestedState.alignAttrs.includes('center') && nestedState.alignAttrs.includes('right'));
    assert.equal(nestedState.copyButtons, 1);
    console.log('✓ 嵌套列表、嵌套引用、重复标题 ID、表格对齐与代码转义正常');

    // Empty document
    await chooseFile(fixture('empty.md'), 'empty.md');
    const emptyState = await evaluate(`(() => ({
      empty: document.querySelector('#content .empty-doc')?.innerText,
      meta: document.getElementById('docMetaText').textContent,
      endHidden: document.getElementById('docEnd').hidden,
      tocHidden: document.getElementById('articleToc').hidden,
      toggleHidden: document.getElementById('tocToggle').hidden,
      hasToc: document.getElementById('readerShell').classList.contains('has-toc'),
    }))()`);
    assert.match(emptyState.empty || '', /这是一页空白/);
    assert.equal(emptyState.meta, '空白文档');
    assert.equal(emptyState.endHidden, true);
    assert.equal(emptyState.tocHidden, true);
    assert.equal(emptyState.toggleHidden, true);
    assert.equal(emptyState.hasToc, false);
    console.log('✓ 空白文档显示友好的空状态');

    // Local text encodings common on Windows
    await chooseFile(fixture('utf16.md'), 'utf16.md');
    assert.equal(await evaluate("document.querySelector('#content h1').textContent"), 'UTF-16 文档');
    assert.match(await evaluate("document.getElementById('content').textContent"), /中文不应乱码|正确识别编码/);
    await chooseFile(fixture('gbk.md'), 'gbk.md');
    assert.equal(await evaluate("document.querySelector('#content h1').textContent"), 'GBK 文档');
    assert.match(await evaluate("document.getElementById('content').textContent"), /打开后中文不应乱码/);
    assert.ok(!(await evaluate("document.getElementById('content').textContent")).includes('\uFFFD'));
    console.log('✓ UTF-16LE（带 BOM）与 GBK 编码的中文 Markdown 均可正常读取');

    // Drag/drop with an in-memory Markdown file (also checks the drop overlay)
    const dropResult = await evaluate(`(async () => {
      const transfer = new DataTransfer();
      transfer.items.add(new File(['# 拖入成功\\n\\n正文'], 'dropped.md', { type: 'text/markdown' }));
      window.dispatchEvent(new DragEvent('dragenter', { bubbles: true, cancelable: true, dataTransfer: transfer }));
      const overlayShown = document.body.classList.contains('is-dragging');
      window.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: transfer }));
      for (let i = 0; i < 40; i += 1) {
        await new Promise((resolve) => setTimeout(resolve, 50));
        if (document.getElementById('docName').textContent === 'dropped.md') break;
      }
      return {
        overlayShown,
        overlayAfter: document.body.classList.contains('is-dragging'),
        name: document.getElementById('docName').textContent,
        heading: document.querySelector('#content h1')?.textContent,
      };
    })()`);
    assert.equal(dropResult.overlayShown, true);
    assert.equal(dropResult.overlayAfter, false);
    assert.equal(dropResult.name, 'dropped.md');
    assert.equal(dropResult.heading, '拖入成功');
    console.log('✓ 拖拽提示层与 Markdown 文件拖放正常');

    // Unsupported file and over-size file keep the current document
    const rejectionState = await evaluate(`(async () => {
      const drop = (file) => {
        const transfer = new DataTransfer();
        transfer.items.add(file);
        window.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: transfer }));
      };
      drop(new File(['not markdown'], 'notes.pdf', { type: 'application/pdf' }));
      await new Promise((resolve) => setTimeout(resolve, 100));
      const firstToast = document.getElementById('toast').textContent;
      const firstDoc = document.getElementById('docName').textContent;
      drop(new File([new Uint8Array(5 * 1024 * 1024 + 1)], 'huge.md', { type: 'text/markdown' }));
      await new Promise((resolve) => setTimeout(resolve, 110));
      return { firstToast, firstDoc, secondToast: document.getElementById('toast').textContent, secondDoc: document.getElementById('docName').textContent };
    })()`);
    assert.match(rejectionState.firstToast, /Markdown 或纯文本文件/);
    assert.match(rejectionState.secondToast, /5 MB/);
    assert.equal(rejectionState.firstDoc, 'dropped.md');
    assert.equal(rejectionState.secondDoc, 'dropped.md');
    console.log('✓ 非文本文件与超过 5 MB 的文件被友好拒绝，当前文档不受影响');

    // Ctrl+O asks the file input to open (observe via a temporary click spy)
    const shortcutClicks = await evaluate(`(() => {
      const original = HTMLInputElement.prototype.click;
      let count = 0;
      HTMLInputElement.prototype.click = function () { count += 1; };
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'o', ctrlKey: true, bubbles: true, cancelable: true }));
      HTMLInputElement.prototype.click = original;
      return count;
    })()`);
    assert.equal(shortcutClicks, 1);
    console.log('✓ Ctrl + O 快捷键可唤起文件选择');

    // No runtime / CSP errors, no external network access
    assert.deepEqual(consoleErrors, [], '页面出现运行时错误：' + consoleErrors.join(' | '));
    assert.deepEqual(logErrors, [], '浏览器日志出现错误 / CSP 违规：' + logErrors.join(' | '));
    assert.deepEqual(networkRequests, [], '测试过程中出现了外部网络请求：' + networkRequests.join(', '));
    console.log('✓ 全程无运行时错误、无 CSP 违规、无外部网络请求');

    jsonReport({
      passed: true,
      htmlBytes: readFileSync(path.join(projectRoot, 'md-viewer.html')).length,
      screenshots: ['welcome.png', 'reader-light.png', 'reader-dark.png', 'mobile-reader.png'],
      artifacts: ['reader-code.png', 'reader-table.png', 'mobile-toc.png', 'mobile-small.png', 'tablet-welcome.png', 'mobile-welcome.png'],
    });
    console.log('ALL E2E CHECKS PASSED');
  } finally {
    try { if (socket && socket.readyState === WebSocket.OPEN) socket.close(); } catch {}
    try { browser.kill(); } catch {}
    await sleep(350);
    try { rmSync(tempRoot, { recursive: true, force: true }); } catch {}
    if (browserLog.join('').includes('FATAL')) {
      console.error('Browser FATAL log detected:\n' + browserLog.join('').split('\n').filter((line) => line.includes('FATAL')).join('\n'));
    }
  }
}

function jsonReport(report) {
  writeFileSync(path.join(here, 'last-run.json'), JSON.stringify(report, null, 2) + '\n');
}

main().catch((error) => {
  console.error('\n✗ E2E FAILED\n' + (error?.stack || error));
  process.exitCode = 1;
});
