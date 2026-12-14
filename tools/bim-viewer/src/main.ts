import './style.css';
import './navigation-ui.css';
import './review.css';
import './workbench-shell.css';
import { ReviewPanel } from './review-ui.ts';
import { formatCapacityBytes } from './import/capacity.ts';
import { ModelCapacityUI } from './capacity-ui.ts';
import type { ModelCapacitySelection } from './capacity-ui.ts';
import { brand, brandPresentation } from './brand.ts';
import { createDemoModel } from './demo.ts';
import type { BimComponent, BimModel, PropertyGroups } from './model.ts';
import { finishGeometryPreview } from './staged-model.ts';
import { ModelViewer } from './viewer/model-viewer.ts';
import type { ArchiveChoice } from './import/packages.ts';
import type { ArchiveReference } from './desktop.d.ts';
import { UNCLASSIFIED_CATEGORY, visibleTreeRows, revitElementId } from './component-index.ts';
import type { IndexRecord, IndexResult, TreeGroup } from './component-index.ts';
import { compactView, expandView, modelViewKey, readSavedViews } from './saved-views.ts';
import type { SavedView } from './saved-views.ts';
import { bindStaticTranslations, getLanguage, locale, setLanguage, tr, translatedMessage, translatedProgress } from './i18n.ts';
import { mountUpdateUI } from './update-ui.ts';
import { mountRevitUI } from './revit-ui.ts';
import { QuantityPanel } from './quantity-ui.ts';
import { AssistantPanel } from './assistant-ui.ts';
import { VimExportUI } from './vim-export-ui.ts';
import { FormatExportUI } from './format-export-ui.ts';
import { ModelOpenTiming } from './open-timing.ts';
import { bindIndexedProperties } from './property-store.ts';
import { cloudModelFromLocation, downloadCloudModel } from './web-model-loader.ts';
import { workbenchEntry, workbenchParentPath } from './workbench-entry.ts';
import { mountProjectQaBridge } from './project-qa-bridge.ts';
const icons: Record<string, string> = {
    open: '<path d="M3 7h6l2 2h10l-3 10H3V7Z"/><path d="M3 7V4h6l2 3"/>',
    fit: '<path d="M8 3H3v5M16 3h5v5M3 16v5h5M21 16v5h-5"/><path d="m8 8 8 8m0-8-8 8"/>',
    eye: '<path d="M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/>',
    hide: '<path d="m3 3 18 18M10.5 5.2A12 12 0 0 1 12 5c6 0 10 7 10 7a18 18 0 0 1-3 3.7M6.2 6.2A21 21 0 0 0 2 12s4 7 10 7c1.8 0 3.5-.6 5-1.5"/>',
    isolate: '<path d="m12 3 9 5v8l-9 5-9-5V8l9-5Z"/><path d="m3 8 9 5 9-5M12 13v8"/>',
    close: '<path d="m6 6 12 12M18 6 6 18"/>',
    search: '<circle cx="10.5" cy="10.5" r="6.5"/><path d="m16 16 5 5"/>',
    chevron: '<path d="m8 10 4 4 4-4"/>',
    cube: '<path d="m12 3 9 5v8l-9 5-9-5V8l9-5Z"/><path d="m3 8 9 5 9-5M12 13v8"/>',
    copy: '<rect x="8" y="8" width="12" height="12" rx="2"/><path d="M15 8V4H4v11h4"/>',
};
const icon = (name: string) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${icons[name] ?? ''}</svg>`;
const $ = <T extends HTMLElement = HTMLElement>(id: string) => document.getElementById(id) as T;
const app = $('app');
const embedded = window.location.pathname === '/bim-viewer/index.html' && window.parent !== window &&
    (() => { try { return window.parent.location.origin === window.location.origin; } catch { return false; } })();
app.classList.toggle('embedded-viewer', embedded);
let currentModelName = '';
let welcomeMode: 'model' | 'quantity' | 'review' = 'model';
app.innerHTML = `
  <header class="app-header">
    <div class="brand"><span class="brand-mark" aria-hidden="true"><img src="${new URL('./assets/brand-symbol.svg', import.meta.url).href}" alt="" /></span><div><h1 id="brand-name"></h1><span id="brand-subtitle"></span></div></div>
    <div class="header-right">
      <span class="privacy"><i></i>文件在本机处理</span>
      <button id="diff-tool" class="quiet" aria-haspopup="dialog">版本对比</button>
      <button id="language-toggle" class="quiet" title="切换界面语言" aria-label="切换界面语言">English</button>
      <div class="utility-wrap"><button id="utility-toggle" class="quiet" aria-expanded="false" aria-controls="workspace-utilities">更多${icon('chevron')}</button>
        <div id="workspace-utilities"><button id="update-button" class="quiet">更新</button><button id="capacity-button" class="quiet">容量设置</button><button id="help-button" class="quiet">使用说明</button></div>
      </div>
      <button id="open-button" class="primary">${icon('open')}打开模型</button>
    </div>
  </header>
  <nav class="workflow-nav" aria-label="工作流程" data-flow="viewing">
    <select id="flow-select" aria-label="选择工具组"><option value="viewing">空间查看</option><option value="checking">算量与审核</option><option value="export">模型导出</option></select>
    <div class="workflow-group" data-flow="viewing" role="group" aria-labelledby="viewing-label"><span id="viewing-label">空间查看</span>
      <div><button id="navigation-tool" aria-controls="tools-panel" disabled>漫游与飞行</button><button id="section-tool" aria-controls="tools-panel" disabled>剖切盒</button><button id="measurement-tool" aria-controls="tools-panel" disabled>测量</button><button id="views-tool" aria-controls="tools-panel" disabled>视点</button></div></div>
    <div class="workflow-group" data-flow="checking" role="group" aria-labelledby="checking-label"><span id="checking-label">算量与审核</span>
      <div><button id="quantity-tool" aria-controls="tools-panel" disabled>构件量表</button><button id="review-tool" aria-controls="tools-panel" disabled>模型审核</button><button id="audit-tool" aria-controls="tools-panel" disabled>模型统计</button></div></div>
    <div class="workflow-group" data-flow="export" role="group" aria-labelledby="export-label"><span id="export-label">模型导出</span>
      <div><button id="revit-button" title="Revit 导出 BV ZIP" aria-haspopup="dialog">Revit插件</button><button id="format-export-button" aria-haspopup="dialog" disabled>导出 GLB / SCV</button><button id="vim-export-button" aria-haspopup="dialog" disabled>导出 VIM</button></div></div>
    <div class="workflow-assistant"><button id="assistant-tool" aria-controls="tools-panel">模型助手</button></div>
  </nav>
  <nav class="compact-panels" aria-label="工作区面板">
    <button data-panel="tree" aria-controls="model-tree" aria-pressed="false">模型结构</button>
    <button data-panel="canvas" aria-controls="model-canvas" aria-pressed="true">三维模型</button>
    <button data-panel="properties" aria-controls="model-properties" aria-pressed="false">构件信息</button>
  </nav>
  <main class="workspace" data-panel="canvas">
    <aside id="model-tree" class="left-panel panel" aria-label="模型构件">
      <div class="panel-title"><h2>模型结构</h2><span id="component-count" class="count">0</span></div>
      <div class="filters"><label class="search-field">${icon('search')}<input id="search" type="search" placeholder="名称、族、ID 或 Revit #编号" aria-label="搜索构件" disabled /></label>
        <label class="filter-label">楼层<select id="level-filter" aria-label="按楼层筛选" disabled><option value="">全部楼层</option></select></label>
        <label class="filter-label">类别<select id="category-filter" aria-label="按类别筛选" disabled><option value="">全部类别</option></select></label>
      </div>
      <div class="list-heading"><span id="list-summary">尚未打开模型</span><button id="show-filtered" class="text-button" disabled>隔离筛选结果</button></div>
      <div id="component-list" class="component-list"><p class="panel-empty">打开模型后，在这里浏览构件和楼层。</p></div>
      <div id="list-more" class="list-more" hidden><button id="more-button" class="quiet">显示更多构件</button></div>
    </aside>
    <section id="model-canvas" class="viewport-panel" aria-label="三维模型">
      <div class="viewer-toolbar" role="toolbar" aria-label="查看工具">
        <div class="toolbar-group"><button id="fit-all" title="显示整个模型（Home）" disabled>${icon('fit')}全部居中</button><button id="fit-selection" title="定位选中构件（F）" disabled>${icon('fit')}定位</button></div>
        <div class="toolbar-group"><button id="hide-selection" title="隐藏选中构件（H）" disabled>${icon('hide')}隐藏</button><button id="isolate-selection" title="只显示选中构件（I）" disabled>${icon('isolate')}隔离</button><button id="show-all" title="恢复显示全部构件" disabled>${icon('eye')}显示全部</button></div>
        <label class="ghost-control"><input id="ghost-mode" type="checkbox" disabled />隔离时保留透明背景</label>
        <button id="close-model" class="toolbar-close" title="关闭模型" disabled>${icon('close')}<span class="sr-only">关闭模型</span></button>
      </div>
      <section id="tools-panel" class="tools-panel" aria-label="模型工具" hidden>
        <div class="tools-heading"><h2 id="tools-title">模型工具</h2><button id="tools-close" class="icon-button" aria-label="关闭模型工具">${icon('close')}</button></div>
        <div id="section-controls" class="tool-content" hidden><p>选择剖切方向，拖动边界或输入模型坐标。</p><div class="tool-actions"><button id="section-selection" class="quiet">剖切所选</button><button id="section-all" class="quiet">剖切全部</button><button id="section-clear" class="quiet">关闭剖切</button></div><label class="tool-field">选中构件边距<input id="section-padding" type="number" min="0" value="0" step="any" /></label><label class="tool-field">剖切方式<select id="section-mode"><option value="box">六面盒</option><option value="x">X</option><option value="y">Y</option><option value="z">Z</option></select></label><label><input id="section-invert" type="checkbox">反向剖切</label><div id="section-sliders"></div><div class="section-coordinates"><span></span><span>最小值</span><span>最大值</span>${['X', 'Y', 'Z'].map(axis => `<label>${axis}</label><input id="section-min-${axis.toLowerCase()}" aria-label="${axis} 最小值" type="number" step="any" /><input id="section-max-${axis.toLowerCase()}" aria-label="${axis} 最大值" type="number" step="any" />`).join('')}</div><button id="section-apply" class="primary">应用剖切范围</button><p id="section-status" class="tool-note">尚未启用剖切；坐标使用模型原始单位。</p></div>
        <div id="measurement-controls" class="tool-content" hidden><p>依次拾取两个点测距，或拾取三个点测量中间点的夹角。</p><div class="tool-actions"><select aria-label="Measurement" id="measurement-kind"><option value="distance">距离与分量</option><option value="angle">三点夹角</option></select><select aria-label="Snap" id="measurement-snap"><option value="surface">表面</option><option value="vertex">端点</option><option value="edge">边线</option></select><button id="measurement-start" class="quiet">开始测量</button><button id="measurement-stop" class="quiet">结束拾点</button><button id="measurement-clear" class="quiet">清除测量</button></div><label class="tool-field">模型长度单位<select id="source-unit"><option value="unknown">未知，保留模型单位</option><option value="m">米（m）</option><option value="mm">毫米（mm）</option><option value="ft">英尺（ft）</option></select></label><label class="tool-field">显示单位<select id="measurement-unit"><option value="model">模型单位</option><option value="m">米（m）</option><option value="mm">毫米（mm）</option><option value="ft">英尺（ft）</option></select></label><output id="measurement-result" class="measurement-result">尚未测量</output><p id="measurement-note" class="tool-note">旧模型包未声明单位时，请核对源模型后指定。当前是表面两点直线距离，不含顶点或边吸附。</p></div>
        <div id="views-controls" class="tool-content" hidden><label class="tool-field">显示模式<select id="display-mode"><option value="engineering">工程模式</option><option value="presentation">展示模式</option></select></label><label id="ifc-category-field" hidden><input id="ifc-category" type="checkbox">缺少源外观时按类别着色</label><div id="display-options" hidden><label class="tool-field">画质<select id="display-quality"><option value="low">低</option><option value="medium" selected>中</option><option value="high">高</option></select></label><label><input type="checkbox" id="display-shadows">实时阴影</label><label><input type="checkbox" id="display-ao">环境光遮蔽</label></div><p>保存相机、选择、显示和剖切状态，视点保存在本机。</p><label class="tool-field">视点名称<input id="viewpoint-name" maxlength="80" placeholder="例如：二层设备检查" /></label><button id="viewpoint-save" class="primary">保存当前视点</button><label class="tool-field">已保存视点<select id="viewpoint-select" size="5" aria-label="已保存视点"></select></label><div class="tool-actions"><button id="viewpoint-restore" class="quiet">恢复视点</button><button id="viewpoint-delete" class="quiet">删除视点</button></div><p id="viewpoint-note" class="tool-note">同一模型重新打开后可恢复；关闭程序不会删除保存的视点。</p></div>
        <div id="audit-controls" class="tool-content" hidden><p id="audit-summary">统计当前筛选结果。点击类别筛选，点击构件定位。</p><h3>按类别统计</h3><div id="category-summary" class="category-summary"></div><h3>三角面最多的构件</h3><div id="heavy-components" class="heavy-components"></div><p class="tool-note">面数按导出几何及实例累计，可辅助寻找高开销构件，不等同于工程量。信息检查请打开“模型审核”；碰撞检测和模型版本对比尚未提供。</p></div>
        <div id="review-controls" class="tool-content" hidden></div>
        <div id="quantity-controls" class="tool-content" hidden></div>
        <div id="navigation-controls" class="tool-content" hidden>
          <p>人物漫游采用第三人称跟随视角；飞行可自由查看模型。</p>
          <label class="tool-field">导航模式<select id="navigation-mode"><option value="orbit">旋转查看</option><option value="walk">第一人称步行</option><option value="third">第三人称步行</option><option value="fly">自由飞行</option></select></label>
          <label class="tool-field">模型长度单位<select id="navigation-unit"><option value="unknown">未知，请先核对</option><option value="m">米（m）</option><option value="mm">毫米（mm）</option><option value="ft">英尺（ft）</option></select></label>
          <div class="navigation-settings"><label class="tool-field">移动速度（m/s）<input id="navigation-speed" type="number" min="0.1" max="10" step="0.1" value="1.4" /></label><label class="tool-field">步行眼高（m）<input id="navigation-height" type="number" min="0.8" max="2.2" step="0.05" value="1.7" /></label></div>
          <div class="tool-actions"><button id="navigation-place" class="quiet">重新放置人物</button><button id="navigation-exit" class="quiet">退出导航</button></div>
          <p id="navigation-status" class="navigation-status" role="status">打开模型后可使用人物漫游和飞行。</p>
          <p class="tool-note">WASD 移动，右键拖动环看，Shift 加速；飞行时 Q/E 升降。点击三维窗口后启用键盘，Esc 返回旋转查看。</p>
          <p class="tool-note">人物需放置在可确认的模型表面。当前为基础表面检测与射线阻挡，复杂楼梯、狭缝和完整身体碰撞尚待扩展。</p>
        </div>
        <div id="assistant-controls" class="tool-content" hidden></div>
      </section>
      <div id="viewport" class="viewport"></div>
      <div id="welcome" class="welcome"><div class="welcome-card"><div class="welcome-icon">${icon('cube')}</div><h2 id="welcome-title"></h2><p id="welcome-description"></p><div class="welcome-actions"><button id="welcome-open" class="primary">${icon('open')}选择模型文件</button><button id="demo-button" class="demo-link">先体验演示模型 <span aria-hidden="true">↗</span></button></div></div></div>
      <div id="load-overlay" class="load-overlay" hidden><div class="load-card"><span class="eyebrow">正在打开模型</span><h2 id="load-phase">读取文件</h2><progress id="load-progress" max="100" value="0"></progress><div class="load-bottom"><span id="load-percent">0%</span><button id="cancel-load" class="text-button">取消加载</button></div></div></div>
      <div id="drop-overlay" class="drop-overlay" hidden><div>${icon('open')}松开以打开模型</div></div>
      <div class="viewport-bottom"><span id="model-label">未打开模型</span><span id="selection-summary">未选择构件</span><span class="navigation-hint">左键旋转 · 滚轮缩放 · 右键平移</span><span class="axis-note">Z ↑</span></div>
    </section>
    <aside id="model-properties" class="right-panel panel" aria-label="构件属性"><div class="panel-title"><h2>构件信息</h2><button id="clear-selection" class="icon-button" title="取消选择" disabled>${icon('close')}</button></div><div id="properties" class="properties"><div class="property-placeholder">${icon('cube')}<h3>查看构件信息</h3><p>点击模型或左侧列表中的构件，<br />查看它的名称、类别和参数。</p></div></div></aside>
  </main>
  <footer class="app-footer"><span id="footer-status" role="status" aria-live="polite">准备就绪</span><span id="model-stats"></span><span id="company-attribution"></span><span id="version-label"></span></footer>
  <input id="file-input" type="file" accept=".zip,.ifc,application/zip" hidden />
  <div id="toast" class="toast" role="status" hidden></div>
  <section id="load-error" class="import-error" role="alert" hidden><strong>模型未能打开</strong><p id="load-error-message"></p><button id="dismiss-error" class="quiet">关闭提示</button></section>
  <dialog id="archive-dialog"><div class="dialog-heading"><h2>选择包内模型</h2><button id="archive-cancel" class="icon-button" aria-label="取消选择模型">${icon('close')}</button></div><form id="archive-form" class="archive-content"><p id="archive-summary"></p><label for="archive-select">模型</label><select id="archive-select" size="9" required></select><p id="archive-hint">请选择已导出的模型 ZIP。原始 RVT 暂不支持独立读取，不会启动外部建模软件。</p><button type="submit" class="primary">打开选中模型</button></form></dialog>
  <dialog id="help-dialog"><div class="dialog-heading"><h2>使用说明</h2><button id="close-help" class="icon-button" aria-label="关闭使用说明">${icon('close')}</button></div><div class="help-content"><p>选择 IFC 文件、已导出的 BV ZIP 或模型总包，也可直接拖进窗口。全部解析、显示和属性查询均在当前设备进行。</p><h3>查看与选择</h3><p>左键拖动旋转，右键拖动平移，滚轮缩放。点击构件查看属性；使用“定位”“隐藏”“隔离”调整视图。“显示全部”恢复隐藏的构件。</p><h3>支持范围</h3><p>IFC 支持 IFC2x3 / IFC4，当前文件入口限 100 MiB，且受实体、属性和几何预算限制；不保证上限以内任意模型均可加载。信息审核按所选规则运行，可导出 CSV / JSON 或打印为 PDF。模型 ZIP 支持 ZIP64 和分段读取，默认容量为 16 GiB，可在“容量设置”中按本机资源调整。加载时分别检查文件容量、几何工作集和对象内存预算。总包可直接打开，再选择包内模型。查看器不会启动任何 Revit；原始 RVT 的独立读取尚未实现。</p><h3>数据核对</h3><p>属性按文件中的实例、类型、族信息原样展示。缺失或无效引用会在模型概览中提示；当前仍需对照原 RVT 验收坐标、单位和参数完整性。</p><h3>快捷键</h3><p>Home：全部居中　F：定位　H：隐藏　I：隔离　Esc：取消选择</p></div></dialog>
