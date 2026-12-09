// «Soliqdan cheklarni yuklash» — yuklash qismi. C# bilan aloqa: WebView2 xabarlari (CheklarHost.HandleAsync).
(() => {
  const $ = (id) => document.getElementById(id);
  const S = { since: 0, terms: [], termSig: "", selected: new Set(), filter: "all", q: "",
              keysSig: "", wasBusy: "", subsBuilt: false, outTouched: false, didoxInit: false };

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
  // Sinov uchun (brauzerda): window.__mockHost(msg) => javob
  const hostRpc = (msg) => wv ? new Promise((resolve) => { const id = ++seq; pending.set(id, resolve); wv.postMessage({ kind: "rpc", id, msg }); })
    : Promise.resolve(window.__mockHost ? window.__mockHost(msg) : { ok: false, error: "Ishonch ichida oching" });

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

  // ---------- bo'limlar
  const showView = (v) => {
    localStorage.setItem("view", v);
    [...$("views").children].forEach((b) => b.classList.toggle("on", b.dataset.v === v));
    $("view-dl").hidden = v !== "dl";
    $("view-ikpu").hidden = v !== "ikpu";
    document.body.classList.toggle("fit", v === "ikpu");   // IKPU jadvali butun oynani egallaydi
  };
  $("views").onclick = (e) => { const v = e.target.dataset.v; if (v) showView(v); };
  showView(localStorage.getItem("view") === "ikpu" ? "ikpu" : "dl");

  // ---------- sanalar (KK.OO.YYYY, qo'lda yoki kalendardan)
  const pad = (n) => String(n).padStart(2, "0");
  const fmt = (d) => `${pad(d.getDate())}.${pad(d.getMonth() + 1)}.${d.getFullYear()}`;
  const toIso = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  function parse(s) {
    const m = /^(\d{2})\.(\d{2})\.(\d{4})$/.exec((s || "").trim());
    if (!m) return null;
    const d = new Date(+m[3], +m[2] - 1, +m[1]);
    return d.getFullYear() === +m[3] && d.getMonth() === +m[2] - 1 && d.getDate() === +m[1] && +m[3] >= 2015 ? d : null;
  }
  const today = new Date(); today.setHours(0, 0, 0, 0);
  const monthStart = (back) => new Date(today.getFullYear(), today.getMonth() - back, 1);
  const PRESETS = {
    y5: () => [monthStart(59), today], y4: () => [monthStart(47), today], y3: () => [monthStart(35), today],
    y2: () => [monthStart(23), today], y1: () => [monthStart(11), today], m6: () => [monthStart(5), today],
    m1: () => [monthStart(1), new Date(today.getFullYear(), today.getMonth(), 0)],
  };
  function setPeriod(a, b) { $("d1").value = fmt(a); $("d2").value = fmt(b); refreshPeriod(); }
  function refreshPeriod() {
    const a = parse($("d1").value), b = parse($("d2").value), info = $("periodInfo");
    $("d1").classList.toggle("bad", !!$("d1").value && !a && document.activeElement !== $("d1"));
    $("d2").classList.toggle("bad", !!$("d2").value && !b && document.activeElement !== $("d2"));
    [...$("quick").children].forEach((c) => {
      const [x, y] = PRESETS[c.dataset.q]();
      c.classList.toggle("on", !!a && !!b && fmt(a) === fmt(x) && fmt(b) === fmt(y));
    });
    info.classList.remove("bad");
    if (!a || !b) { info.textContent = "Sanani KK.OO.YYYY ko'rinishida kiriting (masalan 01.01.2024)"; return; }
    if (a > b) { info.textContent = "Boshlanish sanasi tugash sanasidan katta"; info.classList.add("bad"); return; }
    const months = (b.getFullYear() - a.getFullYear()) * 12 + b.getMonth() - a.getMonth() + 1;
    const yrs = b.getFullYear() - a.getFullYear() + 1;
    info.innerHTML = `Davr: <b>${fmt(a)} — ${fmt(b)}</b> · ${months} oy · ${yrs} yil papkasi`;
  }
  ["d1", "d2"].forEach((id) => {
    const el = $(id);
    el.addEventListener("input", (e) => {
      if (e.inputType && e.inputType.startsWith("delete")) { refreshPeriod(); return; }
      const dg = el.value.replace(/\D/g, "").slice(0, 8);
      el.value = dg.length > 4 ? `${dg.slice(0, 2)}.${dg.slice(2, 4)}.${dg.slice(4)}` : dg.length > 2 ? `${dg.slice(0, 2)}.${dg.slice(2)}` : dg;
      refreshPeriod();
    });
    el.addEventListener("blur", refreshPeriod);
    el.addEventListener("keydown", (e) => {   // ↑/↓ — kunni o'zgartirish
      if (e.key !== "ArrowUp" && e.key !== "ArrowDown") return;
      const d = parse(el.value); if (!d) return;
      e.preventDefault(); d.setDate(d.getDate() + (e.key === "ArrowUp" ? 1 : -1)); el.value = fmt(d); refreshPeriod();
    });
  });
  document.querySelectorAll(".date-box .cal").forEach((btn) => btn.onclick = (e) => {
    e.preventDefault();
    const pk = btn.parentElement.querySelector(".picker"), d = parse($(btn.dataset.for).value);
    pk.value = d ? toIso(d) : "";
    try { pk.showPicker(); } catch (_) { pk.focus(); pk.click(); }
  });
  document.querySelectorAll(".date-box .picker").forEach((pk) => pk.onchange = () => {
    if (!pk.value) return;
    const [y, m, d] = pk.value.split("-").map(Number);
    $(pk.dataset.for).value = fmt(new Date(y, m - 1, d)); refreshPeriod();
  });
  setPeriod(PRESETS.y1()[0], today);
  $("quick").onclick = (e) => { const q = e.target.dataset.q; if (!q) return; const [a, b] = PRESETS[q](); setPeriod(a, b); };

  // ---------- kalit / kirish
  $("reloadKeys").onclick = () => api("keys").catch(() => {});
  $("loginBtn").onclick = () => {
    const v = $("keySel").value;
    if (v === "" || isNaN(+v)) return toast("Avval kalitni tanlang", "err");
    api("login", { key: +v }).then(() => toast("E-IMZO oynasida kalit parolini kiriting")).catch(() => {});
  };

  // ---------- papka
  $("outDir").oninput = () => S.outTouched = true;
  $("pickDir").onclick = () => api("pickDir").then((j) => { if (j.path) { $("outDir").value = j.path; S.outTouched = true; } }).catch(() => {});
  $("openDir").onclick = () => api("openDir", { dir: $("outDir").value }).catch(() => {});

  // ---------- fiskal modullar
  $("search").oninput = (e) => { S.q = e.target.value.trim().toLowerCase(); renderTerms(); };
  $("filter").onclick = (e) => {
    const f = e.target.dataset.f; if (!f) return;
    S.filter = f; [...$("filter").children].forEach((b) => b.classList.toggle("on", b.dataset.f === f));
    renderTerms();
  };
  const visible = () => S.terms.filter((t) =>
    (S.filter === "all" || (S.filter === "active") === t.active) &&
    (!S.q || (t.id + " " + t.name + " " + t.address).toLowerCase().includes(S.q)));
  $("selAll").onchange = (e) => { visible().forEach((t) => e.target.checked ? S.selected.add(t.id) : S.selected.delete(t.id)); renderTerms(); };
  function renderTerms() {
    const box = $("terms");
    if (!S.terms.length) return;
    const vis = visible();
    box.innerHTML = vis.length ? vis.map((t) => `
      <div class="term ${t.active ? "" : "off"} ${S.selected.has(t.id) ? "sel" : ""}" data-id="${esc(t.id)}">
        <label class="check"><input type="checkbox" ${S.selected.has(t.id) ? "checked" : ""}><i></i></label>
        <div class="term-main">
          <div class="term-top"><span class="fm">${esc(t.id)}</span>
            <span class="badge ${t.active ? "on" : "off"}">${t.active ? "Faol" : "Nofaol"}</span></div>
          <div class="term-sub" title="${esc(t.name + " — " + t.address)}">${esc(t.name)}${t.address ? " — " + esc(t.address) : ""}</div>
        </div>
      </div>`).join("") : `<div class="empty">Hech narsa topilmadi</div>`;
    const selVis = vis.filter((t) => S.selected.has(t.id)).length;
    $("selAll").checked = vis.length > 0 && selVis === vis.length;
    $("selAll").indeterminate = selVis > 0 && selVis < vis.length;
    const act = S.terms.filter((t) => t.active).length;
    $("termCount").textContent = `Tanlangan: ${S.selected.size} / ${S.terms.length}  ·  faol ${act}, nofaol ${S.terms.length - act}`;
  }
  $("terms").onclick = (e) => {
    const row = e.target.closest(".term"); if (!row) return;
    e.preventDefault();
    const id = row.dataset.id;
    S.selected.has(id) ? S.selected.delete(id) : S.selected.add(id);
    renderTerms();
  };

  // ---------- boshlash / to'xtatish
  $("startBtn").onclick = () => {
    const subs = [...document.querySelectorAll("#subs input:checked")].map((i) => i.value);
    const a = parse($("d1").value), b = parse($("d2").value);
    if (!a || !b) return toast("Sanani KK.OO.YYYY ko'rinishida to'g'ri kiriting", "err");
    if (a > b) return toast("Boshlanish sanasi tugash sanasidan katta", "err");
    api("start", { d1: toIso(a), d2: toIso(b), subs, terms: [...S.selected], out: $("outDir").value,
                   skipExist: $("skipExist").checked, skipEmpty: $("skipEmpty").checked, didox: $("withDidox").checked }).catch(() => {});
  };
  $("stopBtn").onclick = () => api("stop").then(() => { S.stopped = true; toast("To'xtatilmoqda…"); }).catch(() => {});
  $("startBtn").addEventListener("click", () => S.stopped = false);

  // ---------- yuklash tugaganda — o'rtada oyna, «OK» bilan yopiladi
  function showDone(s) {
    const st = s.stats, err = !!s.error, stop = !err && S.stopped;
    const box = $("doneBox");
    box.className = "done-box " + (err ? "err" : stop ? "stop" : "ok");
    $("doneIcon").innerHTML = err ? "!" : stop ? "■" : "✓";
    $("doneTitle").textContent = err ? "Yuklashda xatolik" : stop ? "Yuklash to'xtatildi" : "Yuklab bo'lindi";
    $("doneText").textContent = err ? s.error : stop ? "Shu paytgacha yuklanganlar saqlandi." : st.err ? "Yuklash tugadi, lekin ba'zi oylar yuklanmadi — jurnalga qarang." : "Barcha tanlangan fiskal modullar cheklari yuklandi.";
    $("doneStats").innerHTML = [["Saqlandi", st.saved, "s-green"], ["Cheki yo'q", st.empty, "s-gray"], ["Avval bor", st.exist, "s-blue"], ["Xatolik", st.err, "s-red"]]
      .map(([t, v, c]) => `<div class="stat ${c}"><b>${v}</b><span>${t}</span></div>`).join("");
    $("donePath").textContent = s.outDir || "";
    // cheklar bilan birga yuklangan Didox reestri
    const dd = s.dlDidox, box2 = $("doneDidox");
    box2.hidden = !dd;
    if (dd) { box2.className = "done-didox" + (dd.ok ? "" : " bad"); box2.textContent = (dd.ok ? "Didox reestr: " : "Didox reestr yuklanmadi: ") + dd.text; }
    $("doneSup").hidden = !(dd && dd.ok && dd.suppliers > 0);
    S.doneTin = dd && dd.tin;
    $("doneModal").hidden = false;
    $("doneOk").focus();
  }
  const closeDone = () => $("doneModal").hidden = true;
  $("doneOk").onclick = closeDone;
  $("doneSup").onclick = () => { closeDone(); openSuppliers(S.doneTin); };

  // ---------- fakturadagi ta'minotchilar: qaysilari kirimga olinmasin (suv, kommunal to'lovlar…)
  const SUP = { list: [], off: new Set(), tin: "", q: "" };
  const money = (v) => (Math.round(v || 0)).toLocaleString("ru-RU").replace(/,/g, " ");
  async function openSuppliers(tin) {
    let j;
    try { j = await api("ikpu.suppliers", { tin: tin || "" }); } catch (_) { return; }
    SUP.list = j.list || []; SUP.tin = j.tin; SUP.q = "";
    SUP.off = new Set(SUP.list.filter((x) => x.off).map((x) => x.key));
    const per = (j.period || "").split("|").map((d) => d.split("-").reverse().join(".")).join(" — ");
    $("supSub").textContent = `STIR ${j.tin}` + (per ? ` · reestr davri ${per}` : "") + ` · ${SUP.list.length} ta ta'minotchi`;
    $("supSearch").value = "";
    renderSup();
    $("supModal").hidden = false;
    $("supSearch").focus();
  }
  function renderSup() {
    const q = SUP.q.toLowerCase();
    const vis = SUP.list.filter((x) => !q || (x.name + " " + x.tin).toLowerCase().includes(q));
    $("supBody").innerHTML = vis.length ? vis.map((x) => `
      <tr data-k="${esc(x.key)}" class="${SUP.off.has(x.key) ? "off" : ""}">
        <td class="c-off"><label class="check" style="margin:0;justify-content:center"><input type="checkbox" ${SUP.off.has(x.key) ? "checked" : ""}><i></i></label></td>
        <td>${esc(x.name || "—")}</td><td>${esc(x.tin || "—")}</td>
        <td class="num">${x.docs}</td><td class="num">${x.lines}</td><td class="num">${money(x.sum)}</td>
      </tr>`).join("") : `<tr><td colspan="6" class="empty">Hech narsa topilmadi</td></tr>`;
    $("supCount").textContent = `Olinmaydi: ${SUP.off.size} ta`;
  }
  $("supSearch").oninput = (e) => { SUP.q = e.target.value.trim(); renderSup(); };
  $("supBody").onclick = (e) => {
    const tr = e.target.closest("tr[data-k]"); if (!tr) return;
    e.preventDefault();
    const k = tr.dataset.k;
    SUP.off.has(k) ? SUP.off.delete(k) : SUP.off.add(k);
    renderSup();
  };
  const closeSup = () => $("supModal").hidden = true;
  $("supClose").onclick = closeSup;
  $("supCancel").onclick = closeSup;
  $("supSave").onclick = () => api("ikpu.exclude", { tin: SUP.tin, keys: [...SUP.off] })
    .then(() => { closeSup(); toast(`Saqlandi: ${SUP.off.size} ta ta'minotchi kirimga olinmaydi — qayta hisoblanmoqda`, "ok"); }).catch(() => {});
  document.addEventListener("keydown", (e) => { if (!$("supModal").hidden && e.key === "Escape") { e.preventDefault(); closeSup(); } });
  document.addEventListener("keydown", (e) => { if (!$("doneModal").hidden && (e.key === "Enter" || e.key === "Escape")) { e.preventDefault(); closeDone(); } });

  // ---------- holat
  const EMPTY_TERMS = `<div class="empty"><svg viewBox="0 0 24 24" width="34" height="34" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M7 9h10M7 13h6"/></svg><div>Kalit bilan kirganingizdan so'ng<br>fiskal modullar shu yerda chiqadi</div></div>`;
  function applyState(s) {
    if (!S.subsBuilt) {
      $("subs").innerHTML = s.subtypes.map((x) =>
        `<label><input type="checkbox" value="${x.code}" ${x.code === "SALE" ? "checked" : ""}><span>${x.name}</span></label>`).join("");
      S.subsBuilt = true;
    }
    if (!S.outTouched && document.activeElement !== $("outDir")) $("outDir").value = s.outDir;
    if (!S.didoxInit) { $("withDidox").checked = s.withDidox !== false; S.didoxInit = true; }

    const sig = s.keys.map((k) => k.title).join("|");
    if (sig !== S.keysSig) {
      const cur = $("keySel").value;
      $("keySel").innerHTML = s.keys.length
        ? s.keys.map((k) => `<option value="${k.i}">${esc(k.title)}${k.expired ? " — muddati o'tgan" : ""}</option>`).join("")
        : `<option value="">${s.busyKind === "keys" ? "E-IMZO dan kalitlar yuklanmoqda…" : "Kalit topilmadi — E-IMZO ishga tushganini tekshiring"}</option>`;
      if (cur && s.keys.some((k) => String(k.i) === cur)) $("keySel").value = cur;
      S.keysSig = sig;
    }

    const ub = $("userBox");
    ub.innerHTML = s.login === "in" && s.user
      ? `<span class="dot green"></span><div><div class="user-name">${esc(s.user.name)}</div><div class="user-sub">STIR ${esc(s.user.tin)} · tizimga kirildi</div></div>`
      : s.login === "progress"
        ? `<span class="dot amber"></span><div><div class="user-name">Kirilmoqda…</div><div class="user-sub">E-IMZO oynasida parolni kiriting</div></div>`
        : `<span class="dot red"></span><div><div class="user-name">Kirilmagan</div><div class="user-sub">Kalitni tanlab «Kirish»ni bosing</div></div>`;

    const tsig = s.terms.map((t) => t.id).join(",");
    if (tsig !== S.termSig) {
      S.terms = s.terms; S.termSig = tsig;
      S.selected = new Set(s.terms.map((t) => t.id));
      if (!s.terms.length) { $("terms").innerHTML = EMPTY_TERMS; $("termCount").textContent = ""; }
      else renderTerms();
    }

    $("loginBtn").disabled = s.busy;
    $("startBtn").disabled = s.busy || s.login !== "in";
    $("stopBtn").disabled = s.busyKind !== "download";
    $("reloadKeys").disabled = s.busy;
    if (S.wasBusy === "download" && !s.busy) showDone(s);
    else if ((S.wasBusy === "login" || S.wasBusy === "keys") && !s.busy && s.error) toast(s.error, "err");
    S.wasBusy = s.busyKind;

    const p = s.progress, pct = p.total ? Math.round(p.done * 100 / p.total) : 0;
    $("bar").style.width = pct + "%"; $("pct").textContent = pct + "%";
    $("bar").parentElement.classList.toggle("run", s.busyKind === "download");
    $("status").textContent = s.busyKind === "download" ? `${s.status}   (${p.done}/${p.total})` : s.status;
    $("stSaved").textContent = s.stats.saved; $("stEmpty").textContent = s.stats.empty;
    $("stExist").textContent = s.stats.exist; $("stErr").textContent = s.stats.err;

    if (s.logs.length) {
      const log = $("log"), atEnd = log.scrollTop + log.clientHeight >= log.scrollHeight - 30;
      const frag = document.createDocumentFragment();
      s.logs.forEach((l) => {
        const d = document.createElement("div");
        d.innerHTML = `<span class="t">${l.t}</span><span class="${l.c}">${esc(l.m)}</span>`;
        frag.appendChild(d);
      });
      log.appendChild(frag);
      if (atEnd) log.scrollTop = log.scrollHeight;
    }
    S.since = s.logCount;
  }

  async function poll() {
    try {
      const st = await hostRpc({ type: "state", since: S.since });
      if (st && st.subtypes) {
        applyState(st);
        if (window.onAppState) try { window.onAppState(st); } catch (e) { console.error(e); }
      }
    } catch (e) { $("status").textContent = "Dastur bilan aloqa yo'q…"; }
    setTimeout(poll, S.wasBusy ? 500 : 900);
  }
  window.App = { api, toast, esc, hostRpc, openSuppliers };
  poll().then(() => api("keys").catch(() => {}));
})();
