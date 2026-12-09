// «Ijara» — ijara.soliq.uz shartnomalari va Guvohnomalarni (PDF) yuklash. C# bilan aloqa: IjaraHost.HandleAsync.
(() => {
  const $ = (id) => document.getElementById(id);
  const S = { keysSig: "", st: null, sel: new Set(), q: "", wasBusy: false, listKey: "" };

  // ---------- C# ko'prigi
  const wv = window.chrome && window.chrome.webview;
  let seq = 0;
  const pending = new Map();
  if (wv) wv.addEventListener("message", (e) => {
    const m = e.data;
    if (!m || m.kind !== "rpcReply") return;
    const done = pending.get(m.id); pending.delete(m.id);
    if (done) done(m.data);
  });
  const hostRpc = (msg) => wv ? new Promise((resolve) => { const id = ++seq; pending.set(id, resolve); wv.postMessage({ kind: "rpc", id, msg }); })
    : Promise.resolve({ ok: false, error: "Ishonch ichida oching" });
  async function api(type, body) {
    const j = await hostRpc(Object.assign({ type }, body || {}));
    if (!j || j.ok === false) { const err = (j && j.error) || "Xatolik"; toast(err, "err"); throw new Error(err); }
    return j;
  }
  let tt;
  function toast(msg, kind) {
    const t = $("toast"); t.textContent = msg; t.className = "toast show " + (kind || "");
    clearTimeout(tt); tt = setTimeout(() => t.className = "toast " + (kind || ""), 3500);
  }

  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  const fmt = (n) => Number(n || 0).toLocaleString("ru-RU", { maximumFractionDigits: 0 }).replace(/,/g, " ");

  // ---------- ko'rinish
  const visible = () => {
    const rows = (S.st && S.st.rows) || [], q = S.q.trim().toLowerCase();
    if (!q) return rows;
    return rows.filter((r) => [r.id, r.cadastre, r.address, r.lessor, r.lessee, r.state].join(" ").toLowerCase().includes(q));
  };

  function renderChips() {
    const st = S.st, list = (st.panel && st.panel[st.dir]) || [];
    $("chips").innerHTML = list.map((c) => `<button class="chip ${c.state === st.state ? "on" : ""}" data-s="${c.state}">${esc(c.name)} <b>${c.count}</b></button>`).join("");
    document.querySelectorAll("#dirSeg button").forEach((b) => b.classList.toggle("on", b.dataset.d === st.dir));
  }

  function renderTable() {
    const st = S.st, rows = visible();
    if (!st.listLoaded) { $("tbl").innerHTML = `<div class="empty">Yuklanmoqda…</div>`; return; }
    if (!rows.length) { $("tbl").innerHTML = `<div class="empty">Shartnoma yo'q</div>`; updateSel(); return; }
    const allOn = rows.every((r) => S.sel.has(r.id));
    const head = `<th class="cb-cell"><input type="checkbox" class="cb" id="all" ${allOn ? "checked" : ""}></th><th>№</th><th>Holati</th><th>Ro'yxatga olingan</th><th>Kadastr / manzil</th><th>Ijara muddati</th><th class="n">Oylik, so'm</th><th>Ijaraga beruvchi</th><th>Ijaraga oluvchi</th>`;
    const body = rows.map((r) => `<tr>
      <td class="cb-cell"><input type="checkbox" class="cb" data-id="${r.id}" ${S.sel.has(r.id) ? "checked" : ""}></td>
      <td class="nowrap"><b>${r.id}</b></td>
      <td><span class="pill ${r.state === "Tasdiqlangan" ? "green" : /Rad|tugagan/i.test(r.state) ? "red" : "amber"}">${esc(r.state)}</span></td>
      <td class="nowrap">${esc(r.created)}</td>
      <td><div class="nowrap">${esc(r.cadastre)}</div><div class="addr">${esc(r.address)}</div></td>
      <td class="nowrap">${esc(r.begin)} — ${esc(r.end)}</td>
      <td class="n">${fmt(r.month)}</td>
      <td>${esc(r.lessor)}</td><td>${esc(r.lessee)}</td></tr>`).join("");
    const upd = st.at ? ` · oxirgi yangilangan: ${esc(st.at)}${st.cached ? ` <span class="stale">(kesh${st.login === "in" ? ", yangilanmoqda…" : ""})</span>` : ""}` : "";
    $("tbl").innerHTML = `<div class="box-head"><h2>Shartnomalar <span class="sub">${rows.length} ta${upd}</span></h2></div><div class="tbl-wrap"><table><thead><tr>${head}</tr></thead><tbody>${body}</tbody></table></div>`;
    updateSel();
  }

  function updateSel() {
    const ids = new Set(((S.st && S.st.rows) || []).map((r) => r.id));
    for (const id of [...S.sel]) if (!ids.has(id)) S.sel.delete(id);
    const n = S.sel.size;
    $("selInfo").textContent = n ? `Tanlangan: ${n} ta` : "";
    $("dlBtn").disabled = !n || !!(S.st && (S.st.busy || S.st.login !== "in"));
  }

  function renderDl() {
    const d = S.st.dl, card = $("dlCard");
    if (!d || !d.total) { card.hidden = true; return; }
    card.hidden = false;
    const done = d.done + d.fail, pct = Math.round(done * 100 / d.total), running = S.st.busyKind === "download";
    card.innerHTML = `<div class="dl-row"><b>${running ? "Yuklanmoqda" : "Yuklash tugadi"}: ${done}/${d.total}</b>
      <span class="muted">${d.fail ? `xato: ${d.fail}` : ""}</span>
      ${running ? `<button class="link-btn" id="dlStop">To'xtatish</button>` : d.folder ? `<button class="link-btn" id="dlOpen">Papkani ochish</button>` : ""}
      <span class="muted nowrap">${esc(d.folder || "")}</span></div>
      <div class="dl-bar"><i style="width:${pct}%"></i></div>
      ${(d.errors || []).map((e) => `<div class="dl-err">${esc(e)}</div>`).join("")}`;
  }

  // ---------- holat
  async function poll() {
    let st;
    try { st = await hostRpc({ type: "state" }); } catch { st = null; }
    if (st && st.ok !== false) apply(st);
    setTimeout(poll, st && st.busy ? 500 : 1500);
  }

  function apply(st) {
    const sig = JSON.stringify(st.keys);
    if (sig !== S.keysSig) {
      S.keysSig = sig;
      $("firmSel").innerHTML = st.keys.map((k) => `<option value="${k.i}">${esc(k.title)}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("");
      const sel = $("keySel"), prev = localStorage.getItem("ij.key");
      sel.innerHTML = st.keys.length ? st.keys.map((k) => `<option value="${k.i}" ${k.title === prev ? "selected" : ""}>${esc(k.title)}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("")
        : `<option value="-1">${st.busyKind === "keys" ? "E-IMZO dan kalitlar yuklanmoqda…" : "Kalit topilmadi — E-IMZO ishga tushganini tekshiring"}</option>`;
    }
    const inView = st.login === "in" || !!st.preview; // kirish ketayotganda keshdagi ma'lumot ko'rinadi
    $("loginView").hidden = inView;
    $("dashView").hidden = !inView;
    $("topActions").hidden = !inView;
    if (st.cur >= 0 && document.activeElement !== $("firmSel")) $("firmSel").value = String(st.cur);
    $("loginBtn").disabled = st.busy;
    $("loginBtn").textContent = st.login === "progress" ? "Kirilmoqda…" : "Kirish";
    const ls = $("loginStatus");
    ls.textContent = st.error ? st.error : st.login === "progress" ? st.status : "";
    ls.className = "status " + (st.error ? "err" : "");
    $("firmSub").textContent = st.user ? `${st.user.name} · STIR ${st.user.tin}` : "ijara.soliq.uz — ijara shartnomalari va Guvohnomalar";
    $("busyBar").hidden = !(inView && st.busy);
    $("busyText").textContent = st.status;
    $("reloadBtn").disabled = st.busy;
    if (inView && st.error && S.wasBusy && !st.busy) toast(st.error, "err");
    S.wasBusy = st.busy;
    const prevVer = S.st && S.st.ver;
    S.st = st;
    if (!inView) return;
    if (st.ver !== prevVer) {
      renderChips();
      const key = [st.dir, st.state, st.rows.length, st.listLoaded, st.at, st.cached, st.login].join(":");
      if (key !== S.listKey) { S.listKey = key; renderTable(); }
      renderDl();
    }
    updateSel();
  }

  // ---------- tugmalar
  // firma almashtirish: tanlangan firmaning ERI kaliti bilan qayta kiriladi (parol E-IMZO oynasida)
  $("firmSel").onchange = () => {
    const i = parseInt($("firmSel").value, 10);
    if (!(i >= 0) || (S.st && (S.st.busy || i === S.st.cur))) { if (S.st && S.st.cur >= 0) $("firmSel").value = String(S.st.cur); return; }
    S.sel.clear(); S.listKey = "";
    localStorage.setItem("ij.key", $("firmSel").selectedOptions[0].textContent.replace(" (muddati o'tgan)", ""));
    api("login", { key: i }).catch(() => {});
  };
  $("reloadKeys").onclick = () => api("keys").catch(() => {});
  $("loginBtn").onclick = () => {
    const i = parseInt($("keySel").value, 10);
    if (!(i >= 0)) { toast("Avval ERI kalitni tanlang", "err"); return; }
    localStorage.setItem("ij.key", $("keySel").selectedOptions[0].textContent.replace(" (muddati o'tgan)", ""));
    api("login", { key: i }).catch(() => {});
  };
  $("reloadBtn").onclick = () => { S.listKey = ""; api("reload").catch(() => {}); };
  $("logoutBtn").onclick = () => { S.sel.clear(); S.listKey = ""; $("tbl").innerHTML = ""; api("logout").catch(() => {}); };
  $("dirSeg").onclick = (e) => {
    const b = e.target.closest("button"); if (!b || (S.st && S.st.busy)) return;
    S.sel.clear(); S.listKey = "";
    api("open", { dir: b.dataset.d, state: 20 }).catch(() => {});
  };
  $("chips").onclick = (e) => {
    const b = e.target.closest(".chip"); if (!b || (S.st && S.st.busy)) return;
    S.sel.clear(); S.listKey = "";
    api("open", { dir: S.st.dir, state: parseInt(b.dataset.s, 10) }).catch(() => {});
  };
  $("q").oninput = (e) => { S.q = e.target.value; renderTable(); };
  $("tbl").onchange = (e) => {
    const t = e.target;
    if (t.id === "all") { const rows = visible(); rows.forEach((r) => t.checked ? S.sel.add(r.id) : S.sel.delete(r.id)); renderTable(); return; }
    if (t.dataset.id) { const id = parseInt(t.dataset.id, 10); t.checked ? S.sel.add(id) : S.sel.delete(id); const rows = visible(); const a = $("all"); if (a) a.checked = rows.every((r) => S.sel.has(r.id)); updateSel(); }
  };
  $("dlBtn").onclick = async () => {
    if (!S.sel.size) return;
    try {
      const r = await api("download", { ids: [...S.sel] });
      if (r.started) toast("Yuklash boshlandi", "");
    } catch { /* xato toast da */ }
  };
  $("dlCard").onclick = (e) => {
    if (e.target.id === "dlStop") api("cancel").catch(() => {});
    if (e.target.id === "dlOpen") api("openFolder").catch(() => {});
  };

  api("keys").catch(() => {});
  poll();
})();
