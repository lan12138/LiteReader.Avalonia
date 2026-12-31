import { Compartment, EditorState } from "@codemirror/state";
import { EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter,
  drawSelection, highlightSpecialChars, rectangularSelection } from "@codemirror/view";
import { history, historyKeymap, defaultKeymap, undo, redo, undoDepth, redoDepth, indentWithTab } from "@codemirror/commands";
import { search, searchKeymap, openSearchPanel, highlightSelectionMatches } from "@codemirror/search";
import { bracketMatching, indentOnInput, syntaxHighlighting, defaultHighlightStyle, StreamLanguage } from "@codemirror/language";
import { closeBrackets, closeBracketsKeymap } from "@codemirror/autocomplete";
import { oneDark } from "@codemirror/theme-one-dark";
import { sql } from "@codemirror/lang-sql";
import { python } from "@codemirror/lang-python";
import { json } from "@codemirror/lang-json";
import { javascript } from "@codemirror/lang-javascript";
import { markdown } from "@codemirror/lang-markdown";
import { xml } from "@codemirror/lang-xml";
import { html } from "@codemirror/lang-html";
import { csharp, java, cpp } from "@codemirror/legacy-modes/mode/clike";
import { installComparison } from "./compare.js";
import { handleCallback, nasBrowser } from "./folders.js";

const $ = (id) => document.getElementById(id);
const button = (name) => document.querySelector('[data-act="' + name + '"]');
const paths = {
  plus: "M5 12h14M12 5v14",
  upload: "M12 16V3M7 8l5-5 5 5M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4",
  download: "M12 3v13M7 11l5 5 5-5M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4",
  refresh: "M3 11a9 9 0 0 1 15-6l3 3m0-5v5h-5M21 13a9 9 0 0 1-15 6l-3-3m0 5v-5h5",
  lock: "M5 10h14v11H5zM8 10V7a4 4 0 0 1 8 0v3M12 14v3",
  panel: "M3 3h18v18H3zM9 3v18",
  sun: "M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM12 2v2m0 16v2M2 12h2m16 0h2M5 5l1 1m12 12 1 1M5 19l1-1M18 6l1-1",
  moon: "M21 14a9 9 0 0 1-11-11 9.2 9.2 0 1 0 11 11Z",
  undo: "M9 5 3 11l6 6M4 11h10q7 0 7 8",
  redo: "m15 5 6 6-6 6m5-6H10q-7 0-7 8",
  search: "M17 10A7 7 0 1 1 3 10a7 7 0 0 1 14 0Zm-2 5 6 6",
  wrap: "M3 5h18M3 11h14a4 4 0 1 1 0 8h-4m2-3-3 3 3 3M3 19h4",
  copy: "M9 8h12v13H9zM15 5V3H3v12h3",
  save: "M4 3h13l4 4v14H3V3h1m3 0v6h10V3M7 21v-7h10v7",
  close: "M6 6l12 12M18 6 6 18",
  file: "M5 2h9l5 5v15H5zM14 2v6h5M9 12h6M9 16h5",
  folder: "M3 5h7l2 2h9v13H3zM3 10h18",
  folderPlus: "M3 5h7l2 2h9v13H3zM12 10v7M8.5 13.5h7",
  up: "m6 15 6-6 6 6",
  down: "m6 9 6 6 6-6",
  compare: "M3 4h7v16H3zM14 4h7v16h-7zM5 9h3M16 13h3",
  swap: "M3 7h18l-4-4M21 17H3l4 4",
  code: "m8 6-6 6 6 6m8-12 6 6-6 6M14 3l-4 18",
};
function icon(key) {
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(svg.namespaceURI, "path");
  path.setAttribute("d", paths[key]);
  svg.append(path);
  return svg;
}
for (const el of document.querySelectorAll("[data-icon]")) el.prepend(icon(el.dataset.icon));
const mobile = matchMedia("(max-width: 780px)");
const fold = (yes) => document.body.classList.toggle("folded", yes);
fold(mobile.matches);
mobile.addEventListener("change", () => fold(mobile.matches));
const docs = [], color = new Compartment(), wrapping = new Compartment();
let active, names = [], busy = false;
let light = localStorage.getItem("lr.light") === "true";
let wrap = localStorage.getItem("lr.wrap") === "true";
const lang = (name) => name.split(".").pop().toLowerCase();
const code = (name) => /\.(cs|js|jsx|tsx?|py|java|cpp|h|c|sql|xml|json|html|css|axaml)$/i.test(name);
function parser(name) {
  switch (lang(name)) {
    case "sql": case "ddl": case "dml": return sql();
    case "py": case "pyw": case "pyi": return python();
    case "md": case "markdown": return markdown();
    case "json": case "jsonc": return json();
    case "ts": case "tsx": case "js": case "jsx": case "mjs":
      return javascript({typescript:lang(name).startsWith("ts"), jsx:name.endsWith("x")});
    case "xml": case "axaml": case "csproj": case "xaml": case "svg": return xml();
    case "html": case "htm": return html();
    case "cs": return StreamLanguage.define(csharp);
    case "java": return StreamLanguage.define(java);
    case "c": case "cpp": case "cc": case "hpp": case "h": return StreamLanguage.define(cpp);
    default: return [];
  }
}
const phrases = {Find:"查找", Replace:"替换", next:"下一个", previous:"上一个", all:"全选",
  "match case":"区分大小写", regexp:"正则", "by word":"整词", replace:"替换",
  "replace all":"全部替换", close:"关闭", "Go to line":"跳转到行", go:"跳转", "No results":"未找到"};
