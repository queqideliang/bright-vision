const { app, BrowserWindow, Menu, dialog, protocol, session, ipcMain } = require('electron');
const { readFile } = require('node:fs/promises');
const { mkdirSync } = require('node:fs');
const path = require('node:path');
const { resolveAssetPath, responseHeaders } = require('./static-assets.cjs');
const { extractArchiveEntry } = require('./archive-extractor.cjs');
const { setupDesktopUpdates } = require('./desktop-updates.cjs');
const { setupRevitIntegration } = require('./revit-integration.cjs');
const { createModelHandoff, inspectLaunchModel } = require('./local-model-open.cjs');
const { modelRangeResponse } = require('./local-model-range.cjs');
const { requestedRendererHeapBytes, systemCapacity, transportLimits } = require('./system-capacity.cjs');

const requestedHeapBytes = requestedRendererHeapBytes();
app.commandLine.appendSwitch('js-flags', `--max-old-space-size=${requestedHeapBytes / 1024 ** 2}`);

// Keep the existing profile when the visible product name changes.
app.setName('bright.vision');
const profilePath = process.argv.includes('--test-hidden') && process.env.BIM_TEST_USER_DATA && path.isAbsolute(process.env.BIM_TEST_USER_DATA)
  ? process.env.BIM_TEST_USER_DATA : path.join(app.getPath('appData'), 'bim-model-viewer');
mkdirSync(profilePath, { recursive: true });
app.setPath('userData', profilePath);
app.setPath('sessionData', profilePath);
if (process.platform === 'win32') app.setAppUserModelId('local.bim.modelviewer');

const VIEWER_URL = 'app://viewer/';
let mainWindow = null;
let archiveRead = null;
const archiveModels = new Map();
let uiLanguage = 'zh';
let modelHandoff = null;
let launchArguments = process.argv;
// Chromium can reorder switches in second-instance argv. Preserve the original
// explicit handoff as Electron's structured instance-lock data instead.
const primaryInstance = app.requestSingleInstanceLock({ modelArguments: process.argv.slice() });
if (!primaryInstance) app.quit();
app.on('second-instance', (_event, argv, _workingDirectory, additionalData) => {
  const args = Array.isArray(additionalData?.modelArguments) && additionalData.modelArguments.length < 64 && additionalData.modelArguments.every(value => typeof value === 'string' && value.length < 32768)
    ? additionalData.modelArguments : argv;
  if (modelHandoff) void modelHandoff.accept(args);
  else launchArguments = args;
  if (mainWindow && !mainWindow.isDestroyed()) {
    if (mainWindow.isMinimized()) mainWindow.restore();
    if (!process.argv.includes('--test-hidden')) { mainWindow.show(); mainWindow.focus(); }
  }
});
const label = (zh, en) => uiLanguage === 'en' ? en : zh;

protocol.registerSchemesAsPrivileged([
  { scheme: 'app', privileges: { standard: true, secure: true, supportFetchAPI: true, corsEnabled: true } },
]);

function openFilePicker() {
  if (!mainWindow || mainWindow.isDestroyed()) return;
  // This fixed event opens the renderer's ordinary browser file input.
  // No path or filesystem API is exposed to the renderer.
  mainWindow.webContents.executeJavaScript("window.dispatchEvent(new Event('bim-open-file'))", true).catch(() => {});
}

