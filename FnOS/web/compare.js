import {EditorState} from "@codemirror/state";
import {EditorView, lineNumbers, drawSelection} from "@codemirror/view";
import {syntaxHighlighting, defaultHighlightStyle} from "@codemirror/language";
import {oneDark} from "@codemirror/theme-one-dark";
import {MergeView} from "@codemirror/merge";

const $ = id => document.getElementById(id);

export function installComparison({docs, view, active, light, parser, icon, ready, run, title, report}) {
  const menu = $("context"), dialog = $("compare");
  let merge, files, current = 0, returnFocus;
  const snapshot = file => file === active() ? view.state.doc : file.state.doc;
  function pane(file) {
    return {doc:snapshot(file),extensions:[
      EditorState.readOnly.of(true), EditorView.editable.of(false),
      EditorView.contentAttributes.of({"aria-label":title(file),tabindex:"0",spellcheck:"false"}),
      lineNumbers(), drawSelection(), EditorView.lineWrapping, parser(file.name),
      syntaxHighlighting(defaultHighlightStyle,{fallback:true}), light() ? [] : oneDark
    ]};
  }
  function jump(delta) {
    const count = merge.chunks.length;
    if (!count) return;
    current = (current + count + delta) % count;
    const chunk = merge.chunks[current];
    const [editor, pos] = chunk.fromA === chunk.toA ? [merge.b,chunk.fromB] : [merge.a,chunk.fromA];
    editor.dispatch({effects:EditorView.scrollIntoView(Math.min(pos,editor.state.doc.length),{y:"center"})});
    $("diffCount").textContent = (current + 1) + " / " + count + " 处差异";
  }
  function draw() {
    merge?.destroy();
    $("diffViews").replaceChildren();
    for (const [i,id] of ["leftName","rightName"].entries()) {
      const file = files[i];
      $(id).textContent = title(file) + (file.dirty ? " · 未保存" : "");
      $(id).title = file.path || ("我的文档 / " + file.name);
    }
    merge = new MergeView({a:pane(files[0]),b:pane(files[1]),parent:$("diffViews"),
      gutter:true,highlightChanges:true,diffConfig:{scanLimit:1200,timeout:600}});
    const count = merge.chunks.length;
    $("previousDiff").disabled = $("nextDiff").disabled = !count;
    $("diffCount").textContent = "内容相同";
    current = Math.min(current, Math.max(0,count - 1));
    jump(0);
  }
  function compare(left,right) {
    if (left === right || !docs.includes(left) || !docs.includes(right)) return;
    files = [left,right];
    current = 0;
    dialog.showModal();
    try { draw(); }
    catch (err) { dialog.close(); throw err; }
    $("closeDiff").focus();
  }
  $("previousDiff").onclick = () => jump(-1);
  $("nextDiff").onclick = () => jump(1);
  $("swapDiff").onclick = () => { files.reverse(); draw(); };
  $("closeDiff").onclick = () => dialog.close();
  dialog.onclose = () => {
    merge?.destroy();
    merge = files = null;
    $("diffViews").replaceChildren();
    view.focus();
  };
  dialog.onkeydown = e => {
    if (e.key === "F7") { e.preventDefault(); jump(e.shiftKey ? -1 : 1); }
    if ((e.ctrlKey || e.metaKey) && ["s","o"].includes(e.key.toLowerCase())) e.preventDefault();
  };

  function hide(restore = false) {
    menu.hidden = true;
    menu.replaceChildren();
    if (restore && returnFocus?.isConnected) returnFocus.focus();
    returnFocus = null;
  }
  function option(text, symbol, go, parent = menu) {
    const button = document.createElement("button"), label = document.createElement("span");
    label.textContent = button.title = text;
    button.type = "button";
    button.setAttribute("role","menuitem");
    button.append(icon(symbol),label);
    button.onclick = go;
    parent.append(button);
    return button;
  }
  function place(x,y) {
    menu.style.left = Math.max(5,Math.min(innerWidth-menu.offsetWidth-6,x)) + "px";
    menu.style.top = Math.max(5,Math.min(innerHeight-menu.offsetHeight-6,y)) + "px";
  }
  function context(e, source, inEditor = false) {
    hide();
    if (!source || docs.length < 2 || !ready() || dialog.open || e.shiftKey) return;
    e.preventDefault();
    e.stopPropagation();
    returnFocus = document.activeElement;
    const x = e.clientX, y = e.clientY;
    if (inEditor) {
      // 在非 HTTPS 的局域网桌面也保留原来的常用剪贴板操作。
      const selection = view.state.selection.main;
      for (const [label,command] of [["剪切","cut"],["复制","copy"],["粘贴","paste"],["全选","selectAll"]]) {
        const edit = command === "cut" || command === "paste";
        if (edit && source.writable === false) continue;
        const item = option(label, command === "paste" ? "file" : "copy", () => {
          hide();
          view.focus();
          if (command === "selectAll") view.dispatch({selection:{anchor:0,head:view.state.doc.length}});
          else if (!document.execCommand(command))
            report("浏览器限制剪贴板访问，请使用 " + {cut:"Ctrl+X",copy:"Ctrl+C",paste:"Ctrl+V"}[command] + "。");
        });
        item.disabled = selection.empty && ["cut","copy"].includes(command);
      }
    }
    const choices = document.createElement("div");
    choices.className = "targets";
    choices.setAttribute("role","group");
    choices.setAttribute("aria-label","选择另一个标签");
    const expand = () => {
      if (choices.isConnected) return;
      choose.setAttribute("aria-expanded","true");
      for (const other of docs) {
        if (other === source) continue;
        const item = option(title(other) + (other.dirty ? " · 未保存" : ""), "file", () => {
          hide();
          run(() => compare(source,other));
        }, choices);
        item.title = other.path || ("我的文档 / " + other.name);
      }
      menu.append(choices);
      place(x,y);
    };
    const choose = option("对比差异", "compare", () => { expand(); choices.firstChild?.focus(); });
    choose.className = "compareChoice";
    choose.setAttribute("aria-expanded","false");
    choose.onpointerenter = () => { if (innerHeight - y > 230) expand(); };
    choose.onkeydown = e => {
      if (e.key === "ArrowRight") { e.preventDefault(); choose.click(); }
    };
    menu.hidden = false;
    place(x,y);
    choose.focus({preventScroll:true});
  }
  menu.onkeydown = e => {
    if (e.key === "Escape" || e.key === "Tab") { e.preventDefault(); hide(true); return; }
    if (!["ArrowUp","ArrowDown"].includes(e.key)) return;
    e.preventDefault();
    const list = [...menu.querySelectorAll("button:enabled")];
    list[(list.indexOf(document.activeElement)+list.length+(e.key === "ArrowUp" ? -1 : 1))%list.length].focus();
  };
  document.addEventListener("pointerdown", e => { if (!menu.contains(e.target)) hide(); },true);
  window.addEventListener("blur", () => hide());
  window.addEventListener("resize", () => hide());
  $("editor").addEventListener("contextmenu", e => {
    if (e.target.closest(".cm-scroller")) context(e,active(),true);
  });
  return {attach:file => { file.tab.oncontextmenu = e => context(e,file); }, hide};
}
