// IKPU bo'yicha sotuv: yuklangan cheklardan har bir IKPU qaysi oyda qancha sotilgani; Didox kirim reestri berilsa —
// har oy yonidagi ustunda solishtirish (limit / kirimdan oshib ketgan).
(() => {
  const $ = (id) => document.getElementById(id);
  const { api, toast, esc } = window.App;
  const I = { ver: -1, res: null, filter: "all", q: "", page: 0, size: [20, 50, 100].includes(+localStorage.getItem("ikSize")) ? +localStorage.getItem("ikSize") : 50,
              fm: "", kind: "all", soldOnly: localStorage.getItem("ikSoldOnly") === "1", busy: false, wasBusy: false,
              touched: { kirim: false, checks: false }, openYears: new Set(), sort: loadSort() };
  const KIND = { m: "Markirovkali", u: "Markirovkasiz" };
  // Saralash: ustun sarlavhasini bosish — ▲ o'sish, ▼ kamayish, uchinchisi — odatiy tartib (IKPU bo'yicha)
  function loadSort() {
    try { const v = JSON.parse(localStorage.getItem("ikSort") || "null"); return v && v.key && (v.dir === 1 || v.dir === -1) ? v : { key: "", dir: 1 }; }
    catch { return { key: "", dir: 1 }; }
  }
  // Fiskal modul tanlangan bo'lsa — shu FM dagi sotuv; aks holda — hammasi
  const sArr = (r) => I.fm ? ((r.byFm || {})[I.fm] || []) : r.s;
  const nArr = (r) => I.fm ? ((r.byFmN || {})[I.fm] || []) : r.n;
  const perS = (r) => I.fm ? sArr(r).reduce((a, b) => a + (b || 0), 0) : r.periodS;
  const soldIn = (r) => perS(r) !== 0 || nArr(r).some((x) => x > 0);
  const nf = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 3 });
  const n = (v) => nf.format(v || 0);
  const nf1 = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 1 });
  const MON = ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr"];
  const mTitle = (k) => { const [y, m] = k.split("-"); return `${MON[+m - 1]} ${y}`; };
  const mShort = (k) => { const [y, m] = k.split("-"); return `${MON[+m - 1].slice(0, 3)} ${y.slice(2)}`; };
  const dTitle = (d) => d && d.length === 10 ? `${d.slice(8)}.${d.slice(5, 7)}.${d.slice(0, 4)}` : (d || "");
  // Kirim manbai: Didox reestri (kunma-kun, markirovka kodlari bilan); eski saqlangan hisobda boshqa format bo'lishi mumkin
  const isDidox = () => !!(I.res && I.res.summary.kirimFormat === "Didox reestr");
  const src = () => "Didox reestrida";
  // Shu oydagi kirim sanalari (Didox): «04.12.2026 — 5»
  const daysIn = (r, m) => Object.entries(r.days || {}).filter(([d]) => d.startsWith(m)).map(([d, v]) => `${dTitle(d)} — ${n(v)}`);

  // ---------- davr (joriy yil boshidan joriy oygacha)
  const now = new Date(), pad = (x) => String(x).padStart(2, "0");

  // ---------- fayl / papka
  // Kirim — cheklar bilan birga yuklangan Didox reestri (qo'lda tanlanmaydi); hisoblashda avtomatik solishtiriladi
  const showKirim = (ik) => {
    const el = $("ikKirimName"), [r1, r2] = (ik.didox || "").split("|");
    const per = r1 && r2 ? `${dTitle(r1)} — ${dTitle(r2)}` : "";
    // cheklar reestrdan oldinroq boshlansa — o'sha oylardagi sotuv «kirimsiz» bo'lib oshgan chiqadi
    const gap = ik.kirim && r1 && ik.checksFrom && ik.checksFrom < r1.slice(0, 7);
    const t = !ik.kirim ? "Yuklanmagan — «Cheklarni yuklash» da «Didox'dan kirim reestrini ham yuklash» yoqilgan holda yuklang"
      : gap ? `Reestr ${per} — cheklar esa ${mTitle(ik.checksFrom)} dan. «Cheklarni yuklash» ni qayta bosing: reestr cheklar boshidan olinadi`
      : `Didox reestr: ${per}` + (ik.excluded ? ` · ${ik.excluded} ta ta'minotchi olinmaydi` : "");
    el.textContent = t; el.title = ik.kirim ? `${t}
${ik.kirim}` : t;
    el.classList.toggle("none", !ik.kirim); el.classList.toggle("warn", !!gap);
    $("ikSuppliers").disabled = !ik.kirim;
  };
  $("ikSuppliers").onclick = () => window.App.openSuppliers(I.firm);
  $("ikChecks").oninput = () => I.touched.checks = true;
  // Tanlangan papka boshqa firmaniki bo'lsa (yoki ichida bir nechta firma bo'lsa) — darhol xatolik
  $("ikPickChecks").onclick = () => api("pickFolder", { start: $("ikChecks").value }).then(async (j) => {
    if (!j.path) return;
    const c = await window.App.hostRpc({ type: "ikpu.checkDir", checks: j.path });
    if (!c || !c.ok) { const e = (c && c.error) || "Xatolik"; setStatus(e, true); return toast(e, "err"); }
    $("ikChecks").value = j.path; I.touched.checks = true;
    // papka tanlangach — o'zi hisoblanadi
    api("ikpu.calc", { checks: j.path }).then(() => { setStatus("Hisoblanmoqda…"); I.busy = true; sync(); }).catch((e) => setStatus(e.message, true));
  }).catch(() => {});

  // ---------- firma
  I.firm = null;
  async function loadFirms() {
    const j = await window.App.hostRpc({ type: "ikpu.firms" });
    if (!j || !j.ok) return;
    const sel = $("ikFirm");
    sel.innerHTML = j.firms.length
      ? (j.sel ? "" : `<option value="">— Firmani tanlang —</option>`) + j.firms.map((f) => `<option value="${esc(f.tin)}">${esc(f.name)} — ${esc(f.tin)}</option>`).join("")
      : `<option value="">Firma papkalari topilmadi — avval cheklarni yuklang</option>`;
    sel.value = j.sel || "";
    I.firms = j.firms;
  }
  loadFirms();
  $("ikFirm").onfocus = loadFirms;   // yangi yuklangan firma ham ro'yxatga tushsin
  $("ikFirm").onchange = (e) => {
    const tin = e.target.value; if (!tin) return;
    api("ikpu.firm", { tin }).then(() => {
      I.touched = { kirim: false, checks: false };
      clearRes("Yuklanmoqda…");
    }).catch(() => { $("ikFirm").value = I.firm || ""; });
  };

  // Tanlangan firmada hali hisob yo'q (yoki o'qilmoqda) — jadval tozalanadi
  function clearRes(msg) {
    I.res = null; I.page = 0;
    $("ikPager").hidden = true;
    ["ikStSold", "ikStLines", "ikStOver", "ikStOverQty", "ikStMiss", "ikStMark"].forEach((id) => $(id).textContent = "—");
    $("ikFm").innerHTML = `<option value="">Barchasi</option>`; I.fm = "";
    $("ikWrap").innerHTML = `<div class="empty"><div>${msg}</div></div>`;
    sync();
  }
  $("ikExport").onclick = () => {
    $("ikExport").disabled = true;
    api("ikpu.export").then((j) => toast("Excel saqlandi: " + j.path, "ok")).catch(() => {}).finally(sync);
  };

  // «Tavsiya»: pastdagi jadval qizargan IKPU lar tavsiya bo'yicha almashtirilgan holda ko'rsatiladi; qayta bosilsa — asl holat
  I.plan = false;
  $("ikPlan").onclick = () => {
    const on = !I.plan;
    $("ikPlan").disabled = true;
    setStatus(on ? "Tavsiya qo'llanmoqda…" : "Asl holat tiklanmoqda…");
    api("ikpu.plan", { on }).then((r) => { I.plan = !!r.on; if (r.busy) { I.busy = true; setStatus("Hisoblanmoqda…"); }
      else if (r.on) toast((r.fixedQty ? `Miqdori narxga teng ${n(r.fixedQty)} ta chek qatori 1 ga tuzatildi. ` : "") + `Qizargan ${n(r.total)}: boshqa IKPU ga o'tkazildi ${n(r.placed)}` + (r.cut > 0.0005 ? `. O'tkazib bo'lmadi: ${n(r.cut)}` : "")
        + (r.junk ? `. Tovardan juda ko'p (xato) miqdorli cheklar tegilmadi: ${n(r.junk)} ta` : ""), r.cut > 0.0005 ? "err" : "ok");
      showPlanBtn(); })
      .catch((e) => setStatus(e.message, true)).finally(sync);
  };
  $("ikChanges").onclick = () => {
    $("ikChanges").disabled = true;
    api("ikpu.changes").then((r) => toast("Saqlandi: " + r.path, "ok")).catch(() => {}).finally(() => $("ikChanges").disabled = false);
  };
  function showPlanBtn() {
    $("ikChanges").hidden = !I.plan;
    const b = $("ikPlan");
    b.classList.toggle("on", I.plan);
    b.lastChild.textContent = I.plan ? "Tavsiya (yoqilgan)" : "Tavsiya";
    b.title = I.plan ? "Jadval tavsiya bo'yicha almashtirilgan holda ko'rsatilmoqda — bosilsa asl holatga qaytadi"
      : "Qizargan IKPU lar o'rniga mos IKPU larni qo'yib ko'rsatish (jadval o'zgaradi)";
  }

  function setStatus(t, err) { const el = $("ikStatus"); el.textContent = t; el.classList.toggle("err", !!err); el.title = t; }
  function sync() { $("ikPlan").disabled = I.busy || !I.res; $("ikExport").disabled = I.busy || !I.res; $("ikFirm").disabled = I.busy; }

  window.onAppState = (s) => {
    const ik = s.ikpu || {};
    if (ik.firm !== I.firm) {
      I.firm = ik.firm || "";
      I.touched = { kirim: false, checks: false };
      if ($("ikFirm").value !== I.firm) { if ([...$("ikFirm").options].some((o) => o.value === I.firm)) $("ikFirm").value = I.firm; else loadFirms(); }
    }
    showKirim(ik);
    if (!I.touched.checks && document.activeElement !== $("ikChecks")) $("ikChecks").value = ik.checks || "";
    I.busy = !!s.busy;
    const mine = s.busyKind === "ikpu";
    if (mine) { I.lastKind = s.busyKind; setStatus(s.status + (s.logs.length ? "  · " + s.logs[s.logs.length - 1].m.trim() : "")); }
    if (I.wasBusy && !mine && s.error) { setStatus("Xatolik: " + s.error, true); toast(s.error, "err"); }
    I.wasBusy = mine;
    sync();
    if (!!ik.plan !== I.plan) { I.plan = !!ik.plan; showPlanBtn(); }
    if (ik.ver !== I.ver) {
      I.ver = ik.ver;
      if (ik.ready) load();
      else if (!mine) {
        const f = (I.firms || []).find((x) => x.tin === I.firm);
        clearRes(ik.loading ? "Saqlangan hisob o'qilmoqda…"
          : I.firm ? `«${esc(f ? f.name : I.firm)}» bo'yicha cheklar topilmadi — «Cheklarni yuklash» da yuklang (keyin o'zi hisoblanadi)` : "Yuqorida firmani tanlang");
        if (!ik.loading) setStatus(I.firm ? "Bu firma bo'yicha hisob yo'q: cheklar yuklangach jadval o'zi hisoblanadi." : "Firmani tanlang.");
      }
    }
  };

  async function load() {
    const j = await window.App.hostRpc({ type: "ikpu.result" });
    if (!j || !j.ok) return;
    I.res = j.res;
    const r = I.res, sm = r.summary, k = r.hasKirim;
    // FM ro'yxati (tanlangani yangi natijada bo'lmasa — «Barchasi»)
    const fms = sm.allFms || [];
    if (I.fm && !fms.includes(I.fm)) I.fm = "";
    // Faol / Nofaol bo'yicha guruhlab (holati cheklar papkasi nomidan yoki my.soliq.uz ro'yxatidan)
    const st = j.fmStatus || {};
    const opt = (f) => `<option value="${esc(f)}">${esc(f)}${f in st ? (st[f] ? "  ● Faol" : "  ○ Nofaol") : ""}</option>`;
    const grp = (title, list) => list.length ? `<optgroup label="${title} (${list.length})">${list.map(opt).join("")}</optgroup>` : "";
    const act = fms.filter((f) => st[f] === true), off = fms.filter((f) => st[f] === false), unk = fms.filter((f) => !(f in st));
    $("ikFm").innerHTML = `<option value="">Barchasi (${fms.length})</option>`
      + grp("Faol", act) + grp("Nofaol", off) + grp("Holati noma'lum", unk);
    $("ikFm").value = I.fm;
    $("ikStMark").textContent = n(sm.marked);
    document.body.classList.toggle("nok", !k);
    $("ikStats").classList.toggle("nok", !k);
    if (!k && I.filter !== "all") setFilter("all");
    $("ikStSold").textContent = n(sm.sold);
    $("ikStLines").textContent = n(sm.periodLines);
    $("ikStOver").textContent = n(sm.over);
    $("ikStOverQty").textContent = n(sm.overQty);
    $("ikStMiss").textContent = n(sm.missing);
    const ign = Object.entries(sm.ignored || {}).map(([a, b]) => `${a}: ${b}`).join(", ");
    const at = r.at ? new Date(r.at) : null;
    setStatus((at ? `Hisoblangan: ${at.toLocaleDateString("ru-RU")} ${at.toLocaleTimeString("ru-RU", { hour: "2-digit", minute: "2-digit" })} · ` : "")
      + `Davr: ${mTitle(r.p1)} — ${mTitle(r.p2)} · ${sm.files} ta chek fayli`
      + (k ? (isDidox() ? ` · Kirim: Didox reestr (${sm.kirimNote || ""}), qoldiq kirim sanasidan boshlab hisoblandi`
              + ` · kirim sanasidan oldin sotilgan: ${n(sm.dayOver)} ta IKPU` + (sm.mkOut ? ` · kirimda yo'q markirovka kodi: ${n(sm.mkOut)}` : "")
            : sm.kirimFormat ? ` · Kirim: ${sm.kirimFormat} («${sm.kirimSheet}»), qoldiq ${mTitle(r.allFrom)} dan hisoblandi`
            : ` · Didox reestri yo'q — faqat 1C qoldig'i bilan solishtirildi`) : " · Kirim fayli qo'shilsa — har oy yonida solishtiriladi")
      + (sm.stockSource ? ` · 1C qoldig'i: ${sm.stockSource} — ${sm.stockNote || ""}` : "")
      + (sm.chiqimNote ? ` · Chiquvchi fakturalar: ${sm.chiqimNote}` : "")
      + (I.plan ? " · TAVSIYA YOQILGAN: qizargan IKPU lar tavsiya bo'yicha almashtirilgan holda ko'rsatilmoqda" : "")
      + (sm.badFiles.length ? ` · o'qilmagan: ${sm.badFiles.length}` : "") + (ign ? ` · hisobga olinmagan turlar — ${ign}` : ""));
    sync();
    render();
  }

  // ---------- filtr / qidiruv
  function setFilter(f) {
    I.filter = f; I.page = 0;
    [...$("ikFilter").children].forEach((b) => b.classList.toggle("on", b.dataset.f === f));
  }
  $("ikSearch").oninput = (e) => { I.q = e.target.value.trim().toLowerCase(); I.page = 0; render(); };
  $("ikFilter").onclick = (e) => { const f = e.target.dataset.f; if (!f) return; setFilter(f); render(); };
  $("ikFm").onchange = (e) => { I.fm = e.target.value; I.page = 0; render(); };
  $("ikKind").onclick = (e) => {
    const k = e.target.dataset.k; if (!k) return;
    I.kind = k; I.page = 0;
    [...$("ikKind").children].forEach((b) => b.classList.toggle("on", b.dataset.k === k));
    render();
  };
  $("ikSoldOnly").checked = I.soldOnly;
  $("ikSoldOnly").onchange = (e) => { I.soldOnly = e.target.checked; localStorage.setItem("ikSoldOnly", I.soldOnly ? "1" : "0"); I.page = 0; render(); };
  // Ustun qiymati (null — bo'sh, «—»: har doim oxirida)
  const coll = new Intl.Collator("ru", { numeric: true, sensitivity: "base" });
  const SORT = {
    ikpu: { t: "s", v: (r) => r.ikpu },
    name: { t: "s", v: (r) => r.name || null },
    kind: { t: "s", v: (r) => KIND[r.kind || "u"] },
    fm: { t: "s", v: (r) => (I.fm || r.fms.join(", ")) || null },
    sold: { t: "n", v: (r) => perS(r) },
    totK: { t: "n", v: (r) => r.missing ? null : r.totK },
    last: { t: "n", v: (r) => r.missing ? null : r.last },
  };
  function sortRows(rows) {
    const c = SORT[I.sort.key];
    if (!c) return rows;
    const d = I.sort.dir;
    return rows.map((r) => [r, c.v(r)]).sort(([ra, a], [rb, b]) => {
      if (a == null || b == null) return a == null && b == null ? 0 : a == null ? 1 : -1;
      const x = c.t === "n" ? a - b : coll.compare(a, b);
      return x ? x * d : coll.compare(ra.ikpu, rb.ikpu);
    }).map(([r]) => r);
  }
  function sortTh(key, title, cls, rs) {
    const on = I.sort.key === key;
    const tip = on ? (I.sort.dir === 1 ? "Kamayish bo'yicha saralash" : "Saralashni olib tashlash") : "O'sish bo'yicha saralash";
    return `<th class="${cls} srt ${on ? "on" : ""}" rowspan="${rs}" data-sort="${key}" title="${tip}">`
      + `${title}<span class="sa">${on ? (I.sort.dir === 1 ? "▲" : "▼") : "↕"}</span></th>`;
  }

  const rowsFiltered = () => I.res.rows.filter((r) =>
    (I.filter === "all" || (I.filter === "over" && r.overMonths.length) || (I.filter === "missing" && r.missing)) &&
    (I.kind === "all" || (r.kind || "u") === I.kind) &&
    (!I.fm || (r.byFm && r.byFm[I.fm])) &&
    (!I.soldOnly || soldIn(r)) &&
    (!I.q || (r.ikpu + " " + r.name + " " + r.codes.join(" ")).toLowerCase().includes(I.q)));

  // ---------- sahifalash: 20 / 50 / 100
  function syncSize() { [...$("ikSize").children].forEach((b) => b.classList.toggle("on", +b.dataset.n === I.size)); }
  syncSize();
  $("ikSize").onclick = (e) => {
    const s = +e.target.dataset.n; if (!s) return;
    const first = I.page * I.size;              // birinchi ko'rinib turgan qator saqlanadi
    I.size = s; I.page = Math.floor(first / s);
    localStorage.setItem("ikSize", s); syncSize(); render(true);
  };
  const goPage = (p) => { I.page = p; render(true); };
  $("ikFirst").onclick = () => goPage(0);
  $("ikPrev").onclick = () => goPage(I.page - 1);
  $("ikNext").onclick = () => goPage(I.page + 1);
  $("ikLast").onclick = () => goPage(1e9);

  // ---------- ustunlar: yillar yig'iladi (jami) / yoyiladi (oyma-oy)
  function columns(ms) {
    const cols = [], byY = {};
    ms.forEach((m, i) => (byY[m.slice(0, 4)] = byY[m.slice(0, 4)] || []).push(i));
    Object.keys(byY).sort().forEach((y) => {
      if (I.openYears.has(y)) byY[y].forEach((i) => cols.push({ y, i, idx: [i] }));
      else cols.push({ y, year: true, idx: byY[y], i: byY[y][byY[y].length - 1] });
    });
    return { cols, byY };
  }
  const sumOf = (arr, idx) => idx.reduce((a, i) => a + (arr[i] || 0), 0);

  // Sotuv katagi: shu oy (yil) da sotilgan miqdor
  function soldCell(r, c) {
    const ms = I.res.months, v = sumOf(sArr(r), c.idx), cnt = sumOf(nArr(r), c.idx);
    // qizil: kirimdan oshib sotilgan oy, yoki kirimi umuman yo'q tovar sotilgan (kirimsiz sotuv)
    const bad = c.idx.some((i) => r.overMonths.includes(ms[i])) || (r.missing && I.res.hasKirim && (v || cnt));
    const lbl = c.year ? `${c.y} yil` : mTitle(ms[c.i]);
    return `<td class="s ${v || cnt ? "" : "dim"} ${bad ? "bad" : ""} ${c.year ? "y" : ""} gap" data-i="${c.i}" title="${esc(`${lbl}: sotilgan ${n(v)} · ${cnt} ta chek qatori`)}">${v || cnt ? n(v) : "·"}</td>`;
  }

  // Solishtirish katagi (Didox kirimi bilan): limit yoki minus (oshib ketgan)
  function cmpCell(r, c) {
    const ms = I.res.months, i = c.i;
    if (r.missing) {
      const v = sumOf(r.s, c.idx) + (r.ch ? sumOf(r.ch, c.idx) : 0);
      return v ? `<td class="m miss" title="${src()} bu IKPU yo'q — kirim qilinmagan tovar sotilgan (chek yoki fakturada)">yo'q</td>` : `<td class="m dim"></td>`;
    }
    // «Sotsa bo'lardi»: davr boshida bor edi + kirim − fakturada chiqqan (minus oldingi oydan o'tmaydi)
    const i0 = c.idx[0], start = i0 > 0 ? Math.max(r.q[i0 - 1], 0) : (r.open || 0);
    const kk = sumOf(r.k, c.idx), cc = r.ch ? sumOf(r.ch, c.idx) : 0, ss = sumOf(r.s, c.idx);
    const can = Math.max(start + kk - cc, 0);
    const over = c.idx.some((x) => r.q[x] < -1e-9) || ss > can + 1e-9;
    const lbl = c.year ? `${c.y} yil` : mTitle(ms[i]);
    const kd = c.year ? [] : daysIn(r, ms[i]);
    const P = c.year ? "Yil" : "Oy";
    const tip = [`${lbl} — qancha sotsa bo'lardi?`, `${P} boshida bor edi: ${n(start)}`, `Kirim: ${n(kk)}`, ...kd.map((x) => "  " + x),
      ...(r.ch ? [`Fakturada chiqqan: −${n(cc)}`] : []), `= Sotsa bo'lardi: ${n(can)}`, `Sotilgan (chekda): ${n(ss)}`,
      over ? `Oshib ketgan: ${n(Math.max(ss - can, -Math.min(...c.idx.map((x) => r.q[x]))))}` : `${P} oxirida qolgan: ${n(r.q[c.i])}`].join("\n");
    let cls = "m" + (c.year ? " y" : "");
    if (over) cls += " bad"; else if (can <= 0) cls += ss || r.ck[i] ? " zero" : " dim";
    return `<td class="${cls}" data-i="${i}" title="${esc(tip)}">${n(can)}</td>`;
  }

  function kindBadge(r) {
    const kd = r.kind || "u";
    const tip = kd === "m" ? "Cheklarda «Маркировка коди» yozilgan" : "Cheklarda markirovka kodi yo'q";
    return `<span class="kind ${kd}" data-kind="${kd}" title="${tip}">${KIND[kd]}</span>`;
  }

  function pager(total) {
    const pages = Math.max(1, Math.ceil(total / I.size));
    I.page = Math.min(Math.max(I.page, 0), pages - 1);
    const a = total ? I.page * I.size + 1 : 0, b = Math.min(total, (I.page + 1) * I.size);
    $("ikPager").hidden = !I.res;
    $("ikPgInfo").textContent = `${n(a)}–${n(b)} / ${n(total)} ta IKPU`;
    $("ikPgNo").textContent = `${I.page + 1} / ${pages}`;
    $("ikFirst").disabled = $("ikPrev").disabled = I.page === 0;
    $("ikNext").disabled = $("ikLast").disabled = I.page >= pages - 1;
    return [a - 1, b];
  }

  function render(top) {
    const wrap = $("ikWrap");
    if (!I.res) return;
    const rows = sortRows(rowsFiltered()), ms = I.res.months, k = I.res.hasKirim, per = k ? 2 : 1;
    const [from, to] = pager(rows.length);
    if (!rows.length) {
      wrap.innerHTML = `<div class="empty">${I.filter === "missing" ? "Barcha IKPU lar kirimda bor ✓" : I.filter === "over" ? "Kirimdan oshib ketgan IKPU yo'q ✓" : "Hech narsa topilmadi"}</div>`;
      return;
    }
    const st = top ? 0 : wrap.scrollTop, sl = wrap.scrollLeft;
    const { cols, byY } = columns(ms);
    const years = Object.keys(byY).sort(), rs = k ? 3 : 2;
    const fixed = sortTh("ikpu", "IKPU", "c-ikpu", rs) + sortTh("name", "Tovar nomi", "c-name", rs) + sortTh("kind", "Turi", "", rs) + sortTh("fm", "Fiskal modul", "", rs)
      + sortTh("sold", I.fm ? "Davrda sotilgan (FM)" : "Davrda sotilgan", "", rs) + (k ? sortTh("totK", "Jami kirim", "", rs) + sortTh("last", "Oxirgi qoldiq", "", rs) : "");
    const head = `<tr class="r1">${fixed}` + years.map((y) => { const op = I.openYears.has(y);
        return `<th class="yh gap ${op ? "op" : ""}" data-y="${y}" colspan="${(op ? byY[y].length : 1) * per}" title="${op ? "Yig'ish — yil jami" : "Yoyish — oyma-oy"}">${op ? "▾" : "▸"} ${y}</th>`; }).join("")
      + `</tr><tr class="r2">` + cols.map((c) => c.year
        ? `<th class="yj gap" data-y="${c.y}" colspan="${per}" title="${c.y} yil jami — bosing, oyma-oy ochiladi">Jami</th>`
        : `<th class="gap" colspan="${per}" title="${mTitle(ms[c.i])}">${mShort(ms[c.i])}</th>`).join("") + `</tr>`
      + (k ? `<tr class="r3">` + cols.map(() => `<th class="gap">Sotuv</th><th title="Shu davrda qancha sotsa bo'lardi: boshida bor edi + kirim − fakturada chiqqan. Qizil — undan ko'p sotilgan">Sotsa bo'lardi</th>`).join("") + `</tr>` : "");
    const body = rows.slice(from, to).map((r) => `
      <tr class="${r.overMonths.length ? "bad" : ""} ${r.missing ? "miss" : ""}" data-ikpu="${r.ikpu}">
        <td class="c-ikpu">${r.ikpu}</td>
        <td class="c-name" title="${esc(r.name + (r.from ? "\nBirinchi kirim: " + dTitle(r.from) : ""))}">${esc(r.name || "—")}${r.overMonths.length ? `<span class="tag">+${n(r.over)}</span>` : ""}${r.dayOver > 0 ? `<span class="tag" title="Kirim sanasidan oldingi cheklarda sotilgan (eng ko'pi ${n(r.dayOver)}) — birinchi kirim ${dTitle(r.from)}">sanadan oldin</span>` : ""}${r.mkOut ? `<span class="tag" title="Cheklardagi ${n(r.mkOut)} ta markirovka kodi Didox reestrida yo'q">kod: ${n(r.mkOut)}</span>` : ""}${r.missing ? `<span class="tag miss">kirimda yo'q</span>` : ""}</td>
        <td class="kd">${kindBadge(r)}</td>
        <td class="fms" title="${esc(r.fms.join(", "))}">${esc(I.fm || r.fms.join(", ") || "—")}</td>
        <td class="n"><b>${n(perS(r))}</b></td>
        ${k ? `<td class="n">${r.missing ? "—" : n(r.totK)}</td><td class="n">${r.missing ? "—" : n(r.last)}</td>` : ""}
        ${cols.map((c) => soldCell(r, c) + (k ? cmpCell(r, c) : "")).join("")}
      </tr>`).join("");
    wrap.innerHTML = `<table class="ik-t"><thead>${head}</thead><tbody>${body}</tbody></table>`;
    wrap.scrollTop = st; wrap.scrollLeft = sl;
  }

  // To'liq ekran: jadval kartasi butun oynani egallaydi (Esc yoki tugma — qaytish)
  const card = document.querySelector(".ik-table-card");
  function setFull(on) {
    card.classList.toggle("full", on);
    document.body.classList.toggle("ik-full", on);
    $("ikFull").textContent = on ? "✕ Kichraytirish" : "⛶ To'liq ekran";
    $("ikFull").title = on ? "Oddiy ko'rinishga qaytish (Esc)" : "Jadvalni butun oynaga kattalashtirish (Esc — qaytish)";
  }
  $("ikFull").onclick = () => setFull(!card.classList.contains("full"));
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && card.classList.contains("full") && $("ikModal").hidden) setFull(false); }, true);   // ushlash bosqichida: avval IKPU oynasi ochiq-yo'qligi tekshiriladi

  $("ikWrap").onclick = (e) => {
    const sh = e.target.closest("th[data-sort]");
    if (sh) {
      const key = sh.dataset.sort, s = I.sort;
      I.sort = s.key !== key ? { key, dir: 1 } : s.dir === 1 ? { key, dir: -1 } : { key: "", dir: 1 };
      localStorage.setItem("ikSort", JSON.stringify(I.sort));
      I.page = 0;
      return render(true);
    }
    const th = e.target.closest("th[data-y]");
    if (th) { const y = th.dataset.y; I.openYears.has(y) ? I.openYears.delete(y) : I.openYears.add(y); return render(); }
    const tr = e.target.closest("tbody tr[data-ikpu]"); if (!tr) return;
    const r = I.res.rows.find((x) => x.ikpu === tr.dataset.ikpu); if (!r) return;
    const td = e.target.closest("td[data-i]");
    const c = td ? +td.dataset.i : null;
    // yig'ilgan yil katagi — butun davr
    openIkpu(r, td && !td.classList.contains("y") ? c : null);
  };

  // ---------- oyna: IKPU oyma-oy va cheklari
  const modal = $("ikModal");
  const closeModal = () => modal.hidden = true;
  $("ikMClose").onclick = closeModal;
  modal.onclick = (e) => { if (e.target === modal) closeModal(); };
  document.addEventListener("keydown", (e) => { if (e.key === "Escape") closeModal(); });

  function linesTable(lines, total) {
    if (!lines.length) return `<div class="muted">Bu davrda chek yo'q</div>`;
    const mk = lines.some((l) => l.mc);   // markirovka kodi bor qatorlar bo'lsa — ustun chiqadi
    const dk = isDidox();                 // Didox reestri: kirim sanasidan oldingi chek va kod kirimda bor-yo'qligi
    return (total > lines.length ? `<div class="muted">Birinchi ${n(lines.length)} ta qator ko'rsatildi (jami ${n(total)}). To'liq ro'yxat — «Excel».</div>` : "")
      + `<table class="ik-t lines"><thead><tr><th>Oy</th><th>FM</th><th>Chek sanasi</th><th>Chek №</th><th>Mahsulot nomi (chekda)</th><th>Miqdor</th><th>Narx</th><th>Chek turi</th>`
      + (mk ? `<th>Markirovka kodi</th>` : "") + (dk ? `<th title="Didox reestri bo'yicha: chek kirim sanasidan keyinmi, markirovka kodi kirimda bormi">Kirim</th>` : "") + `<th></th></tr></thead><tbody>`
      + lines.map((l) => `<tr class="${l.pre || l.kin === false ? "bad" : ""}"><td>${mTitle(l.m)}</td><td>${esc(l.fm)}</td><td>${esc(l.d)}</td><td class="n">${esc(l.no)}</td>
          <td>${esc(l.name)}</td><td class="n">${n(l.q)}</td><td class="n">${n(l.price)}</td><td>${esc(l.t)}</td>`
        + (mk ? `<td class="mc" title="${esc(l.mc || "")}">${l.mc ? esc(l.mc) : `<span class="muted">—</span>`}</td>` : "")
        + (dk ? `<td>${[l.pre ? `<span class="tag" title="Chek shu IKPU ning birinchi kirim sanasidan oldin — bu chekka tovar qo'yib bo'lmaydi">kirimdan oldin</span>` : "",
            l.kin === false ? `<span class="tag" title="Bu markirovka kodi Didox reestrida (kiruvchi fakturalarda) yo'q">kod kirimda yo'q</span>` : l.kin === true ? `<span class="muted" title="Kod kirimda bor">kod ✓</span>` : ""].join(" ")}</td>` : "")
        + `<td class="c-ed">${l.fm && l.no ? `<button class="ghost sm ed-open" title="my.soliq.uz da shu chekni tahrirlash: miqdor, summa yoki MXIK" data-line="${esc(JSON.stringify({ fm: l.fm, no: l.no, d: l.d, name: l.name, q: l.q, ikpu: l.ikpu }))}">Tahrirlash</button>` : ""}</td>`
        + `</tr>`).join("")
      + `</tbody></table>`;
  }

  // Oyna ikki ko'rinishda: avval oylar ro'yxati; oy bosilsa — faqat shu oyning cheklari («← Oylar» bilan qaytiladi).
  function openIkpu(r, i) {
    const k = I.res.hasKirim && !r.missing;
    $("ikMTitle").textContent = `${r.ikpu} — ${r.name || ""}`;
    $("ikMSub").textContent = `${KIND[r.kind || "u"]} · ` + (I.fm ? `FM ${I.fm} · ` : "")
      + (r.missing ? `${src()} yo'q · ` : "") + `davrda sotilgan ${n(perS(r))}`
      + (r.open ? ` · ${mTitle(I.res.months[0])} boshida 1C qoldig'i ${n(r.open)}` : "")
      + (k ? ` · oxirida qolgan ${n(r.last)}` : "")
      + (r.from ? ` · birinchi kirim ${dTitle(r.from)} (undan oldingi cheklarga qo'yib bo'lmaydi)` : "")
      + (r.dayOver > 0 ? ` · kirim sanasidan oldin oshgan ${n(r.dayOver)}` : "")
      + (r.mkKirim || r.mkIn || r.mkOut ? ` · markirovka kodlari: kirimda ${n(r.mkKirim)}, sotilgani kirimda bor ${n(r.mkIn)}, yo'q ${n(r.mkOut)}` : "");
    modal.hidden = false;
    modal.classList.add("wide");
    // Doim avval oylar; jadvaldagi oy katagi bosilgan bo'lsa — o'sha oy belgilanib turadi
    showMonths(r, i);
  }

  function showMonths(r, cur) {
    // Yillar pastga (qatorlar), oylar tepada (ustunlar); har yil ichida ko'rsatkichlar qatorma-qator
    const ms = I.res.months, S = sArr(r), N = nArr(r);
    const idx = {}; ms.forEach((mm, x) => idx[mm] = x);
    const years = [...new Set(ms.map((mm) => mm.slice(0, 4)))];
    // Har bir tovarda bir xil 4 qator: oy boshida bor edi + kirim − sotilgan = qolgan.
    // Kirimda yo'q tovar: kirim 0, qolgan — sotilganicha minus (kirimsiz sotilgan). Reestr umuman yo'q bo'lsa — 0.
    const has = I.res.hasKirim, K = has && !r.missing ? r.k : ms.map(() => 0);
    let Q = has && !r.missing ? r.q : null;
    const CH = r.ch || null;   // Didox chiquvchi fakturalarda chiqqan (biz fakturada sotgan)
    if (!Q) Q = ms.map((_, x) => has ? -((r.s[x] || 0) + (CH ? CH[x] || 0 : 0)) : 0);   // kirimsiz: har oy faqat o'z sotuvicha minus
    const k = has;   // qizil belgilash faqat kirim bilan solishtirilganda
    const metrics = [
      { t: "Bor edi (oy boshida)", v: (x) => n(x > 0 ? Math.max(Q[x - 1], 0) : (r.open || 0)),
        tip: (x) => x === 0 && r.open ? "Birinchi oy boshidagi qoldiq — 1C dan (reestrdan oldin kirgan tovar)" : "" },
      { t: "Kirim", v: (x) => n(K[x]), tip: (x) => r.missing ? "" : daysIn(r, ms[x]).join("\n") },
      { t: `Sotilgan${CH ? " (chekda)" : ""}${I.fm ? " (FM)" : ""}`, b: true, v: (x) => n(S[x]) },
    ].concat(CH ? [{ t: "Fakturada chiqqan", b: true, v: (x) => n(CH[x]), tip: () => "Didox chiquvchi fakturalar (shu IKPU bilan sotilgan)" }] : [], [
      { t: "Qolgan (oy oxirida)", b: true, v: (x) => n(Q[x]) },
    ]).concat(r.ost ? [{ t: "1C qoldig'i (oy oxirida)", c: "c1", v: (x) => n(r.ost[x]), tip: () => "1C dagi qoldiq (28/29 hisoblar, shu IKPU li nomenklatura)" }] : []);
    const body = years.map((y) => metrics.map((mt, j) => `<tr class="${j === 0 ? "ystart" : ""}">`
      + (j === 0 ? `<th class="yr" rowspan="${metrics.length}">${y}</th>` : "")
      + `<td class="mt ${mt.c || ""}">${mt.t}</td>`
      + MON.map((_, mi) => {
          const x = idx[`${y}-${String(mi + 1).padStart(2, "0")}`];
          if (x == null) return `<td class="n out"></td>`;
          const go = N[x] || has;   // kirim bilan solishtirilganda har oy ochiladi (kunma-kun)
          const cls = ["n", "mcl", mt.c || "", k && Q[x] < 0 ? "bad" : "", x === cur ? "cur" : "", go ? "has" : "none"].join(" ");
          const tip = mt.tip ? mt.tip(x) : "";
          return `<td class="${cls}" data-x="${x}" title="${esc(mTitle(ms[x]) + (go ? " — bosing: kunma-kun va cheklar" : " — chek yo'q") + (tip ? "\n" + tip : ""))}">${mt.b ? `<b>${mt.v(x)}</b>` : mt.v(x)}</td>`;
        }).join("") + `</tr>`).join("")).join("");
    $("ikMBody").innerHTML = `<h3>Har oy: oy boshida bor edi + kirim − sotilgan${r.ch ? " (chekda va fakturada)" : ""} = qolgan. Qizil — shu oyda kirimsiz sotilgan (minus keyingi oyga o'tmaydi). Oy ustunini bosing — shu oy kunma-kun (qaysi kuni sotsa bo'ladi) va cheklari chiqadi${I.fm ? ` (faqat FM ${esc(I.fm)})` : ""}</h3>
      <table class="ik-t months grid"><thead><tr><th>Yil</th><th>Ko'rsatkich</th>${MON.map((m) => `<th>${m}</th>`).join("")}</tr></thead>
      <tbody>${body}</tbody></table>`;
    const tb = $("ikMBody").querySelector("tbody");
    tb.onclick = (e) => {
      const td = e.target.closest("td[data-x]"); if (!td) return;
      const x = +td.dataset.x;
      if (N[x] || has) showMonth(r, x);
    };
    // ustun bo'ylab yoritish
    tb.onmouseover = (e) => {
      const td = e.target.closest("td[data-x]");
      tb.querySelectorAll("td.hov").forEach((c) => c.classList.remove("hov"));
      if (td && td.classList.contains("has")) tb.querySelectorAll(`td[data-x="${td.dataset.x}"]`).forEach((c) => c.classList.add("hov"));
    };
    tb.onmouseleave = () => tb.querySelectorAll("td.hov").forEach((c) => c.classList.remove("hov"));
    if (cur != null) tb.querySelector(`td[data-x="${cur}"]`)?.scrollIntoView({ block: "nearest", inline: "nearest" });
  }

  // Oy ichida kunma-kun: kun boshida bor edi + kirim − fakturada chiqqan = sotsa bo'lardi; − sotilgan = qolgan.
  // Minus keyingi kunga o'tmaydi (kirimsiz sotilgani shu kunning o'zida qizil).
  function daysTable(r, x, sold) {
    const m = I.res.months[x], [y, mo] = m.split("-").map(Number), dn = new Date(y, mo, 0).getDate();
    const has = !r.missing;
    let bal = has ? (x > 0 ? Math.max(r.q[x - 1], 0) : (r.open || 0)) : 0;
    const WD = ["Ya", "Du", "Se", "Ch", "Pa", "Ju", "Sh"];
    const D = [];
    for (let d = 1; d <= dn; d++) {
      const key = `${m}-${pad(d)}`;
      const bor = Math.max(bal, 0);
      const k = has ? ((r.days || {})[key] || 0) : 0, ch = (r.chDays || {})[key] || 0, sv = sold[key] || 0;
      const can = Math.max(bor + k - ch, 0), end = bor + k - ch - sv;
      D.push({ d, key, wd: WD[new Date(y, mo - 1, d).getDay()], bor, k, ch, sv, can, end, over: sv > can + 1e-9 });
      bal = end;
    }
    const all = D.length;
    const okN = D.filter((o) => o.sv && !o.over).length, badN = D.filter((o) => o.over).length;
    const shown = D.filter((o) => o.sv || o.k || o.ch);
    D.length = 0; D.push(...(shown.length ? shown : []));
    const chRow = r.chDays && D.some((o) => o.ch);
    const full = D.length <= 14;   // ustunlar kam bo'lsa — sonlar to'liq
    const c = (v) => { if (full) return n(v); const a = Math.abs(v || 0), sg = v < 0 ? "−" : "";
      return a >= 1e9 ? sg + nf1.format(a / 1e9) + " mlrd" : a >= 1e6 ? sg + nf1.format(a / 1e6) + " mln" : a >= 1e4 ? sg + nf1.format(a / 1e3) + " ming" : n(v); };
    const rows = [
      ["Bor edi (kun boshida)", (o) => c(o.bor)],
      ["Kirim", (o) => o.k ? `<b>${c(o.k)}</b>` : "·"],
    ].concat(chRow ? [["Fakturada chiqqan", (o) => o.ch ? c(o.ch) : "·"]] : [], [
      ["Sotsa bo'lardi", (o) => `<b>${c(o.can)}</b>`, "can"],
      ["Sotilgan (chekda)", (o) => o.sv ? `<b>${c(o.sv)}</b>` : "·"],
      ["Qolgan (kun oxirida)", (o) => c(o.end)],
      ["Sotish mumkinmi?", (o) => o.over ? "✗<br>oshgan" : o.can > 1e-9 ? "✓<br>ha" : "✗<br>yo'q", "st"],
    ]);
    const cls = (o) => o.over ? "bad" : o.can > 1e-9 ? "okd" : "nod";
    const tip = (o) => esc(`${dTitle(o.key)}\nKun boshida bor edi: ${n(o.bor)}\nKirim: ${n(o.k)}` + (o.ch ? `\nFakturada chiqqan: −${n(o.ch)}` : "")
      + `\n= Sotsa bo'lardi: ${n(o.can)}\nSotilgan: ${n(o.sv)}` + (o.over ? `\nOshib ketgan: ${n(o.sv - o.can)} (kirimsiz sotilgan)` : `\nQolgan: ${n(o.end)}`));
    if (!D.length) return `<h3 class="days-h">Bu oyda chek, kirim va faktura yo'q.</h3>`;
    return `<h3 class="days-h">Kunma-kun: yashil — shu kuni sotsa bo'ladi, kulrang — tovar yo'q (sotib bo'lmaydi), qizil — bor tovardan ko'p sotilgan. Kunni bosing — pastda shu kunning cheklari chiqadi.
        <span class="muted">Faqat chek, kirim yoki faktura bo'lgan kunlar: ${D.length} / ${all} · to'g'ri sotilgan kunlar: ${okN} · oshib ketgan kunlar: ${badN}${r.missing ? " · bu IKPU kirimda yo'q" : ""}</span></h3>
      <div class="days-wrap"><table class="ik-t days grid ${full ? "few" : ""}"><thead><tr><th class="mt">Kun</th>${D.map((o) => `<th class="dc ${o.wd === "Ya" ? "sun" : ""}" data-day="${o.key}" title="Bosing — ${dTitle(o.key)} kungi cheklar">${o.d}<small>${o.wd}</small></th>`).join("")}</tr></thead>
      <tbody>${rows.map(([t, f, c]) => `<tr class="${c || ""}"><td class="mt">${t}</td>${D.map((o) => `<td class="n dc ${c ? cls(o) : ""}" data-day="${o.key}" title="${tip(o)}\n— bosing, shu kungi cheklar">${f(o)}</td>`).join("")}</tr>`).join("")}</tbody></table></div>`;
  }

  async function showMonth(r, x) {
    const m = I.res.months[x], k = I.res.hasKirim && !r.missing;
    $("ikMBody").innerHTML = `<div class="m-head">
        <button class="ghost sm" id="ikMBack">← Oylar</button>
        <h3>${mTitle(m)} — kunma-kun va cheklar</h3>
        <span class="muted">${I.fm ? `FM ${esc(I.fm)} · ` : ""}sotilgan ${n(sArr(r)[x])} · ${n(nArr(r)[x])} ta qator${k ? ` · qolgan ${n(r.q[x])}` : ""}</span>
      </div><div id="ikMLines" class="muted">Yuklanmoqda…</div>`;
    $("ikMBack").onclick = () => showMonths(r, x);
    const j = await window.App.hostRpc({ type: "ikpu.lines", ikpu: r.ikpu, m, fm: I.fm });
    const el = $("ikMLines");
    if (!el) return;
    const ls = j && j.ok ? j.lines : [];
    // eski (kodlarsiz saqlangan) hisob: markirovkali, lekin kodlar yo'q
    const old = r.kind === "m" && ls.length && !ls.some((l) => l.mc)
      ? `<div class="muted">Markirovka kodlari eski hisobda yo'q — jadval qayta hisoblangach ko'rinadi.</div>` : "";
    if (!(I.res.hasKirim && j && j.ok)) { el.outerHTML = old + linesTable(ls, j && j.ok ? j.total : 0); return; }
    // Kunma-kun jadvali; pastda — faqat bosilgan kunning cheklari (noto'g'ri chekni topish uchun)
    el.insertAdjacentHTML("beforebegin", daysTable(r, x, j.days || {}));
    el.classList.remove("muted");
    el.innerHTML = `<div class="muted">Yuqorida kunni bosing — shu kunning cheklari shu yerda chiqadi.</div>`;
    const dt = $("ikMBody").querySelector("table.days");
    const showDay = (day) => {
      dt.querySelectorAll(".dc.sel").forEach((c) => c.classList.remove("sel"));
      dt.querySelectorAll(`[data-day="${day}"]`).forEach((c) => c.classList.add("sel"));
      const dl = ls.filter((l) => IkDay(l.d) === day);
      const fq = (r.chDays || {})[day] || 0;   // shu kuni Didox chiquvchi fakturada chiqqan
      el.innerHTML = `<h3 class="days-h">${dTitle(day)} — cheklar (${dl.length} ta qator${dl.length ? `, sotilgan ${n(dl.reduce((a, l) => a + (l.q || 0), 0))}` : ""})${I.fm ? ` · faqat FM ${esc(I.fm)}` : ""}</h3>`
        + (fq ? `<div class="muted">Shu kuni fakturada chiqqan (Didox chiquvchi reestr): <b>${n(fq)}</b> — sotilganga emas, qoldiqdan ayirilgan. Faktura o'zgartirilmaydi, faqat cheklar.</div>` : "")
        + docsTbl("Chiquvchi faktura (shu kuni)", (r.chDocs || []).filter((x) => x.day === day), "Kimga")
        + docsTbl("Kiruvchi faktura — kirim (shu kuni)", (r.kDocs || []).filter((x) => x.day === day), "Kimdan")
        + old + (dl.length ? linesTable(dl, dl.length) : `<div class="muted">Bu kuni chek yo'q</div>`);
    };
    dt.onclick = (e) => { const c = e.target.closest("[data-day]"); if (c) showDay(c.dataset.day); };
  }
  const docsTbl = (title, arr, who) => arr.length
    ? `<div class="muted" style="margin-top:8px">${title}</div><table class="ik-t"><thead><tr><th>Faktura №</th><th>${who}</th><th>Miqdor</th></tr></thead><tbody>`
      + arr.map((x) => `<tr><td>${esc(x.no || "—")}</td><td>${esc(x.partner || "—")}</td><td class="n">${n(x.q)}</td></tr>`).join("") + `</tbody></table>`
    : "";
  // «07.09.2023 19:06:16» → «2023-09-07»
  const IkDay = (d) => { const mm = /^(\d{2})\.(\d{2})\.(\d{4})/.exec(d || ""); return mm ? `${mm[3]}-${mm[2]}-${mm[1]}` : ""; };
})();
