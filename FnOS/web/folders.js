import {TrimApp} from "@trimjs/web-app";

const $ = id => document.getElementById(id);
const appName = "litereader";
const callbackPath = "/app/litereader/callback.html";
const messageType = "litereader:folder";
const picker = {directory:true, sidebarGroup:["myFiles","otherShare","favorites","team"]};
// 在页面载入时与飞牛桌面握手。独立网页及部分“打开方式”窗口没有可用的宿主桥。
const client = new TrimApp({appName});
let embedded = false;
client.ready().then(() => { embedded = !client.isStandaloneWeb; }, () => { embedded = false; });

export function handleCallback() {
  if (location.pathname !== callbackPath) return false;
  const result = client.parseAppAuthCallback(location.href);
  const text = document.createElement("p");
  text.textContent = "请返回 LiteReader 刷新 NAS 目录。";
  document.body.replaceChildren(text);
  if (result.state && (!result.appName || result.appName === appName) &&
      (!result.method || result.method === "pickUserFile") && window.opener && !window.opener.closed) {
    window.opener.postMessage({type:messageType,state:result.state,status:result.status,
      path:result.path?.[0]},location.origin);
    window.close();
  }
  return true;
}

export function nasBrowser({request, button, icon, fileButton, active, open, run, fold, privateList, report}) {
  let enabled = false, folder = null, roots = [], authState, authWindow;
  function mode(nas) {
    enabled = nas;
    $("folders").hidden = !nas;
    $("scope").replaceChildren(icon("lock"), nas ? "按飞牛权限访问" : "当前账号私有");
    $("files").setAttribute("aria-label",nas ? "NAS 目录" : "我的文档");
    button("private").setAttribute("aria-pressed",String(!nas));
    button("nas").setAttribute("aria-pressed",String(nas));
    $("files").scrollTop = 0;
    fold(false);
  }
  function render() {
    if (!enabled) { privateList(); return; }
    const list = $("files");
    list.replaceChildren();
    button("up").hidden = !folder;
    if (folder) {
      $("here").textContent = folder.path.split("/").pop();
      button("up").title = "返回上一级 · " + folder.path;
      for (const entry of folder.entries) {
        const path = folder.path + "/" + entry.name;
        const item = fileButton(entry.name, () => entry.dir ? browse(path) : open(path),
          entry.dir ? "folder" : entry.writable ? null : "lock");
        item.title = path + (entry.dir || entry.writable ? "" : "（只读）");
        item.classList.toggle("current", active()?.path === path);
        list.append(item);
      }
      if (folder.next != null)
        list.append(fileButton("加载更多",() => browse(folder.path,folder.next),"down"));
    } else {
      for (const path of roots) {
        const item = fileButton(path.split("/").pop(),() => browse(path),"folder");
        item.className = "folder";
        item.title = path;
        const context = document.createElement("small");
        context.textContent = path.slice(0,path.lastIndexOf("/"));
        item.lastChild.append(context);
        list.append(item);
      }
    }
    if (!list.childElementCount) {
      const hint = document.createElement("small");
      hint.textContent = folder ? "没有可访问的内容" : "选择“授权文件夹”添加目录，或在飞牛应用设置中配置共享授权。";
      list.append(hint);
    }
  }
  async function browse(path, offset = 0) {
    try {
      if (path) {
        const page = await request("folder",path,undefined,"",false,{offset});
        if (offset && folder?.path === path) page.entries.unshift(...folder.entries);
        folder = page;
      } else {
        const data = await request("roots");
        roots = data.paths;
        folder = null;
      }
    } catch (e) {
      folder = null;
      roots = [];
      render();
      throw e;
    }
    render();
    if (!offset) $("files").scrollTop = 0;
  }
  async function show() {
    mode(true);
    $("files").replaceChildren();
    button("up").hidden = true;
    await browse();
  }
  async function authorized(value) {
    await show();
    // 回调仅作定位提示。能否打开仍取决于服务端为当前账号返回的授权列表。
    const path = typeof value === "string" ? value.replace(/\/+$/,"") : "";
    if (roots.includes(path)) await browse(path);
    report("已刷新 NAS 目录");
  }
  async function routePicker() {
    authState = [...crypto.getRandomValues(new Uint32Array(4))].map(n=>n.toString(16).padStart(8,"0")).join("");
    const url = new URL(await client.buildAppAuthUrl("pickUserFile",{
      ...picker,appName,redirectUri:callbackPath,state:authState
    }));
    if (url.origin !== location.origin) throw new Error("请从飞牛桌面重新打开 LiteReader 后授权。");
    // 直接导航到 SDK 生成的同源路由。openAppAuth 自身依赖宿主连接，连接失败后无法调用。
    authWindow = window.open(url.href,"_blank","popup,width=750,height=630");
    const link = $("launchPicker");
    link.href = url.href;
    link.hidden = !!authWindow;
    report(authWindow ? "请在飞牛窗口中选择文件夹，授权后可刷新目录。" : "浏览器已拦截弹窗，请点击“打开授权页面”。");
  }
  async function authorize() {
    if (client.isWeb && !embedded) return routePicker();
    let result;
    try {
      result = await client.pickUserFile({...picker,title:"选择 LiteReader 授权目录",okText:"确认授权"});
    } catch (error) {
      if (client.isWeb && /connection|timed out|bridge|not supported|not available/i.test(error.message)) {
        embedded = false;
        return routePicker();
      }
      throw new Error("飞牛选择器无法连接，请在应用设置中检查目录授权。");
    }
    if (result?.code && !result.data?.length) throw new Error(result.msg || "未能授权该目录。");
    if (result?.data?.length) await authorized(result.data[0]);
  }
  window.addEventListener("message", e => {
    const msg = e.data;
    if (!authState || e.origin !== location.origin || (authWindow && e.source !== authWindow) ||
        msg?.type !== messageType || msg.state !== authState) return;
    authState = null;
    authWindow = null;
    $("launchPicker").hidden = true;
    $("launchPicker").removeAttribute("href");
    if (msg.status === "success") run(() => authorized(msg.path));
    else if (msg.status === "error") report("未能授权该目录。",true);
    else report("已取消授权");
  });
  return {
    render, authorize, show,
    up:() => browse(folder?.parent),
    private:() => { mode(false); render(); },
    refresh:async () => { if (enabled) await browse(folder?.path); }
  };
}