const view = new EditorView({parent:$("editor")});
function onUpdate(update) {
  if (!active || (!update.docChanged && !update.selectionSet)) return;
  if (update.docChanged) {
    const dirty = !update.state.doc.eq(active.saved);
    if (active.dirty !== dirty) {
      active.dirty = dirty;
      active.tab.classList.toggle("dirty", dirty);
      showStatus();
    }
  }
  coordinates();
}
function createState(file) {
  return EditorState.create({doc:file.text, extensions:[
    EditorState.readOnly.of(file.writable === false),EditorView.editable.of(file.writable !== false),
    lineNumbers(), history(), drawSelection(), rectangularSelection(), highlightActiveLine(),
    highlightActiveLineGutter(), highlightSpecialChars(), EditorState.phrases.of(phrases),
    color.of(light ? [] : oneDark), wrapping.of(wrap ? EditorView.lineWrapping : []),
    syntaxHighlighting(defaultHighlightStyle, {fallback:true}), parser(file.name),
    ...(code(file.name) ? [bracketMatching(), indentOnInput(), closeBrackets()] : []),
    search({top:true}), highlightSelectionMatches(), EditorView.updateListener.of(onUpdate),
    EditorView.contentAttributes.of({"aria-label":"文档内容",tabindex:"0",spellcheck:"false"}),
    keymap.of([...closeBracketsKeymap, ...defaultKeymap, ...searchKeymap, ...historyKeymap, indentWithTab])
  ]});
}
function report(message, warning = false) {
  $("state").textContent = message;
  $("state").title = message;
  $("state").classList.toggle("warning", warning);
}
function coordinates() {
  const {doc, selection} = view.state;
  const i = selection.main.head, line = doc.lineAt(i);
  $("position").textContent = active ? "行 " + line.number + "，列 " + (i - line.from + 1) : "";
  button("undo").disabled = !undoDepth(view.state);
  button("redo").disabled = !redoDepth(view.state);
}
function showStatus() {
  button("save").disabled = active?.writable === false;
  report(!active ? "就绪" : active.writable === false ? "只读 · 可另存为" :
    active.dirty || !active.revision ? "尚未保存" : "已保存到 NAS");
  $("linebreak").textContent = active?.eol || "";
  $("encoding").textContent = active ? active.encoding + (active.bom ? " BOM" : "") : "";
  $("language").textContent = active ? (active.language || "纯文本") : "";
  coordinates();
}
function preferences() {
  document.documentElement.classList.toggle("light", light);
  button("theme").replaceChildren(icon(light ? "moon" : "sun"));
  button("wrap").setAttribute("aria-pressed", String(wrap));
  if (active) view.dispatch({effects:[color.reconfigure(light ? [] : oneDark),
    wrapping.reconfigure(wrap ? EditorView.lineWrapping : [])]});
}
function ask(title, message, ok = "确定", filename = null, discard = false) {
  return new Promise((resolve) => {
    const d = $("prompt"), input = $("filename");
    $("heading").textContent = title;
    $("question").textContent = message;
    $("confirm").textContent = ok;
    $("discard").hidden = !discard;
    $("cancel").hidden = !ok;
    $("confirm").hidden = !ok;
    if (!ok) { $("cancel").textContent = "知道了"; $("cancel").hidden = false; }
    else $("cancel").textContent = "取消";
    input.hidden = filename === null;
    input.value = filename ?? "";
    input.required = !input.hidden;
    $("cancel").onclick = () => d.close("cancel");
    $("discard").onclick = () => d.close("discard");
    d.returnValue = "cancel";
    d.onclose = () => resolve(d.returnValue === "ok" && filename !== null ? input.value.trim() :
      d.returnValue === "ok" ? true : d.returnValue === "discard" ? "discard" : false);
    d.showModal();
    if (!input.hidden) {
      input.focus();
      input.setSelectionRange(0, input.value.lastIndexOf(".") > 0 ? input.value.lastIndexOf(".") : input.value.length);
    }
    else if (ok) $("confirm").focus();
  });
}
async function safe(task) {
  if (busy || $("compare").open) return;
  busy = true;
  try { await task(); }
  catch (error) {
    report(error.message, true);
    await ask("操作未完成", error.message, null);
  } finally { busy = false; }
}
async function request(api, name, body, revision = "", convert = false, extra = {}) {
  const params = new URLSearchParams(extra);
  if (name) params.set("name", name);
  if (convert) params.set("utf8","1");
  const response = await fetch("/app/litereader/api/" + api + "?" + params, {
    method:body === undefined ? "GET" : "POST", body, credentials:"same-origin",
    headers:{"X-LiteReader":"1","X-Revision":revision}, redirect:"error"
  });
  const download = api.endsWith("download");
  if (response.ok && download && response.headers.get("Content-Type")?.startsWith("application/octet-stream"))
    return response.blob();
  const data = await response.json().catch(() => null);
  if (!response.ok || !data || typeof data !== "object" || data.error || download) {
    const err = new Error(data?.error || (response.status === 401 || response.ok ?
      "飞牛会话已过期，请重新登录。" : "无法连接 LiteReader，请刷新页面重试。"));
    err.status = response.status;
    throw err;
  }
  return data;
}
function fileButton(name, handler, symbol) {
  const b = document.createElement("button");
  const label = document.createElement("span");
  b.title = label.textContent = name;
  b.append(icon(symbol || (code(name) ? "code" : "file")), label);
  b.onclick = () => safe(handler);
  return b;
}
function privateList() {
  $("files").replaceChildren();
  for (const name of names) {
    const item = fileButton(name, () => open(name));
    item.classList.toggle("current", !active?.path && active?.name === name && !!active.revision);
    $("files").append(item);
  }
  if (!names.length) {
    const small = document.createElement("small");
    small.textContent = "还没有保存的文档";
    $("files").append(small);
  }
}
function title(file) {
  if (!docs.some(d => d !== file && d.name === file.name)) return file.name;
  return file.name + " · " + (file.path ? file.path.slice(0,file.path.lastIndexOf("/")) : "我的文档");
}
function labelTabs() {
  for (const d of docs) {
    const b = d.tab.firstChild;
    b.querySelector("span").textContent = title(d);
    b.title = (d.path || "我的文档 / " + d.name) + (d.writable === false ? "（只读）" : "");
  }
}
const compare = installComparison({docs,view,active:()=>active,light:()=>light,parser,icon,
  ready:()=>!busy,run:safe,title,report});