function createMenu() {
  Menu.setApplicationMenu(Menu.buildFromTemplate([
    { label: label('文件', 'File'), submenu: [
      { label: label('打开模型…', 'Open model…'), accelerator: 'CmdOrCtrl+O', click: openFilePicker },
      { type: 'separator' },
      { role: 'close', label: label('关闭窗口', 'Close window') },
      { role: 'quit', label: label('退出', 'Exit') },
    ] },
    { label: label('查看', 'View'), submenu: [
      { role: 'togglefullscreen', label: label('全屏', 'Full screen') },
      { role: 'resetZoom', label: label('实际大小', 'Actual size') },
      { role: 'zoomIn', label: label('放大界面', 'Zoom in') },
      { role: 'zoomOut', label: label('缩小界面', 'Zoom out') },
    ] },
    { label: label('帮助', 'Help'), submenu: [
      { label: label('Revit 插件…', 'Revit plugin…'), click: () => {
        mainWindow?.webContents.executeJavaScript("window.dispatchEvent(new Event('bim-open-revit'))").catch(() => {});
      } },
      { label: label('更新…', 'Update…'), click: () => {
        mainWindow?.webContents.executeJavaScript("window.dispatchEvent(new Event('bim-open-updates'))").catch(() => {});
      } },
      { type: 'separator' },
      { label: label('关于BRIGHT VISION', 'About BRIGHT VISION'), click: () => {
        dialog.showMessageBox(mainWindow, {
          type: 'info', title: 'BRIGHT VISION',
          message: `BRIGHT VISION ${app.getVersion()}`,
          detail: label('版权所有 © 2026 BRIGHT VISION。\n模型容量按本机资源和加载设置校验，模型数据保留在本机。\n项目许可证与署名见 LICENSE、NOTICE；第三方组件见 THIRD-PARTY-NOTICES.md。', 'Copyright © 2026 BRIGHT VISION.\nModel capacity is checked against device resources and load settings. Model data stays on this device.\nSee LICENSE, NOTICE and THIRD-PARTY-NOTICES.md for license and attribution details.'),
          buttons: [label('确定', 'OK')], noLink: true,
        });
      } },
    ] },
  ]));
}

function createWindow() {
  mainWindow = new BrowserWindow({
    icon: path.join(__dirname, 'assets/bv.ico'),
    width: 1480, height: 940, minWidth: 960, minHeight: 640,
    show: false, backgroundColor: '#101923', title: 'BRIGHT VISION',
    webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'),
      sandbox: true,
      contextIsolation: true,
      nodeIntegration: false,
      webviewTag: false,
      webSecurity: true,
      allowRunningInsecureContent: false,
      spellcheck: false,
    },
  });
  mainWindow.once('ready-to-show', () => {
    if (!process.argv.includes('--test-hidden')) mainWindow?.show();
  });
  mainWindow.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  mainWindow.webContents.on('will-navigate', (event, url) => {
    if (url !== VIEWER_URL) event.preventDefault();
  });
  mainWindow.webContents.on('will-attach-webview', (event) => event.preventDefault());
  mainWindow.on('closed', () => { archiveRead?.abort(); mainWindow = null; });
  mainWindow.loadURL(VIEWER_URL).catch((error) => {
    dialog.showErrorBox('查看器启动失败', `无法加载本地界面。请重新构建或安装程序。\n${error.message}`);
    app.quit();
  });
}

