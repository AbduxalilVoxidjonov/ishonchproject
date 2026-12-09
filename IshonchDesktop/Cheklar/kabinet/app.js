// «Soliq kabineti» — my.soliq.uz ma'lumotlarini ko'rsatish (faqat o'qish). C# bilan aloqa: SoliqCabinetHost.HandleAsync.
(() => {
  const $ = (id) => document.getElementById(id);
  const S = { payOpen: new Set(), payPg: {}, keysSig: "", ver: -1, data: null, tab: localStorage.getItem("kab.tab") || "taxes", wasBusy: false, q: "" };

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

  // ---------- yordamchilar
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  const nm = (x) => x == null ? "" : typeof x === "object" ? (x.name_uz_latn || x.nameLat || x.name_uz || x.name_ru || x.nameRu || x.name_uz_cyrl || x.name || "") : String(x);
  const num = (v) => { const n = typeof v === "number" ? v : parseFloat(String(v).replace(/\s/g, "").replace(",", ".")); return isFinite(n) ? n : 0; };
  const fmt = (v, d = 0) => num(v).toLocaleString("ru-RU", { minimumFractionDigits: d, maximumFractionDigits: d }).replace(/,/g, ".");
  const money = (v) => `<span class="${num(v) < 0 ? "neg" : ""}">${fmt(v, Math.abs(num(v)) < 1000 && num(v) % 1 ? 2 : 0)}</span>`;
  const mln = (v) => { const n = num(v); return Math.abs(n) >= 1e6 ? fmt(n / 1e6, 1) + "<small>mln</small>" : fmt(n) + "<small>so'm</small>"; };
  const sec = (k) => S.data && S.data.sections ? S.data.sections[k] : null;
  const REF = `<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M21 12a9 9 0 1 1-3-6.7L21 8"/><path d="M21 3v5h-5"/></svg>`;
  /** key — shu bo'limni to'liq qayta olish tugmasi (↻) uchun */
  const box = (title, sub, body, key) => {
    const s = key ? sec(key) : null, at = s && s.ok && s.at ? `<span class="upd">oxirgi yangilangan: ${esc(s.at)}</span>` : "";
    const stale = s && s.ok && s.error ? `<div class="err-box" style="margin-bottom:10px">Yangilab bo'lmadi (keshdagi ma'lumot ko'rsatilmoqda): ${esc(s.error)}</div>` : "";
    return `<div class="card box"><div class="box-head"><h2>${esc(title)}${key ? ` <button class="sec-ref" data-ref="${key}" title="Yangilash" ${S.busy ? "disabled" : ""}>${REF}</button>` : ""}</h2><span class="sub">${at}${at && sub ? '<span class="dot">·</span>' : ""}${sub || ""}</span></div>${stale}${body}</div>`;
  };
  const empty = (t) => `<div class="empty">${esc(t || "Ma'lumot yo'q")}</div>`;
  /** Bo'lim holati: yuklanmoqda / xato / tayyor (render chaqiriladi). */
  function guard(k, render) {
    const s = sec(k);
    if (!s) return `<div class="empty">Yuklanmoqda…</div>`;
    if (!s.ok) return `<div class="err-box">Olinmadi: ${esc(s.error)}</div>`;
    try { return render(s.data); } catch (e) { return `<div class="err-box">Ko'rsatib bo'lmadi: ${esc(e.message)}</div>`; }
  }
  const list = (d) => Array.isArray(d) ? d : d && (Array.isArray(d.list) ? d.list : Array.isArray(d.rows) ? d.rows
    : d.data && Array.isArray(d.data.content) ? d.data.content : Array.isArray(d.data) ? d.data : Array.isArray(d.content) ? d.content : null) || [];

  /** Umumiy jadval: columns = [{k, t, n(son), f(qiymat→html)}] */
  function table(rows, cols, opts) {
    opts = opts || {};
    if (!rows.length) return empty(opts.empty);
    const head = cols.map((c) => `<th class="${c.n ? "n" : ""}">${esc(c.t)}</th>`).join("");
    const body = rows.map((r) => "<tr>" + cols.map((c) => {
      const v = typeof c.k === "function" ? c.k(r) : r[c.k];
      return `<td class="${c.n ? "n" : ""}">${c.f ? c.f(v, r) : c.n ? money(v) : esc(nm(v))}</td>`;
    }).join("") + "</tr>").join("");
    let foot = "";
    if (opts.total) foot = "<tfoot><tr>" + cols.map((c, i) => {
      if (i === 0) return `<td>Jami (${rows.length})</td>`;
      if (!c.n || c.noSum) return "<td></td>";
      return `<td class="n">${money(rows.reduce((a, r) => a + num(typeof c.k === "function" ? c.k(r) : r[c.k]), 0))}</td>`;
    }).join("") + "</tr></tfoot>";
    return `<div class="tbl-wrap"><table><thead><tr>${head}</tr></thead><tbody>${body}</tbody>${foot}</table></div>`;
  }
  /** Tuzilishi oldindan ma'lum bo'lmagan ro'yxat: oddiy (son/matn) maydonlar ustun bo'ladi. */
  function autoTable(rows, skip) {
    if (!rows.length) return empty();
    const keys = [];
    rows.slice(0, 20).forEach((r) => Object.keys(r || {}).forEach((k) => {
      const v = r[k];
      if (keys.includes(k) || (skip && skip.test(k))) return;
      if (v == null || typeof v !== "object" || (v.name_uz_latn || v.name_ru)) keys.push(k);
    }));
    const cols = keys.slice(0, 14).map((k) => ({ k, t: k, n: rows.some((r) => typeof r[k] === "number") && !/code|id|year|tin|pinfl|ns1/i.test(k) }));
    return table(rows, cols, { total: true });
  }
  const dateOf = (v) => {
    if (!v) return "";
    const s = String(v);
    const m = s.match(/^(\d{4})-(\d{2})-(\d{2})/);
    return m ? `${m[3]}.${m[2]}.${m[1]}` : s.length > 10 && /^\d+$/.test(s) ? new Date(+s).toLocaleDateString("ru-RU") : s.slice(0, 10);
  };

  // ---------- bo'limlar
  function renderKpis() {
    const d = sec("debt"), x = d && d.ok && d.data && (d.data.data || d.data);
    const p = sec("payments"), rows = p && p.ok ? list(p.data) : [];
    const paid = rows.reduce((a, r) => a + num(r.summa), 0);
    const k = (cls, title, val, sub) => `<div class="card kpi ${cls}"><div class="k">${title}</div><div class="v">${val}</div><div class="s">${sub || ""}</div></div>`;
    if (!x) { $("kpis").innerHTML = d && !d.ok ? `<div class="err-box">Qarz ma'lumoti olinmadi: ${esc(d.error)}</div>` : ""; return; }
    $("kpis").innerHTML =
      k(num(x.taxDebt) > 0 ? "red" : "green", "Soliq qarzi", mln(x.taxDebt), num(x.taxDebt) > 0 ? "To'lanishi kerak" : "Qarz yo'q") +
      k("blue", "Ortiqcha to'lov", mln(x.overpayment), "Barcha soliqlar bo'yicha") +
      k("", "Hisoblangan", mln(x.calcTaxSum), "Shaxsiy hisobvaraq bo'yicha") +
      k("amber", "To'langan", mln(x.payedTaxSum), p && p.ok ? `${S.data.year} yilda ${rows.length} ta to'lov · ${fmt(paid / 1e6, 1)} mln` : "");
  }

  const R = {};
  R.taxes = () => {
    const taxes = guard("taxes", (d) => {
      let rows = (d && (d.taxList || (d.data && d.data.taxList))) || list(d);
      if (d && Array.isArray(d.regions)) {
        // har hudud (tuman) uchun alohida: «Viloyat, tuman» ustuni bilan
        rows = d.regions.flatMap((g) => (g.taxList || []).map((t) => Object.assign({ _reg: [nm(g.ns11Name), nm(g.ns10Name)].filter(Boolean).join(", ") || `${g.ns10Code}/${g.ns11Code}` }, t)));
        if (!rows.length) return empty("Soliq turlari bo'yicha ortiqcha to'lov yo'q");
        const numKeys = [...new Set(rows.flatMap((r) => Object.keys(r).filter((k) => typeof r[k] === "number" && !/code|ns1|tin/i.test(k))))];
        const label = { pereplata: "Ortiqcha to'lov", debt: "Qarz", nedoimka: "Qarz", saldo: "Saldo" };
        return table(rows, [{ k: "_reg", t: "Hudud (tuman)", f: (v) => `<b>${esc(v)}</b>` }, { k: (r) => r.na2Name || r.taxName, t: "Soliq turi" },
          { k: "na2Code", t: "Kod", f: (v) => esc(v) },
          ...numKeys.map((k) => ({ k, t: label[k] || k, n: true })),
          { k: (r) => r.accountKz || r.account || "", t: "Hisob raqam", f: (v) => `<span class="muted">${esc(v)}</span>` }], { total: true });
      }
      if (!rows.length) return empty("Soliq turlari bo'yicha ortiqcha to'lov yo'q");
      const numKeys = [...new Set(rows.flatMap((r) => Object.keys(r).filter((k) => typeof r[k] === "number" && !/code|ns1|tin/i.test(k))))];
      const label = { pereplata: "Ortiqcha to'lov", debt: "Qarz", nedoimka: "Qarz", saldo: "Saldo" };
      return table(rows, [{ k: (r) => r.na2Name || r.taxName, t: "Soliq turi" },
        { k: "na2Code", t: "Kod", f: (v) => esc(v) },
        ...numKeys.map((k) => ({ k, t: label[k] || k, n: true })),
        { k: (r) => r.accountKz || r.account || "", t: "Hisob raqam", f: (v) => `<span class="muted">${esc(v)}</span>` }], { total: true });
    });
    return box("Soliq turlari bo'yicha saldo", "Hudud (tuman) bo'yicha — ortiqcha to'lovni boshqa soliqqa o'tkazish bo'limidagi ma'lumot", taxes, "taxes");
  };

  const MONTHS = ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr"];
  const PAGE = 50;
  const monthOf = (v) => { const m = String(v || "").match(/^(\d{4})-(\d{2})/); if (m) return m[1] + "-" + m[2];
    const d = /^\d{10,}$/.test(String(v)) ? new Date(+v) : null; return d ? `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}` : "—"; };
  /** «‹ Oldingi | 1 2 3 … | Keyingi ›» — data-pg="oy:sahifa" */
  function pager(mk, page, pages) {
    if (pages <= 1) return "";
    const nums = [...new Set([0, 1, page - 1, page, page + 1, pages - 2, pages - 1].filter((i) => i >= 0 && i < pages))].sort((a, b) => a - b);
    let h = `<button class="pg" data-pg="${mk}:${page - 1}" ${page === 0 ? "disabled" : ""}>‹ Oldingi</button>`;
    nums.forEach((i, j) => { if (j && i - nums[j - 1] > 1) h += `<span class="pg-gap">…</span>`; h += `<button class="pg ${i === page ? "on" : ""}" data-pg="${mk}:${i}">${i + 1}</button>`; });
    return `<div class="pager">${h}<button class="pg" data-pg="${mk}:${page + 1}" ${page >= pages - 1 ? "disabled" : ""}>Keyingi ›</button></div>`;
  }
  R.payments = () => {
    const p = sec("payments");
    const states = {};
    if (p && p.ok && p.data && Array.isArray(p.data.states)) p.data.states.forEach((s) => states[s.code] = nm(s.name));
    const body = guard("payments", (d) => {
      const all = list(d);
      const rows = S.q ? all.filter((r) => JSON.stringify(r).toLowerCase().includes(S.q)) : all;
      if (!all.length) return empty("Bu yilda to'lov yo'q");
      if (!rows.length) return empty("Qidiruv bo'yicha to'lov topilmadi");
      const groups = {};
      rows.forEach((r) => (groups[monthOf(r.paymentDate)] = groups[monthOf(r.paymentDate)] || []).push(r));
      const keys = Object.keys(groups).sort().reverse();
      // ochiq oylar: yil almashganda — joriy oy (yoki eng oxirgi oy)
      const y = S.data.year;
      if (S.payYear !== y) { S.payYear = y; const now = new Date(), cur = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}`; S.payOpen = new Set([keys.includes(cur) ? cur : keys[0]]); S.payPg = {}; }
      const cols = `<tr><th>Sana</th><th>Soliq turi</th><th class="n">Summa</th><th>Holat</th></tr>`;
      let h = "";
      for (const mk of keys) {
        const g = groups[mk].slice().sort((a, b) => String(b.paymentDate).localeCompare(String(a.paymentDate)));
        const open = !!S.q || S.payOpen.has(mk);
        const sum = g.reduce((a, r) => a + num(r.summa), 0);
        const mi = parseInt(mk.slice(5), 10);
        h += `<tbody class="mgrp"><tr class="mhead ${open ? "open" : ""}" data-m="${mk}"><td colspan="2"><span class="caret">▸</span> <b>${esc(MONTHS[mi - 1] || mk)}</b> <span class="muted">${esc(mk.slice(0, 4))}</span></td>
          <td class="n"><b>${fmt(sum)}</b></td><td class="muted">${g.length} ta to'lov</td></tr></tbody>`;
        if (!open) continue;
        const pages = Math.ceil(g.length / PAGE), pg = Math.min(S.payPg[mk] || 0, pages - 1);
        h += "<tbody>" + g.slice(pg * PAGE, pg * PAGE + PAGE).map((r) => `<tr><td>${esc(dateOf(r.paymentDate))}</td><td>${esc(nm(r.na2Name) || "—")}</td><td class="n">${money(r.summa)}</td>
          <td><span class="pill ${r.state == 4 ? "green" : r.state == 3 || r.state == 5 ? "red" : ""}">${esc(states[r.state] || r.state)}</span></td></tr>`).join("") + "</tbody>";
        if (pages > 1) h += `<tbody><tr class="pg-row"><td colspan="4">${pager(mk, pg, pages)}</td></tr></tbody>`;
      }
      const total = rows.reduce((a, r) => a + num(r.summa), 0);
      return `<div class="tbl-wrap flat"><table class="paytbl"><thead>${cols}</thead>${h}</table></div>
        <div class="pay-foot">Jami <b>${rows.length}</b> ta to'lov, <b>${fmt(total)}</b> so'm${S.q ? ` <span class="muted">(qidiruv bo'yicha; yil bo'yicha ${all.length} ta)</span>` : ""}</div>`;
    });
    const now = new Date().getFullYear();
    let ys = `<select id="payYear" ${S.busy ? "disabled" : ""}>`;
    for (let i = now; i >= 2020; i--) ys += `<option ${i === S.data.year ? "selected" : ""}>${i}</option>`;
    ys += "</select>";
    return box("To'lovlar", `${ys}<input class="search" id="q" placeholder="Qidirish…" value="${esc(S.q)}">`, body, "payments");
  };

  const stColor = { approved: "green", rejected: "red", error: "red", processing: "amber", sent: "blue", draft: "", scheduled: "" };
  R.reports = () => {
    const o = S.old || {};
    const yearSel = () => { const now = new Date().getFullYear(); let h = `<select id="oldYear" ${o.busy ? "disabled" : ""}>`; for (let i = now; i >= now - 6; i--) h += `<option ${i === o.year ? "selected" : ""}>${i}</option>`; return h + "</select>"; };
    let body;
    if (o.login !== "in") {
      body = o.busy || o.login === "progress"
        ? `<div class="empty"><span class="spin" style="display:inline-block;vertical-align:middle;margin-right:8px"></span>${esc(o.status || "oldmy.soliq.uz ga kirilmoqda…")}</div>`
        : `<div class="empty">Yuridik shaxslarning soliq hisobotlari faqat oldmy.soliq.uz da. U yerga alohida kiriladi (shu ERI kalit bilan).
           ${o.error ? `<div class="reason" style="margin:8px auto">${esc(o.error)}</div>` : ""}<div style="margin-top:12px"><button class="primary" id="oldLogin">oldmy.soliq.uz ga kirish (ERI)</button></div></div>`;
      return box("Soliq hisobotlari", "oldmy.soliq.uz", body);
    }
    body = (o.busy ? `<div class="busy-bar" style="margin-bottom:12px"><span class="spin"></span>${esc(o.status || "Olinmoqda…")}</div>` : "") + guard("reports", (d) => {
      const tables = (d.tables || []).filter((t) => t.rows.length);
      if (!tables.length) return empty(`${d.year} yilda hisobot yo'q`);
      if (!tables.some((t) => t.status === S.rst)) S.rst = tables[0].status;
      const chips = `<div class="chips" id="rchips">${tables.map((t) => `<button class="chip ${t.status === S.rst ? "on" : ""}" data-s="${t.status}">${esc(t.title)}<b>${t.rows.length}</b></button>`).join("")}</div>`;
      const t = tables.find((x) => x.status === S.rst);
      const skip = new Set(t.headers.map((h, i) => /harakat|действ/i.test(h) || h === "" ? i : -1).filter((i) => i >= 0));
      const ncols = Math.max(t.headers.length, ...t.rows.map((r) => r.cells.length));
      const idx = [...Array(ncols).keys()].filter((i) => !skip.has(i) && t.rows.some((r) => (r.cells[i] || "").trim()));
      const nameIdx = t.headers.findIndex((h) => /^nomi|наимен/i.test(h));
      const head = idx.map((i) => `<th>${esc(t.headers[i] || "")}</th>`).join("") + "<th></th>";
      const rows = t.rows.map((r, ri) => "<tr>" + idx.map((i) => {
        const v = r.cells[i] || "";
        const isState = /holat|состоя|статус/i.test(t.headers[i] || "");
        return `<td>${isState ? `<span class="pill ${stColor[t.status] || ""}">${esc(v)}</span>` : esc(v)}${i === nameIdx && r.reason ? `<div class="reason">Rad etish sababi: ${esc(r.reason)}</div>` : ""}</td>`;
      }).join("") + `<td style="white-space:nowrap">${r.view ? `<button class="mini" data-view="${ri}">Ko'rish</button> ` : ""}${r.export ? `<button class="mini" data-exp="${ri}">Excel</button>` : ""}</td></tr>`).join("");
      S.rrows = t.rows; S.rname = nameIdx;
      return chips + `<div class="tbl-wrap"><table><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>`;
    });
    return box("Soliq hisobotlari", `oldmy.soliq.uz · ${yearSel()}`, body, "reports");
  };

  // np25d — faqat so'rovlar tarixi; haqiqiy dalolatnoma (np25) foydalanuvchi qaroridan keyin qo'shiladi
  R.act = () => box("Solishtirma dalolatnoma", "Soliqlar bo'yicha hisob-kitob holati (KLS)", `<div class="empty">Tez orada — dalolatnoma hududlar va soliq turlari bo'yicha shu yerda ko'rinadi.</div>`);

  R.docs = () => {
    const fac = guard("facturas", (d) => {
      const x = d && (d.data || d);
      const part = (arr, title) => `<div style="margin-bottom:10px"><div class="muted" style="font-weight:600;margin-bottom:6px">${title}</div><div class="stats">${
        (arr || []).map((s) => `<div class="stat"><div class="k">${esc(s.currentStateName)}</div><div class="v">${fmt(s.count)}</div></div>`).join("") || empty()}</div></div>`;
      return part(x.Seller, "Sotuvchi sifatida (chiquvchi)") + part(x.Buyer, "Xaridor sifatida (kiruvchi)");
    });
    const names = { factura: "Hisob-faktura", contract: "Shartnoma", act: "Akt", empowerment: "Ishonchnoma", waybill: "Yuk xati", verificationAct: "Solishtirma dalolatnoma",
      acceptanceTransferAct: "Qabul-topshirish akti", agentFactura: "Agent fakturasi", buildingFactura: "Qurilish fakturasi" };
    const ed = guard("edocs", (d) => {
      const rows = Object.entries(d || {}).filter(([, v]) => v && typeof v === "object" && ("sent" in v || "received" in v))
        .map(([k, v]) => Object.assign({ name: names[k] || k }, v)).filter((r) => num(r.sent) + num(r.received) + num(r.draft) > 0);
      return table(rows, [{ k: "name", t: "Hujjat" },
        { k: "sent", t: "Yuborilgan", n: true }, { k: "sentAccepted", t: "↳ qabul qilingan", n: true }, { k: "sentWaitingReply", t: "↳ kutilmoqda", n: true }, { k: "sentRejected", t: "↳ rad etilgan", n: true },
        { k: "received", t: "Kelgan", n: true }, { k: "receivedAccepted", t: "↳ qabul qilingan", n: true }, { k: "receivedWaitingReply", t: "↳ kutilmoqda", n: true }, { k: "receivedRejected", t: "↳ rad etilgan", n: true }],
        { empty: "E-hujjatlar yo'q" });
    });
    return `<div class="grid2">${box("Hisob-fakturalar holati", "", fac, "facturas")}</div>` + box("Elektron hujjatlar (yuborilgan va kelgan)", "", ed, "edocs");
  };

  R.auto = () => box("Kameral tekshiruvdan oldingi avtomatlashtirilgan tahlil", "Soliq turlari bo'yicha", guard("autocameral", (d) => {
    const rows = list(d);
    const jami = rows.find((r) => String(r.id) === "0");
    const rest = rows.filter((r) => String(r.id) !== "0");
    const cols = [{ k: (r) => r.nameLat || r.nameUz || r.name, t: "Soliq turi" },
      { k: "resultSum", t: "Natija summasi", n: true }, { k: "recalcSum", t: "Qayta hisoblangan", n: true },
      { k: "unexplainedSum", t: "Tushuntirilmagan", n: true }, { k: "reducedSum", t: "Kamaytirilgan", n: true },
      { k: "payedSum", t: "To'langan", n: true }, { k: "remainderSum", t: "Qoldiq", n: true }];
    return table(jami ? rest.concat([Object.assign({}, jami, { nameLat: "JAMI" })]) : rest, cols, { empty: "Tahlil natijasi yo'q" });
  }), "autocameral");

  R.kassa = () => box("Onlayn nazorat-kassa texnikasi", "Fiskal modullar", guard("terminals", (d) => {
    const rows = list(d);
    return table(rows, [{ k: "terminalId", t: "Fiskal modul", f: (v) => `<b>${esc(v)}</b>` },
      { k: "status", t: "Holat", f: (v) => `<span class="pill ${String(v) === "1" ? "green" : "red"}">${String(v) === "1" ? "Faol" : "Nofaol"}</span>` },
      { k: "salePointName", t: "Savdo nuqtasi" }, { k: "salePointAddress", t: "Manzil" },
      { k: (r) => nm(r.ns11Name) || nm(r.ns10Name), t: "Hudud" },
      { k: "ofdCreatedDate", t: "Ro'yxatga olingan", f: (v) => esc(dateOf(v)) },
      { k: "expiryDate", t: "Muddati", f: (v) => { const t = dateOf(v); const late = v && new Date(String(v).slice(0, 10)) < new Date(); return v ? `<span class="pill ${late ? "red" : ""}">${esc(t)}</span>` : ""; } }],
      { empty: "Kassa yo'q" });
  }), "terminals");

  R.org = () => {
    const prof = guard("profile", (d) => {
      const c = d.company || {}, o = d.taxOrgan || {}, r = d.rating || {};
      const row = (k, v) => v ? `<dt>${k}</dt><dd>${esc(v)}</dd>` : "";
      const info = `<dl class="dl">${row("Nomi", c.name)}${row("STIR", c.tin)}${row("Manzil", c.address)}${row("Mahalla", c.mahallaLatn || c.mahallaUz)}${row("Telefon", c.phone)}
        ${row("Email", typeof c.email === "string" ? c.email : "")}${row("Tarmoq", c.sectorNameLatn || c.sectorNameUz)}${row("QQS to'lovchi (sana)", c.vatDate)}
        ${row("Soliq inspeksiyasi", nm(o.taxOrg))}${row("Inspeksiya manzili", nm(o.address))}${row("Inspeksiya telefoni", o.phoneNumber)}
        ${row("Barqarorlik reytingi", r.rating ? `${r.rating} — ${r.ratingPoints} ball (o'rtacha ${r.averageRatingPoints})` : "")}</dl>`;
      const founders = Array.isArray(d.founders) && d.founders.length ? table(d.founders, [{ k: "name", t: "Ta'sischi" }, { k: (x) => x.tin || x.pinfl, t: "STIR / JShShIR", f: (v) => esc(v) },
        { k: "shareSum", t: "Ulush summasi", n: true }, { k: (x) => x.sharePercent != null ? x.sharePercent + "%" : "", t: "Ulush", f: (v) => esc(v) }]) : empty("Ta'sischilar ma'lumoti yo'q");
      return box("Korxona", "", info, "profile") + box("Ta'sischilar", "", founders, "profile");
    });
    const br = guard("branches", (d) => table(list(d), [{ k: (r) => r.name || r.branchName, t: "Filial" }, { k: (r) => r.branchNum || r.code || r.id, t: "Kod", f: (v) => esc(v) },
      { k: (r) => r.address || nm(r.ns11Name) || "", t: "Manzil" }], { empty: "Filial yo'q" }));
    const cert = guard("certificates", (d) => table(list(d), [{ k: "name", t: "Ma'lumotnoma" },
      { k: (r) => r.createdAt || r.date || r.issueDate || "", t: "Sana", f: (v) => esc(dateOf(v)) },
      { k: (r) => r.number || r.docNum || r.id, t: "№", f: (v) => esc(v) }], { empty: "Ma'lumotnoma yo'q" }));
    const acc = guard("accounts", (d) => table(list(d), [{ k: "account", t: "Hisob raqam", f: (v) => `<b>${esc(v)}</b>` }, { k: "mfo", t: "MFO", f: (v) => esc(v) }, { k: "bankName", t: "Bank" }], { empty: "Bank hisobi yo'q" }));
    const p = sec("profile");
    return (p && p.ok ? `<div class="grid2">${prof}</div>` : box("Korxona", "", prof, "profile")) + `<div class="grid2">${box("Filiallar", "", br, "branches")}${box("Bank hisob raqamlari", "", acc, "accounts")}</div>` + box("Soliq qarzi yo'qligi haqida ma'lumotnomalar", "", cert, "certificates");
  };

  function renderPanel() {
    [...$("tabs").children].forEach((b) => b.classList.toggle("on", b.dataset.t === S.tab));
    const scroll = window.scrollY;
    const focus = document.activeElement && document.activeElement.id === "q";
    $("panel").innerHTML = (R[S.tab] || R.taxes)();
    window.scrollTo(0, scroll);
    if ($("oldLogin")) $("oldLogin").onclick = () => api("oldLogin").catch(() => {});
    $("panel").querySelectorAll("[data-ref]").forEach((b) => b.onclick = () => {
      const k = b.dataset.ref;
      b.classList.add("spinning"); b.disabled = true;
      (k === "reports" ? api("oldReload") : api("refreshSection", { key: k })).catch(() => { b.classList.remove("spinning"); b.disabled = false; });
    });
    if ($("payYear")) $("payYear").onchange = (e) => api("year", { year: parseInt(e.target.value, 10) }).catch(() => {});
    $("panel").querySelectorAll("[data-m]").forEach((r) => r.onclick = () => { const m = r.dataset.m; if (S.payOpen.has(m)) S.payOpen.delete(m); else S.payOpen.add(m); renderPanel(); });
    $("panel").querySelectorAll("[data-pg]").forEach((b) => b.onclick = () => { const [m, pg] = b.dataset.pg.split(":"); S.payPg[m] = +pg; renderPanel(); });
    if ($("oldYear")) $("oldYear").onchange = (e) => api("oldYear", { year: parseInt(e.target.value, 10) }).catch(() => {});
    if ($("rchips")) $("rchips").onclick = (e) => { const b = e.target.closest("button"); if (b) { S.rst = b.dataset.s; renderPanel(); } };
    $("panel").querySelectorAll("[data-view]").forEach((b) => b.onclick = async () => {
      const r = S.rrows[+b.dataset.view]; b.disabled = true;
      try { await api("oldView", { path: r.view }); toast("Hisobot brauzerda ochildi"); } catch { /* xabar ko'rsatildi */ } finally { b.disabled = false; }
    });
    $("panel").querySelectorAll("[data-exp]").forEach((b) => b.onclick = async () => {
      const r = S.rrows[+b.dataset.exp]; b.disabled = true;
      const name = [r.cells[S.rname] || "Hisobot", ...r.cells.filter((c) => /^\d{4}$/.test(c))].join(" ").slice(0, 90);
      try { const j = await api("oldExport", { id: r.export, name }); toast("Saqlandi: " + j.path); } catch { /* xabar ko'rsatildi */ } finally { b.disabled = false; }
    });
    const q = $("q");
    if (q) {
      q.oninput = () => { S.q = q.value.trim().toLowerCase(); renderPanel(); };
      if (focus) { q.focus(); q.setSelectionRange(q.value.length, q.value.length); }
    }
  }

  // ---------- holat
  async function poll() {
    let st;
    try { st = await hostRpc({ type: "state" }); } catch { st = null; }
    if (st && st.ok !== false) apply(st);
    setTimeout(poll, st && st.busy ? 600 : 1500);
  }

  async function apply(st) {
    const sig = JSON.stringify(st.keys);
    if (sig !== S.keysSig) {
      S.keysSig = sig;
      $("firmSel").innerHTML = st.keys.map((k) => `<option value="${k.i}">${esc(k.title)}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("");
      const sel = $("keySel"); const prev = localStorage.getItem("kab.key");
      sel.innerHTML = st.keys.length ? st.keys.map((k) => `<option value="${k.i}" ${k.title === prev ? "selected" : ""}>${esc(k.title)}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("")
        : `<option value="-1">${st.busyKind === "keys" ? "E-IMZO dan kalitlar yuklanmoqda…" : "Kalit topilmadi — E-IMZO ishga tushganini tekshiring"}</option>`;
    }
    const inView = st.login === "in" || !!st.preview;
    $("loginView").hidden = inView;
    $("dashView").hidden = !inView;
    $("topActions").hidden = !inView;
    if (st.cur >= 0 && document.activeElement !== $("firmSel")) $("firmSel").value = String(st.cur);
    $("loginBtn").disabled = st.busy;
    $("loginBtn").textContent = st.login === "progress" ? "Kirilmoqda…" : "Kirish";
    const ls = $("loginStatus");
    ls.textContent = st.error ? st.error : st.login === "progress" ? st.status : "";
    ls.className = "status " + (st.error ? "err" : "");
    $("firmSub").textContent = st.user ? `${st.user.name} · STIR ${st.user.tin}` : "my.soliq.uz — faqat o'qiladi";
    $("busyBar").hidden = !(inView && st.busy);
    $("busyText").textContent = st.status;
    $("reloadBtn").disabled = st.busy;
    $("reloadBtn").classList.toggle("spinning", !!st.busy && st.login === "in");
    const busyAll = !!st.busy || !!(st.old && st.old.busy);
    if (busyAll !== S.busy) { S.busy = busyAll; if (inView && S.data) renderPanel(); }
    if (inView && st.error && S.wasBusy && !st.busy) toast(st.error, "err");
    S.wasBusy = st.busy; S.cur = st.cur;
    showCaptcha(st.old || {});
    const oldSig = JSON.stringify(Object.assign({}, st.old || {}, { captcha: undefined }));
    if (oldSig !== S.oldSig) { S.oldSig = oldSig; S.old = st.old; if (inView && S.data && S.tab === "reports") renderPanel(); }
    if (inView && st.ver !== S.ver) {
      S.ver = st.ver;
      try {
        const d = await hostRpc({ type: "data" });
        if (d && d.ok) { S.data = d; renderKpis(); renderPanel(); const dbt = d.sections && d.sections.debt; $("foot").textContent = dbt && dbt.at ? `Qarz ma'lumoti: oxirgi yangilangan ${dbt.at}${dbt.error ? " (kesh)" : ""} · my.soliq.uz` : ""; }
      } catch { /* keyingi so'rovda */ }
    }
  }

  // ---------- captcha (esi.uz) — raqamlarni foydalanuvchi o'zi yozadi
  function showCaptcha(o) {
    const on = o.login === "captcha";
    $("capModal").hidden = !on;
    if (!on) { S.capImg = null; return; }
    if (o.captcha !== S.capImg) {
      S.capImg = o.captcha;
      $("capImg").src = o.captcha || "";
      $("capText").value = "";
      setTimeout(() => $("capText").focus(), 30);
    }
    $("capErr").textContent = o.busy ? (o.status || "") : (o.captchaError || o.error || "");
    $("capErr").className = "status " + (o.busy ? "" : "err");
    $("capOk").disabled = $("capRefresh").disabled = !!o.busy;
  }
  const capSubmit = () => {
    const t = $("capText").value.trim();
    if (!t) { $("capErr").textContent = "Rasmdagi raqamlarni kiriting"; return; }
    api("oldCaptcha", { text: t }).catch(() => {});
  };
  $("capOk").onclick = capSubmit;
  $("capText").onkeydown = (e) => { if (e.key === "Enter") capSubmit(); if (e.key === "Escape") $("capCancel").click(); };
  $("capRefresh").onclick = () => api("oldCaptchaRefresh").catch(() => {});
  $("capImg").onclick = () => $("capRefresh").click();
  $("capCancel").onclick = () => api("oldCaptchaCancel").catch(() => {});

  // ---------- tugmalar
  $("tabs").onclick = (e) => { const b = e.target.closest("button"); if (!b) return; S.tab = b.dataset.t; localStorage.setItem("kab.tab", S.tab); renderPanel(); };
  // firma almashtirish: tanlangan firmaning ERI kaliti bilan qayta kiriladi (parol E-IMZO oynasida)
  $("firmSel").onchange = () => {
    const i = parseInt($("firmSel").value, 10), cur = S.cur;
    if (!(i >= 0) || S.busy || i === cur) { if (cur >= 0) $("firmSel").value = String(cur); return; }
    localStorage.setItem("kab.key", $("firmSel").selectedOptions[0].textContent.replace(" (muddati o'tgan)", ""));
    S.data = null; S.ver = -1; $("kpis").innerHTML = ""; $("panel").innerHTML = "";
    api("login", { key: i }).catch(() => {});
  };
  $("reloadKeys").onclick = () => api("keys").catch(() => {});
  $("loginBtn").onclick = () => {
    const i = parseInt($("keySel").value, 10);
    if (!(i >= 0)) { toast("Avval ERI kalitni tanlang", "err"); return; }
    localStorage.setItem("kab.key", $("keySel").selectedOptions[0].textContent.replace(" (muddati o'tgan)", ""));
    api("login", { key: i }).catch(() => {});
  };
  $("reloadBtn").onclick = () => api("reload").catch(() => {});
  $("logoutBtn").onclick = () => { S.data = null; S.ver = -1; $("kpis").innerHTML = ""; $("panel").innerHTML = ""; api("logout").catch(() => {}); };

  api("keys").catch(() => {});
  poll();
})();