`;
const revitHelp = document.createElement('section');
revitHelp.innerHTML = '<h3>Revit导出插件</h3><p>Windows 桌面版包含 Revit 导出插件，可在这里查看安装状态并安装或修复。</p><p>没有 Revit 也能直接查看已导出的模型 ZIP。</p><button id="help-revit-button" class="quiet">管理Revit插件</button>';
$('help-dialog').querySelector('.help-content')!.append(revitHelp);
const vimHelp = document.createElement('section');
vimHelp.innerHTML = '<h3>导出 VIM</h3><p>打开模型 ZIP 后，点击“导出 VIM”，核对源模型长度单位，再依次点击“生成 VIM 文件”和“保存 VIM 文件”。单位未知时必须先明确选择。转换在本机完成，原 ZIP 保持不变。</p><p>导出全部已加载快照，不随筛选、隐藏和剖切变化，也不会补回完整 RVT 或缺失数量。单个输出上限为 512 MiB；保留原始数据和转换过程会增加内存占用，较大模型请缩小 Revit 导出视图。</p>';
$('help-dialog').querySelector('.help-content')!.append(vimHelp);
const navigationHelp = document.createElement('section');
navigationHelp.innerHTML = '<h3>第一人称步行与飞行</h3><p>打开“漫游与飞行”，核对模型长度单位。选择“第一人称步行”后点击模型地面放置人物；WASD 行走，拖动环看，Shift 加速。选择“自由飞行”后点击三维窗口启用，Q/E 升降；Esc 返回旋转查看。</p><h3>本地模型助手</h3><p>打开“模型助手”，可查询模型概览、类别数量、楼层分布、所选属性、缺失项和原始量，也可输入“查找：关键词”或“缺少参数：参数名”。结果附构件定位依据；切换模型或查询范围后请重新查询。此版本使用本地有限规则查询，模型数据不上传。</p>';
$('help-dialog').querySelector('.help-content')!.append(navigationHelp);
const companyHelp = document.createElement('section');
companyHelp.id = 'company-information';
for (const [tag, id] of [['h3', 'brand-license-heading'], ['p', 'brand-attribution'], ['p', 'brand-license-summary']] as const) {
    const element = document.createElement(tag); element.id = id; companyHelp.append(element);
}
$('help-dialog').querySelector('.help-content')!.append(companyHelp);
const applyStaticTranslations = bindStaticTranslations(app);
const viewportPanel = document.querySelector<HTMLElement>('.viewport-panel')!;
const workspace = document.querySelector<HTMLElement>('.workspace')!;
const panelSelectors = document.querySelectorAll<HTMLButtonElement>('.compact-panels button');
const flowSelect = $<HTMLSelectElement>('flow-select');
function selectWorkflow(group: string) {
    flowSelect.value = group;
    flowSelect.closest<HTMLElement>('.workflow-nav')!.dataset.flow = group;
}
flowSelect.onchange = () => selectWorkflow(flowSelect.value);
flowSelect.closest('nav')!.addEventListener('click', event => {
    const group = event.target instanceof Element ? event.target.closest<HTMLElement>('.workflow-group') : null;
    if (group?.dataset.flow) selectWorkflow(group.dataset.flow);
});
function showWorkspacePanel(panel: string) {
    workspace.dataset.panel = panel;
    for (const button of panelSelectors) button.setAttribute('aria-pressed', String(button.dataset.panel === panel));
}
for (const button of panelSelectors) button.onclick = () => showWorkspacePanel(button.dataset.panel!);
const utilities = $('utility-toggle');
function showUtilities(open: boolean) { utilities.setAttribute('aria-expanded', String(open)); }
utilities.onclick = () => showUtilities(utilities.getAttribute('aria-expanded') !== 'true');
document.addEventListener('click', event => {
    if (event.target instanceof Element && !event.target.closest('#utility-toggle')) showUtilities(false);
});
document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && utilities.getAttribute('aria-expanded') === 'true') {
        showUtilities(false); utilities.focus();
    }
});
const updateToolInsets = () => {
    const height = [...viewportPanel.querySelectorAll<HTMLElement>('.viewer-toolbar')]
        .reduce((sum, toolbar) => sum + toolbar.getBoundingClientRect().height, 0);
    viewportPanel.style.setProperty('--tools-offset', `${height}px`);
};
const toolbarResizeObserver = new ResizeObserver(updateToolInsets);
for (const toolbar of viewportPanel.querySelectorAll('.viewer-toolbar')) toolbarResizeObserver.observe(toolbar);
updateToolInsets();
document.documentElement.lang = getLanguage() === 'en' ? 'en' : 'zh-CN';
applyStaticTranslations();
mountUpdateUI();
mountRevitUI();
applyBrand();
const capacityUI = new ModelCapacityUI($<HTMLButtonElement>('capacity-button'), async () => {
    const native = await window.desktopApp?.getSystemCapacity?.();
    if (native) return {
        totalMemoryBytes: native.totalMemoryBytes,
        availableMemoryBytes: native.availableMemoryBytes,
        heapLimitBytes: native.rendererHeapLimitBytes,
    };
    const browserMemory = (performance as Performance & { memory?: { jsHeapSizeLimit?: number } }).memory;
    return browserMemory?.jsHeapSizeLimit === undefined ? {} : { heapLimitBytes: browserMemory.jsHeapSizeLimit };
});
let capacityRequestSerial = 0;
let model: BimModel | null = null;
// The renderer releases its import dictionaries after building GPU batches.
// Retain the original dictionaries, without copying typed arrays, for faithful export.
let exportModel: BimModel | null = null;
let selectedId: string | null = null;
let componentMap = new Map<string, number>();
let viewer: ModelViewer;
let worker: Worker | null = null;
let geometryPreview: BimModel | null = null;
let engineeringPending = false;
let priorityProperty: { reference: string; groups?: PropertyGroups } | null = null;
let loadId = 0;
let openTimings: ModelOpenTiming | null = null;
let loading = false;
let cloudDownload: AbortController | null = null;
let readingArchive = false;
let propertyTab: 'properties' | 'typeProperties' | 'familyProperties' = 'properties';
let toastTimer: ReturnType<typeof setTimeout>;
let allFiltered: BimComponent[] = [];
let viewerUnavailable = false;
let indexWorker: Worker | null = null;
let rejectIndexBuild: ((reason: Error) => void) | null = null;
let indexRequest = 0;
let indexResult: IndexResult | null = null;
let treeRows: Int32Array = new Int32Array();
let triangleCounts = new Float64Array();
let collapsedGroups = new Set<string>();
let selectedIds = new Set<string>();
let selecting = false;
let selectionAnchor = -1;
let listRenderFrame = 0;
let measuring = false;
const toolIds = ['section', 'measurement', 'views', 'audit', 'review', 'quantity', 'navigation', 'assistant'] as const;
let activeTool: typeof toolIds[number] | null = null;
let viewStorageKey = '';
let savedViews: SavedView[] = [];
let currentPhase = '读取文件';
let lastToastMessage = '';
let lastImportError = '';
let currentArchiveChoices: ArchiveChoice[] | null = null;
let filtering = false;
const TREE_ROW_HEIGHT = 48;
const componentForId = (id: string) => model?.components[componentMap.get(id) ?? -1];
const projectQaBridge = mountProjectQaBridge(() => loading ? null : model);
window.addEventListener('bv-model-ready', projectQaBridge.changed);
window.addEventListener('pagehide', event => { if (!event.persisted) projectQaBridge.destroy(); });
const reviewPanel = new ReviewPanel($('review-controls'), {
    getModel: () => loading ? null : model,
    onLocate: (ids: string[]) => {
        if (!model || loading || viewerUnavailable) return;
        const visible = ids.filter(id => componentForId(id)?.nodeIds.length);
        if (!visible.length) { notify('此问题的构件没有可显示的几何，请在属性中核对。'); selectMany(ids); return; }
        viewer.setSectionBox(null);
        selectMany(visible); viewer.focusSelection();
    }, notify,
});
const vimExport = new VimExportUI($<HTMLButtonElement>('vim-export-button'), () => loading ? null : exportModel);
const formatExport = new FormatExportUI($<HTMLButtonElement>('format-export-button'), () => loading ? null : exportModel);
let currentLocalFile: File | null = null;
const quantityPanel = new QuantityPanel($('quantity-controls'), () => ({
    file: currentLocalFile,
    projectGlobalId: model?.source?.format === 'IFC' && typeof model.source.projectGlobalId === 'string'
        ? model.source.projectGlobalId : undefined,
    modelName: model?.name ?? '', all: model?.components ?? [], filtered: allFiltered,
    ifcSource: model?.source?.format === 'IFC',
    quantitySnapshotsExported: model?.source?.exportOptions?.quantitySnapshot,
    selected: [...selectedIds].map(componentForId).filter((component): component is BimComponent => !!component),
    filterDescription: [
        $<HTMLSelectElement>('level-filter').value || tr('全部楼层'),
        $<HTMLSelectElement>('category-filter').value || tr('全部类别'),
        $<HTMLInputElement>('search').value ? tr('搜索：{0}', { '0': $<HTMLInputElement>('search').value }) : '',
    ].filter(Boolean).join(' · '),
    filtering: filtering || loading,
}), ids => { selectMany(ids); viewer.focusSelection(); }, notify);
function renderQuantities() { if (model && activeTool === 'quantity') quantityPanel.refresh(); }
const assistantPanel = new AssistantPanel($('assistant-controls'), {
    getContext: () => ({ model, filtered: allFiltered,
        selected: [...selectedIds].map(componentForId).filter((component): component is BimComponent => !!component),
        filtering: filtering || loading,
        filterKey: JSON.stringify([$<HTMLSelectElement>('level-filter').value, $<HTMLSelectElement>('category-filter').value, $<HTMLInputElement>('search').value]),
        filterDescription: [$<HTMLSelectElement>('level-filter').value || tr('全部楼层'),
            $<HTMLSelectElement>('category-filter').value || tr('全部类别'), $<HTMLInputElement>('search').value].filter(Boolean).join(' · '),
    }),
    onLocate: (ids: readonly string[]) => { if (!model || loading || viewerUnavailable) return; selectMany(ids); viewer.focusSelection(); },
    getLanguage,
});
function refreshAssistant() { assistantPanel.refresh(); }
let thirdPersonWalk = false;
function refreshNavigation() {
    if (!viewer || viewerUnavailable) return;
    const state = viewer.getNavigationState();
    const viewport = $('viewport');
    Object.assign(viewport.dataset, { navigationMode: state.mode, navigationActive: String(state.active),
        navigationNeedsGroundPlacement: String(state.needsGroundPlacement), navigationAvatarVisible: String(state.avatarVisible) });
    $<HTMLSelectElement>('navigation-mode').value = state.mode === 'walk' && thirdPersonWalk ? 'third' : state.mode;
    $<HTMLSelectElement>('navigation-unit').value = state.unit;
    $<HTMLInputElement>('navigation-speed').value = String(state.speedMetersPerSecond);
    $<HTMLInputElement>('navigation-height').value = String(state.eyeHeightMeters);
    $<HTMLButtonElement>('navigation-exit').disabled = state.mode === 'orbit';
    $<HTMLButtonElement>('navigation-place').disabled = state.mode !== 'walk';
    $<HTMLSelectElement>('navigation-mode').disabled = !model || loading;
    let message: string;
    if (!model || state.reason === 'no-model') message = tr('打开模型后可使用第一人称步行和飞行。');
    else if (state.reason === 'unknown-unit') message = tr('请先核对并指定模型长度单位，再进入导航。');
    else if (state.mode === 'orbit') message = tr('旋转查看模式。可选择第一人称步行或自由飞行。');
    else if (state.needsGroundPlacement) message = tr('请在三维窗口点击可见地面，设置步行起点。');
    else if (state.groundStatus === 'blocked') message = tr('前方表面或障碍未通过当前检测，本次移动已停止。');
    else if (!state.active) message = tr('点击三维窗口以启用移动；输入框和面板中不会行走。');
    else message = state.mode === 'walk' ? tr(thirdPersonWalk ? '第三人称步行 · WASD 移动 · Esc 退出' : '第一人称步行中 · WASD 移动 · 拖动环看 · Esc 退出') : tr('自由飞行中 · WASD 移动 · Q/E 升降 · Esc 退出');
    $('navigation-status').textContent = message;
    const hint = document.querySelector<HTMLElement>('.navigation-hint');
    if (hint) hint.textContent = state.mode === 'orbit' ? tr('左键旋转 · 滚轮缩放 · 右键平移')
        : state.mode === 'walk' ? tr(thirdPersonWalk ? '第三人称步行 · WASD 移动 · Esc 退出' : '第一人称步行 · WASD 移动 · 拖动环看 · Esc 退出') : tr('自由飞行 · WASD / Q E · Esc 退出');
}
function notify(message: string) {
    lastToastMessage = message;
    $('toast').textContent = translatedMessage(message);
    $('toast').hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { $('toast').hidden = true; }, 5000);
}
function reportImportError(message: string, finishLoading = true) {
    if (finishLoading) {
        loading = false;
        readingArchive = false;
        updateActions();
    }
    lastImportError = message;
    $('load-error-message').textContent = translatedMessage(message, true);
    $('load-error').hidden = false;
    notify(message);
}
$('dismiss-error').onclick = () => { $('load-error').hidden = true; };
let chooseArchive: ((choice: ArchiveChoice | null) => void) | null = null;
function selectArchive(choices: ArchiveChoice[]): Promise<ArchiveChoice | null> {
    currentArchiveChoices = choices;
    const dialog = $<HTMLDialogElement>('archive-dialog');
    $('archive-summary').textContent = tr("包内找到 {0} 个模型，请选择要打开的一个。", { "0": choices.length.toLocaleString(locale()) });
    const select = $<HTMLSelectElement>('archive-select');
    select.replaceChildren();
    for (const [index, choice] of choices.entries()) {
        const size = choice.size ? ` · ${(choice.size / 1024 / 1024).toFixed(1)} MB` : '';
        const option = new Option(`${choice.name}${choice.kind === 'rvt' ? tr(" · RVT 暂未支持直读") : ''}${size}`, String(index));
        option.disabled = choice.kind === 'rvt';
        select.add(option);
    }
    select.selectedIndex = choices.findIndex(choice => choice.kind !== 'rvt');
    $<HTMLButtonElement>('archive-form').querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled = select.selectedIndex < 0;
    $<HTMLFormElement>('archive-form').onsubmit = event => { event.preventDefault(); finishArchiveChoice(choices[Number(select.value)] ?? null); };
    dialog.showModal();
    return new Promise(resolve => { chooseArchive = resolve; });
}
function refreshArchiveLabels() {
    if (!currentArchiveChoices) return;
    const choices = currentArchiveChoices;
    const select = $<HTMLSelectElement>('archive-select');
    $('archive-summary').textContent = tr('包内找到 {0} 个模型，请选择要打开的一个。', { '0': choices.length.toLocaleString(locale()) });
    for (const [index, choice] of choices.entries()) {
        const size = choice.size ? ` · ${(choice.size / 1024 / 1024).toFixed(1)} MB` : '';
        select.options[index]!.textContent = `${choice.name}${choice.kind === 'rvt' ? tr(' · RVT 暂未支持直读') : ''}${size}`;
    }
}
function finishArchiveChoice(choice: ArchiveChoice | null) {
    $<HTMLDialogElement>('archive-dialog').close();
    const resolve = chooseArchive;
    chooseArchive = null;
    currentArchiveChoices = null;
    resolve?.(choice);
}
$('archive-cancel').onclick = () => finishArchiveChoice(null);
$<HTMLDialogElement>('archive-dialog').addEventListener('cancel', event => { event.preventDefault(); finishArchiveChoice(null); });
function setProgress(phase: string, progress: number) {
    currentPhase = phase;
    $('load-phase').textContent = translatedProgress(phase);
    const value = Math.min(100, Math.max(0, Math.round(progress)));
    ($('load-progress') as HTMLProgressElement).value = value;
    $('load-percent').textContent = `${value}%`;
}
function updateActions() {
    capacityUI.setBusy(loading);
    for (const id of ['open-button', 'welcome-open', 'demo-button'])
        $<HTMLButtonElement>(id).disabled = loading || viewerUnavailable;
    for (const id of ['fit-all', 'show-all', 'close-model', 'search', 'level-filter', 'category-filter', 'show-filtered', 'vim-export-button', 'format-export-button']) {
        ($<HTMLButtonElement>(id)).disabled = !model || loading;
    }
    for (const id of ['fit-selection', 'hide-selection', 'isolate-selection', 'clear-selection']) {
        ($<HTMLButtonElement>(id)).disabled = !selectedIds.size || loading;
    }
    const selectedGeometry = !viewerUnavailable && [...selectedIds].some(id => viewer.getComponentBounds(id) !== null);
    for (const id of ['fit-selection', 'isolate-selection', 'section-selection'])
        $<HTMLButtonElement>(id).disabled = !selectedGeometry || loading;
    for (const id of ['ghost-mode', 'section-tool', 'measurement-tool', 'views-tool', 'audit-tool', 'review-tool', 'quantity-tool', 'navigation-tool'])
        $<HTMLButtonElement>(id).disabled = !model || loading;
    $<HTMLButtonElement>('assistant-tool').disabled = loading;
    if (engineeringPending) for (const id of ['vim-export-button', 'format-export-button', 'quantity-tool', 'assistant-tool', 'review-tool']) $<HTMLButtonElement>(id).disabled = true;
    $('selection-summary').textContent = selectedIds.size ? tr("已选 {0} 个构件 · Ctrl 点击多选", { "0": selectedIds.size.toLocaleString(locale()) }) : tr("Ctrl 点击可多选");
    $('load-overlay').hidden = !loading;
    if (!loading) $('load-overlay').classList.remove('model-preview');
    $('welcome').hidden = !!model || loading;
    renderQuantities();
    refreshNavigation();
    refreshAssistant();
    if (model) {
        const hidden = viewer.getHiddenCount();
        const ghosted = viewer.getStats().ghostedComponents;
        const hiddenOnly = Math.max(0, hidden - ghosted);
        $('footer-status').textContent = [hiddenOnly ? tr("已隐藏 {0} 个构件", { "0": hiddenOnly.toLocaleString(locale()) }) : '', ghosted ? tr("{0} 个透明背景构件", { "0": ghosted.toLocaleString(locale()) }) : ''].filter(Boolean).join(' · ') || tr("模型已就绪");
        requestAnimationFrame(() => {
            if (!model)
                return;
            const stats = viewer.getStats();
            $('model-stats').textContent = tr("{0} 构件 · {1} 三角面", { "0": model.components.length.toLocaleString(locale()), "1": stats.triangles.toLocaleString(locale()) });
            $('model-stats').title = tr("{0} 次绘制 · {1} 个空间批次 · {2} 个复用实例 · {3} 个有几何的显示构件。三角面为 GPU 提交数量，可能包含隐藏的面。渲染数组 {4} MiB；空间索引估计 {5} MiB；最近拾取 {6} 批 / {7} 面 / {8} ms。", { "0": stats.drawCalls.toLocaleString(locale()), "1": stats.batches.toLocaleString(locale()), "2": stats.instancedPlacements.toLocaleString(locale()), "3": stats.renderedComponents.toLocaleString(locale()), "4": (stats.renderBufferBytes / 1048576).toFixed(1), "5": (stats.spatialIndexBytesEstimate / 1048576).toFixed(1), "6": stats.lastPickBatches, "7": stats.lastPickTriangles, "8": stats.lastPickMilliseconds.toFixed(2) });
            Object.assign($('model-stats').dataset, { batches: String(stats.batches), instancedPlacements: String(stats.instancedPlacements), renderBufferBytes: String(stats.renderBufferBytes), pickBatches: String(stats.lastPickBatches), pickTriangles: String(stats.lastPickTriangles), pickMilliseconds: String(stats.lastPickMilliseconds) });
        });
    }
}
function syncSelection() {
    if (viewerUnavailable)
        return;
    selectedIds = new Set(viewer.getSelectedIds());
    selectedId = viewer.getSelectedId();
    for (const row of document.querySelectorAll<HTMLElement>('.component-row')) {
        const selected = selectedIds.has(row.dataset.id ?? '');
        row.classList.toggle('selected', selected);
        row.querySelector('.component-main')?.setAttribute('aria-pressed', String(selected));
    }
    renderProperties();
    updateActions();
}
function selectMany(ids: Iterable<string>, mode: 'replace' | 'add' | 'toggle' = 'replace', reveal = true) {
    if (viewerUnavailable)
        return;
    const valid = [...ids].filter(id => componentMap.has(id));
    selecting = true;
    try {
        if (reveal)
            viewer.setVisible(valid, true);
        viewer.selectMany(valid, mode);
    }
    finally {
        selecting = false;
    }
    syncSelection();
    renderList();
}
function select(id: string | null) { selectMany(id ? [id] : []); }

let diffPanel: ReturnType<typeof import('./version-diff-panel.ts').createDiffPanel> | undefined;
let requestedDiffFocus: { load: number; element: string } | null = null;
function focusDiffElement(id: string) {
    if (!componentMap.has(id)) { notify(tr('所选构件不在当前版本。')); return; }
    select(id);
    const component = model?.components[componentMap.get(id)!];
    if (component?.nodeIds.length) viewer.focus(id);
    else notify(tr('已选择构件。此版本没有可定位的几何。'));
}
async function openVersionDiff() {
    const { createDiffPanel } = await import('./version-diff-panel.ts');
    diffPanel ??= createDiffPanel((file, id) => {
        if (file === currentLocalFile && model && !loading) focusDiffElement(id);
        else void openFile(file, id);
    });
    diffPanel.open();
}
$('diff-tool').onclick = () => void openVersionDiff();
function filterList() {
    if (!model || !indexWorker)
        return;
    const request = ++indexRequest;
    filtering = true;
    renderQuantities();
    refreshAssistant();
    $('list-summary').textContent = tr("正在筛选…");
    indexWorker.postMessage({ type: 'query', request, filter: {
            search: $<HTMLInputElement>('search').value,
            level: $<HTMLSelectElement>('level-filter').value,
            category: $<HTMLSelectElement>('category-filter').value,
        } });
}
function receiveIndex(result: IndexResult) {
    if (!model)
        return;
    indexResult = result;
    filtering = false;
    allFiltered = Array.from(result.indices, index => model!.components[index]!);
    treeRows = visibleTreeRows(result, collapsedGroups);
    selectionAnchor = -1;
    $('component-list').scrollTop = 0;
    $('list-summary').textContent = tr("{0} 个构件", { "0": allFiltered.length.toLocaleString(locale()) });
    $('list-more').hidden = true;
    $('show-filtered').setAttribute('aria-label', tr("隔离筛选得到的 {0} 个构件", { "0": allFiltered.length }));
    renderList();
    renderAudit();
    renderQuantities();
    refreshAssistant();
    // 首次构件树查询也已返回，筛选/属性/计量可用；后续用户筛选不重置打开时间。
    if (openTimings?.snapshot().loadId === loadId && !loading) {
        openTimings.mark('initialTreeReady'); openTimings.interactive();
        $('viewport').dataset.loadTimings = JSON.stringify(openTimings.snapshot());
    }
}
function selectTreeGroup(group: TreeGroup, additive: boolean) {
    if (!model || !indexResult)
        return;
    const ids = Array.from(indexResult.indices.subarray(group.first, group.last), index => model!.components[index]!.id);
    const mode = additive ? (ids.every(id => selectedIds.has(id)) ? 'toggle' : 'add') : 'replace';
    selectMany(ids, mode);
}
function renderList() {
    const list = $('component-list');
    if (!model || !indexResult)
        return;
    if (!treeRows.length) {
        list.replaceChildren(textElement('p', tr("没有符合条件的构件"), 'panel-empty'));
        return;
    }
    const scrollTop = Math.min(list.scrollTop, Math.max(0, treeRows.length * TREE_ROW_HEIGHT - list.clientHeight));
    const first = Math.max(0, Math.floor(scrollTop / TREE_ROW_HEIGHT) - 5);
    const last = Math.min(treeRows.length, first + Math.ceil((list.clientHeight || 500) / TREE_ROW_HEIGHT) + 12);
    const spacer = document.createElement('div');
    spacer.className = 'tree-spacer';
    spacer.style.height = `${treeRows.length * TREE_ROW_HEIGHT}px`;
    const window = document.createElement('div');
    window.className = 'tree-window';
    window.style.transform = `translateY(${first * TREE_ROW_HEIGHT}px)`;
    for (let rowIndex = first; rowIndex < last; rowIndex++) {
        const reference = treeRows[rowIndex]!;
        if (reference < 0) {
            const group = indexResult.groups[-reference - 1]!;
            const sourceLabel = (JSON.parse(group.key) as string[])[group.depth];
            const groupLabel = sourceLabel ? group.label : tr(['未分类', '未提供族', '未提供类型'][group.depth]!);
            const row = document.createElement('div');
            row.className = 'tree-group';
            row.style.paddingLeft = `${group.depth * 11}px`;
            const toggle = document.createElement('button');
            toggle.className = 'tree-toggle';
            toggle.textContent = collapsedGroups.has(group.key) ? '›' : '⌄';
            toggle.setAttribute('aria-label', `${collapsedGroups.has(group.key) ? tr("展开") : tr("折叠")} ${groupLabel}`);
            toggle.setAttribute('aria-expanded', String(!collapsedGroups.has(group.key)));
            toggle.onclick = () => { if (collapsedGroups.has(group.key))
                collapsedGroups.delete(group.key);
            else
                collapsedGroups.add(group.key); treeRows = visibleTreeRows(indexResult!, collapsedGroups); selectionAnchor = -1; renderList(); };
            const button = document.createElement('button');
            button.className = 'tree-group-main';
            button.title = tr("选择本组 {0} 个构件", { "0": group.count.toLocaleString(locale()) });
            button.append(textElement('span', groupLabel), textElement('span', group.count.toLocaleString(locale()), 'tree-group-count'));
            button.onclick = event => selectTreeGroup(group, event.ctrlKey || event.metaKey);
            row.append(toggle, button);
            window.append(row);
            continue;
        }
        const c = model.components[reference]!;
        const row = document.createElement('div');
        row.className = 'component-row';
        row.dataset.id = c.id;
        row.classList.toggle('selected', selectedIds.has(c.id));
        const button = document.createElement('button');
        button.className = 'component-main';
        button.setAttribute('aria-pressed', String(selectedIds.has(c.id)));
        const name = document.createElement('span');
        name.className = 'component-name';
        name.textContent = c.name || c.type || c.id;
        name.title = name.textContent;
        const subtitle = document.createElement('span');
        subtitle.className = 'component-subtitle';
        const revitId = revitElementId(model, c);
        subtitle.textContent = `${revitId ? 'Revit #' + revitId + ' · ' : ''}${c.category || tr("未分类")} · ${c.id}`;
        subtitle.title = subtitle.textContent;
        button.append(name, subtitle);
        button.onclick = event => {
            if (event.shiftKey && selectionAnchor >= 0) {
                const refs = treeRows.subarray(Math.min(selectionAnchor, rowIndex), Math.max(selectionAnchor, rowIndex) + 1);
                selectMany(Array.from(refs).filter(index => index >= 0).map(index => model!.components[index]!.id), event.ctrlKey ? 'add' : 'replace');
            }
            else
                selectMany([c.id], event.ctrlKey || event.metaKey ? 'toggle' : 'replace');
            selectionAnchor = rowIndex;
        };
        button.ondblclick = () => { select(c.id); viewer.focus(c.id); };
        const visible = viewer.isComponentVisible(c.id);
        const eye = document.createElement('button');
        eye.className = 'row-eye';
        eye.innerHTML = icon(visible ? 'eye' : 'hide');
        eye.setAttribute('aria-label', tr("{0}构件 {1}", { "0": visible ? tr("隐藏") : tr("显示"), "1": c.id }));
        eye.onclick = () => { viewer.setVisible([c.id], !visible); renderList(); updateActions(); };
        row.classList.toggle('is-hidden', !visible);
        row.append(button, eye);
        window.append(row);
    }
    spacer.append(window);
    list.replaceChildren(spacer);
    list.scrollTop = scrollTop;
}
$('component-list').addEventListener('scroll', () => {
    if (listRenderFrame)
        return;
    listRenderFrame = requestAnimationFrame(() => { listRenderFrame = 0; renderList(); });
}, { passive: true });
function textElement(tag: string, value: string, className?: string) {
    const el = document.createElement(tag);
    el.textContent = value;
    if (className)
        el.className = className;
    return el;
}
function renderOverview() {
    const target = $('properties');
    target.replaceChildren();
    if (!model) {
        const block = textElement('div', '', 'property-placeholder');
        block.innerHTML = `${icon('cube')}<h3>${tr('查看构件信息')}</h3><p>${tr('点击模型或左侧列表中的构件，')}<br />${tr('查看它的名称、类别和参数。')}</p>`;
        target.append(block);
        return;
    }
    const heading = textElement('div', '', 'model-overview');
    heading.append(textElement('span', tr("模型概览"), 'eyebrow'), textElement('h3', model.name), textElement('p', tr("选择构件，查看文件中保留的参数。"), 'muted'));
    const stats = document.createElement('dl');
    stats.className = 'overview-stats';
    for (const [label, value] of [[tr("构件"), model.components.length], [tr("楼层"), model.levels.length], [tr("几何记录"), model.stats.geometries]]) {
        stats.append(textElement('dt', String(label)), textElement('dd', Number(value).toLocaleString(locale())));
    }
    heading.append(stats);
    target.append(heading);
    if (model.warnings.length) {
        const warning = document.createElement('details');
        warning.className = 'model-warnings';
        warning.open = true;
        warning.append(textElement('summary', tr("数据提示 · {0}", { "0": model.warnings.length })));
        if (getLanguage() === 'en') warning.append(textElement('p', tr('源诊断可能保留原文。'), 'diagnostic-note'));
        for (const message of model.warnings)
            warning.append(textElement('p', message));
        target.append(warning);
    }
}
function renderGroups(groups: PropertyGroups, target: HTMLElement) {
    const entries = Object.entries(groups);
    if (!entries.length) {
        target.append(textElement('p', tr("当前模型未提供这类属性。"), 'panel-empty'));
        return;
    }
    for (const [index, [name, values]] of entries.entries()) {
        const section = document.createElement('details');
        section.className = 'property-group';
        section.open = index < 3;
        const summary = document.createElement('summary');
        summary.append(textElement('span', name), textElement('span', `${Object.keys(values).length}`, 'property-count'));
        section.append(summary);
        const dl = document.createElement('dl');
        for (const [key, value] of Object.entries(values)) {
            const formatted = value === null || value === undefined ? tr("未提供") : typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value);
            dl.append(textElement('dt', key), textElement('dd', formatted));
        }
        section.append(dl);
        target.append(section);
    }
}
function renderProperties() {
    const c = selectedId ? componentForId(selectedId) : undefined;
    if (!c) {
        renderOverview();
        return;
    }
    const target = $('properties');
    target.replaceChildren();
    if (selectedIds.size > 1) {
        const block = textElement('div', '', 'multi-selection');
        block.append(textElement('span', tr("当前选择集合"), 'eyebrow'), textElement('h3', tr("已选 {0} 个构件", { "0": selectedIds.size.toLocaleString(locale()) })));
        let triangles = 0;
        const categories = new Set<string>();
        for (const id of selectedIds) {
            const index = componentMap.get(id);
            if (index !== undefined) {
                triangles += triangleCounts[index] ?? 0;
                categories.add((model ?? geometryPreview)!.components[index]!.category);
            }
        }
        block.append(textElement('p', tr("{0} 个类别 · {1} 个三角面", { "0": categories.size.toLocaleString(locale()), "1": triangles.toLocaleString(locale()) }), 'muted'), textElement('p', tr("定位、隐藏、隔离和剖切均作用于当前选择集合。Ctrl 点击增减选择，单击一个构件查看具体属性。"), 'muted'));
        target.append(block);
        return;
    }
    const header = textElement('div', '', 'selected-heading');
    header.append(textElement('span', c.category || tr("未分类"), 'eyebrow'), textElement('h3', c.name || c.id));
    header.querySelector('.eyebrow')!.setAttribute('title', c.categoryCode ?? c.category);
    const idRow = textElement('div', '', 'id-row');
    idRow.append(textElement('code', c.id));
    const copy = document.createElement('button');
    copy.className = 'icon-button';
    copy.innerHTML = icon('copy');
    copy.title = tr("复制构件 ID");
    copy.onclick = async () => { try {
        await navigator.clipboard.writeText(c.id);
        notify(tr("构件 ID 已复制"));
    }
    catch {
        notify(tr("构件 ID：{0}", { "0": c.id }));
    } };
    idRow.append(copy);
    header.append(idRow);
    const metadata = document.createElement('dl');
    metadata.className = 'component-metadata';
    for (const [label, value] of [[tr("族"), c.family], [tr("类型"), c.type], [tr("楼层"), c.levelNames.join(tr("、"))]])
        metadata.append(textElement('dt', label), textElement('dd', value || tr("未提供")));
    header.append(metadata);
    target.append(header);
    const tabs = document.createElement('div');
    tabs.className = 'property-tabs';
    tabs.setAttribute('role', 'tablist');
    tabs.setAttribute('aria-label', tr("属性来源"));
    for (const [key, label] of [['properties', tr("实例")], ['typeProperties', tr("类型")], ['familyProperties', tr("族")]] as const) {
        const button = document.createElement('button');
        button.textContent = label;
        button.classList.toggle('active', propertyTab === key);
        button.setAttribute('role', 'tab');
        button.setAttribute('aria-selected', String(propertyTab === key));
        button.onclick = () => { propertyTab = key; renderProperties(); };
        tabs.append(button);
    }
    target.append(tabs);
    const groups = textElement('div', '', 'property-groups');
    const reference = c.propertyRefs?.[propertyTab === 'properties' ? 0 : propertyTab === 'typeProperties' ? 1 : 2];
    if (engineeringPending && reference) {
        if (priorityProperty?.reference !== reference) {
            priorityProperty = { reference };
            worker?.postMessage({ type: 'property', reference, index: componentMap.get(c.id) });
        }
        if (priorityProperty.groups) renderGroups(priorityProperty.groups, groups);
        else groups.append(textElement('p', tr('正在优先读取此构件的属性…'), 'panel-empty'));
    } else renderGroups(c[propertyTab], groups);
    target.append(groups);
}
// Staged ZIPs can finish loading properties either before or after the first
// frame. Publish the IDs only when both the preview index and source data exist.
function indexPreviewSources(next: BimModel) {
    indexWorker?.postMessage({ type: 'sources', ids: next.components.map(c => revitElementId(next, c)) });
}
async function prepareIndex(next: BimModel, id: number, staged: boolean) {
    const records: IndexRecord[] = [];
    const faces = new Float64Array(next.components.length);
    let start = performance.now();
    for (let index = 0; index < next.components.length; index++) {
        const component = next.components[index]!;
        let triangles = 0;
        for (const nodeId of component.nodeIds) {
            const node = next.nodes[nodeId];
            if (node)
                triangles += (next.geometries[node.geometryId]?.indices.length ?? 0) / 3;
        }
        faces[index] = triangles;
        records.push({ id: component.id, name: component.name, category: component.category, categoryCode: component.categoryCode ?? '',
            family: component.family, type: component.type, levels: component.levelNames, triangles,
            revitId: staged ? undefined : revitElementId(next, component) });
        if (performance.now() - start > 12) {
            await new Promise(resolve => setTimeout(resolve, 0));
            if (id !== loadId)
                throw new Error(tr("构件索引加载已取消。"));
            start = performance.now();
        }
    }
    triangleCounts = faces;
    const worker = new Worker(new URL('./component-index.worker.ts', import.meta.url), { type: 'module' });
    indexWorker = worker;
    const ready = new Promise<void>((resolve, reject) => {
        rejectIndexBuild = reject;
        worker.onmessage = event => {
            if (id !== loadId)
                return;
            if (event.data.type === 'ready') {
                rejectIndexBuild = null;
                resolve();
            }
            else if (event.data.type === 'result' && event.data.request === indexRequest)
                receiveIndex(event.data.result as IndexResult);
            else if (event.data.type === 'error') {
                if (rejectIndexBuild) {
                    rejectIndexBuild = null;
                    reject(new Error(event.data.message));
                }
                else
                    notify(event.data.message);
            }
        };
        worker.onerror = () => { if (rejectIndexBuild) {
            rejectIndexBuild = null;
            reject(new Error(tr("构件索引进程中断。")));
        }
        else if (id === loadId)
            notify(tr("构件索引进程中断，请重新打开模型。")); };
        worker.postMessage({ type: 'build', records });
    });
    return { ready };
}
function renderAudit() {
    const categories = $('category-summary');
    categories.replaceChildren();
    const heavy = $('heavy-components');
    heavy.replaceChildren();
    if (!model || !indexResult)
        return;
    const faces = indexResult.categories.reduce((count, category) => count + category.triangles, 0);
    const stats = viewer.getStats();
    $('audit-summary').textContent = tr("当前筛选：{0} 个构件，{1} 个三角面（含重复实例）。渲染数组 {2} MiB，复用实例 {3} 个。", { "0": allFiltered.length.toLocaleString(locale()), "1": faces.toLocaleString(locale()), "2": (stats.renderBufferBytes / 1048576).toFixed(1), "3": stats.instancedPlacements.toLocaleString(locale()) });
    const maximum = Math.max(1, ...indexResult.categories.map(category => category.count));
    for (const category of indexResult.categories) {
        const button = document.createElement('button');
        button.className = 'category-stat';
        button.append(textElement('span', category.name || tr("未分类")), textElement('strong', category.count.toLocaleString(locale())), textElement('small', tr("{0} 面", { "0": category.triangles.toLocaleString(locale()) })));
        const bar = document.createElement('i');
        bar.style.width = `${category.count / maximum * 100}%`;
        button.append(bar);
        button.onclick = () => { $<HTMLSelectElement>('category-filter').value = category.name || UNCLASSIFIED_CATEGORY; filterList(); notify(tr("已按类别筛选：{0}", { "0": category.name || tr("未分类") })); };
        categories.append(button);
    }
    for (const item of indexResult.heavy) {
        const component = model.components[item.index]!;
        const button = document.createElement('button');
        button.className = 'heavy-component';
        button.append(textElement('span', component.name || component.id), textElement('small', tr("{0} 面 · {1}", { "0": item.triangles.toLocaleString(locale()), "1": component.id })));
        button.onclick = () => { select(component.id); viewer.focus(component.id); };
        heavy.append(button);
    }
    if (!indexResult.heavy.length)
        heavy.append(textElement('p', tr("当前筛选没有可统计的三角面。"), 'tool-note'));
}
function refreshSectionInputs(updateInputs = true) {
    const box = viewer.getSectionBox();
    if (updateInputs) for (const [axisIndex, axis] of ['x', 'y', 'z'].entries()) {
        $<HTMLInputElement>(`section-min-${axis}`).value = box ? String(Number(box.min[axisIndex]!.toPrecision(10))) : '';
        $<HTMLInputElement>(`section-max-${axis}`).value = box ? String(Number(box.max[axisIndex]!.toPrecision(10))) : '';
    }
    $<HTMLSelectElement>('section-mode').value=viewer.sectionMode;
    $<HTMLInputElement>('section-invert').checked=viewer.sectionInverted;
    const sliders=$('section-sliders');
    sliders.replaceChildren();
    if (box) for (const [i,axis] of ['x','y','z'].entries()) {
        if(viewer.sectionMode!=='box' && viewer.sectionMode!==axis)continue;
        const bounds=viewer.getWorldBounds();
        for (const face of (viewer.sectionMode==='box'?['min','max']:['min']) as ('min'|'max')[]) {
            const start=Math.min(bounds.min[i]!,box.min[i]!), end=Math.max(bounds.max[i]!,box.max[i]!);
            if(end<=start)continue;
            const field=document.createElement('label'),slider=document.createElement('input');
            slider.type='range'; slider.min=String(start); slider.max=String(end); slider.step='any'; slider.value=String(box[face][i]);
            const label=axis.toUpperCase()+(viewer.sectionMode==='box'?(face==='min'?' −':' +'):'');
            slider.setAttribute('aria-label',label); field.className='tool-field'; field.append(label,slider);
            slider.oninput=()=>{
                const changed=viewer.getSectionBox(); if(!changed)return;
                let value=Number(slider.value);
                if(viewer.sectionMode==='box')value=face==='min'?Math.min(value,changed.max[i]!):Math.max(value,changed.min[i]!);
                changed[face][i]=value; slider.value=String(value);
                $<HTMLInputElement>('section-'+face+'-'+axis).value=String(value);
                viewer.setSectionBox(changed,viewer.sectionMode,viewer.sectionInverted);
            };
            sliders.append(field);
        }
    }
    $('section-status').textContent=box ? tr('剖切已启用') : tr('尚未启用剖切；坐标使用模型原始单位。');

}
function renderMeasurement() {
    const measurement = viewer.getMeasurement();
    const source = $<HTMLSelectElement>('source-unit').value;
    const target = $<HTMLSelectElement>('measurement-unit').value;
    const raw = measurement?.distance;
    const points = measurement?.points ?? [];
    if (viewer.measurementKind === 'angle' && points.length === 3) {
        const [a,b,c] = points;
        const ab=a!.map((v,i)=>v-b![i]!), cb=c!.map((v,i)=>v-b![i]!);
        const lengths=Math.hypot(...ab)*Math.hypot(...cb);
        const dot=ab.reduce((sum,v,i)=>sum+v*cb[i]!,0);
        $('measurement-result').textContent = lengths ? (Math.acos(Math.max(-1,Math.min(1,dot/lengths)))*180/Math.PI).toFixed(2)+'°' : tr('重合点无法定义夹角');
        return;
    }
    if (raw == null || viewer.measurementKind === 'angle') {
        $('measurement-result').textContent = !measuring && !points.length ? tr('尚未测量') : tr('拾取点')+' '+(points.length+1)+' / '+(viewer.measurementKind==='angle'?3:2);
        return;
    }
    const factors: Record<string, number> = { m: 1, mm: 0.001, ft: 0.3048 };
    const factor = source !== 'unknown' && target !== 'model' ? factors[source]! / factors[target]! : 1;
    const unit = target === 'model' || source === 'unknown' ? tr("模型单位") : target;
    const [x,y,z]=points[1]!.map((v,i)=>v-points[0]![i]!) as [number,number,number];
    const fmt=(v:number)=>(v*factor).toLocaleString(locale(),{maximumFractionDigits:6})+' '+unit;
    $('measurement-result').textContent = '3D '+fmt(raw)+' · XY '+fmt(Math.hypot(x,y))+' · ΔZ '+fmt(z)+' · ΔX '+fmt(x)+' · ΔY '+fmt(y);
}
function refreshMeasurementNote() {
    $('measurement-note').textContent = model?.units?.length && model.units.length!=='unknown'
        ? tr('模型长度单位')+' · '+model.units.length : tr('请核对源模型长度单位');
}
function renderFilterOptions() {
    if (!model) return;
    const levels = $<HTMLSelectElement>('level-filter');
    const levelValue = levels.value;
    levels.replaceChildren(new Option(tr('全部楼层'), ''));
    for (const level of model.levels)
        levels.add(new Option(`${level.name} (${level.componentIds.length.toLocaleString(locale())})`, level.name));
    if ([...levels.options].some(option => option.value === levelValue)) levels.value = levelValue;
    const categories = $<HTMLSelectElement>('category-filter');
    const categoryValue = categories.value;
    categories.replaceChildren(new Option(tr('全部类别'), ''));
    const counts = new Map<string, number>();
    for (const component of model.components) counts.set(component.category, (counts.get(component.category) ?? 0) + 1);
    for (const [category, count] of [...counts].sort((a, b) => a[0].localeCompare(b[0], locale())))
        categories.add(new Option(`${category || tr('未分类')} (${count.toLocaleString(locale())})`, category || UNCLASSIFIED_CATEGORY));
    if ([...categories.options].some(option => option.value === categoryValue)) categories.value = categoryValue;
}
function renderViewpoints() {
    if(viewer) refreshDisplay();
    const select = $<HTMLSelectElement>('viewpoint-select');
    const selected = select.value;
    select.replaceChildren();
    for (const view of savedViews)
        select.add(new Option(view.name, view.id));
    if (savedViews.some(view => view.id === selected))
        select.value = selected;
    else if (savedViews.length)
        select.selectedIndex = 0;
    $<HTMLButtonElement>('viewpoint-restore').disabled = !savedViews.length;
    $<HTMLButtonElement>('viewpoint-delete').disabled = !savedViews.length;
    $('viewpoint-note').textContent = savedViews.length ? tr("{0} 个视点保存在本机。将自动恢复相机、选择、显示和剖切。", { "0": savedViews.length }) : tr("尚未保存视点。视点只保存在本机当前应用中。");
}
function saveViewStorage() {
    try {
        localStorage.setItem(viewStorageKey, JSON.stringify(savedViews));
        return true;
    }
    catch {
        notify(tr("视点未保存：本机存储空间不足或不可用。可减少视点数量后重试。"));
        return false;
    }
}
function openTool(tool: NonNullable<typeof activeTool>) {
    showWorkspacePanel('canvas');
    const closing = activeTool === tool && !$('tools-panel').hidden;
    if (closing) {
        closeTools();
        return;
    }
    if (tool !== 'measurement' && measuring) {
        measuring = false;
        viewer.setMeasurementMode(false);
    }
    viewer.setSectionHandles(tool === 'section');
    if (tool !== 'navigation') viewer.setNavigationMode('orbit');
    activeTool = closing ? null : tool;
    $('tools-panel').hidden = closing;
    $('tools-panel').classList.toggle('quantity-panel', tool === 'quantity');
    $('tools-panel').classList.toggle('assistant-panel', tool === 'assistant');
    $('tools-panel').classList.toggle('review-panel', tool === 'review');
    for (const id of toolIds) {
        $(`${id}-controls`).hidden = closing || tool !== id;
        $(`${id}-tool`).setAttribute('aria-pressed', String(!closing && tool === id));
    }
    const titles = { section: tr("剖切盒"), measurement: tr("两点测量"), views: tr("命名视点"), audit: tr("模型统计"), review: tr('模型审核'), quantity: tr('构件量表'), navigation: tr('漫游与飞行'), assistant: tr('模型助手') };
    $('tools-title').textContent = titles[tool];
    if (tool === 'section')
        refreshSectionInputs();
    else if (tool === 'measurement')
        renderMeasurement();
    else if (tool === 'views')
        renderViewpoints();
    else if (tool === 'quantity')
        renderQuantities();
    else if (tool === 'navigation')
        refreshNavigation();
    else if (tool === 'assistant')
        refreshAssistant();
    else if (tool === 'review')
        reviewPanel.refresh();
    else
        renderAudit();
}
function closeTools() {
    viewer?.setSectionHandles(false);
    if (measuring) {
        measuring = false;
        viewer.setMeasurementMode(false);
    }
    $('tools-panel').hidden = true;
    activeTool = null;
    $('tools-panel').classList.remove('quantity-panel');
    $('tools-panel').classList.remove('assistant-panel');
    $('tools-panel').classList.remove('review-panel');
    for (const id of toolIds)
        $(`${id}-tool`).setAttribute('aria-pressed', 'false');
}
async function displayModel(next: BimModel, id: number, staged = false) {
    if (id !== loadId)
        return;
    if (openTimings?.snapshot().loadId !== id) openTimings = new ModelOpenTiming(id, performance.now());
    const loadTimings = openTimings!;
    const publishLoadTimings = () => { $('viewport').dataset.loadTimings = JSON.stringify(loadTimings.snapshot()); };
    loadTimings.beginPresentation();
    // Worker 只传紧凑索引。主线程绑定按需属性访问器，不在交接时展开全部构件的参数。
    bindIndexedProperties(next);
    if (!staged) loadTimings.mark('propertyStoreBound');
    $('load-overlay').classList.remove('model-preview');
    publishLoadTimings();
    setProgress(tr("准备三维场景"), 64);
    try {
        const indexBuild = await prepareIndex(next, id, staged);
        loadTimings.mark('componentIndexDispatched');
        if (id !== loadId)
            return;
        const exportSource = { ...next };
        await Promise.all([viewer.load(next, timings => {
            if (id !== loadId) return;
            loadTimings.viewerChanged(timings);
            if (timings.firstModelDraw !== null) {
                if (loading) {
                    $('load-overlay').classList.add('model-preview');
                    $('load-overlay').classList.toggle('geometry-interactive', staged);
                }
            }
            publishLoadTimings();
        }), indexBuild.ready.then(() => loadTimings.mark('componentIndexReady'))]);
        if (id !== loadId)
            return;
        model = next;
        if (staged && !engineeringPending) indexPreviewSources(next);
        exportModel = Object.assign(exportSource, { indexedProperties: next.indexedProperties, parameterDictionary: next.parameterDictionary });
        if (!staged) {
            componentMap = new Map(next.components.map((c, index) => [c.id, index]));
            selectedId = null;
            selectedIds.clear();
        }
        propertyTab = 'properties';
        collapsedGroups.clear();
        viewStorageKey = modelViewKey(next);
        try {
            savedViews = readSavedViews(localStorage.getItem(viewStorageKey));
        }
        catch {
            savedViews = [];
        }
        const sourceUnit = next.units?.length ?? 'unknown';
        $<HTMLSelectElement>('source-unit').value = sourceUnit;
        viewer.setNavigationUnit(sourceUnit);
        $<HTMLSelectElement>('measurement-unit').value = sourceUnit === 'unknown' ? 'model' : sourceUnit;
        refreshMeasurementNote();
        $('load-error').hidden = true;
        $('component-count').textContent = next.components.length.toLocaleString(locale());
        $<HTMLInputElement>('search').value = '';
        $<HTMLSelectElement>('level-filter').value = '';
        $<HTMLSelectElement>('category-filter').value = '';
        renderFilterOptions();
        showWorkspacePanel('canvas');
        currentModelName = next.name;
        if (embedded) applyBrand();
        $('model-label').textContent = next.name;
        $('model-label').title = next.name;
        loading = false;
        filterList();
        renderProperties();
        updateActions();
        reviewPanel.refresh();
        if (!engineeringPending) {
            loadTimings.mark('fullModelReady');
            window.dispatchEvent(new CustomEvent('bv-model-ready', { detail: { name: next.name, components: next.components.length } }));
        }
        loadTimings.mark('presentationUiReady');
        publishLoadTimings();
        if (next.warnings.length)
            notify(tr("模型已打开，有 {0} 项数据提示，可在右侧模型概览查看。", { "0": next.warnings.length }));
        if (requestedDiffFocus?.load === id) {
            const element = requestedDiffFocus.element;
            requestedDiffFocus = null;
            focusDiffElement(element);
        }
    }
    catch (error) {
        if (id !== loadId)
            return;
        closeModel();
        reportImportError(error instanceof Error ? error.message : tr("三维场景创建失败"));
    }
}
function startArchiveWorker(file: File | ArchiveReference, name: string, id: number, capacity: ModelCapacitySelection, depth = 0) {
    const nextWorker = new Worker(new URL('./model.worker.ts', import.meta.url), { type: 'module' });
    let initialWarningCount = 0;
    const timings = openTimings;
    const workerOrdinal = timings?.dispatchWorker();
    const publishTimings = () => { if (timings && id === loadId) $('viewport').dataset.loadTimings = JSON.stringify(timings.snapshot()); };
    publishTimings();
    worker = nextWorker;
    nextWorker.onmessage = async (event: MessageEvent) => {
        if (id !== loadId)
            return;
        if (event.data.type === 'progress') {
            if (!geometryPreview) setProgress(event.data.phase, event.data.progress * 60);
        } else if (event.data.type === 'geometry') {
            const preview: BimModel = event.data.model;
            engineeringPending = true;
            geometryPreview = preview;
            initialWarningCount = preview.warnings.length;
            componentMap = new Map(preview.components.map((c, index) => [c.id, index]));
            timings?.mark('geometryReceived'); publishTimings();
            void displayModel(preview, id, true);
        } else if (event.data.type === 'selectedProperty') {
            if (priorityProperty?.reference === event.data.reference && priorityProperty) {
                priorityProperty.groups = event.data.groups;
                renderProperties();
            }
        } else if (event.data.type === 'engineering' && geometryPreview) {
            finishGeometryPreview(geometryPreview, event.data, componentMap, initialWarningCount);
            if (exportModel) Object.assign(exportModel, { indexedProperties: geometryPreview.indexedProperties, parameterDictionary: geometryPreview.parameterDictionary });
            engineeringPending = false;
            priorityProperty = null;
            timings?.mark('propertyStoreBound');
            if (workerOrdinal !== undefined) timings?.workerReceived(workerOrdinal, event.data.timings);
            if (model === geometryPreview) {
                indexPreviewSources(model);
                filterList();
                timings?.mark('fullModelReady');
                window.dispatchEvent(new CustomEvent('bv-model-ready', { detail: { name: model.name, components: model.components.length } }));
                renderProperties(); updateActions(); reviewPanel.refresh();
            } else if (selectedId) renderProperties();
            publishTimings(); nextWorker.terminate(); worker = null;
        }
        else if (event.data.type === 'loaded') {
            if (workerOrdinal !== undefined) timings?.workerReceived(workerOrdinal, event.data.timings);
            publishTimings();
            nextWorker.terminate();
            worker = null;
            void displayModel(event.data.model, id);
        }
        else if (event.data.type === 'error') {
            if (workerOrdinal !== undefined) timings?.workerReceived(workerOrdinal, event.data.timings, false);
            timings?.mark('importFailed'); publishTimings();
            nextWorker.terminate();
            worker = null;
            if (geometryPreview) closeModel();
            reportImportError(event.data.message);
        }
        else if (event.data.type === 'choices') {
            try {
                if (workerOrdinal !== undefined) timings?.workerReceived(workerOrdinal, event.data.timings, false);
                timings?.beginChoice();
                let choice: ArchiveChoice | null;
                try { choice = await selectArchive(event.data.choices as ArchiveChoice[]); }
                finally { timings?.endChoice(); publishTimings(); }
                if (id !== loadId)
                    return;
                if (!choice) {
                    closeModel();
                    notify(tr("已取消选择模型"));
                    return;
                }
                if (choice.kind === 'rvt')
                    throw new Error(tr("原始 RVT 尚未支持独立读取，请选择已导出的模型 ZIP。"));
                if (choice.kind === 'directory' || !window.localBim) {
                    nextWorker.postMessage({ type: 'choose', index: choice.index });
                    return;
                }
                if (depth >= 4)
                    throw new Error(tr("ZIP 嵌套超过四层，请先解压外层。"));
                nextWorker.terminate();
                worker = null;
                readingArchive = true;
                timings?.mark('nativeArchiveExtractionStarted');
                setProgress(tr("读取包内模型"), 2);
                const extracted = await window.localBim.openArchiveEntry(file, choice, {
                    maxModelBytes: capacity.resolved.limits.compressedBytes,
                    maxArchiveBytes: Math.max(128 * 1024 ** 3, capacity.resolved.limits.compressedBytes),
                });
                if (id !== loadId)
                    return;
                readingArchive = false;
                timings?.mark('nativeArchiveExtractionFinished'); publishTimings();
                startArchiveWorker(extracted, extracted.name, id, capacity, depth + 1);
            }
            catch (error) {
                if (id !== loadId)
                    return;
                nextWorker.terminate();
                worker = null;
                reportImportError(error instanceof Error ? error.message : tr("包内模型读取失败"));
            }
        }
    };
    nextWorker.onerror = () => {
        if (id !== loadId)
            return;
        nextWorker.terminate();
        worker = null;
        if (geometryPreview) closeModel();
        reportImportError(tr("模型处理进程中断。请检查设备可用内存，或关闭其他程序后重试。"));
    };
    let geometryFirst = true;
    try { geometryFirst = localStorage.getItem('bv.geometryFirst') !== 'off'; } catch { /* Storage may be unavailable in embedded views. */ }
    nextWorker.postMessage({ file, name, geometryFirst, capacity: { settings: capacity.settings, hardware: capacity.hardware } });
}
window.localBim?.onProgress(data => { if (readingArchive && loading)
    setProgress(data.phase, data.progress * 55); });
function startIfcWorker(file: File, id: number) {
    const nextWorker = new Worker(new URL('./ifc.worker.ts', import.meta.url), { type: 'module' });
    worker = nextWorker;
    nextWorker.onmessage = (event: MessageEvent) => {
        if (id !== loadId) return;
        if (event.data.type === 'progress') setProgress(event.data.phase, event.data.progress * 60);
        else if (event.data.type === 'result') {
            nextWorker.terminate(); worker = null;
            void displayModel(event.data.model, id);
        } else if (event.data.type === 'error') {
            nextWorker.terminate(); worker = null; reportImportError(event.data.message);
        }
    };
    nextWorker.onerror = () => {
        if (id !== loadId) return;
        nextWorker.terminate(); worker = null;
        reportImportError('IFC 读取进程中断。请检查文件、浏览器内存与网络，或缩小模型后重试。');
    };
    nextWorker.postMessage({ file, wasmPath: new URL('./wasm/', window.location.href).href });
}
async function openFile(file: File | ArchiveReference, diffElement?: string) {
    const requestedAt = performance.now();
    const capacityRequest = ++capacityRequestSerial;
    if (viewerUnavailable) {
        notify(tr("当前设备无法初始化三维窗口，请启用硬件加速后重试。"));
        return;
    }
    if (file.name.toLowerCase().endsWith('.rvt')) {
        reportImportError(tr("原始 RVT 尚未支持独立读取。请选择已导出的模型 ZIP；查看器不会启动 Revit。"), false);
        return;
    }
    const isIfc = file.name.toLowerCase().endsWith('.ifc');
    if (!file.name.toLowerCase().endsWith('.zip') && !isIfc) {
        reportImportError('请选择 IFC 文件或已导出的 BV ZIP。', false);
        return;
    }
    if (isIfc && (!(file instanceof File) || file.size > 100 * 1024 ** 2)) {
        reportImportError('当前 IFC 入口限 100 MiB。请选取本机 IFC 文件；实际可打开规模取决于模型复杂度和设备内存。', false);
        return;
    }
    let capacity: ModelCapacitySelection;
    try { capacity = await capacityUI.selection(); }
    catch (error) {
        if (capacityRequest === capacityRequestSerial)
            reportImportError(error instanceof Error ? error.message : tr('容量设置无效。'), false);
        return;
    }
    if (capacityRequest !== capacityRequestSerial) return;
    if (file.size > capacity.resolved.limits.compressedBytes) {
        reportImportError(tr('模型文件超过当前容量上限 {0}，可在“容量设置”中调整。', { 0: formatCapacityBytes(capacity.resolved.limits.compressedBytes) }), false);
        return;
    }
    if (!closeModel())
        return;
    const id = ++loadId;
    currentLocalFile = file instanceof File ? file : null;
    if (diffElement !== undefined) requestedDiffFocus = {load:id, element:diffElement};
    openTimings = new ModelOpenTiming(id, requestedAt);
    openTimings.mark('capacityValidated');
    loading = true;
    updateActions();
    setProgress(tr("读取模型目录"), 1);
    try {
        if (isIfc) startIfcWorker(file as File, id);
        else startArchiveWorker(file, file.name, id, capacity);
    }
    catch (error) {
        if (id === loadId)
            reportImportError(error instanceof Error ? error.message : tr("文件读取失败"));
    }
}
function closeModel() {
    requestedDiffFocus = null; currentLocalFile = null;
    geometryPreview = null; engineeringPending = false; priorityProperty = null;
    $('load-overlay').classList.remove('geometry-interactive');
    cloudDownload?.abort();
    cloudDownload = null;
    $('load-overlay').classList.remove('model-preview');
    delete $('viewport').dataset.loadTimings;
    openTimings = null;
    ++capacityRequestSerial;
    vimExport.reset();
    formatExport.reset();
    if (chooseArchive)
        finishArchiveChoice(null);
    $('load-error').hidden = true;
    if (readingArchive) {
        window.localBim?.cancelArchiveRead();
        readingArchive = false;
    }
    ++loadId;
    worker?.terminate();
    worker = null;
    loading = false;
    indexWorker?.terminate();
    indexWorker = null;
    rejectIndexBuild?.(new Error(tr("构件索引加载已取消。")));
    rejectIndexBuild = null;
    if (listRenderFrame)
        cancelAnimationFrame(listRenderFrame);
    listRenderFrame = 0;
    indexResult = null;
    filtering = false;
    treeRows = new Int32Array();
    triangleCounts = new Float64Array();
    collapsedGroups.clear();
    const hadModel = !!model;
    model = null;
    exportModel = null;
    if (hadModel) projectQaBridge.changed();
    componentMap.clear();
    selectedId = null;
    selectedIds.clear();
    allFiltered = [];
    savedViews = [];
    viewStorageKey = '';
    measuring = false;
    $('tools-panel').hidden = true;
    activeTool = null;
    $<HTMLInputElement>('ghost-mode').checked = false;
    quantityPanel.clear();
    reviewPanel.reset();
    for (const tool of toolIds)
        $(`${tool}-tool`).setAttribute('aria-pressed', 'false');
    viewerUnavailable = true;
    viewer?.dispose();
    const available = createViewer();
    $('component-count').textContent = '0';
    $('component-list').replaceChildren(textElement('p', tr("打开模型后，在这里浏览构件和楼层。"), 'panel-empty'));
    $('list-summary').textContent = tr("尚未打开模型");
    $('list-more').hidden = true;
    $('model-label').textContent = tr("未打开模型");
    currentModelName = '';
    if (embedded) applyBrand();
    $('model-stats').textContent = '';
    $('footer-status').textContent = tr("准备就绪");
    renderOverview();
    updateActions();
    if (!available)
        $('footer-status').textContent = tr("无法创建三维窗口");
    return available;
}
function createViewer() {
    try {
        viewer = new ModelViewer($('viewport'), () => { if (!selecting && (model || geometryPreview))
            syncSelection(); }, (phase, progress, placed, total) => {
                setProgress(phase, 64 + progress * 36);
                if (geometryPreview && placed !== undefined && total !== undefined) {
                    $('load-phase').textContent = tr('已加载 {0} / {1} 个几何放置', {
                        '0': placed.toLocaleString(locale()), '1': total.toLocaleString(locale()) });
                }
            });
        viewer.onSelectionChange = () => { if (!selecting && (model || geometryPreview))
            syncSelection(); };
        viewer.onSectionDragEnd=()=>refreshSectionInputs();
        viewer.onSnapMiss=()=>notify(tr('请靠近可见的捕捉目标再拾点'));
        viewer.onMeasurementChange = () => { renderMeasurement(); if (model)
            updateActions(); };
        viewer.onNavigationChange = () => refreshNavigation();
        viewerUnavailable = false;
        updateCanvasLanguage();
        return true;
    }
    catch (error) {
        viewerUnavailable = true;
        $('footer-status').textContent = tr("无法创建三维窗口");
        notify(tr("当前设备无法初始化 WebGL：{0}", { "0": error instanceof Error ? error.message : tr("请检查显卡或浏览器设置") }));
        for (const id of ['open-button', 'welcome-open', 'demo-button'])
            $<HTMLButtonElement>(id).disabled = true;
        return false;
    }
}
createViewer();
async function openLaunchModel() {
    try {
        const file = await window.localBim?.takeLaunchModel();
        if (file) await openFile(file);
    } catch (error) {
        reportImportError(error instanceof Error ? error.message : tr('文件读取失败'), false);
    }
}
window.localBim?.onLaunchModel(() => { void openLaunchModel(); });
void openLaunchModel();
const input = $<HTMLInputElement>('file-input');
const chooseFile = () => { if (!loading)
    input.click(); };
input.onchange = () => { const file = input.files?.[0]; input.value = ''; if (file)
    void openFile(file); };
for (const id of ['open-button', 'welcome-open'])
    $(id).onclick = chooseFile;
window.addEventListener('bim-open-file', chooseFile);
$('demo-button').onclick = () => { if (!closeModel()) return; ++loadId; loading = true; updateActions(); void displayModel(createDemoModel(), loadId); };
$('fit-all').onclick = () => viewer.focus();
$('fit-selection').onclick = () => { if (selectedIds.size)
    viewer.focusSelection(); };
$('hide-selection').onclick = () => { if (selectedIds.size) {
    viewer.setVisible(selectedIds, false);
    syncSelection();
    renderList();
    updateActions();
} };
$('isolate-selection').onclick = () => { if (selectedIds.size) {
    viewer.isolate(selectedIds);
    viewer.focusSelection();
    renderList();
    updateActions();
} };
$('show-all').onclick = () => { viewer.showAll(); renderList(); updateActions(); };
$('clear-selection').onclick = () => select(null);
$('close-model').onclick = closeModel;
$('cancel-load').onclick = () => { closeModel(); notify(tr("加载已取消")); };
$('show-filtered').onclick = () => { viewer.isolate(allFiltered.map((c) => c.id)); renderList(); updateActions(); };
$('more-button').onclick = () => { };
let searchTimer: ReturnType<typeof setTimeout>;
$('search').oninput = () => { clearTimeout(searchTimer); searchTimer = setTimeout(filterList, 120); };
for (const id of ['level-filter', 'category-filter'])
    $(id).onchange = filterList;
$('ghost-mode').onchange = () => viewer.setGhostMode($<HTMLInputElement>('ghost-mode').checked);
for (const tool of toolIds)
    $(`${tool}-tool`).onclick = () => openTool(tool);
$('tools-close').onclick = closeTools;
$('section-selection').onclick = () => {
    if (![...selectedIds].some(id => viewer.getComponentBounds(id) !== null)) {
        notify(tr("当前选择没有可显示几何，请选择三维构件后剖切。"));
        return;
    }
    const padding = Number($<HTMLInputElement>('section-padding').value);
    if (!Number.isFinite(padding) || padding < 0) {
        notify(tr("边距必须为非负有限数值。"));
        return;
    }
    viewer.sectionSelection(padding);
    refreshSectionInputs();
};
$('section-mode').onchange=()=>{
    const mode=$<HTMLSelectElement>('section-mode').value as 'x'|'y'|'z'|'box';
    const box=viewer.getWorldBounds();
    if(mode!=='box'){const i=['x','y','z'].indexOf(mode);box.min[i]=(box.min[i]!+box.max[i]!)/2;}
    viewer.setSectionBox(box,mode,$<HTMLInputElement>('section-invert').checked);
    refreshSectionInputs();
};
$('section-invert').onchange=()=>{viewer.setSectionBox(viewer.getSectionBox()??viewer.getWorldBounds(),viewer.sectionMode,$<HTMLInputElement>('section-invert').checked);refreshSectionInputs();};
$('section-all').onclick = () => { viewer.sectionAll(); refreshSectionInputs(); };
$('section-clear').onclick = () => { viewer.setSectionBox(null); refreshSectionInputs(); };
$('section-apply').onclick = () => {
    const min = ['x', 'y', 'z'].map(axis => Number($<HTMLInputElement>(`section-min-${axis}`).value));
    const max = ['x', 'y', 'z'].map(axis => Number($<HTMLInputElement>(`section-max-${axis}`).value));
    if ([...min, ...max].some(value => !Number.isFinite(value)) || min.some((value, index) => value > max[index]!)) {
        notify(tr("请填写有效边界，各轴最小值不能大于最大值。"));
        return;
    }
    viewer.setSectionBox({ min: min as [
            number,
            number,
            number
        ], max: max as [
            number,
            number,
            number
        ] },viewer.sectionMode,viewer.sectionInverted);
    refreshSectionInputs();
};
function refreshDisplay(){
    const options=viewer.display;
    $('ifc-category-field').hidden=model?.source?.format!=='IFC';
    $<HTMLInputElement>('ifc-category').checked=viewer.categoryFallback;
    $<HTMLSelectElement>('display-mode').value=options.enabled?'presentation':'engineering';
    $<HTMLSelectElement>('display-quality').value=options.quality;
    $<HTMLInputElement>('display-shadows').checked=options.shadows;
    $<HTMLInputElement>('display-ao').checked=options.ao;
    $('display-options').hidden=!options.enabled;
}
$('ifc-category').onchange=()=>viewer.setCategoryFallback($<HTMLInputElement>('ifc-category').checked);
for(const id of ['display-mode','display-quality','display-shadows','display-ao'])$(id).onchange=()=>{
    viewer.setDisplay({enabled:$<HTMLSelectElement>('display-mode').value==='presentation',
        quality:$<HTMLSelectElement>('display-quality').value as 'low'|'medium'|'high',
        shadows:$<HTMLInputElement>('display-shadows').checked,ao:$<HTMLInputElement>('display-ao').checked});
    refreshDisplay();
};
$('measurement-kind').onchange=()=>{viewer.measurementKind=$<HTMLSelectElement>('measurement-kind').value as 'distance'|'angle';viewer.clearMeasurement();renderMeasurement();};
$('measurement-snap').onchange=()=>{viewer.measurementSnap=$<HTMLSelectElement>('measurement-snap').value as 'surface'|'vertex'|'edge';};
$('measurement-start').onclick = () => { measuring = true; viewer.clearMeasurement(); viewer.setMeasurementMode(true); renderMeasurement(); };
$('measurement-stop').onclick = () => { measuring = false; viewer.setMeasurementMode(false); renderMeasurement(); };
$('measurement-clear').onclick = () => { viewer.clearMeasurement(); renderMeasurement(); };
for (const id of ['source-unit', 'measurement-unit'])
    $(id).onchange = () => {
        if (id === 'source-unit') viewer.setNavigationUnit($<HTMLSelectElement>('source-unit').value as 'm' | 'mm' | 'ft' | 'unknown');
        renderMeasurement(); refreshNavigation();
    };
$('navigation-unit').onchange = () => {
    const unit = $<HTMLSelectElement>('navigation-unit').value as 'm' | 'mm' | 'ft' | 'unknown';
    $<HTMLSelectElement>('source-unit').value = unit;
    viewer.setNavigationUnit(unit); renderMeasurement(); refreshNavigation();
};
$('navigation-mode').onchange = () => {
    if (measuring) { measuring = false; viewer.setMeasurementMode(false); renderMeasurement(); }
    const selectedMode = $<HTMLSelectElement>('navigation-mode').value;
    thirdPersonWalk = selectedMode === 'third';
    viewer.setWalkPerspective(!thirdPersonWalk);
    viewer.setNavigationMode(thirdPersonWalk ? 'walk' : selectedMode as 'orbit' | 'walk' | 'fly');
    refreshNavigation();
};
$('navigation-exit').onclick = () => { viewer.setNavigationMode('orbit'); refreshNavigation(); };
$('navigation-place').onclick = () => { viewer.resetWalkPlacement(); refreshNavigation(); };
$('navigation-speed').onchange = () => {
    const speed = Number($<HTMLInputElement>('navigation-speed').value);
    if (!Number.isFinite(speed) || speed < 0.1 || speed > 10) { notify(tr('移动速度需在 0.1 至 10 m/s 之间。')); refreshNavigation(); return; }
    viewer.setNavigationSpeed(speed); refreshNavigation();
};
$('navigation-height').onchange = () => {
    const height = Number($<HTMLInputElement>('navigation-height').value);
    if (!Number.isFinite(height) || height < 0.8 || height > 2.2) { notify(tr('步行眼高需在 0.8 至 2.2 m 之间。')); refreshNavigation(); return; }
    viewer.setNavigationEyeHeight(height); refreshNavigation();
};
$('viewpoint-save').onclick = () => {
    if (!model)
        return;
    if (savedViews.length >= 20) {
        notify(tr("每个模型最多保存 20 个视点，请先删除不需要的视点。"));
        return;
    }
    const name = $<HTMLInputElement>('viewpoint-name').value.trim() || tr("视点 {0}", { "0": savedViews.length + 1 });
    const saved = compactView(name, viewer.captureView(), model.components.map(component => component.id));
    savedViews.push(saved);
    if (!saveViewStorage())
        savedViews.pop();
    renderViewpoints();
    $<HTMLSelectElement>('viewpoint-select').value = saved.id;
};
$('viewpoint-restore').onclick = () => {
    if (!model)
        return;
    const saved = savedViews.find(view => view.id === $<HTMLSelectElement>('viewpoint-select').value);
    if (!saved)
        return;
    try {
        viewer.restoreView(expandView(saved, model.components.map(component => component.id)));
    }
    catch (error) {
        notify(error instanceof Error ? error.message : tr("视点无法恢复。"));
        return;
    }
    refreshDisplay();
    $<HTMLInputElement>('ghost-mode').checked = saved.view.ghostMode;
    syncSelection();
    renderList();
    refreshSectionInputs();
    notify(tr("已恢复视点：{0}", { "0": saved.name }));
};
$('viewpoint-delete').onclick = () => {
    const id = $<HTMLSelectElement>('viewpoint-select').value;
    const previous = savedViews;
    savedViews = savedViews.filter(view => view.id !== id);
    if (!saveViewStorage())
        savedViews = previous;
    renderViewpoints();
};
const help = $<HTMLDialogElement>('help-dialog');
$('help-button').onclick = () => help.showModal();
$('close-help').onclick = () => help.close();
help.addEventListener('click', (event) => { if (event.target === help)
    help.close(); });
let dragDepth = 0;
window.addEventListener('dragenter', (event) => { if (event.dataTransfer?.types.includes('Files')) {
    event.preventDefault();
    dragDepth++;
    $('drop-overlay').hidden = false;
} });
window.addEventListener('dragleave', () => { dragDepth = Math.max(0, dragDepth - 1); if (!dragDepth)
    $('drop-overlay').hidden = true; });
window.addEventListener('dragover', (event) => { if (event.dataTransfer?.types.includes('Files'))
    event.preventDefault(); });
window.addEventListener('drop', (event) => { event.preventDefault(); dragDepth = 0; $('drop-overlay').hidden = true; const file = event.dataTransfer?.files[0]; if (file)
    void openFile(file); });
window.addEventListener('keydown', (event) => {
    if (event.defaultPrevented) return;
    if (viewerUnavailable)
        return;
    if (document.querySelector('dialog[open]') || (event.target instanceof HTMLElement && event.target.closest('input,select,textarea,[contenteditable="true"]')) || event.ctrlKey || event.metaKey || event.altKey)
        return;
    if (loading)
        return;
    if (event.key === 'Escape') {
        if (viewer.getNavigationState().mode !== 'orbit') { viewer.setNavigationMode('orbit'); refreshNavigation(); return; }
        if (measuring) {
            measuring = false;
            viewer.setMeasurementMode(false);
            renderMeasurement();
        }
        else
            select(null);
    }
    else if (model && event.key === 'Home') {
        event.preventDefault();
        viewer.focus();
    }
    else if (selectedId && event.key.toLowerCase() === 'f')
        viewer.focusSelection();
    else if (selectedId && event.key.toLowerCase() === 'h')
        $('hide-selection').click();
    else if (selectedId && event.key.toLowerCase() === 'i')
        $('isolate-selection').click();
});
window.addEventListener('beforeunload', () => { vimExport.reset(); formatExport.reset(); worker?.terminate(); indexWorker?.terminate(); toolbarResizeObserver.disconnect(); assistantPanel.destroy(); viewer?.dispose(); });

function updateCanvasLanguage() {
    $('viewport').querySelector('canvas')?.setAttribute('aria-label', tr('三维模型，拖动旋转，滚轮缩放，单击选择构件'));
}
/** Update labels in place without recreating the renderer or changing model state. */
function applyBrand() {
    const presentation = brandPresentation(getLanguage());
    $('brand-name').textContent = embedded ? currentModelName || tr('本机模型') : presentation.name;
    $('brand-subtitle').textContent = embedded ? '' : presentation.subtitle;
    if (embedded) $('brand-name').title = currentModelName;
    $('company-attribution').textContent = presentation.copyright;
    $('version-label').textContent = tr('预览版 {0}', { '0': brand.version });
    $('brand-license-heading').textContent = presentation.licenseHeading;
    $('brand-attribution').textContent = presentation.copyright;
    $('brand-license-summary').textContent = presentation.licenseSummary;
    document.title = presentation.title;
}

function renderWelcome() {
    const [title, description] = ({
        model: ['模型查看与审核', '拖入 IFC 或 BV ZIP，浏览三维构件、核对工程量和审核模型。'],
        quantity: ['工程算量', '选择 IFC 或 BV ZIP，打开后可在构件量表中按楼层或类别核对工程量。'],
        review: ['模型审核', '选择 IFC 或 BV ZIP，打开后可运行审核规则并定位有问题的构件。'],
    } as const)[welcomeMode];
    $('welcome-title').textContent = tr(title);
    $('welcome-description').textContent = tr(description);
}

function applyLanguage() {
    const language = getLanguage();
    document.documentElement.lang = language === 'en' ? 'en' : 'zh-CN';
    applyStaticTranslations();
    vimExport.refresh();
    formatExport.refresh();
    $('language-toggle').textContent = language === 'en' ? '中文' : 'English';
    applyBrand();
    renderWelcome();
    updateCanvasLanguage();
    refreshArchiveLabels();
    const properties = $('properties');
    const scrollTop = properties.scrollTop;
    const expandedGroups = [...properties.querySelectorAll<HTMLDetailsElement>('details')].map(group => group.open);
    renderProperties();
    [...properties.querySelectorAll<HTMLDetailsElement>('details')].forEach((group, index) => { if (expandedGroups[index] !== undefined) group.open = expandedGroups[index]!; });
    properties.scrollTop = scrollTop;
    if (model) {
        $('component-count').textContent = model.components.length.toLocaleString(locale());
        renderFilterOptions();
        $('list-summary').textContent = filtering ? tr('正在筛选…') : tr('{0} 个构件', { '0': allFiltered.length.toLocaleString(locale()) });
        $('show-filtered').setAttribute('aria-label', tr('隔离筛选得到的 {0} 个构件', { '0': allFiltered.length }));
        renderList();
        renderAudit();
        renderQuantities();
    } else {
        $('list-summary').textContent = tr('尚未打开模型');
        $('component-list').replaceChildren(textElement('p', tr('打开模型后，在这里浏览构件和楼层。'), 'panel-empty'));
        $<HTMLSelectElement>('level-filter').replaceChildren(new Option(tr('全部楼层'), ''));
        $<HTMLSelectElement>('category-filter').replaceChildren(new Option(tr('全部类别'), ''));
        $('model-label').textContent = tr('未打开模型');
        $('footer-status').textContent = tr(viewerUnavailable ? '无法创建三维窗口' : '准备就绪');
    }
    renderViewpoints();
    refreshMeasurementNote();
    if (!viewerUnavailable) {
        refreshSectionInputs(false);
        renderMeasurement();
    }
    if (activeTool) {
        const titles = { section: '剖切盒', measurement: '两点测量', views: '命名视点', audit: '模型统计', review: '模型审核', quantity: '构件量表', navigation: '漫游与飞行', assistant: '模型助手' };
        $('tools-title').textContent = tr(titles[activeTool]);
    }
    $('load-phase').textContent = translatedProgress(currentPhase);
    if (!$('toast').hidden) $('toast').textContent = translatedMessage(lastToastMessage);
    if (!$('load-error').hidden) $('load-error-message').textContent = translatedMessage(lastImportError, true);
    updateActions();
    window.dispatchEvent(new CustomEvent('bright-language-changed', { detail: { language } }));
}
window.addEventListener('storage',event=>{
    if(event.key==='bright-vision.language'&&(event.newValue==='en'||event.newValue==='zh')&&event.newValue!==getLanguage()){
        setLanguage(event.newValue);applyLanguage();
    }
});
$('language-toggle').onclick = () => {
    setLanguage(getLanguage() === 'en' ? 'zh' : 'en');
    applyLanguage();
    void window.desktopApp?.setLanguage(getLanguage()).catch(() => { /* The web UI remains usable if native preferences are unavailable. */ });
};
applyLanguage();
if (new URLSearchParams(location.search).get('tool') === 'diff') void openVersionDiff();
void window.desktopApp?.setLanguage(getLanguage()).catch(() => { /* Synchronize a persisted web preference with the native menu when available. */ });

// Explicit site-only entry point. Desktop and ordinary local-file pages retain
// their existing behavior, even if a caller supplies modelId/URL fragments.
async function openSiteModel() {
    let id: string | null;
    try { id = cloudModelFromLocation(window.location, !!window.localBim); }
    catch (error) { reportImportError(error instanceof Error ? error.message : '模型链接无效。'); return; }
    if (viewerUnavailable) return;
    const entry = workbenchEntry(window.location, !!window.localBim);
    const tool = entry.tool;
    if (!id && !entry.demo && (tool === 'quantity' || tool === 'review')) {
        welcomeMode = tool;
        renderWelcome();
    }
    if (tool) selectWorkflow(tool === 'export' ? 'export' : 'checking');
    if (tool) window.addEventListener('bv-model-ready', () => {
        welcomeMode = 'model';
        renderWelcome();
        if (tool === 'export') $<HTMLButtonElement>('format-export-button').click();
        else if (activeTool !== tool) openTool(tool);
    }, { once: true });
    if (!id) {
        if (entry.demo) $<HTMLButtonElement>('demo-button').click();
        else if (tool === 'export') $<HTMLButtonElement>('revit-button').click();
        return;
    }
    const controller = new AbortController();
    cloudDownload = controller; loading = true; updateActions();
    setProgress('下载模型到本机', 0);
    try {
        const file = await downloadCloudModel(id, { signal: controller.signal,
            storageOrigin: document.querySelector<HTMLMetaElement>('meta[name="bv-storage-origin"]')?.content ?? '',
            onProgress: (received, total) => { if (cloudDownload === controller) setProgress('下载模型到本机', received / total * 100); },
        });
        if (cloudDownload !== controller || controller.signal.aborted) return;
        cloudDownload = null; loading = false;
        await openFile(file);
    } catch (error) {
        if (!controller.signal.aborted && cloudDownload === controller)
            reportImportError(error instanceof Error ? error.message : '模型下载失败，请重试。');
    } finally {
        if (cloudDownload === controller) { cloudDownload = null; loading = false; updateActions(); }
    }
}
window.addEventListener('pagehide', () => cloudDownload?.abort());
function showRequestedReview() {
    selectWorkflow('checking');
    if (activeTool !== 'review' || $('tools-panel').hidden) openTool('review');
    else showWorkspacePanel('canvas');
}
window.addEventListener('message', event => {
    if (event.data?.type !== 'bv:open-review' || event.source !== window.parent || event.origin !== location.origin || !workbenchParentPath()) return;
    selectWorkflow('checking');
    if (!model) {
        welcomeMode = 'review';
        renderWelcome();
        window.addEventListener('bv-model-ready', showRequestedReview, {once:true});
        return;
    }
    showRequestedReview();
});
void openSiteModel();
