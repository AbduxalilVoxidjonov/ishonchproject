// «Didoxdan reestrni yuklash» — C# bilan aloqa: WebView2 xabarlari (DidoxReestrHost.HandleAsync).
(() => {
  const $ = (id) => document.getElementById(id);
  const S = { since: 0, firms: [], firmSig: "", selected: new Set(), q: "", init: false, wasBusy: false, outTouched: false, sentStatuses: false };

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
    y3: () => [monthStart(35), today], y2: () => [monthStart(23), today], y1: () => [monthStart(11), today], m6: () => [monthStart(5), today],
    m1: () => [monthStart(1), new Date(today.getFullYear(), today.getMonth(), 0)], cm: () => [monthStart(0), today],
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
    const days = Math.round((b - a) / 86400000) + 1;
    info.innerHTML = `Davr: <b>${fmt(a)} — ${fmt(b)}</b> · ${days} kun`;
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
    el.addEventListener("keydown", (e) => {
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
  setPeriod(...PRESETS.m1());
  $("quick").onclick = (e) => { const q = e.target.dataset.q; if (!q) return; const [a, b] = PRESETS[q](); setPeriod(a, b); };

  // ---------- firmalar
  const visible = () => {
    const q = S.q.toLowerCase();
    return S.firms.filter((f) => !q || (f.name + " " + f.tin).toLowerCase().includes(q));
  };
  function renderFirms() {
    const box = $("firms"), vis = visible();
    box.innerHTML = vis.length ? vis.map((f) => `
      <div class="term ${f.expired ? "off" : ""} ${S.selected.has(f.tin) ? "sel" : ""}" data-tin="${esc(f.tin)}">
        <label class="check"><input type="checkbox" ${S.selected.has(f.tin) ? "checked" : ""} ${f.expired ? "disabled" : ""}><i></i></label>
        <div class="term-main">
          <div class="term-top"><span class="fm">${esc(f.name)}</span>${f.expired ? `<span class="badge off">Kalit muddati o'tgan</span>` : ""}${f.noKey ? `<span class="badge off">Kalit ko'rinmayapti</span>` : ""}${f.hasPw ? `<span class="badge pw">Parol saqlangan</span>` : ""}</div>
          <div class="term-sub">STIR ${esc(f.tin)}</div>
        </div>${f.noKey ? `<button class="rm" data-rm="${esc(f.tin)}" title="Ro'yxatdan olib tashlash">✕</button>` : ""}
      </div>`).join("") : `<div class="empty">${S.firms.length ? "Hech narsa topilmadi" : esc(S.keysMsg || "Firmalar topilmadi")}</div>`;
    const selVis = vis.filter((f) => S.selected.has(f.tin)).length, sel = vis.filter((f) => !f.expired).length;
    $("selAll").checked = sel > 0 && selVis === sel;
    $("selAll").indeterminate = selVis > 0 && selVis < sel;
    $("firmCount").textContent = S.firms.length ? `Tanlangan: ${S.selected.size} / ${S.firms.length}` : "";
  }
  $("firms").onclick = (e) => {
    const rm = e.target.closest("[data-rm]");
    if (rm) { e.preventDefault(); if (confirm("Firma ro'yxatdan olib tashlansinmi?")) api("removeFirm", { tin: rm.dataset.rm }).then(() => { S.selected.delete(rm.dataset.rm); S.firmSig = ""; }).catch(() => {}); return; }
    const row = e.target.closest(".term"); if (!row || row.classList.contains("off")) return;
    e.preventDefault();
    const t = row.dataset.tin;
    S.selected.has(t) ? S.selected.delete(t) : S.selected.add(t);
    renderFirms();
  };
  $("selAll").onchange = (e) => {
    visible().filter((f) => !f.expired).forEach((f) => e.target.checked ? S.selected.add(f.tin) : S.selected.delete(f.tin));
    renderFirms();
  };
  $("afSave").onclick = () => api("addFirm", { name: $("afName").value, tin: $("afTin").value, password: $("afPw").value }).then((j) => {
    toast(j.note || "Firma saqlandi", j.note ? "err" : "ok");
    $("afName").value = $("afTin").value = $("afPw").value = ""; $("addBox").open = false; S.firmSig = "";
  }).catch(() => {});
  $("afImport").onclick = () => api("importFirms").then((j) => {
    if (!j.count) { if (j.skipped) toast("Mos qator topilmadi (Firma | ИНН | Parol)", "err"); return; }
    toast(`Yuklandi: ${j.count} ta firma, ${j.withPw} tasida Didox paroli saqlandi`, "ok"); S.firmSig = "";
  }).catch(() => {});
  $("search").oninput = (e) => { S.q = e.target.value.trim(); renderFirms(); };
  $("reloadKeys").onclick = () => api("keys").then(() => toast("Kalitlar qayta o'qilmoqda…")).catch(() => {});

  // ---------- papka va boshqaruv
  $("outDir").oninput = () => { S.outTouched = true; };
  $("partner").oninput = () => { S.partnerTouched = true; $("partner").value = $("partner").value.replace(/\D/g, ""); };
  $("outDir").onchange = () => api("setDir", { dir: $("outDir").value }).catch(() => {});
  $("pickDir").onclick = () => api("pickDir").then((j) => { if (j.path) { $("outDir").value = j.path; S.outTouched = false; } }).catch(() => {});
  $("openDir").onclick = () => api("openDir", { dir: $("outDir").value }).catch(() => {});
  const checked = (sel) => [...document.querySelectorAll(sel + " input:checked")].map((i) => i.value);
  $("startBtn").onclick = () => {
    const a = parse($("d1").value), b = parse($("d2").value);
    if (!a || !b) return toast("Sanani KK.OO.YYYY ko'rinishida to'g'ri kiriting", "err");
    if (a > b) return toast("Boshlanish sanasi tugash sanasidan katta", "err");
    const dir = checked("#dir"), kind = checked("#kind");
    S.stopped = false;
    $("results").innerHTML = "";
    api("start", { d1: toIso(a), d2: toIso(b), tins: [...S.selected], out: $("outDir").value, incoming: dir.includes("in"), outgoing: dir.includes("out"),
                   reestr: kind.includes("reestr"), fakturalar: kind.includes("fakt"), statuses: checked("#statuses"), partner: $("partner").value }).catch(() => {});
  };
  $("stopBtn").onclick = () => api("stop").then(() => { S.stopped = true; toast("To'xtatilmoqda…"); }).catch(() => {});
  $("results").onclick = (e) => { const b = e.target.closest("button[data-p]"); if (b) api("openFile", { path: b.dataset.p }).catch(() => {}); };

  // ---------- holat
  function applyState(s) {
    if (!S.init) {
      S.init = true;
      $("statuses").innerHTML = s.statuses.map((x) =>
        `<label><input type="checkbox" value="${x.key}" ${s.saved.statuses.includes(x.key) ? "checked" : ""}><span>${esc(x.name)}</span></label>`).join("");
      document.querySelectorAll("#dir input").forEach((i) => i.checked = i.value === "in" ? s.saved.incoming : s.saved.outgoing);
      document.querySelectorAll("#kind input").forEach((i) => i.checked = i.value === "reestr" ? s.saved.reestr : s.saved.fakturalar);
      if (document.activeElement !== $("partner") && !S.partnerTouched) $("partner").value = s.saved.partner || "";
      S.selected = new Set(s.saved.tins);
    }
    if (!S.outTouched && document.activeElement !== $("outDir")) $("outDir").value = s.outDir;

    const sig = s.firms.map((f) => f.tin + (f.expired ? "!" : "") + (f.noKey ? "k" : "") + (f.hasPw ? "p" : "")).join(",") + "|" + s.keysLoading + "|" + s.keysError;
    if (sig !== S.firmSig) {
      S.firmSig = sig;
      S.firms = s.firms;
      S.keysMsg = s.keysLoading ? "E-IMZO dan firmalar yuklanmoqda…" : s.keysError || "Firmalar topilmadi";
      const ok = new Set(s.firms.filter((f) => !f.expired).map((f) => f.tin));
      S.selected = new Set([...S.selected].filter((t) => ok.has(t)));
      renderFirms();
    }

    $("startBtn").disabled = s.busy;
    $("stopBtn").disabled = !s.busy;
    $("reloadKeys").disabled = s.busy || s.keysLoading;
    if (S.wasBusy && !s.busy) {
      if (s.error) toast(s.error, "err");
      else if (S.stopped) toast("To'xtatildi. Shu paytgacha yuklanganlar saqlandi.");
      else if (s.stats.err) toast("Tugadi, lekin ba'zi firmalarda xatolik bo'ldi — jurnalga qarang", "err");
      else toast(`Yuklab bo'lindi: ${s.stats.saved} ta fayl`, "ok");
    }
    S.wasBusy = s.busy;

    const p = s.progress, pct = p.total ? Math.round(p.done * 100 / p.total) : 0;
    $("bar").style.width = pct + "%"; $("pct").textContent = pct + "%";
    $("bar").parentElement.classList.toggle("run", s.busy);
    $("status").textContent = s.busy ? `${s.status}   (${p.done}/${p.total} firma)` : s.status;
    $("stSaved").textContent = s.stats.saved; $("stErr").textContent = s.stats.err;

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

    const rsig = s.results.join("|");
    if (rsig !== S.resSig) {
      S.resSig = rsig;
      $("results").innerHTML = s.results.map((r) => `<button class="ghost sm" data-p="${esc(r)}" title="Faylni ochish">${esc(r.split("\\").slice(-2).join("\\"))}</button>`).join("");
    }
  }

  async function poll() {
    try {
      const st = await hostRpc({ type: "state", since: S.since });
      if (st && st.firms) applyState(st);
    } catch (e) { $("status").textContent = "Dastur bilan aloqa yo'q…"; }
    setTimeout(poll, S.wasBusy ? 500 : 900);
  }
  poll();
})();