const folders = nasBrowser({request,button,icon,fileButton,active:()=>active,open:openNas,run:safe,
  fold,privateList,report});
async function refresh() {
  const data = await request("files");
  names = data.files;
  $("version").textContent = data.version ? "v" + data.version : "fnOS";
  await folders.refresh();
  folders.render();
}
function select(file) {
  if (active && active !== file) {
    active.state = view.state;
    active.scroll = [view.scrollDOM.scrollLeft, view.scrollDOM.scrollTop];
  }
  const changed = file !== active;
  active = file;
  $("tools").hidden = $("editor").hidden = !active;
  $("welcome").hidden = !!active;
  for (const d of docs) d.tab.classList.toggle("active", d === active);
  if (changed) {
    view.setState(file?.state || EditorState.create());
    preferences();
    view.scrollDOM.scrollTo(...(file?.scroll || [0,0]));
  }
  if (active) {
    active.tab.scrollIntoView({block:"nearest",inline:"nearest"});
    view.focus();
  }
  if (mobile.matches) fold(true);
  folders.render();
  showStatus();
}
function add(file) {
  const state = createState(file);
  const tab = document.createElement("div");
  tab.className = "tab";
  const d = {...file, state, tab, saved:state.doc, dirty:false};
  delete d.text;
  const closeBtn = document.createElement("button");
  closeBtn.title = "关闭 " + file.name;
  closeBtn.setAttribute("aria-label",closeBtn.title);
  closeBtn.append(icon("close"));
  closeBtn.onclick = () => safe(() => close(d));
  tab.append(fileButton(file.name, () => select(d), file.writable === false ? "lock" : null), closeBtn);
  compare.attach(d);
  $("tabs").append(tab);
  docs.push(d);
  labelTabs();
  select(d);
}
async function open(name) {
  const d = docs.find(f => !f.path && f.name === name);
  if (d) select(d);
  else add(await request("document", name));
}
async function openNas(path, entry = false) {
  const d = docs.find(f => f.path === path);
  // 单文件入口仅只读。后来为所在目录授权时，允许在目录里重新点选以获得实际写权限。
  if (d && (d.dirty || d.writable || entry)) { select(d); return; }
  const file = await request("nas/file",path,undefined,"",false,entry ? {entry:1} : {});
  if (d) {
    const state = createState(file);
    const {text:_, ...info} = file;
    Object.assign(d,info,{entry,state,saved:state.doc,scroll:[0,0]});
    d.tab.firstChild.firstChild.replaceWith(icon(d.writable ? (code(d.name) ? "code" : "file") : "lock"));
    if (active === d) view.setState(state);
    labelTabs();
    select(d);
    return;
  }
  add({...file,entry});
}
function checkName(name) {
  if (!name || name.startsWith(".") || /[\\/:\x00-\x1f]/.test(name) || new TextEncoder().encode(name).length > 240)
    throw new Error("请输入有效的文件名，不要使用路径、控制字符或以点开头。");
  if (names.includes(name) || docs.some(d => !d.path && d.name === name)) throw new Error("已存在同名文档，请更换文件名。");
}
async function newFile() {
  let i = 1, name = "未命名.txt";
  while (names.includes(name) || docs.some(d => d.name === name)) name = "未命名 " + ++i + ".txt";
  const value = await ask("新建文档", "按扩展名识别语言，保存后存放在你的私有目录。", "新建", name);
  if (value === false) return;
  checkName(value);
  add({name:value, text:"", encoding:"UTF-8", eol:"LF", language:lang(value).toUpperCase(), revision:""});
}
async function close(file) {
  if (file.dirty) {
    select(file);
    const choice = await ask("保存更改？", file.name + " 仍有未保存的内容。", "保存", null, true);
    if (!choice || (choice === true && !(await save(false)))) return;
  }
  const index = docs.indexOf(file);
  compare.hide();
  docs.splice(index,1);
  file.tab.remove();
  labelTabs();
  if (active === file) select(docs[Math.min(index, docs.length - 1)]);
}
async function save(asCopy) {
  const item = active;
  if (!item || (!asCopy && item.writable === false)) return false;
  let name = item.name;
  if (asCopy) {
    const dot = name.lastIndexOf(".");
    const suggested = dot > 0 ? name.slice(0,dot) + " 副本" + name.slice(dot) : name + " 副本";
    name = await ask("另存为", "副本将以 UTF-8 保存到“我的文档”，原文件保持不变。", "保存", suggested);
    if (name === false) return false;
    checkName(name);
  } else if (!item.dirty && item.revision) return true;
  const external = !asCopy && !!item.path;
  if (external && !item.confirmed && !(await ask("保存到原文件？",item.path,"保存"))) return false;
  const snapshot = view.state.doc;
  const text = snapshot.sliceString(0, snapshot.length, item.eol === "CRLF" ? "\r\n" : "\n");
  if (!asCopy && item.mixed && !(await ask("统一换行符？", "当前文件有多种换行符，保存时将统一为 " + item.eol + "。", "保存"))) return false;
  let data;
  const body = new TextEncoder().encode(text);
  const api = external ? "nas/save" : "save", target = external ? item.path : name;
  try { data = await request(api, target, body, asCopy ? "" : item.revision); }
  catch (e) {
    if (e.status !== 422) throw e;
    if (!(await ask("编码转换", e.message, "转存为 UTF-8"))) return false;
    data = await request(api, target, body, item.revision, true);
  }
  if (!external) names = [name, ...names.filter(n => n !== name)];
  if (asCopy) add(data);
  else {
    const {text:_, ...info} = data;
    Object.assign(item, info);
    item.confirmed = true;
    item.saved = snapshot;
    item.dirty = !view.state.doc.eq(snapshot);
    item.tab.classList.toggle("dirty", item.dirty);
    folders.render();
    showStatus();
  }
  return !item.dirty;
}
async function download() {
  if (!active) return;
  if ((!active.revision || active.dirty) && (!(await ask("下载文档", "先保存当前更改，以原编码下载到电脑。", "保存并下载")) || !(await save(false)))) return;
  const url = URL.createObjectURL(await request(active.path ? "nas/download" : "download",
    active.path || active.name,undefined,"",false,active.entry ? {entry:1} : {}));
  const link = document.createElement("a");
  link.href = url;
  link.download = active.name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 60000);
}
async function upload(files) {
  for (const file of files) {
    if (file.size > 8 * 1024 * 1024) throw new Error(file.name + " 超过 8 MiB。");
    let name = file.name;
    if (names.includes(name) || docs.some(d => !d.path && d.name === name))
      name = await ask("已有同名文件", "请更改文件名后再导入。", "导入", name);
    if (name === false) continue;
    checkName(name);
    const imported = await request("import",name,file);
    names.unshift(name);
    add(imported);
  }
}
const actions = {
  nas:folders.show, private:folders.private, authorize:folders.authorize, up:folders.up,
  new:newFile, import:() => $("upload").click(), save:() => save(false), saveas:() => save(true),
  download, refresh, sidebar:() => document.body.classList.toggle("folded"),
  undo:() => {undo(view);view.focus();}, redo:() => {redo(view);view.focus();},
  find:() => openSearchPanel(view),
  theme:() => {light = !light; localStorage.setItem("lr.light", light); preferences();},
  wrap:() => {wrap = !wrap; localStorage.setItem("lr.wrap", wrap); preferences();}
};
for (const btn of document.querySelectorAll("[data-act]")) btn.onclick = () => safe(actions[btn.dataset.act]);
$("upload").onchange = () => {
  const files = [...$("upload").files];
  $("upload").value = "";
  safe(() => upload(files));
};
window.addEventListener("keydown", (e) => {
  if ($("prompt").open || $("compare").open || e.isComposing || !$("context").hidden) return;
  if (e.key === "Escape" && mobile.matches) fold(true);
  if ((!e.ctrlKey && !e.metaKey) || e.altKey) return;
  const action = {s:e.shiftKey ? "saveas" : "save",o:"import",f:"find"}[e.key.toLowerCase()];
  if (!action || (!active && action !== "import")) return;
  e.preventDefault();
  e.stopPropagation();
  safe(actions[action]);
}, true);
window.addEventListener("dragover", e => {
  if (!e.dataTransfer.types.includes("Files")) return;
  e.preventDefault();
  $("drop").hidden = busy || $("compare").open;
});
window.addEventListener("dragleave", e => { if (!e.relatedTarget) $("drop").hidden = true; });
window.addEventListener("drop", e => {
  e.preventDefault();
  $("drop").hidden = true;
  const files = [...e.dataTransfer.files];
  safe(() => upload(files));
});
window.addEventListener("beforeunload", e => {
  if (docs.some(d => d.dirty)) { e.preventDefault(); e.returnValue = true; }
});
if (!handleCallback()) safe(async () => {
  preferences();
  await refresh();
  const path = new URL(location.href).searchParams.get("path");
  if (path) await openNas(path,true);
  else if (names.length) await open(names[0]);
  else showStatus();
});