if (primaryInstance) app.whenReady().then(async () => {
  const trusted = event => event.sender === mainWindow?.webContents && event.senderFrame?.url === VIEWER_URL;
  ipcMain.handle('bim:system-capacity', async event => {
    if (!trusted(event)) throw new Error('Untrusted application frame.');
    let rendererHeapLimitBytes = null;
    try {
      rendererHeapLimitBytes = await event.sender.executeJavaScript('Number.isSafeInteger(performance.memory?.jsHeapSizeLimit) ? performance.memory.jsHeapSizeLimit : null');
    } catch { /* A missing runtime metric is reported as unknown, never as the requested heap. */ }
    return systemCapacity({ rendererHeapLimitBytes, requestedHeapBytes });
  });
  setupRevitIntegration({ getWindow: () => mainWindow, trusted, getLanguage: () => uiLanguage });
  const updates = await setupDesktopUpdates({ getWindow: () => mainWindow, trusted, onLanguage: language => {
    uiLanguage = language;
    createMenu();
    mainWindow?.setTitle('BRIGHT VISION');
  } });
  const publish = result => {
    archiveModels.clear(); archiveModels.set(result.id, result);
    return { url: `app://viewer/models/${result.id}`, name: result.name, size: result.size, cacheId: result.id };
  };
  modelHandoff = createModelHandoff({ publish, inspect: inspectLaunchModel,
    notify: () => { if (mainWindow && !mainWindow.isDestroyed()) mainWindow.webContents.send('bim:launch-model-ready'); },
    reportError: message => dialog.showMessageBox(mainWindow, { type: 'error', title: '无法打开模型', message, detail: '模型 ZIP 不会被修改。可在查看器中重新选择有效模型。' }),
  });
  ipcMain.handle('bim:take-launch-model', event => {
    if (!trusted(event)) throw new Error('Untrusted application frame.');
    return modelHandoff.take();
  });
  ipcMain.handle('bim:open-archive-entry', async (event, request) => {
    if (!trusted(event) || archiveRead || !request || typeof request !== 'object') throw new Error('当前无法读取包内模型。');
    if (request.kind !== 'zip') throw new Error('原始 RVT 尚未支持独立读取，请选择已导出的模型 ZIP。');
    const limits = transportLimits(request.capacity);
    const input = request.cacheId ? archiveModels.get(request.cacheId)?.path : request.input;
    if (!input) throw new Error('模型包已关闭，请重新选择文件。');
    const controller = new AbortController(); archiveRead = controller;
    try {
      event.sender.send('bim:archive-read-progress', { phase: '读取包内模型', progress: 0.03 });
      const result = await extractArchiveEntry({ input, index: request.index, kind: request.kind, name: request.name,
        ...limits,
        root: path.join(app.getPath('userData'), 'archive-cache'),
        helperDirectory: app.isPackaged ? path.join(process.resourcesPath, 'native-helper') : path.join(app.getAppPath(), 'native', 'generated'),
        signal: controller.signal });
      return publish(result);
    } finally { if (archiveRead === controller) archiveRead = null; }
  });
  ipcMain.on('bim:cancel-archive-read', event => { if (event.sender === mainWindow?.webContents) archiveRead?.abort(); });
  const root = path.join(app.getAppPath(), 'dist');
  protocol.handle('app', async (request) => {
    const url = new URL(request.url);
    if (url.hostname !== 'viewer' || url.username || url.password || url.port) return new Response('Not found', { status: 404 });
    if (request.method !== 'GET' && request.method !== 'HEAD') return new Response('Method not allowed', { status: 405 });
    if (url.pathname.startsWith('/models/')) {
      const model = archiveModels.get(url.pathname.slice('/models/'.length));
      if (!model) return new Response('Not found', { status: 404 });
      return modelRangeResponse(model, request);
    }
    const filePath = resolveAssetPath(root, url.pathname);
    if (!filePath) return new Response('Not found', { status: 404 });
    try {
      const data = await readFile(filePath);
      return new Response(request.method === 'HEAD' ? null : data, { headers: responseHeaders(filePath) });
    } catch {
      return new Response('Not found', { status: 404 });
    }
  });
  session.defaultSession.setPermissionRequestHandler((_contents, _permission, callback) => callback(false));
  session.defaultSession.setPermissionCheckHandler(() => false);
  // The packaged viewer uses bundled scripts and local Blob textures only.
  // Updates use filesystem access in the main process; web traffic stays blocked.
  session.defaultSession.webRequest.onBeforeRequest({ urls: ['http://*/*', 'https://*/*', 'ws://*/*', 'wss://*/*'] }, (_details, callback) => callback({ cancel: true }));
  createMenu();
  createWindow();
  void modelHandoff.accept(launchArguments);
  void updates.check();
  app.on('activate', () => { if (BrowserWindow.getAllWindows().length === 0) createWindow(); });
}).catch((error) => {
  dialog.showErrorBox('查看器启动失败', error.message);
  app.quit();
});

app.on('window-all-closed', () => { if (process.platform !== 'darwin') app.quit(); });
