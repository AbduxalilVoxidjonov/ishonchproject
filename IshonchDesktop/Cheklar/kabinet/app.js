// «Soliq kabineti» — my.soliq.uz ma'lumotlarini ko'rsatish (faqat o'qish). C# bilan aloqa: SoliqCabinetHost.HandleAsync.
(() => {
  const $ = (id) => document.getElementById(id);
  const S = { payOpen: new Set(), payPg: {}, keysSig: "", ver: -1, data: null, tab: localStorage.getItem("kab.tab") || "taxes", wasBusy: false, q: "" };
  try { const f = JSON.parse(localStorage.getItem("kab.actf") || "{}"); S.actFirm = f.f || ""; S.actTax = f.t || ""; S.actReg = f.r || ""; S.actFrom = f.a || ""; S.actTo = f.b || ""; S.actMetric = f.m || ""; } catch { /* eski qiymat */ }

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
  /** Kalit yorlig'i: «STIR — kalit fayli nomi» (fayl bo'lmasa — oddiy sarlavha) */
  const keyLabel = (k) => k.file ? `${String(k.title).split(" — ")[0]} — ${k.file.replace(/\.pfx$/i, "")}` : k.title;
  const pad = (x) => String(x).padStart(2, "0");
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
    return `<div class="card box"><div class="box-head"><h2>${esc(title)}${key ? ` <button class="sec-ref" data-ref="${key}" title="Yangilash" ${S.busy ? "disabled" : ""} ${S.offline ? "hidden" : ""}>${REF}</button>` : ""}</h2><span class="sub">${at}${at && sub ? '<span class="dot">·</span>' : ""}${sub || ""}</span></div>${stale}${body}</div>`;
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

  // Solishtirma dalolatnoma / shaxsiy hisobvaraq (my.soliq.uz → kls-api/yur-kls/full): hudud × soliq turi bo'yicha yil operatsiyalari
  const ACT_COLS = [["termDate", "To'lov muddati", "d"], ["nachislenN", "To'lash uchun hisoblangan"], ["umenshenasN", "Kamaytirilgan"], ["uplochN", "To'langan"], ["vozvrat", "Qaytarilgan"],
    ["saldoTekN", "Qarzdorlik"], ["pereplata", "Ortiqcha to'lov"], ["otrisalka", "Shundan salbiy farq"], ["nachislenP", "Penya"], ["periodP", "Ustama muddati", "d"],
    ["uplochP", "To'langan ustama"], ["saldoTekP", "Qoldiq ustama"], ["izlishUpl", "Ortiqcha to'langan summa"]];
  const zc = (v) => num(v) === 0 ? `<td class="n"></td>` : `<td class="n">${money(v)}</td>`;
  const regOf = (g) => [nm(g.rows[0].ns10Name), nm(g.rows[0].ns11Name)].filter(Boolean).join(", ");
  // sana tezkor tanlovlari: bugungi kundan orqaga
  const isoD = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const presetRange = (k) => {
    const to = new Date(), f = new Date();
    if (k === "d7") f.setDate(f.getDate() - 7); else if (k === "m1") f.setMonth(f.getMonth() - 1); else if (k === "m6") f.setMonth(f.getMonth() - 6); else if (k === "y1") f.setFullYear(f.getFullYear() - 1);
    return [isoD(f), isoD(to)];
  };
  const actPreset = (k) => { const [f, t] = presetRange(k); return S.actFrom === f && S.actTo === t; };
  R.act = () => {
    const now = new Date().getFullYear();
    let ys = `<select id="actYear" ${S.busy ? "disabled" : ""}>`;
    for (let i = now; i >= 2020; i--) ys += `<option ${i === S.data.year ? "selected" : ""}>${i}</option>`;
    ys += "</select>";
    const key = [S.data.year, S.data.ver, S.autoRunning].join("|");
    if (S.actKey !== key) {
      S.actKey = key;
      hostRpc({ type: "actAll" }).then((j) => { if (j && j.ok) { S.actAll = j; if (S.tab === "act") renderPanel(); } });
    }
    const A = S.actAll;
    let body;
    if (!A) body = `<div class="empty">Yuklanmoqda…</div>`;
    else {
      const firms = A.firms || [];
      if (S.actFirm && !firms.some((f) => f.tin === S.actFirm)) S.actFirm = "";
      const sel = `<div class="act-filters"><select id="actFirm" style="font-weight:600"><option value="">Umumiy — barcha firmalar (${firms.filter((f) => f.has).length}/${firms.length})</option>${firms.map((f) => `<option value="${esc(f.tin)}" ${f.tin === S.actFirm ? "selected" : ""}>${esc(f.title)}${f.has ? "" : " — olinmagan"}</option>`).join("")}</select></div>`;
      const shown = firms.filter((f) => !S.actFirm || f.tin === S.actFirm);
      const missing = shown.filter((f) => !f.has);
      const run = S.autoRunning ? `<span class="pill amber">Olinmoqda…</span>` : "";
      const getable = missing.filter((f) => f.hasPw && f.serial);
      const miss = missing.length ? `<div class="err-box" style="margin-bottom:12px">Kabinet ma'lumoti olinmagan: <b>${missing.map((f) => esc(f.title)).join(", ")}</b>
        ${getable.length ? `<div style="margin-top:8px"><button class="primary" id="actGet" style="height:34px" ${S.autoRunning ? "disabled" : ""}>Olinmaganlarni olish (${getable.length})</button> ${run}</div>` : ""}
        ${missing.length > getable.length ? `<div class="muted" style="margin-top:6px">Parol saqlanmagan firmalarni «Avto-yangilash» oynasida qo'shing yoki ularning kaliti bilan kirib «Yangilash»ni bosing.</div>` : ""}</div>` : "";
      const groups = shown.filter((f) => f.has).flatMap((f) => ((f.data && f.data.groups) || []).filter((g) => g.rows && g.rows.length).map((g) => Object.assign({}, g, { _firm: f.title })));
      const multi = shown.filter((f) => f.has).length > 1;
      if (!groups.length) body = sel + miss + (missing.length ? "" : empty(`${A.year} yilda ma'lumot yo'q`));
      else {
        const taxes = [...new Map(groups.map((g) => [g.na2Code, g.na2Code + " — " + nm(g.na2Name)])).entries()].sort((a, b) => a[0] - b[0]);
        const regs = [...new Set(groups.map(regOf))].sort();
        if (S.actReg && !regs.includes(S.actReg)) S.actReg = "";
        const fg = groups.filter((g) => (!S.actTax || String(g.na2Code) === S.actTax) && (!S.actReg || regOf(g) === S.actReg));
        const filters = sel.replace("</div>", `<select id="actTax"><option value="">Barcha soliq turlari (${taxes.length})</option>${taxes.map(([c, t]) => `<option value="${c}" ${String(c) === S.actTax ? "selected" : ""}>${esc(t)}</option>`).join("")}</select>
          <select id="actReg"><option value="">Barcha hududlar (${regs.length})</option>${regs.map((r) => `<option ${r === S.actReg ? "selected" : ""}>${esc(r)}</option>`).join("")}</select>
          <select id="actMetric"><option value="">Barcha ko'rsatkichlar</option>${ACT_COLS.filter((c) => !c[2]).map((c) => `<option value="${c[0]}" ${c[0] === S.actMetric ? "selected" : ""}>Ko'rsatkich: ${esc(c[1])}</option>`).join("")}</select>
          <label class="muted" style="display:inline-flex;align-items:center;gap:6px">Sanadan <input type="date" id="actFrom" value="${esc(S.actFrom || "")}"></label>
          <label class="muted" style="display:inline-flex;align-items:center;gap:6px">gacha <input type="date" id="actTo" value="${esc(S.actTo || "")}"></label>
          <span class="chips" style="margin:0">${[["d0", "Bugun"], ["d7", "1 hafta"], ["m1", "1 oy"], ["m6", "Yarim yil"], ["y1", "1 yil"]].map(([k, t]) => `<button class="chip ${actPreset(k) ? "on" : ""}" data-pre="${k}">${t}</button>`).join("")}</span>
          ${S.actFrom || S.actTo ? `<button class="mini-btn" id="actClr">Tozalash</button>` : ""}</div>`);
        if (!fg.length) body = filters + miss + empty("Tanlangan filtr bo'yicha ma'lumot yo'q");
        else {
          const F = (g) => multi ? `<td>${esc(g._firm)}</td>` : "";
          const FH = multi ? "<th>Firma</th>" : "";
          const sum = ""; // bitta jadval: faqat operatsiyalar (sana bo'yicha)
          let n = 0;
          // penya / avans / saldo qatorlari ko'rsatilmaydi; butunlay nol ustunlar yashiriladi
          const SKIP = /пен[иь]|аван|сальдо/i;
          // faqat saldo/penya qatorlari bo'lgan (nol) hudud ham yo'qolmasin: unda barcha qatorlar ko'rsatiladi
          const ymd = (v) => { const m = String(v || "").match(/^(\d{2})\.(\d{2})\.(\d{4})/); return m ? m[3] + m[2] + m[1] : ""; };
          const from = (S.actFrom || "").replace(/-/g, ""), to = (S.actTo || "").replace(/-/g, "");
          const inR = (r) => { if (!from && !to) return true; const d = ymd(r.operDate) || ymd(r.termDate); return !!d && (!from || d >= from) && (!to || d <= to); };
          const vis = fg.map((g) => { const base = g.rows.filter(inR); const r = base.filter((x) => !SKIP.test(nm(x.operName))); return { g, rows: r.length ? r : base }; }).filter((x) => x.rows.length);
          const cols0 = ACT_COLS.filter((c) => vis.some((x) => x.rows.some((r) => c[2] ? r[c[0]] : num(r[c[0]]) !== 0)));
          const cols1 = cols0.length ? cols0 : ACT_COLS;
          const cols = S.actMetric ? ACT_COLS.filter((c) => c[2] || c[0] === S.actMetric) : cols1;
          const head = `<tr><th>T/R</th>${FH}<th>Hudud</th><th>Soliq turi</th><th>Operatsiya sanasi</th><th>Operatsiya mazmuni</th>${cols.map((c) => `<th class="${c[2] ? "" : "n"}">${esc(c[1])}</th>`).join("")}</tr>`;
          // hammasi sana bo'yicha ketma-ket (eskidan yangiga); sanasi bo'sh qatorlar to'lov muddati bo'yicha
          const flat = vis.flatMap(({ g, rows }) => rows.map((r) => ({ g, r }))).filter(({ r }) => !S.actMetric || num(r[S.actMetric]) !== 0).map((x, i) => ({ x, i, d: ymd(x.r.operDate) || ymd(x.r.termDate) }))
            .sort((a, b) => (a.d < b.d ? -1 : a.d > b.d ? 1 : a.i - b.i)).map((e) => e.x);
          const ACT_PG = +S.actSize || +localStorage.getItem("kab.pgsize") || 20, pages = Math.max(1, Math.ceil(flat.length / ACT_PG)), pg = Math.min((S.payPg && S.payPg.act) || 0, pages - 1);
          const rows = flat.slice(pg * ACT_PG, pg * ACT_PG + ACT_PG).map(({ g, r }, i) =>
            `<tr><td>${pg * ACT_PG + i + 1}</td>${F(g)}<td>${esc(regOf({ rows: [r] }))}</td><td>${esc(g.na2Code)}</td><td>${esc(r.operDate || "")}</td><td class="wrapc">${esc(nm(r.operName))}</td>${cols.map((c) => c[2] ? `<td>${esc(r[c[0]] || "")}</td>` : zc(r[c[0]])).join("")}</tr>`).join("");
          n = flat.length;
          const pagerH = pager("act", pg, pages);
          const bar = `<div class="pg-bar">${pagerH}<label class="muted pg-size">Sahifada: <select class="actSize">${[20, 50, 100].map((v) => `<option ${v === ACT_PG ? "selected" : ""}>${v}</option>`).join("")}</select> qator</label></div>`;
          body = filters + miss + sum + `<div class="muted" style="font-weight:600;margin-bottom:6px">Operatsiyalar (${n})</div>${bar}<div class="tbl-wrap act" data-top="${ACT_PG >= 50 ? 1 : 0}" data-freeze="5"><table class="actt"><thead>${head}</thead><tbody>${rows}</tbody></table></div>${bar}`;
        }
      }
    }
    return box("Solishtirma dalolatnoma — shaxsiy hisobvaraq", `${ys} <span class="muted">so'm</span>`, body, "act");
  };

  // Yig'ma: firma → hudud (tuman) bo'yicha jami; ichida soliq turlari. Oqimlar yig'indi, qoldiqlar oxirgi operatsiyadan.
  const z0 = (v) => num(v) === 0 ? `<td class="n z">0</td>` : `<td class="n">${money(v)}</td>`;
  const SUMF = ["nachislenN", "umenshenasN", "uplochN", "vozvrat", "nachislenP", "uplochP"], SUMB = ["saldoTekN", "pereplata", "saldoTekP", "izlishUpl"];
  const aggG = (g) => { const o = {}; SUMF.forEach((k) => o[k] = g.rows.reduce((a, r) => a + num(r[k]), 0)); const l = g.rows[g.rows.length - 1]; SUMB.forEach((k) => o[k] = num(l[k])); return o; };
  const addA = (a, b) => { const o = {}; [...SUMF, ...SUMB].forEach((k) => o[k] = (a ? a[k] : 0) + b[k]); return o; };
  R.sum = () => {
    const now = new Date().getFullYear();
    let ys = `<select id="actYear" ${S.busy ? "disabled" : ""}>`;
    for (let i = now; i >= 2020; i--) ys += `<option ${i === S.data.year ? "selected" : ""}>${i}</option>`;
    ys += "</select>";
    const key = [S.data.year, S.data.ver, S.autoRunning].join("|");
    if (S.actKey !== key) { S.actKey = key; hostRpc({ type: "actAll" }).then((j) => { if (j && j.ok) { S.actAll = j; if (S.tab === "sum") renderPanel(); } }); }
    const A = S.actAll;
    let body;
    if (!A) body = `<div class="empty">Yuklanmoqda…</div>`;
    else {
      const firms = A.firms || [];
      if (S.actFirm && !firms.some((f) => f.tin === S.actFirm)) S.actFirm = "";
      const sel = `<div class="act-filters"><select id="actFirm" style="font-weight:600"><option value="">Umumiy — barcha firmalar (${firms.filter((f) => f.has).length}/${firms.length})</option>${firms.map((f) => `<option value="${esc(f.tin)}" ${f.tin === S.actFirm ? "selected" : ""}>${esc(f.title)}${f.has ? "" : " — olinmagan"}</option>`).join("")}</select></div>`;
      const shown = firms.filter((f) => !S.actFirm || f.tin === S.actFirm);
      const missing = shown.filter((f) => !f.has);
      const miss = missing.length ? `<div class="err-box" style="margin-bottom:12px">Kabinet ma'lumoti olinmagan: <b>${missing.map((f) => esc(f.title)).join(", ")}</b> — «Solishtirma dalolatnoma» tabida olish mumkin.</div>` : "";
      // ko'rsatkich tanlanadi; satr = hudud (tuman), ustun = soliq turi, katak = shu ko'rsatkich
      const METRICS = [["nachislenN", "Hisoblangan"], ["umenshenasN", "Kamaytirilgan"], ["uplochN", "To'langan"], ["vozvrat", "Qaytarilgan"], ["saldoTekN", "Qarzdorlik"],
        ["pereplata", "Ortiqcha to'lov"], ["nachislenP", "Penya hisoblangan"], ["uplochP", "To'langan ustama"], ["saldoTekP", "Qoldiq ustama"]];
      const mk = METRICS.some((m) => m[0] === S.sumMetric) ? S.sumMetric : (localStorage.getItem("kab.summ") || "nachislenN");
      S.sumMetric = METRICS.some((m) => m[0] === mk) ? mk : "nachislenN";
      const msel = `<select id="sumMetric" style="height:34px;border-radius:9px;border:1px solid var(--line);background:var(--field);padding:0 8px;font-weight:600">${METRICS.map(([k, t]) => `<option value="${k}" ${k === S.sumMetric ? "selected" : ""}>Ko'rsatkich: ${t}</option>`).join("")}</select>`;
      const sel2 = sel.replace("</select></div>", `</select>${msel}</div>`);
      const taxName = new Map(), rowsM = []; // rowsM: {firm, dist, vals: Map(code → qiymat)}
      shown.filter((f) => f.has).forEach((f) => {
        const gs = ((f.data && f.data.groups) || []).filter((g) => g.rows && g.rows.length);
        const dists = new Map();
        gs.forEach((g) => { taxName.set(g.na2Code, nm(g.na2Name)); const r = regOf(g); if (!dists.has(r)) dists.set(r, { vals: new Map(), tot: {} }); const d = dists.get(r), o = aggG(g); d.vals.set(g.na2Code, o[S.sumMetric]); METRICS.forEach(([k]) => d.tot[k] = (d.tot[k] || 0) + o[k]); });
        [...dists.entries()].sort((x, y) => x[0].localeCompare(y[0])).forEach(([r, d]) => rowsM.push({ firm: keyLabel({ title: f.title, file: f.file }), dist: r, vals: d.vals, tot: d.tot }));
      });
      const nz = (v) => num(v) !== 0;
      const live = rowsM.filter((r) => METRICS.some(([k]) => nz(r.tot[k])));
      const codes = [...taxName.keys()].filter((c) => live.some((r) => nz(r.vals.get(c)))).sort((x, y) => x - y);
      const mcols = METRICS.filter(([k]) => live.some((r) => nz(r.tot[k])));
      const mTot = {}; METRICS.forEach(([k]) => mTot[k] = live.reduce((a, r) => a + num(r.tot[k]), 0));
      const manyFirms = new Set(live.map((r) => r.firm)).size > 1;
      let h = "", prevFirm = null, seq = 0; const colTot = new Map(codes.map((c) => [c, 0])); let all = 0;
      live.forEach((r) => {
        let tot = 0;
        const cs = codes.map((c) => { const v = num(r.vals.get(c)); tot += v; colTot.set(c, colTot.get(c) + v); return z0(v); }).join("");
        all += tot;
        h += `<tr><td class="seq">${++seq}</td><td class="ind0">${esc(r.dist)}</td><td class="firmc">${esc(r.firm)}</td>${mcols.map(([k]) => z0(r.tot[k])).join("")}${cs}<td class="n tot">${money(tot)}</td></tr>`;
      });
      const foot = live.length > 1 ? `<tr class="dist"><td></td><td>JAMI</td><td></td>${mcols.map(([k]) => `<td class="n">${money(mTot[k])}</td>`).join("")}${codes.map((c) => `<td class="n">${money(colTot.get(c))}</td>`).join("")}<td class="n">${money(all)}</td></tr>` : "";
      const mname = METRICS.find((m) => m[0] === S.sumMetric)[1];
      body = sel2 + miss + (live.length ? `<div class="tbl-wrap act"><table class="sumtbl"><thead><tr><th>T/R</th><th>Hudud (tuman)</th><th>Firma</th>${mcols.map(([k, t]) => `<th class="n sth mh">${t}</th>`).join("")}${codes.map((c) => `<th class="n sth"><b>${esc(c)}</b><br><span>${esc(taxName.get(c))}</span></th>`).join("")}<th class="n sth"><b>Jami</b></th></tr></thead><tbody>${h}${foot}</tbody></table></div>
        <div class="am-note" style="margin-top:8px">«${esc(mname)}» — ${/^(nachislenN|umenshenasN|uplochN|vozvrat|nachislenP|uplochP)$/.test(S.sumMetric) ? "yil bo'yicha yig'indi" : "oxirgi operatsiya holati"}. Hamma qiymati nol bo'lgan hudud va soliq turlari ko'rsatilmaydi.</div>` : empty(`${A.year} yilda «${mname}» bo'yicha ma'lumot yo'q`));
    }
    return box("Yig'ma — tumanlar bo'yicha jami", `${ys} <span class="muted">so'm</span>`, body, "act");
  };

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

  /** Keng jadval: birinchi N ustun qotadi (surilmaydi), 50+ qatorda tepada ham gorizontal aylantirish chiqadi. */
  function setupWide(wrap) {
    const t = wrap.querySelector("table"); if (!t) return;
    const n = +wrap.dataset.freeze || 0, ths = [...t.querySelectorAll("thead th")].slice(0, n);
    let left = 0;
    const lefts = ths.map((th) => { const l = left; left += th.getBoundingClientRect().width; return l; });
    t.querySelectorAll("tr").forEach((tr) => [...tr.children].slice(0, n).forEach((c, i) => {
      if (tr.children.length < n) return;
      c.classList.add("frz"); c.style.left = lefts[i] + "px";
      if (i === n - 1) c.classList.add("frz-last");
    }));
    if (wrap.dataset.top === "1") {
      const top = document.createElement("div"); top.className = "topscroll";
      const sp = document.createElement("div"); sp.style.width = t.scrollWidth + "px"; sp.style.height = "1px"; top.appendChild(sp);
      wrap.parentNode.insertBefore(top, wrap);
      let lock = false;
      top.onscroll = () => { if (!lock) { lock = true; wrap.scrollLeft = top.scrollLeft; lock = false; } };
      wrap.onscroll = () => { if (!lock) { lock = true; top.scrollLeft = wrap.scrollLeft; lock = false; } };
    }
  }
  function renderPanel() {
    localStorage.setItem("kab.actf", JSON.stringify({ f: S.actFirm, t: S.actTax, r: S.actReg, a: S.actFrom, b: S.actTo, m: S.actMetric }));
    const offOk = (t) => t === "act" || t === "sum";
    const tab = S.offline && !offOk(S.tab) ? "act" : S.tab;
    [...$("tabs").children].forEach((b) => { b.classList.toggle("on", b.dataset.t === tab); b.hidden = !!S.offline && !offOk(b.dataset.t); });
    const scroll = window.scrollY;
    const focus = document.activeElement && document.activeElement.id === "q";
    $("panel").innerHTML = (R[tab] || R.taxes)();
    window.scrollTo(0, scroll);
    if ($("oldLogin")) $("oldLogin").onclick = () => api("oldLogin").catch(() => {});
    $("panel").querySelectorAll("[data-ref]").forEach((b) => b.onclick = () => {
      const k = b.dataset.ref;
      b.classList.add("spinning"); b.disabled = true;
      (k === "reports" ? api("oldReload") : api("refreshSection", { key: k })).catch(() => { b.classList.remove("spinning"); b.disabled = false; });
    });
    $("panel").querySelectorAll(".tbl-wrap[data-freeze]").forEach(setupWide);
    if ($("actYear")) $("actYear").onchange = (e) => api("year", { year: parseInt(e.target.value, 10) }).catch(() => {});
    if ($("actTax")) $("actTax").onchange = (e) => { S.payPg.act = 0; S.actTax = e.target.value; renderPanel(); };
    if ($("actFrom")) $("actFrom").onchange = (e) => { S.payPg.act = 0; S.actFrom = e.target.value; renderPanel(); };
    if ($("actTo")) $("actTo").onchange = (e) => { S.payPg.act = 0; S.actTo = e.target.value; renderPanel(); };
    $("panel").querySelectorAll("[data-pre]").forEach((b) => b.onclick = () => {
      const k = b.dataset.pre; S.payPg.act = 0;
      if (actPreset(k)) { S.actFrom = S.actTo = ""; } else { [S.actFrom, S.actTo] = presetRange(k); }
      renderPanel();
    });
    $("panel").querySelectorAll(".actSize").forEach((el) => el.onchange = (e) => { S.actSize = +e.target.value; localStorage.setItem("kab.pgsize", S.actSize); S.payPg.act = 0; renderPanel(); });
    if ($("actClr")) $("actClr").onclick = () => { S.payPg.act = 0; S.actFrom = S.actTo = ""; renderPanel(); };
    if ($("actMetric")) $("actMetric").onchange = (e) => { S.payPg.act = 0; S.actMetric = e.target.value; renderPanel(); };
    if ($("actReg")) $("actReg").onchange = (e) => { S.payPg.act = 0; S.actReg = e.target.value; renderPanel(); };
    if ($("sumMetric")) $("sumMetric").onchange = (e) => { S.sumMetric = e.target.value; localStorage.setItem("kab.summ", S.sumMetric); renderPanel(); };
    if ($("actFirm")) $("actFirm").onchange = (e) => { S.payPg.act = 0; S.actFirm = e.target.value; renderPanel(); };
    if ($("actGet")) $("actGet").onclick = () => {
      const ser = ((S.actAll && S.actAll.firms) || []).filter((f) => !f.has && f.hasPw && f.serial && (!S.actFirm || f.tin === S.actFirm)).map((f) => f.serial);
      api("autoRun", { serials: ser }).then(() => { toast("Olinmoqda — E-IMZO oynasiga qarang"); S.autoRunning = true; S.actKey = ""; renderPanel(); }).catch(() => {});
    };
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
    S.keys = st.keys;
    const wasRun = S.autoRunning;
    S.autoRunning = !!(st.auto && st.auto.running);
    if (wasRun !== S.autoRunning && S.data && (S.tab === "act" || S.tab === "sum")) setTimeout(renderPanel, 0);
    $("autoDot").hidden = !S.autoRunning && !S.autoOn;
    $("autoDot").classList.toggle("run", S.autoRunning);
    const sig = JSON.stringify(st.keys);
    if (sig !== S.keysSig) {
      S.keysSig = sig;
      $("firmSel").innerHTML = st.keys.map((k) => `<option value="${k.i}">${esc(k.title)}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("");
      const sel = $("keySel"); const prev = localStorage.getItem("kab.key");
      sel.innerHTML = st.keys.length ? st.keys.map((k) => `<option value="${k.i}" ${keyLabel(k) === prev ? "selected" : ""}>${esc(keyLabel(k))}${k.expired ? " (muddati o'tgan)" : ""}</option>`).join("")
        : `<option value="-1">${st.busyKind === "keys" ? "E-IMZO dan kalitlar yuklanmoqda…" : "Kalit topilmadi — E-IMZO ishga tushganini tekshiring"}</option>`;
    }
    S.autoFirms = st.auto ? st.auto.firms : 0;
    const live = st.login === "in" || !!st.preview;
    if (live) S.showLogin = false;
    // kirilmagan, lekin saqlangan firmalar bor: umumiy ko'rinish (keshdagi ma'lumot) — kirish shart emas
    const off = !live && S.autoFirms > 0 && !S.showLogin;
    if (off !== !!S.offline) { S.offline = off; if (S.data) renderPanel(); }
    const inView = live || off;
    $("firmSel").hidden = off;
    $("logoutBtn").textContent = off ? "Kalit bilan kirish" : "Chiqish";
    $("backOffline").hidden = !(S.autoFirms > 0);
    $("loginView").hidden = inView;
    $("dashView").hidden = !inView;
    $("topActions").hidden = !inView;
    if (st.cur >= 0 && document.activeElement !== $("firmSel")) $("firmSel").value = String(st.cur);
    $("loginBtn").disabled = st.busy;
    $("loginBtn").textContent = st.login === "progress" ? "Kirilmoqda…" : "Kirish";
    const ls = $("loginStatus");
    ls.textContent = st.error ? st.error : st.login === "progress" ? st.status : "";
    ls.className = "status " + (st.error ? "err" : "");
    $("firmSub").textContent = off ? "Barcha firmalar — saqlangan ma'lumot" : st.user ? `${st.user.name} · STIR ${st.user.tin}` : "my.soliq.uz — faqat o'qiladi";
    $("busyBar").hidden = !(inView && st.busy);
    $("busyText").textContent = st.status;
    $("reloadBtn").disabled = st.busy || (off && S.autoRunning);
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
  $("reloadBtn").onclick = () => S.offline
    ? api("autoRun").then(() => { toast("Yangilanmoqda — E-IMZO oynasiga qarang"); S.autoRunning = true; S.actKey = ""; renderPanel(); }).catch(() => {})
    : api("reload").catch(() => {});
  $("backOffline").onclick = () => { S.showLogin = false; };
  $("logoutBtn").onclick = () => { if (S.offline) { S.showLogin = true; return; } S.data = null; S.ver = -1; $("kpis").innerHTML = ""; $("panel").innerHTML = ""; api("logout").catch(() => {}); };

  // ---------- avtomatik yangilash oynasi
  let autoTimer = null;
  async function autoLoad(force) {
    const j = await hostRpc({ type: "autoGet" });
    if (!j || !j.ok) return;
    S.autoOn = !!j.auto.enabled;
    $("autoDot").hidden = !S.autoRunning && !S.autoOn;
    const sig = JSON.stringify(j.auto);
    const typing = $("autoBody").contains(document.activeElement) && document.activeElement.tagName === "INPUT";
    if (!force && (sig === S.autoSig || typing)) { S.auto = j.auto; return; }
    S.autoSig = sig; S.auto = j.auto; renderAuto();
  }
  function renderAuto() {
    const a = S.auto; if (!a) return;
    const keys = S.keys || [];
    const have = new Set(a.firms.map((f) => f.serial));
    const free = keys.filter((k) => !have.has(k.serial) && !k.expired);
    const times = (S.autoTimes || a.times);
    S.autoTimes = times;
    const firms = a.firms.length ? a.firms.map((f) => {
      const res = f.lastRun ? `Oxirgi: ${esc(f.lastRun)} — <span class="${/^Yangilandi/.test(f.lastResult) ? "good" : "bad"}">${esc(f.lastResult)}</span>` : "Hali yangilanmagan";
      return `<div class="am-firm" data-s="${esc(f.serial)}">
        <div><div class="t">${esc(f.file ? keyLabel(f) : f.title)}</div><div class="s">${f.file ? `${esc(f.title.replace(/^\d+ — /, ""))}<br>` : ""}${f.hasPw ? "Parol saqlangan (shifrlangan)" : '<span class="bad">Parol saqlanmagan — avtomatik kirib bo\'lmaydi</span>'} · ${res}</div></div>
        <div class="acts">
          <label class="switch" style="font-weight:500"><input type="checkbox" data-on ${f.on ? "checked" : ""}> yoqilgan</label>
          <input type="password" data-pw placeholder="${f.hasPw ? "Yangi parol (o'zgartirish)" : "Kalit paroli"}" autocomplete="new-password" style="width:170px">
          <button class="mini-btn" data-save>Saqlash</button>
          <button class="mini-btn" data-now ${a.running || !f.hasPw ? "disabled" : ""}>Hozir yangilash</button>
          <button class="mini-btn danger" data-del>Olib tashlash</button>
        </div></div>`;
    }).join("") : `<div class="muted" style="padding:6px 0">Hali firma qo'shilmagan.</div>`;
    $("autoBody").innerHTML = `
      <div class="am-sec"><div class="am-row"><label class="switch"><input type="checkbox" id="autoEn" ${a.enabled ? "checked" : ""}> Belgilangan vaqtda avtomatik yangilansin</label>
        ${a.running ? `<span class="pill amber">Yangilanmoqda: ${esc(a.status || "")}</span> <button class="mini-btn danger" id="autoStop">To'xtatish</button>` : ""}</div>
        <div class="times" id="autoTimes">${times.map((t, i) => `<span class="time-chip"><input type="time" value="${esc(t)}" data-t="${i}"><button data-rt="${i}" title="Olib tashlash">✕</button></span>`).join("")}
          <button class="mini-btn" id="addTime">+ vaqt qo'shish</button></div>
        <div style="margin-top:10px"><label class="switch" style="font-weight:500"><input type="checkbox" id="autoRem" ${a.remember6h ? "checked" : ""}> E-IMZO oynasida «Запомнить на 6 час.» belgisi qo'yilsin (6 soat ichida parol qayta so'ralmaydi)</label></div>
        <div class="am-note" style="margin-top:8px">Kompyuter va E-IMZO ishlab turishi kerak. Vaqtida kompyuter o'chiq bo'lsa — yoqilgach 3 soat ichida bajariladi. Faqat o'qiladi, soliqqa hech narsa yuborilmaydi.</div>
        <div style="margin-top:10px"><button class="primary" id="autoSaveT" style="height:34px">Vaqtlarni saqlash</button></div></div>
      <div class="am-sec"><h3>Firmalar (ERI kalitlar)</h3>${firms}
        <div class="am-add">${free.length ? `<select id="addKey">${free.map((k) => `<option value="${esc(k.serial)}">${esc(keyLabel(k))}</option>`).join("")}</select>
          <input type="password" id="addPw" placeholder="Kalit paroli" autocomplete="new-password"><button class="primary" id="addFirm" style="height:34px">Firma qo'shish</button>`
          : `<span class="muted">${keys.length ? "Barcha kalitlar qo'shilgan." : "Kalitlar yuklanmagan — E-IMZO ishga tushganini tekshirib, kalitlar ro'yxatini yangilang."}</span> <button class="mini-btn" id="addKeysReload">Kalitlarni o'qish</button>`}
          ${a.firms.some((f) => f.hasPw) ? `<button class="mini-btn" id="runAll" ${a.running ? "disabled" : ""}>Hammasini hozir yangilash</button>` : ""}</div>
        <div class="am-note" style="margin-top:10px">Kalit paroli shu kompyuterda, faqat shu Windows foydalanuvchisi ochadigan qilib shifrlab saqlanadi (DPAPI). U E-IMZO parol oynasi ochilganda o'zi kiritiladi. Parolni o'chirish uchun «Olib tashlash»ni bosing.</div></div>`;
    const b = $("autoBody");
    const timesNow = () => [...b.querySelectorAll("[data-t]")].map((i) => i.value).filter(Boolean);
    b.querySelectorAll("[data-t]").forEach((i) => i.onchange = () => { S.autoTimes = timesNow(); });
    b.querySelectorAll("[data-rt]").forEach((x) => x.onclick = () => { S.autoTimes = timesNow().filter((_, i) => i !== +x.dataset.rt); renderAuto(); });
    $("addTime").onclick = () => { S.autoTimes = timesNow().concat(["12:00"]); renderAuto(); };
    $("autoSaveT").onclick = () => api("autoSave", { enabled: $("autoEn").checked, remember: $("autoRem").checked, times: timesNow() }).then(() => { S.autoTimes = null; toast("Saqlandi"); autoLoad(true); }).catch(() => {});
    $("autoEn").onchange = $("autoRem").onchange = () => $("autoSaveT").click();
    if ($("autoStop")) $("autoStop").onclick = () => api("autoStop").catch(() => {});
    if ($("runAll")) $("runAll").onclick = () => api("autoRun").then(() => { toast("Yangilash boshlandi — E-IMZO oynasiga qarang"); autoLoad(true); }).catch(() => {});
    if ($("addKeysReload")) $("addKeysReload").onclick = () => api("keys").then(() => setTimeout(() => autoLoad(true), 1500)).catch(() => {});
    if ($("addFirm")) $("addFirm").onclick = () => {
      const pw = $("addPw").value;
      if (!pw) { toast("Kalit parolini kiriting", "err"); return; }
      api("autoFirm", { serial: $("addKey").value, password: pw, on: true }).then(() => { toast("Firma qo'shildi"); autoLoad(true); }).catch(() => {});
    };
    b.querySelectorAll(".am-firm").forEach((row) => {
      const serial = row.dataset.s;
      row.querySelector("[data-save]").onclick = () => {
        const pw = row.querySelector("[data-pw]").value;
        api("autoFirm", { serial, on: row.querySelector("[data-on]").checked, password: pw ? pw : null }).then(() => { toast("Saqlandi"); autoLoad(true); }).catch(() => {});
      };
      row.querySelector("[data-now]").onclick = () => api("autoRun", { serial }).then(() => { toast("Yangilash boshlandi — E-IMZO oynasiga qarang"); autoLoad(true); }).catch(() => {});
      row.querySelector("[data-del]").onclick = () => { if (confirm("Firma va uning saqlangan paroli o'chirilsinmi?")) api("autoRemove", { serial }).then(() => autoLoad(true)).catch(() => {}); };
    });
  }
  $("autoBtn").onclick = () => {
    $("autoModal").hidden = false; S.autoTimes = null; S.autoSig = "";
    if (!S.keys || !S.keys.length) api("keys").catch(() => {});
    autoLoad(true);
    clearInterval(autoTimer); autoTimer = setInterval(() => autoLoad(false), 2000);
  };
  $("autoClose").onclick = () => { $("autoModal").hidden = true; clearInterval(autoTimer); };
  autoLoad(true);
  setInterval(() => { if ($("autoModal").hidden) autoLoad(false); }, 15000);

  api("keys").catch(() => {});
  poll();
})();
