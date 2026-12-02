// IKPU bo'yicha sotuv: yuklangan cheklardan har bir IKPU qaysi oyda qancha sotilgani; 1C kirim fayli berilsa —
// har oy yonidagi ustunda solishtirish (limit / kirimdan oshib ketgan).
(() => {
  const $ = (id) => document.getElementById(id);
  const { api, toast, esc } = window.App;
  const I = { ver: -1, res: null, filter: "all", q: "", page: 0, size: [20, 50, 100].includes(+localStorage.getItem("ikSize")) ? +localStorage.getItem("ikSize") : 50,
              fm: "", kind: "all", soldOnly: localStorage.getItem("ikSoldOnly") === "1", busy: false, wasBusy: false,
              touched: { kirim: false, checks: false }, openYears: new Set() };
  const KIND = { m: "Markirovkali", u: "Markirovkasiz" };
  // Fiskal modul tanlangan bo'lsa — shu FM dagi sotuv; aks holda — hammasi
  const sArr = (r) => I.fm ? ((r.byFm || {})[I.fm] || []) : r.s;
  const nArr = (r) => I.fm ? ((r.byFmN || {})[I.fm] || []) : r.n;
  const perS = (r) => I.fm ? sArr(r).reduce((a, b) => a + (b || 0), 0) : r.periodS;
  const soldIn = (r) => perS(r) !== 0 || nArr(r).some((x) => x > 0);
  const nf = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 3 });
  const n = (v) => nf.format(v || 0);
  const MON = ["Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr"];
  const mTitle = (k) => { const [y, m] = k.split("-"); return `${MON[+m - 1]} ${y}`; };
  const mShort = (k) => { const [y, m] = k.split("-"); return `${MON[+m - 1].slice(0, 3)} ${y.slice(2)}`; };

  // ---------- davr (joriy yil boshidan joriy oygacha)
  const now = new Date(), pad = (x) => String(x).padStart(2, "0");
  $("ikP1").value = localStorage.getItem("ikP1") || `${now.getFullYear()}-01`;
  $("ikP2").value = localStorage.getItem("ikP2") || `${now.getFullYear()}-${pad(now.getMonth() + 1)}`;
  ["ikP1", "ikP2"].forEach((id) => $(id).onchange = () => localStorage.setItem(id, $(id).value));

  // ---------- fayl / papka
  $("ikKirim").oninput = () => I.touched.kirim = true;
  $("ikChecks").oninput = () => I.touched.checks = true;
  $("ikPickKirim").onclick = () => api("pickFile", { start: $("ikKirim").value }).then((j) => {
    if (j.path) { $("ikKirim").value = j.path; I.touched.kirim = true; }
  }).catch(() => {});
  $("ikClearKirim").onclick = () => { $("ikKirim").value = ""; I.touched.kirim = true; };
  // Tanlangan papka boshqa firmaniki bo'lsa (yoki ichida bir nechta firma bo'lsa) — darhol xatolik
  $("ikPickChecks").onclick = () => api("pickFolder", { start: $("ikChecks").value }).then(async (j) => {
    if (!j.path) return;
    const c = await window.App.hostRpc({ type: "ikpu.checkDir", checks: j.path });
    if (!c || !c.ok) { const e = (c && c.error) || "Xatolik"; setStatus(e, true); return toast(e, "err"); }
    $("ikChecks").value = j.path; I.touched.checks = true;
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
  $("ikTemplate").onclick = () => api("ikpu.template").then((j) => toast("Shablon ochildi: " + j.path, "ok")).catch(() => {});

  $("ikCalc").onclick = () => {
    const p1 = $("ikP1").value, p2 = $("ikP2").value;
    if (!$("ikFirm").value) return toast("Avval yuqorida firmani tanlang", "err");
    if (!$("ikChecks").value.trim()) return toast("Cheklar papkasini tanlang", "err");
    if (p1 && p2 && p1 > p2) return toast("Davr noto'g'ri: boshlanish oyi tugash oyidan katta", "err");
    api("ikpu.calc", { kirim: $("ikKirim").value, checks: $("ikChecks").value, p1, p2 })
      .then(() => { setStatus("Hisoblanmoqda…"); I.busy = true; sync(); }).catch((e) => setStatus(e.message, true));
  };
  $("ikExport").onclick = () => {
    $("ikExport").disabled = true;
    api("ikpu.export").then((j) => toast("Excel saqlandi: " + j.path, "ok")).catch(() => {}).finally(sync);
  };

  function setStatus(t, err) { const el = $("ikStatus"); el.textContent = t; el.classList.toggle("err", !!err); el.title = t; }
  function sync() { $("ikCalc").disabled = I.busy; $("ikExport").disabled = I.busy || !I.res; $("ikFirm").disabled = I.busy; }

  window.onAppState = (s) => {
    const ik = s.ikpu || {};
    if (ik.firm !== I.firm) {
      I.firm = ik.firm || "";
      I.touched = { kirim: false, checks: false };
      if ($("ikFirm").value !== I.firm) { if ([...$("ikFirm").options].some((o) => o.value === I.firm)) $("ikFirm").value = I.firm; else loadFirms(); }
    }
    if (!I.touched.kirim && document.activeElement !== $("ikKirim")) $("ikKirim").value = ik.kirim || "";
    if (!I.touched.checks && document.activeElement !== $("ikChecks")) $("ikChecks").value = ik.checks || "";
    I.busy = !!s.busy;
    const mine = s.busyKind === "ikpu";
    if (mine) setStatus(s.status + (s.logs.length ? "  · " + s.logs[s.logs.length - 1].m.trim() : ""));
    if (I.wasBusy && !mine && s.error) { setStatus("Xatolik: " + s.error, true); toast(s.error, "err"); }
    I.wasBusy = mine;
    sync();
    if (ik.ver !== I.ver) {
      I.ver = ik.ver;
      if (ik.ready) load();
      else if (!mine) {
        const f = (I.firms || []).find((x) => x.tin === I.firm);
        clearRes(ik.loading ? "Saqlangan hisob o'qilmoqda…"
          : I.firm ? `«${esc(f ? f.name : I.firm)}» bo'yicha hali hisoblanmagan — «Hisoblash»ni bosing` : "Yuqorida firmani tanlang");
        if (!ik.loading) setStatus(I.firm ? "Bu firma bo'yicha hali hisob yo'q. Davrni tanlab «Hisoblash»ni bosing." : "Firmani tanlang.");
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
      + (k ? ` · 1C: ${sm.kirimFormat} («${sm.kirimSheet}»), qoldiq ${mTitle(r.allFrom)} dan hisoblandi` : " · 1C kirim fayli qo'shilsa — har oy yonida solishtiriladi")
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
    const bad = c.idx.some((i) => r.overMonths.includes(ms[i]));
    const lbl = c.year ? `${c.y} yil` : mTitle(ms[c.i]);
    return `<td class="s ${v || cnt ? "" : "dim"} ${bad ? "bad" : ""} ${c.year ? "y" : ""} gap" data-i="${c.i}" title="${esc(`${lbl}: sotilgan ${n(v)} · ${cnt} ta chek qatori`)}">${v || cnt ? n(v) : "·"}</td>`;
  }

  // Solishtirish katagi (1C kirim bilan): limit yoki minus (oshib ketgan)
  function cmpCell(r, c) {
    const ms = I.res.months, i = c.i;
    if (r.missing) {
      const v = sumOf(r.s, c.idx);
      return v ? `<td class="m miss" title="1C kirim faylida bu IKPU yo'q">yo'q</td>` : `<td class="m dim"></td>`;
    }
    const q = r.q[i], lim = r.lim[i];
    if (!c.year) {
      const tip = `${mTitle(ms[i])}\nKirim (oy): ${n(r.k[i])}\nSotilgan (oy): ${n(r.s[i])}\nJami kirim: ${n(r.ck[i])}\nJami sotilgan: ${n(r.cs[i])}\nQoldiq: ${n(q)}\nLimit (qo'shish mumkin): ${n(Math.max(lim, 0))}`;
      let cls = "m", v;
      if (q < 0) { cls += " bad"; v = n(q); } else { v = n(Math.max(lim, 0)); if (lim <= 0) cls += r.ck[i] ? " zero" : " dim"; }
      return `<td class="${cls}" data-i="${i}" title="${esc(tip)}">${v}</td>`;
    }
    const minQ = Math.min(...c.idx.map((k) => r.q[k]));
    const tip = `${c.y} yil (jami)\nKirim (yil): ${n(sumOf(r.k, c.idx))}\nSotilgan (yil): ${n(sumOf(r.s, c.idx))}\n`
      + `Yil oxiri qoldiq: ${n(q)}\nYil oxiri limit: ${n(Math.max(lim, 0))}` + (minQ < 0 ? `\nEng ko'p oshgan: ${n(-minQ)}` : "");
    let cls = "m y", v;
    if (minQ < 0) { cls += " bad"; v = n(minQ); } else { v = n(Math.max(lim, 0)); if (lim <= 0) cls += r.ck[i] ? " zero" : " dim"; }
    return `<td class="${cls}" data-i="${i}" title="${esc(tip)}">${v}</td>`;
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
    const rows = rowsFiltered(), ms = I.res.months, k = I.res.hasKirim, per = k ? 2 : 1;
    const [from, to] = pager(rows.length);
    if (!rows.length) {
      wrap.innerHTML = `<div class="empty">${I.filter === "missing" ? "Barcha IKPU lar 1C da bor ✓" : I.filter === "over" ? "Kirimdan oshib ketgan IKPU yo'q ✓" : "Hech narsa topilmadi"}</div>`;
      return;
    }
    const st = top ? 0 : wrap.scrollTop, sl = wrap.scrollLeft;
    const { cols, byY } = columns(ms);
    const years = Object.keys(byY).sort(), rs = k ? 3 : 2;
    const fixed = `<th class="c-ikpu" rowspan="${rs}">IKPU</th><th class="c-name" rowspan="${rs}">Tovar nomi</th><th rowspan="${rs}">Turi</th><th rowspan="${rs}">Fiskal modul</th>`
      + `<th rowspan="${rs}">${I.fm ? "Davrda sotilgan (FM)" : "Davrda sotilgan"}</th>` + (k ? `<th rowspan="${rs}">Jami kirim</th><th rowspan="${rs}">Oxirgi qoldiq</th>` : "");
    const head = `<tr class="r1">${fixed}` + years.map((y) => { const op = I.openYears.has(y);
        return `<th class="yh gap ${op ? "op" : ""}" data-y="${y}" colspan="${(op ? byY[y].length : 1) * per}" title="${op ? "Yig'ish — yil jami" : "Yoyish — oyma-oy"}">${op ? "▾" : "▸"} ${y}</th>`; }).join("")
      + `</tr><tr class="r2">` + cols.map((c) => c.year
        ? `<th class="yj gap" data-y="${c.y}" colspan="${per}" title="${c.y} yil jami — bosing, oyma-oy ochiladi">Jami</th>`
        : `<th class="gap" colspan="${per}" title="${mTitle(ms[c.i])}">${mShort(ms[c.i])}</th>`).join("") + `</tr>`
      + (k ? `<tr class="r3">` + cols.map(() => `<th class="gap">Sotuv</th><th title="1C kirim bilan solishtirish: yana qo'yish mumkin (limit) yoki minus — oshib ketgan">Limit</th>`).join("") + `</tr>` : "");
    const body = rows.slice(from, to).map((r) => `
      <tr class="${r.overMonths.length ? "bad" : ""} ${r.missing ? "miss" : ""}" data-ikpu="${r.ikpu}">
        <td class="c-ikpu">${r.ikpu}</td>
        <td class="c-name" title="${esc(r.name + (r.codes.length ? "\n1C: " + r.codes.join(", ") : ""))}">${esc(r.name || "—")}${r.overMonths.length ? `<span class="tag">+${n(r.over)}</span>` : ""}${r.missing ? `<span class="tag miss">1C da yo'q</span>` : ""}</td>
        <td class="kd">${kindBadge(r)}</td>
        <td class="fms" title="${esc(r.fms.join(", "))}">${esc(I.fm || r.fms.join(", ") || "—")}</td>
        <td class="n"><b>${n(perS(r))}</b></td>
        ${k ? `<td class="n">${r.missing ? "—" : n(r.totK)}</td><td class="n">${r.missing ? "—" : n(r.last)}</td>` : ""}
        ${cols.map((c) => soldCell(r, c) + (k ? cmpCell(r, c) : "")).join("")}
      </tr>`).join("");
    wrap.innerHTML = `<table class="ik-t"><thead>${head}</thead><tbody>${body}</tbody></table>`;
    wrap.scrollTop = st; wrap.scrollLeft = sl;
  }

  $("ikYearsOpen").onclick = () => { if (I.res) I.res.months.forEach((m) => I.openYears.add(m.slice(0, 4))); render(); };
  $("ikYearsClose").onclick = () => { I.openYears.clear(); render(); };

  $("ikWrap").onclick = (e) => {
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
    return (total > lines.length ? `<div class="muted">Birinchi ${n(lines.length)} ta qator ko'rsatildi (jami ${n(total)}). To'liq ro'yxat — «Excel».</div>` : "")
      + `<table class="ik-t lines"><thead><tr><th>Oy</th><th>FM</th><th>Chek sanasi</th><th>Chek №</th><th>Mahsulot nomi (chekda)</th><th>Miqdor</th><th>Narx</th><th>Chek turi</th>`
      + (mk ? `<th>Markirovka kodi</th>` : "") + `</tr></thead><tbody>`
      + lines.map((l) => `<tr><td>${mTitle(l.m)}</td><td>${esc(l.fm)}</td><td>${esc(l.d)}</td><td class="n">${esc(l.no)}</td>
          <td>${esc(l.name)}</td><td class="n">${n(l.q)}</td><td class="n">${n(l.price)}</td><td>${esc(l.t)}</td>`
        + (mk ? `<td class="mc" title="${esc(l.mc || "")}">${l.mc ? esc(l.mc) : `<span class="muted">—</span>`}</td>` : "") + `</tr>`).join("")
      + `</tbody></table>`;
  }

  // Oyna ikki ko'rinishda: avval oylar ro'yxati; oy bosilsa — faqat shu oyning cheklari («← Oylar» bilan qaytiladi).
  function openIkpu(r, i) {
    const k = I.res.hasKirim && !r.missing;
    $("ikMTitle").textContent = `${r.ikpu} — ${r.name || ""}`;
    $("ikMSub").textContent = (r.codes.length ? "1C kodlari: " + r.codes.join(", ") + " · " : "")
      + `${KIND[r.kind || "u"]} · ` + (I.fm ? `FM ${I.fm} · ` : "")
      + (r.missing ? "1C kirim faylida yo'q · " : "") + `davrda sotilgan ${n(perS(r))}`
      + (k ? ` · jami kirim ${n(r.totK)}, jami sotilgan ${n(r.totS)}, oxirgi qoldiq ${n(r.last)}` : "");
    modal.hidden = false;
    // Doim avval oylar; jadvaldagi oy katagi bosilgan bo'lsa — o'sha oy belgilanib turadi
    showMonths(r, i);
  }

  function showMonths(r, cur) {
    const ms = I.res.months, k = I.res.hasKirim && !r.missing, S = sArr(r), N = nArr(r);
    const rows = ms.map((mm, x) => `<tr class="mrow ${k && r.q[x] < 0 ? "bad" : ""} ${x === cur ? "cur" : ""} ${N[x] ? "" : "none"}" data-x="${x}"
        title="${N[x] ? "Bosing — shu oydagi cheklar" : "Bu oyda chek yo'q"}">
        <td>${mTitle(mm)}${N[x] ? ` <span class="go-m">›</span>` : ""}</td><td class="n"><b>${n(S[x])}</b></td><td class="n">${n(N[x])}</td>`
      + (k ? `<td class="n">${n(r.k[x])}</td><td class="n">${n(r.ck[x])}</td><td class="n">${n(r.cs[x])}</td><td class="n">${n(r.q[x])}</td>
        <td class="n"><b>${n(Math.max(r.lim[x], 0))}</b></td><td class="n">${r.q[x] < 0 ? n(-r.q[x]) : ""}</td>` : "") + `</tr>`).join("");
    $("ikMBody").innerHTML = `<h3>Oylar — oyni bosing, shu oydagi cheklar chiqadi${I.fm ? ` (faqat FM ${esc(I.fm)})` : ""}</h3>
      <table class="ik-t months"><thead><tr><th>Oy</th><th>Sotilgan (oy${I.fm ? ", FM" : ""})</th><th>Chek qatorlari</th>`
      + (k ? `<th>Kirim (oy)</th><th>Jami kirim</th><th>Jami sotilgan</th><th>Qoldiq</th><th>Limit (yana qo'yish mumkin)</th><th>Oshgan</th>` : "")
      + `</tr></thead><tbody>${rows}</tbody></table>`;
    $("ikMBody").querySelectorAll("tr.mrow").forEach((tr) => tr.onclick = () => {
      const x = +tr.dataset.x;
      if (N[x]) showMonth(r, x);
    });
    if (cur != null) $("ikMBody").querySelector(`tr[data-x="${cur}"]`)?.scrollIntoView({ block: "nearest" });
  }

  async function showMonth(r, x) {
    const m = I.res.months[x], k = I.res.hasKirim && !r.missing;
    $("ikMBody").innerHTML = `<div class="m-head">
        <button class="ghost sm" id="ikMBack">← Oylar</button>
        <h3>${mTitle(m)} — cheklar</h3>
        <span class="muted">${I.fm ? `FM ${esc(I.fm)} · ` : ""}sotilgan ${n(sArr(r)[x])} · ${n(nArr(r)[x])} ta qator${k ? ` · qoldiq ${n(r.q[x])} · limit ${n(Math.max(r.lim[x], 0))}` : ""}</span>
      </div><div id="ikMLines" class="muted">Yuklanmoqda…</div>`;
    $("ikMBack").onclick = () => showMonths(r, x);
    const j = await window.App.hostRpc({ type: "ikpu.lines", ikpu: r.ikpu, m, fm: I.fm });
    const el = $("ikMLines");
    const ls = j && j.ok ? j.lines : [];
    // eski (kodlarsiz saqlangan) hisob: markirovkali, lekin kodlar yo'q
    const old = r.kind === "m" && ls.length && !ls.some((l) => l.mc)
      ? `<div class="muted">Markirovka kodlarini ko'rish uchun «Hisoblash»ni bir marta qayta bosing.</div>` : "";
    if (el) el.outerHTML = old + linesTable(ls, j && j.ok ? j.total : 0);
  }
})();
