// =====================================================================
//  1C 4790 to'ldiruvchi — sahifa ichidagi skript (v1.10.0)
//  1) «ОСВ по счету 4790» dan qizil (minus) qoldiqli xodimlarni o'qiydi.
//     Hisobot 1C web-klientida «moxel» iframe'larida div kataklar bilan
//     chiziladi — ustunlar ekrandagi o'rni bo'yicha aniqlanadi.
//  2) «Операция (введенная вручную)»da tanlangan namuna 4790 qatoridan
//     F9 bilan nusxa olib, har bir xodim uchun yangi qator to'ldiradi.
//  Hech qachon «Записать» yoki «Провести» bosmaydi.
// =====================================================================
(() => {
  // Bir sahifaga ikki marta yuklanmasin; lekin extension yangilangan bo'lsa (eski nusxa «o'lik») — qayta yuklanadi.
  try { if (typeof window.__u4790Alive === "function" && window.__u4790Alive()) return; } catch (e) { /* eski nusxa o'lik */ }
  window.__u4790Alive = () => { try { return !!(chrome.runtime && chrome.runtime.id); } catch (e) { return false; } };

  // ---------- Sozlamalar ----------
  const ACCOUNT = "4790";
  const GRID_SUFFIX = "_Хозрасчетный";
  // «Операция» jadvalidagi ustun indekslari (colindex) — TestDB11 formasidan o'qilgan.
  const COL = { num: 0, schetDt: 2, podrDt: 7, subDt1: 8, schetKt: 12, podrKt: 17, subKt1: 18, subKt2: 19, subKt3: 20, summa: 22, nuDt: 25, nuKt: 29 };
  // Har bir ustun bosilganda ochilishi kerak bo'lgan maydon (tekshiruv uchun).
  const FIELD = { 2: "СчетДт", 7: "ПодразделениеДт", 8: "СубконтоДт1", 12: "СчетКт", 17: "ПодразделениеКт", 18: "СубконтоКт1", 19: "СубконтоКт2", 20: "СубконтоКт3", 22: "Сумма", 25: "СуммаНУДт", 29: "СуммаНУКт" };
  // Кт namunasi: qaysi katakdan qaysi maydonga (Add usulida shu tartibda to'ldiriladi).
  const KT_PARTS = [["schet", COL.schetKt, "Кт hisob"], ["podr", COL.podrKt, "Кт bo'lim"], ["sub1", COL.subKt1, "Кт subkonto 1"], ["sub2", COL.subKt2, "Кт subkonto 2"], ["sub3", COL.subKt3, "Кт subkonto 3"]];

  // ---------- Yordamchi funksiyalar ----------
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const norm = (s) => (s || "")
    .replace(/[‘’ʻʼ`´]/g, "'")
    .replace(/[  ]/g, " ")
    .replace(/\s+/g, " ").trim().toUpperCase();

  // Raqam "1 080 000,00" (rus) ham, "1,080,000.00" (ingliz) ham bo'lishi mumkin.
  const isNum = (s) => { const t = (s || "").trim(); return /^[-−]?[\d\s  .,]+$/.test(t) && /\d/.test(t); };
  const decimalSep = (s) => { const m = String(s || "").trim().match(/\d([.,])\d{2}$/); return m ? m[1] : null; };
  const parseNum = (s) => {
    let t = String(s || "").replace(/[\s  ]/g, "").replace("−", "-");
    if (!t) return 0;
    const lc = t.lastIndexOf(","), ld = t.lastIndexOf(".");
    let dec = null;
    if (lc > -1 && ld > -1) dec = lc > ld ? "," : ".";
    else if (lc > -1 || ld > -1) {
      const sep = lc > -1 ? "," : ".";
      const count = t.split(sep).length - 1;
      const after = t.length - t.lastIndexOf(sep) - 1;
      if (count === 1 && after <= 2) dec = sep;          // "1080000,5" / "1080000.50"
    }
    const thou = dec === "," ? "." : dec === "." ? "," : null;
    if (thou) t = t.split(thou).join("");
    else if (!dec) t = t.replace(/[.,]/g, "");           // faqat ming ajratgichlar bor
    if (dec) t = t.replace(dec, ".");
    const n = parseFloat(t);
    return isNaN(n) ? 0 : n;
  };
  const fmt = (n) => n.toLocaleString("ru-RU", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  // 1C maydoniga yoziladigan summa: ming ajratgichsiz; kasr bo'lsa — 1C dagi ajratgich bilan.
  const amountText = (n, dec = ",") => (Math.round(n * 100) % 100 === 0 ? String(Math.round(n)) : n.toFixed(2).replace(".", dec));
  const visible = (el) => !!(el && el.offsetParent);

  const bg = (msg) => new Promise((resolve, reject) => {
    chrome.runtime.sendMessage(msg, (res) => {
      if (chrome.runtime.lastError) return reject(new Error(chrome.runtime.lastError.message));
      if (!res || !res.ok) return reject(new Error((res && res.error) || "Fon skripti javob bermadi"));
      resolve();
    });
  });
  const center = (el) => { const r = el.getBoundingClientRect(); return { x: Math.round(r.left + r.width / 2), y: Math.round(r.top + Math.min(r.height / 2, 12)) }; };
  // Bosish nuqtasini bizning panel to'sib turgan bo'lsa (suzuvchi oyna 1C ustida) — bosish panelga tushib qolmasin:
  // shu bosish davomida panel sichqonchani o'tkazib yuboradi.
  const clickEl = async (el, count = 1) => {
    const p = center(el);
    const own = document.getElementById("u4790-panel");
    const top = document.elementFromPoint(p.x, p.y);
    const through = !!(own && top && own.contains(top) && !own.contains(el));
    if (through) own.style.pointerEvents = "none";
    try { await bg({ cmd: "click", x: p.x, y: p.y, count }); }
    finally { if (through) own.style.pointerEvents = ""; }
  };
  // Katakni boshqa narsa (1C ning modal oynasi) to'sib turibdimi: bosish nuqtasidagi eng ustki element jadvalniki emas.
  const blockedBy = (el) => {
    const p = center(el);
    const own = document.getElementById("u4790-panel");
    const top = document.elementFromPoint(p.x, p.y);
    if (!top || (own && own.contains(top))) return null;
    const grid = el.closest(".grid");
    return el.contains(top) || top.contains(el) || (grid && grid.contains(top)) ? null : top;
  };
  const key = (k, modifiers = 0) => bg({ cmd: "key", key: k, modifiers });
  const typeText = (text, delay = 0) => bg({ cmd: "type", text, delay });
  const insertText = (text) => bg({ cmd: "insert", text });
  // Nusxalash: avval dastur orqali (Ishonch ichida sahifaning clipboard ruxsati yo'q), bo'lmasa brauzerning o'zi (kengaytma)
  const copyText = async (text) => {
    try { await bg({ cmd: "clipboard", text }); return true; } catch (e) { /* eski dastur yoki kengaytma */ }
    try { await navigator.clipboard.writeText(text); return true; } catch (e) { return false; }
  };
  // Escape FAQAT jadval katagi tahrirda bo'lsa bosiladi. Tahrirdan tashqarida Escape 1C'da HUJJAT OYNASINI YOPADI.
  const inGridEditor = () => { const a = document.activeElement; return !!(a && a.tagName === "INPUT" && a.id && a.id.includes(GRID_SUFFIX)); };
  const safeEscape = async () => { if (inGridEditor()) { await key("Escape"); await sleep(300); } };
  // Mac'da «hammasini belgilash» — Cmd+A (CDP modifiers: Meta=4), Windows'da — Ctrl+A (Ctrl=2).
  const IS_MAC = /Mac/i.test(navigator.platform || navigator.userAgent);
  const selectAll = async () => {
    const a = document.activeElement;
    if (a && a.tagName === "INPUT" && typeof a.select === "function") a.select();   // DOM orqali ham belgilaymiz
    await key("a", IS_MAC ? 4 : 2);
  };

  // Tez yozish: matn bir yo'la joylanadi, oxirgi belgi haqiqiy tugma bilan bosiladi (1C qidiruvini ishga tushiradi).
  // Natija maydonda AYNAN shu matnmi — tekshiriladi; bo'lmasa tozalab qayta yoziladi.
  async function fastType(text) {
    const want = norm(text);
    for (let attempt = 1; attempt <= 2; attempt++) {
      const inp = document.activeElement;
      if (inp && inp.tagName === "INPUT") inp.select();
      await selectAll();
      await key("Backspace");
      if (text.length > 1) await insertText(text.slice(0, -1));
      await typeText(text.slice(-1));
      await sleep(40);
      const a = document.activeElement;
      const got = a && a.tagName === "INPUT" ? a.value : null;
      if (got === null || norm(got) === want) return;
      if (attempt === 2) throw new Error("Maydonga «" + text + "» o'rniga «" + got + "» yozildi.");
    }
  }

  // ---------- Holat ----------
  // kt — hujjatdan o'qilgan Кт tomoni («o'tgan oydagidek»); ktManual — foydalanuvchi o'zi kiritgan («boshqa hisobga»);
  // ktMode qaysi biri ishlatilishini aytadi. ktFound — ochiq hujjatda uchragan har xil Кт variantlari (saqlanmaydi).
  let state = { items: [], log: [], kt: null, ktMode: "auto", ktManual: null, ktFound: [] };
  let stopFlag = false;
  let running = false;   // to'ldirish paytida Кт avtomatik yangilanmaydi
  const save = () => chrome.storage.local.set({ u4790: { items: state.items, kt: state.kt, ktMode: state.ktMode, ktManual: state.ktManual } });
  const load = async () => {
    const d = await chrome.storage.local.get("u4790");
    if (!d.u4790) return;
    state.items = d.u4790.items || [];
    state.kt = d.u4790.kt || null;
    state.ktMode = d.u4790.ktMode === "manual" ? "manual" : "auto";
    state.ktManual = d.u4790.ktManual || (state.ktMode === "manual" ? { schet: "", podr: "", sub1: "", sub2: "", sub3: "" } : null);
  };
  const emptyKt = () => ({ schet: "", podr: "", sub1: "", sub2: "", sub3: "" });
  const ktText = (kt) => KT_PARTS.map(([k]) => kt && kt[k]).filter(Boolean).join(" / ");
  const sameKt = (a, b) => !!a && !!b && KT_PARTS.every(([k]) => (a[k] || "") === (b[k] || ""));
  // Hozir ishlatiladigan Кт tomoni: «boshqa hisobga» tanlangan bo'lsa — qo'lda kiritilgani, aks holda hujjatdan o'qilgani.
  const activeKt = () => (state.ktMode === "manual" ? state.ktManual : state.kt);

  // =================================================================
  //  1. ОСВ ni o'qish
  // =================================================================

  // Ko'rinib turgan «moxel» iframe'laridagi barcha matnli kataklar (ekran koordinatalari bilan).
  function collectMoxelCells() {
    const cells = [];
    for (const f of document.querySelectorAll("iframe")) {
      if (!f.offsetParent || !f.offsetWidth || !f.offsetHeight) continue;
      let d; try { d = f.contentDocument; } catch (e) { continue; }
      if (!d || !d.documentElement) continue;
      const fr = f.getBoundingClientRect();
      for (const e of d.querySelectorAll("div[class]")) {
        if (!/(^|\s)R\d+C\d+(\s|$)/.test(e.className)) continue;
        const text = (e.innerText || e.textContent || "").replace(/\s+/g, " ").trim();
        if (!text) continue;
        const r = e.getBoundingClientRect();
        const sp = e.querySelector("span") || e;
        const cs = d.defaultView.getComputedStyle(sp);
        cells.push({ x: fr.left + r.left, y: fr.top + r.top, w: r.width, text, color: cs.color, bold: (parseInt(cs.fontWeight, 10) || 400) >= 600 });
      }
    }
    return cells;
  }

  // Kataklardan qatorlar: sarlavhadagi «Дебет/Кредит» joylashuvi = ustunlar.
  function parseMoxelCells(cells) {
    const heads = cells.filter((c) => /^(дебет|debit|кредит|credit)$/i.test(c.text)).sort((a, b) => a.x - b.x);
    const cols = [];
    heads.forEach((h) => { if (!cols.some((c) => Math.abs(c.x - h.x) < 3)) cols.push(h); });
    if (cols.length < 2 || cols.length % 2) return null;
    const headY = Math.max(...cols.map((c) => c.y));
    const firstX = cols[0].x;
    const rows = [];
    cells.filter((c) => c.y > headY + 2).sort((a, b) => a.y - b.y || a.x - b.x).forEach((c) => {
      let r = rows.find((r) => Math.abs(r.y - c.y) < 4);
      if (!r) { r = { y: c.y, cells: [] }; rows.push(r); }
      r.cells.push(c);
    });
    const items = [];
    let groupColor = null, totalVec = null;
    for (const r of rows) {
      const nameCell = r.cells.find((c) => !isNum(c.text) && c.x < firstX - 1);
      if (!nameCell) continue;
      // Hisob qatori («4790 | Расчеты по прочим операциям»): hisob raqami alohida katakda bo'lishi mumkin — bu qator
      // xodim emas, butun hisobning jami. Qatorning eng chapdagi katagi 4 xonali hisob raqami bo'lsa — tashlab ketiladi.
      const lead = r.cells.filter((c) => c.x < firstX - 1).sort((a, b) => a.x - b.x)[0];
      if (lead && /^\d{4}$/.test(lead.text.trim())) { groupColor = groupColor || nameCell.color; continue; }
      let any = false;
      const vec = cols.map((col) => {
        const c = r.cells.find((c) => isNum(c.text) && Math.abs(c.x - col.x) < Math.max(4, col.w / 2));
        if (c) any = true;
        return c ? parseNum(c.text) : 0;
      });
      // Summasi yo'q qator — sarlavhaning davomi («Подразделение», «Работники организаций | ИНН»), xodim emas
      if (!any) continue;
      const nn = norm(nameCell.text);
      if (/^\d{4}/.test(nn)) { groupColor = groupColor || nameCell.color; continue; }   // «4790, Расчеты…»
      if (/^(ИТОГО|TOTAL|ВСЕГО)/.test(nn)) { totalVec = vec; continue; }
      items.push({ name: nameCell.text, vec, color: nameCell.color, bold: nameCell.bold });
    }
    const dec = decimalSep((cells.find((c) => isNum(c.text) && decimalSep(c.text)) || {}).text) || ",";
    return { items, nCols: cols.length, groupColor, totalVec, dec };
  }

  // Eski usul: oddiy <table> (boshqa 1C versiyalari uchun zaxira).
  function allTables(doc = document, acc = []) {
    try {
      acc.push(...doc.querySelectorAll("table"));
      for (const f of doc.querySelectorAll("iframe")) {
        try { if (f.contentDocument) allTables(f.contentDocument, acc); } catch (e) { /* boshqa domen */ }
      }
    } catch (e) { /* e'tiborsiz */ }
    return acc;
  }
  function tableToRows(table) {
    return [...table.rows].map((tr) => {
      const cells = [];
      for (const td of tr.cells) { cells.push((td.innerText || "").replace(/\s+/g, " ").trim()); for (let i = 1; i < (td.colSpan || 1); i++) cells.push(""); }
      return cells;
    });
  }

  function readOsvFromPage() {
    const cells = collectMoxelCells();
    const m = cells.length ? parseMoxelCells(cells) : null;
    if (m && m.items.length) return finishParse(m.items, m.nCols, m);
    const t = allTables().filter((x) => /Сальдо/i.test(x.innerText || "") && (x.innerText || "").includes(ACCOUNT));
    if (t.length) return readOsvFromRows(tableToRows(t.sort((a, b) => b.rows.length - a.rows.length)[0]));
    throw new Error("Ko'rinib turgan ОСВ hisoboti topilmadi. «ОСВ по счету " + ACCOUNT + "» yorlig'ini OCHIB, «Сформировать» bosilganiga ishonch hosil qiling.");
  }

  // Nusxa joylash (Ctrl+C → Ctrl+V) yoki <table> qatorlari.
  function readOsvFromRows(rows) {
    const h = rows.findIndex((r) => r.filter((c) => /^(дебет|debit)$/i.test(c)).length >= 2);
    if (h < 0) throw new Error("ОСВ sarlavhasida «Дебет/Кредит» ustunlari topilmadi.");
    const P = [];
    rows[h].forEach((c, i) => { if (/^(дебет|debit|кредит|credit)$/i.test(c)) P.push(i); });
    if (P.length % 2 !== 0) throw new Error("Дебет/Кредит ustunlari soni juft emas — ОСВ tuzilishi kutilganidek emas.");
    const items = [];
    let totalVec = null, dec = ",";
    for (let i = h + 1; i < rows.length; i++) {
      const c = rows[i];
      const name = c.slice(0, P[0]).find((x) => x && !isNum(x)) || "";
      if (!name) continue;
      // Hisob qatori («4790» alohida katakda, nomi keyingisida) — xodim emas
      if (/^\d{4}$/.test((c.slice(0, P[0]).find((x) => x) || "").trim())) continue;
      const vec = P.map((p) => parseNum(c[p] || ""));
      if (!P.some((p) => isNum(c[p] || ""))) continue;   // summasi yo'q qator — sarlavha davomi
      c.forEach((x) => { if (isNum(x) && decimalSep(x)) dec = decimalSep(x); });
      const nn = norm(name);
      if (/^\d{4}/.test(nn)) continue;
      if (/^(ИТОГО|TOTAL|ВСЕГО)/.test(nn)) { totalVec = vec; continue; }
      items.push({ name, vec, color: null, bold: false });
    }
    return finishParse(items, P.length, { totalVec, dec });
  }
  const readOsvFromText = (text) => readOsvFromRows(text.split(/\r?\n/).map((l) => l.split("\t").map((c) => c.replace(/\s+/g, " ").trim())));

  // Bo'lim → xodim ierarxiyasi va qizil qoldiqlar.
  function finishParse(items, nCols, opts) {
    if (!items.length) throw new Error("ОСВ da xodim qatorlari topilmadi.");
    const warnings = [];
    const result = [];
    const gc = opts.groupColor;
    let method;
    if (gc && items.some((x) => x.color === gc) && items.some((x) => x.color !== gc)) {
      method = "rang";                                    // bo'lim qatori «4790» qatori bilan bir xil rangda
      let dept = "";
      for (const it of items) { if (it.color === gc) dept = it.name; else result.push({ dept, name: it.name, vec: it.vec }); }
    } else if (items.some((x) => x.bold) && items.some((x) => !x.bold)) {
      method = "qalin shrift";
      let dept = "";
      for (const it of items) { if (it.bold) dept = it.name; else result.push({ dept, name: it.name, vec: it.vec }); }
    } else {
      method = "yig'indi";                                // bo'lim = undan keyingi xodimlar yig'indisi
      const eq = (a, b) => a.every((v, i) => Math.abs(v - b[i]) < 0.005);
      let i = 0;
      while (i < items.length) {
        const r = items[i];
        let acc = r.vec.map(() => 0), found = -1;
        for (let j = i + 1; j < items.length && j - i < 1000; j++) {
          acc = acc.map((v, k) => v + items[j].vec[k]);
          if (eq(acc, r.vec)) { found = j; break; }
        }
        if (found > i) {
          for (let k = i + 1; k <= found; k++) result.push({ dept: r.name, name: items[k].name, vec: items[k].vec });
          i = found + 1;
        } else { result.push({ dept: "", name: r.name, vec: r.vec }); i++; }
      }
      warnings.push("Bo'limlar yig'indi qoidasi bo'yicha aniqlandi — ro'yxatni tekshiring.");
    }
    const kDt = nCols - 2, kKt = nCols - 1;               // oxirgi juftlik = Сальдо на конец периода
    const red = [];
    for (const r of result) {
      const amt = r.vec[kDt] < 0 ? -r.vec[kDt] : (r.vec[kKt] > 0 ? r.vec[kKt] : 0);
      if (amt > 0.004) red.push({ dept: r.dept, name: r.name, amount: Math.round(amt * 100) / 100 });
    }
    if (red.some((r) => !r.dept)) warnings.push("Ba'zi xodimlarning bo'limi aniqlanmadi — ularni qo'lda yozing yoki belgini olib tashlang.");
    return { red, warnings, method, employees: result.length, totalVec: opts.totalVec, nCols, dec: opts.dec || "," };
  }

  // =================================================================
  //  2. «Операция» jadvali bilan ishlash
  // =================================================================
  const findGrid = () => [...document.querySelectorAll('div[id$="' + GRID_SUFFIX + '"]')].find((g) => g.classList.contains("grid") && visible(g));
  // DIQQAT: jadval faqat ko'rinib turgan qatorlarni chizadi, «rowindex» — ekrandagi tartib.
  // Shuning uchun qatorni doim # ustunidagi qator RAQAMI bo'yicha topamiz.
  const lines = (grid) => [...grid.querySelectorAll(".gridLine[rowindex]")];
  const box = (row, col) => row && row.querySelector('.gridBox[colindex="' + col + '"]');
  const cellText = (row, col) => { const b = box(row, col); return b ? (b.innerText || "").trim() : ""; };
  const lineNo = (row) => cellText(row, COL.num);
  const rowByNo = (no) => { const g = findGrid(); return g && lines(g).find((r) => lineNo(r) === String(no)); };
  const selectedRow = (grid) => lines(grid).find((l) => l.classList.contains("select"));
  const activeId = () => { const a = document.activeElement; return a ? (a.id || a.tagName) : ""; };
  const isEditor = (field) => { const a = document.activeElement; return !!(a && a.tagName === "INPUT" && /_i0$/.test(a.id) && a.id.endsWith(GRID_SUFFIX + field + "_i0")); };

  async function waitFor(fn, ms = 4000, step = 150) {
    const t0 = Date.now();
    while (Date.now() - t0 < ms) { const v = fn(); if (v) return v; await sleep(step); }
    return null;
  }

  function templateInfo() {
    const grid = findGrid();
    if (!grid) throw new Error("«Операция (введенная вручную)» yorlig'i ochiq emas. Avval o'sha yorliqqa o'ting.");
    const row = selectedRow(grid);
    if (!row) throw new Error("Jadvalda namuna qator tanlanmagan. Firmaning to'g'ri Кт tomoni yozilgan bitta 4790 qatoriga bir marta bosing.");
    if (norm(cellText(row, COL.schetDt)) !== ACCOUNT) throw new Error("Tanlangan qatorning Дебет hisobi " + ACCOUNT + " emas (" + cellText(row, COL.schetDt) + ").");
    return {
      no: lineNo(row),
      kt: [...row.querySelectorAll(".gridBox")].filter((b) => { const c = +b.getAttribute("colindex"); return c >= 12 && c <= 20; }).map((b) => b.innerText.trim()).filter(Boolean).join(" / ")
    };
  }

  // 1C tanlash ro'yxati (#editDropDown) elementlari: "F.I.Sh. (00-0000162)" → nom va element.
  function dropdownItems() {
    const dd = document.getElementById("editDropDown");
    if (!dd || !dd.offsetParent) return [];
    return [...dd.querySelectorAll(".eddText")].filter((e) => e.offsetParent).map((e) => {
      const t = (e.innerText || "").trim();
      return { el: e, text: t, name: t.replace(/\s*\([^()]*\)\s*$/, "") };
    });
  }

  // Ma'lumotnoma maydoni (bo'lim / xodim): muharrir ochiq bo'lishi shart.
  // Haqiqiy tugmalar bilan yozamiz → 1C qidiruvi ro'yxatda AYNAN shu nomni ko'rsatguncha kutamiz →
  // o'sha element ustiga bosamiz. Ko'r-ko'rona Tab/Enter bosilmaydi (tarixdagi boshqa odam tanlanib qolishi mumkin).
  // stay=true — oxirgi to'ldiriladigan maydon: element ustiga bosiladi (tahrir yopiladi, keyingi maydonga O'TILMAYDI).
  // Aks holda Tab keyingi bo'sh subkontoga olib kirardi — u hujjat turida bo'lsa 1C tanlash oynasini ochib yuboradi.
  async function pickRef(field, value, label, stay) {
    if (!(await waitFor(() => isEditor(field), 3000))) throw new Error(label + " maydoni tahrirga ochilmadi (faol: " + activeId() + ").");
    const want = norm(value);
    const cur = document.activeElement && document.activeElement.value;
    if (cur && norm(cur) === want) return;                  // allaqachon to'g'ri — tegmaymiz (keyingi goTo Tab bilan o'tadi)
    await fastType(value);
    const isHit = (i) => norm(i.text) === want || norm(i.name) === want;
    const items = await waitFor(() => { const it = dropdownItems(); return it.some(isHit) ? it : null; }, 6000, 80);
    if (!items) {
      const seen = dropdownItems().map((i) => i.text).join("; ");
      throw new Error(label + " «" + value + "» 1C ro'yxatida topilmadi" + (seen ? " (ro'yxatda: " + seen + ")" : "") + ".");
    }
    const idx = items.findIndex(isHit);
    // Ro'yxatda birinchi element belgilangan bo'ladi; kerakligi boshqa o'rinda bo'lsa — pastga yuramiz.
    if (stay) {
      await clickEl(items[idx].el);
      await waitFor(() => !dropdownItems().length, 1500, 60);
      await sleep(200);
      return;
    }
    for (let i = 0; i < idx; i++) { await key("ArrowDown"); await sleep(60); }
    await key("Tab");                                      // tanlaydi va keyingi maydonga o'tadi (tahrir yopilmaydi)
    await sleep(200);
  }

  // 1C tasodifan ochgan tanlash oynasi («Выбор документов расчетов с контрагентами» va shu kabi): Escape bilan yopiladi.
  // Sarlavhasi «Выбор …» bilan boshlanadigan ko'rinib turgan oyna. Sarlavha ichida boshqa elementlar ham bo'lishi mumkin,
  // shuning uchun matn tugunlari bo'yicha qidiriladi (panelning o'zi hisobga olinmaydi).
  function choiceForm() {
    const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n = w.nextNode(); n; n = w.nextNode()) {
      const t = (n.nodeValue || "").trim();
      // «Выбор» dan keyin oddiy yoki uzilmas bo'sh joy bo'lishi mumkin — faqat so'zning o'zi tekshiriladi
      if (t.length < 8 || t.length > 90 || t.slice(0, 5) !== "Выбор") continue;
      const el = n.parentElement;
      if (!el || !el.getClientRects().length || (panel && panel.contains(el))) continue;
      return el;
    }
    return null;
  }
  async function closeChoiceForm() {
    for (let i = 0; i < 4; i++) {
      const title = choiceForm();
      if (!title) return;
      log("   1C tanlash oynasi ochilib qoldi («" + title.textContent.trim() + "») — yopilmoqda");
      if (i < 2) await key("Escape");
      else {
        // Escape yopmadi: oynaning o'z «×» (Закрыть) tugmasi — sarlavha bilan bir qatorda, eng o'ngdagisi
        const ty = title.getBoundingClientRect();
        const xs = [...document.querySelectorAll('[title="Закрыть"], [title="Close"]')].filter((e) => e.offsetParent && Math.abs(e.getBoundingClientRect().top - ty.top) < 40 && e.getBoundingClientRect().left > ty.left);
        if (xs.length) await clickEl(xs.sort((p, q) => q.getBoundingClientRect().left - p.getBoundingClientRect().left)[0]);
        else await key("Escape");
      }
      await waitFor(() => !choiceForm(), 2000, 80);
    }
    if (choiceForm()) throw new Error("1C tanlash oynasi yopilmadi — uni qo'lda yoping («Закрыть»), keyin qayta bosing.");
  }

  // Kerakli maydonga o'tish: tahrirda bo'lsa — Tab bilan oldinga; tahrir yopiq bo'lsa — katakni 2x bosish.
  async function goTo(no, col) {
    const field = FIELD[col];
    if (await waitFor(() => isEditor(field), 400, 50)) return;
    if (choiceForm()) await closeChoiceForm();
    // Kerakli katakni 1C oynasi to'sib turgan bo'lsa (sarlavhasi tanilmagan modal oyna ham) — Escape bilan yopiladi.
    // Faqat haqiqatan to'siq bo'lganda bosiladi: aks holda Escape yangi qatorni bekor qilib yuborardi.
    {
      const target = box(rowByNo(no), col);
      for (let k = 0; k < 3 && target && blockedBy(target); k++) {
        const b = blockedBy(target);
        log("   katakni 1C oynasi to'sib turibdi (" + (b.id || b.className || b.tagName) + ") — Escape bilan yopilmoqda");
        await key("Escape");
        await waitFor(() => !blockedBy(target), 2000, 80);
      }
    }
    if (col === COL.summa && inGridEditor()) {
      // Summaga Tab bilan emas: qator tahrirda turganida katagiga bir marta bosiladi — 1C tahrirni o'sha katakka ko'chiradi.
      // Tab yo'lida bo'sh «Документы расчетов» subkontosi bor (6310) — unga kirib chiqilsa 1C tanlash oynasini ochadi.
      for (let i = 0; i < 3 && !isEditor(field); i++) {
        const c = box(rowByNo(no), col);
        if (!c) break;
        // Katakni 1C oynasi to'sib turgan bo'lsa (bo'sh subkontoga kirilganda ochiladigan tanlash oynasi) — avval u yopiladi
        for (let k = 0; k < 3 && blockedBy(c); k++) {
          const b = blockedBy(c);
          log("   «Сумма» katagini 1C oynasi to'sib turibdi (" + (choiceForm() ? choiceForm().textContent.trim() : (b.id || b.className || b.tagName)) + ") — Escape bilan yopilmoqda");
          await key("Escape");
          await waitFor(() => !blockedBy(c), 2000, 80);
        }
        if (blockedBy(c)) throw new Error("«Сумма» katagini 1C oynasi to'sib turibdi va yopilmadi — uni qo'lda yoping («×»), keyin qayta bosing.");
        await clickEl(c);
        await waitFor(() => isEditor(field) || choiceForm(), 1500, 50);
        if (choiceForm()) { await closeChoiceForm(); await sleep(200); }
      }
      if (isEditor(field)) return;
    }
    if (inGridEditor()) {
      // Klaviatura yo'li (odam qilgandek): Tab bilan oldinga. Yo'lda bo'sh subkonto 1C tanlash oynasini ochsa
      // (masalan 6310 da «Документы расчетов с контрагентами») — Escape bilan yopiladi va Tab davom etadi.
      for (let i = 0; i < 10 && !isEditor(field); i++) {
        await key("Tab");
        await waitFor(() => isEditor(field) || choiceForm(), 1000, 50);
        if (choiceForm()) { await closeChoiceForm(); await sleep(200); }
        if (!inGridEditor()) break;                 // tahrir yopilib qoldi — pastdagi bosish yo'liga o'tiladi
      }
      if (isEditor(field)) return;
    }
    const cell = await waitFor(() => box(rowByNo(no), col), 2500);
    if (!cell) throw new Error(field + " maydoniga o'tib bo'lmadi (qator " + no + ", faol: " + activeId() + ").");
    await clickEl(cell, 2);
    if (await waitFor(() => isEditor(field), 2000)) return;
    // Katak tanlandi, lekin tahrir ochilmadi: Enter, bo'lmasa F2 («Изменить») bilan ochiladi
    for (const k of ["Enter", "F2"]) {
      await closeChoiceForm();
      await clickEl(box(rowByNo(no), col) || cell);
      await sleep(300);
      await key(k);
      if (await waitFor(() => isEditor(field), 2000)) return;
    }
    const b = box(rowByNo(no), col);
    throw new Error(field + " maydoni ochilmadi (faol: " + activeId() + (b ? ", katak: " + Math.round(b.getBoundingClientRect().width) + "×" + Math.round(b.getBoundingClientRect().height) + ", tanlangan: " + b.classList.contains("focus") + ", to'siq: " + (blockedBy(b) ? (blockedBy(b).id || blockedBy(b).className || blockedBy(b).tagName) : "yo'q") + ", tanlash oynasi: " + (choiceForm() ? "bor" : "yo'q") : "") + ").");
  }

  // Summa: raqamlar bittalab bosiladi (1C raqam maydoni bir yo'la joylashni qabul qilmaydi).
  async function typeAmount(no, amt) {
    // Summaga klaviatura bilan (Tab) boriladi; yo'lda 1C tanlash oynasini ochsa — goTo uni yopib davom etadi
    await goTo(no, COL.summa);
    const inp = document.activeElement;
    if (inp && inp.tagName === "INPUT") inp.select();
    await selectAll();
    await key("Backspace");
    await typeText(amt);                 // raqam maydoni faqat haqiqiy bosishlarni qabul qiladi
    await waitFor(() => { const x = document.activeElement; return x && Math.abs(parseNum(x.value) - parseNum(amt)) < 0.005; }, 600, 40);
    const a = document.activeElement;
    if (a && a.tagName === "INPUT" && Math.abs(parseNum(a.value) - parseNum(amt)) > 0.004)
      throw new Error("Summa maydoniga «" + amt + "» o'rniga «" + a.value + "» yozildi.");
    await key("Tab");                  // tasdiqlash; Сумма НУ Дт/Кт ni 1C o'zi to'ldiradi
    await sleep(250);
  }

  // Xato bo'lsa — extension yaratgan qatorni o'chiradi (faqat aynan o'sha raqamli qator tanlangan bo'lsa).
  async function removeRow(no) {
    for (let i = 0; i < 3 && inGridEditor(); i++) await safeEscape();
    const row = rowByNo(no);
    if (!row) return false;
    await clickEl(box(row, COL.num));
    await sleep(500);
    const sel = selectedRow(findGrid());
    if (!sel || lineNo(sel) !== String(no)) return false;
    await key("Delete");
    return !!(await waitFor(() => !rowByNo(no) || lineNo(selectedRow(findGrid()) || {}) !== String(no), 2500));
  }

  // Tab bosib, kerakli maydon tahrirga ochilguncha o'tadi (oraliqda yashirin/keraksiz maydonlar bo'lishi mumkin).
  // Faqat oldinga yuradi; maydon topilmasa — xato (keyin qator o'chiriladi).
  async function tabTo(field, maxTabs = 4) {
    for (let i = 0; i < maxTabs; i++) {
      if (isEditor(field)) return;
      await key("Tab");
      if (await waitFor(() => isEditor(field), 1500)) return;
    }
    throw new Error(field + " maydoniga Tab bilan yetib bo'lmadi (faol: " + activeId() + ").");
  }

  // Maydonni ochish: allaqachon tahrirda bo'lsa — shu; aks holda qator katagini ikki marta bosamiz
  // (ro'yxatdan element bosilgach 1C tahrirni yopadi, Tab ishonchsiz — shuning uchun katakning o'ziga bosamiz).
  async function openField(no, col) {
    const field = FIELD[col];
    if (isEditor(field)) return;
    const cell = await waitFor(() => box(rowByNo(no), col), 3000);
    if (!cell) throw new Error(field + " katagi topilmadi (qator " + no + ").");
    await clickEl(cell, 2);
    if (await waitFor(() => isEditor(field), 2500)) return;
    // ikkinchi urinish: bitta bosish + F2 (Изменить)
    await clickEl(cell);
    await sleep(300);
    await key("F2");
    if (!(await waitFor(() => isEditor(field), 2500))) throw new Error(field + " maydoni ochilmadi (faol: " + activeId() + ").");
  }

  // Tanlangan haqiqiy 4790 qatoridan Кт tomonini o'qiydi (taxmin yo'q — faqat jadvaldagi qiymatlar).
  function ktFromSelected() {
    const grid = findGrid();
    if (!grid) throw new Error("«Операция» yorlig'i ochiq emas.");
    const row = selectedRow(grid);
    if (!row) throw new Error("Firmaning to'g'ri Кт tomoni yozilgan bitta 4790 qatoriga bosing.");
    if (norm(cellText(row, COL.schetDt)) !== ACCOUNT) throw new Error("Tanlangan qator " + ACCOUNT + " emas.");
    const kt = {};
    for (const [k, col] of KT_PARTS) {
      const t = cellText(row, col);
      kt[k] = t && t !== "<...>" ? t : "";
    }
    if (!kt.schet) throw new Error("Tanlangan qatorda Кт hisob bo'sh.");
    return kt;
  }

  // Ochiq «Операция»dagi ko'rinib turgan 4790 qatorlaridan Кт tomonlarini o'zi topadi (tanlash shart emas).
  // Faqat to'liq yozilgan qatorlar olinadi (Кт hisob + kamida bitta subkonto bor); bir xillari bir marta.
  function scanKtAll() {
    const grid = findGrid();
    if (!grid) return [];
    const found = [];
    for (const row of lines(grid)) {
      if (norm(cellText(row, COL.schetDt)) !== ACCOUNT) continue;
      const kt = {};
      for (const [k, col] of KT_PARTS) { const t = cellText(row, col); kt[k] = t && t !== "<...>" ? t : ""; }
      if (kt.schet && kt.sub1 && !found.some((f) => sameKt(f, kt))) found.push(kt);   // faqat to'liq qator
    }
    return found;
  }
  const scanKt = () => scanKtAll()[0] || null;
  // «O'tgan oydagidek» rejimida: hujjatdagi Кт eslab qolinadi. Hujjatda bir nechta har xil Кт bo'lsa — foydalanuvchi
  // tanlagani saqlanadi (ro'yxatda turgan bo'lsa almashtirilmaydi). «Boshqa hisobga» rejimida hech narsaga tegilmaydi.
  function autoKt(silent) {
    if (state.ktMode === "manual") return false;
    const all = scanKtAll();
    if (!all.length) return false;
    const listChanged = all.length !== state.ktFound.length || all.some((k, i) => !sameKt(k, state.ktFound[i]));
    state.ktFound = all;
    if (all.some((k) => sameKt(k, state.kt))) { if (listChanged) render(); return true; }
    state.kt = all[0]; save(); render();
    if (!silent) log("Кт tomoni hujjatdan avtomatik olindi: " + ktText(state.kt) + (all.length > 1 ? " (hujjatda " + all.length + " xil Кт bor — panelda tanlash mumkin)" : ""));
    return true;
  }

  // ADD usuli (yangi oy hujjati — 4790 qatori yo'q): Add → 4790 → bo'lim → xodim → Кт tomoni → summa.
  // Tahrirni yakunlash: tahrirdagi katak bo'lsa — o'sha qatorning # katagiga bir marta bosamiz (1C tahrirni yopadi).
  async function endEditing() {
    if (!inGridEditor()) return;
    const sel = selectedRow(findGrid());
    const cell = sel && box(sel, COL.num);
    if (cell) { await clickEl(cell); await waitFor(() => !inGridEditor(), 2000, 60); await sleep(120); }
  }

  // «Add» → HAQIQATAN yangi, bo'sh qator ochilganini tekshiradi. Aks holda — qayta urinadi, keyin to'xtaydi.
  // Hech qachon mavjud qator ustidan yozmaydi.
  async function addFreshRow(usedNos) {
    for (let attempt = 1; attempt <= 2; attempt++) {
      await endEditing();
      const grid = findGrid();
      if (!grid) throw new Error("«Операция» jadvali topilmadi.");
      const addBtn = document.getElementById(grid.id + "Добавить");
      if (!addBtn || !addBtn.offsetParent) throw new Error("Jadvalning «Add» tugmasi topilmadi.");
      const before = selectedRow(grid);
      log("   Add #" + attempt + " (oldin tanlangan qator: " + (before ? lineNo(before) : "yo'q") + ", tahrirda: " + (inGridEditor() ? activeId() : "yo'q") + ")");
      await clickEl(addBtn);
      const no = await waitFor(() => {
        if (!isEditor("СчетДт")) return null;
        const sel = selectedRow(findGrid());
        const n = sel && lineNo(sel);
        if (!n || usedNos.has(n)) return null;
        const inp = document.activeElement;
        if (inp && inp.value && inp.value.trim()) return null;              // bo'sh emas — bu eski qator
        if (cellText(sel, COL.schetDt) && cellText(sel, COL.schetDt) !== inp.value) return null;
        return n;
      }, 4000);
      if (no) { log("   yangi qator: " + no); return no; }
      const sel2 = selectedRow(findGrid());
      log("   yangi qator chiqmadi — tanlangan: " + (sel2 ? lineNo(sel2) + " (" + cellText(sel2, COL.schetDt) + ")" : "yo'q") + ", faol: " + activeId() + (document.activeElement && document.activeElement.value ? " = «" + document.activeElement.value + "»" : ""));
      await sleep(500);
    }
    throw new Error("«Add» bosilganda yangi bo'sh qator ochilmadi (faol: " + activeId() + "). Mavjud qatorlarga tegilmadi.");
  }

  // Qatorni tekshirish: Дт, Кт va summa — aynan kutilganidek bo'lishi shart.
  async function verifyRow(no, item, kt) {
    const ok = await waitFor(() => {
      const r = rowByNo(no);
      return r && Math.abs(parseNum(cellText(r, COL.summa)) - item.amount) < 0.005 ? r : null;
    }, 1500, 100);
    const r = ok || rowByNo(no);
    const errs = [];
    if (norm(cellText(r, COL.schetDt)) !== ACCOUNT) errs.push("Дт hisob: «" + cellText(r, COL.schetDt) + "»");
    if (norm(cellText(r, COL.podrDt)) !== norm(item.dept)) errs.push("bo'lim: «" + cellText(r, COL.podrDt) + "»");
    if (norm(cellText(r, COL.subDt1)) !== norm(item.name)) errs.push("xodim: «" + cellText(r, COL.subDt1) + "»");
    for (const [k, col, label] of KT_PARTS) {
      if (kt[k] && norm(cellText(r, col)) !== norm(kt[k])) errs.push(label + ": «" + cellText(r, col) + "»");
    }
    const sum = parseNum(cellText(r, COL.summa));
    if (Math.abs(sum - item.amount) > 0.004) errs.push("summa: " + fmt(sum));
    for (const [col, label] of [[COL.nuDt, "Сумма НУ Дт"], [COL.nuKt, "Сумма НУ Кт"]]) {
      const t = cellText(r, col);
      if (t && Math.abs(parseNum(t) - item.amount) > 0.004) errs.push(label + ": " + t);
    }
    if (errs.length) throw new Error("Qator " + no + " kutilganidek to'lmadi — " + errs.join(", "));
  }

  // ADD: yangi bo'sh qator — barcha maydonlar (birinchi qator uchun).
  async function fillOneAdd(item, usedNos) {
    const no = await addFreshRow(usedNos);
    usedNos.add(no);
    const kt = activeKt();
    try {
      await pickRef("СчетДт", ACCOUNT, "Дт hisob");
      await goTo(no, COL.podrDt);
      await pickRef("ПодразделениеДт", item.dept, "Bo'lim");
      await goTo(no, COL.subDt1);
      await pickRef("СубконтоДт1", item.name, "Xodim");
      const filled = KT_PARTS.filter(([k]) => kt[k]);
      for (const [k, col, label] of filled) {
        await goTo(no, col);
        await pickRef(FIELD[col], kt[k], label);
      }
      await typeAmount(no, amountText(item.amount, item.dec || ","));
      await verifyRow(no, item, kt);
      return no;
    } catch (e) {
      await endEditing().catch(() => {});          // qator O'CHIRILMAYDI — buxgalter tekshiradi
      e.rowNo = no;
      throw e;
    }
  }

  // COPY: tayyor qatordan nusxa (F9) — 4790 va Кт tomoni nusxada bor; faqat bo'lim, xodim, summa yoziladi.
  // Yangi qator ochilmasa — null qaytaradi (chaqiruvchi ADD ga o'tadi). Mavjud qatorga hech qachon yozmaydi.
  async function copyFreshRow(srcNo, usedNos) {
    await endEditing();
    const src = rowByNo(srcNo);
    if (!src || norm(cellText(src, COL.schetDt)) !== ACCOUNT) return null;
    await clickEl(box(src, COL.num));
    await waitFor(() => { const s = selectedRow(findGrid()); return s && lineNo(s) === String(srcNo); }, 1500, 80);
    await key("F9");
    return await waitFor(() => {
      if (!isEditor("СчетДт")) return null;
      const sel = selectedRow(findGrid());
      const n = sel && lineNo(sel);
      if (!n || n === String(srcNo) || usedNos.has(n)) return null;
      const v = document.activeElement && document.activeElement.value;
      return norm(v) === ACCOUNT ? n : null;           // nusxada 4790 bo'lishi shart
    }, 3000, 100);
  }

  async function fillOneCopy(item, srcNo, usedNos) {
    const no = await copyFreshRow(srcNo, usedNos);
    if (!no) return null;
    usedNos.add(no);
    const kt = activeKt();
    try {
      await goTo(no, COL.podrDt);
      await pickRef("ПодразделениеДт", item.dept, "Bo'lim");
      await goTo(no, COL.subDt1);
      await pickRef("СубконтоДт1", item.name, "Xodim");
      await typeAmount(no, amountText(item.amount, item.dec || ","));
      await verifyRow(no, item, kt);
      return no;
    } catch (e) {
      await endEditing().catch(() => {});
      e.rowNo = no;
      throw e;
    }
  }

  async function runFill(onlyOne) {
    stopFlag = false;
    const todo = state.items.filter((x) => x.checked && !x.done);
    if (!todo.length) return log("To'ldiriladigan qator yo'q.");
    const bad = todo.find((x) => !x.dept || !x.name || !(x.amount > 0));
    if (bad) return log("XATO: «" + (bad.name || "?") + "» qatorida bo'lim, xodim yoki summa bo'sh. Avval to'ldiring yoki belgini olib tashlang.");
    if (!findGrid()) return log("XATO: «Операция (введенная вручную)» oynasi ochiq emas — yangi Операция yarating (Создать) va shu oynada turing.");
    autoKt(false);
    const kt = activeKt();
    if (state.ktMode === "manual") {
      // Boshqa hisobga yopish: Кт hisob shart; bo'lim va subkontolar — o'sha hisob talab qilsagina to'ldiriladi
      if (!(kt && kt.schet)) return log("XATO: «Boshqa hisobga» tanlangan, lekin Кт hisob kiritilmagan. Panelda Кт hisobni (masalan 5010) va kerak bo'lsa subkontolarni yozing.");
    } else if (!(kt && kt.schet && kt.sub1)) {
      return log("XATO: Кт tomoni hali noma'lum. Bu firmaning to'g'ri yozilgan 4790 qatori bor «Операция»ni (masalan o'tgan oy) bir marta oching — extension Кт'ni o'zi eslab qoladi. Keyin yangi hujjatga qaytib, qayta bosing. Boshqa hisobga yopmoqchi bo'lsangiz — panelda «Boshqa hisobga» ni tanlang.");
    }
    log("1-qator Add, keyingilari Copy | " + (state.ktMode === "manual" ? "boshqa hisobga" : "o'tgan oydagidek") + " | Кт: " + ktText(kt));
    // Ishonch jurnaliga ham: qaysi rejimda, Кт qayerdan olingani va nechta qator (keyin tekshirish oson bo'lsin)
    bg({ cmd: "log", text: "to'ldirish boshlandi — rejim: " + (state.ktMode === "manual" ? "boshqa hisobga (qo'lda kiritilgan)" : "o'tgan oydagidek (hujjatdan o'qilgan)") + "; Кт: " + ktText(kt) + "; qatorlar: " + (onlyOne ? 1 : todo.length) + (state.ktFound.length > 1 ? "; hujjatdagi Кт variantlari: " + state.ktFound.map(ktText).join(" || ") : "") }).catch(() => {});
    running = true;
    render();
    const usedNos = new Set();     // shu ishga tushirishda yaratilgan qatorlar raqamlari
    let srcNo = null;              // Copy uchun manba — oxirgi to'liq tekshirilgan qator
    const tAll = Date.now();
    try {
      await bg({ cmd: "attach" });
      const problems = [];
      let failsInRow = 0;
      for (const item of (onlyOne ? todo.slice(0, 1) : todo)) {
        if (stopFlag) { log("To'xtatildi."); break; }
        log("→ " + item.dept + " | " + item.name + " — " + fmt(item.amount));
        try {
          const t0 = Date.now();
          let no = srcNo ? await fillOneCopy(item, srcNo, usedNos) : null;
          const how = no ? "copy" : "add";
          if (!no) no = await fillOneAdd(item, usedNos);
          srcNo = no;                                    // keyingisi shu tayyor qatordan nusxa oladi
          item.done = true; await save(); render();
          log("   ✓ qator " + no + " (" + how + ", " + ((Date.now() - t0) / 1000).toFixed(1) + " s)");
          failsInRow = 0;
        } catch (e) {
          if (!e.rowNo) throw e;                       // yangi qator umuman ochilmagan — davom etish xavfli
          problems.push("qator " + e.rowNo + " (" + item.name + "): " + e.message);
          log("   ⚠ qator " + e.rowNo + " to'liq emas — TEKSHIRING: " + e.message);
          if (++failsInRow >= 2) { log("Ketma-ket 2 ta xato — to'xtadim."); break; }
        }
      }
      if (problems.length) { log("TEKSHIRISH KERAK:"); problems.forEach((p) => log("   " + p)); }
      log("Jami vaqt: " + ((Date.now() - tAll) / 1000).toFixed(1) + " s");
      bg({ cmd: "log", text: "to'ldirish tugadi — tayyor " + todo.filter((x) => x.done).length + "/" + (onlyOne ? 1 : todo.length) + (problems.length ? "; tekshirish kerak: " + problems.join(" | ") : "") }).catch(() => {});
      log("Natija: " + (onlyOne ? "SINOV — faqat 1 ta qator. Qolganlari uchun «Hammasini to'ldirish»." : "barcha belgilangan qatorlar.") );
      log("Tayyor. Hujjatni ko'zdan kechirib, «Записать» / «Провести»ni O'ZINGIZ bosing.");
    } catch (e) {
      log("XATO: " + e.message);
      log("To'xtadim. Hujjat saqlanmagan.");
    } finally {
      running = false;
      render();
      await bg({ cmd: "detach" }).catch(() => {});
    }
  }

  // =================================================================
  //  3. Panel (UI)
  // =================================================================
  let panel;
  // Panel — sahifa ustida suzuvchi oyna: sarlavhasidan ushlab suriladi, pastki o'ng burchagidan o'lchami o'zgartiriladi.
  // Joyi va o'lchami eslab qolinadi (sahifa qayta chizilganda ham); yig'ilganda tepaga chiqadi, ochilganda joyiga qaytadi.
  let place = null;        // { left, top, width, height } — piksel
  let dragged = false;     // surish tugagan zahoti keladigan «click» ochish deb olinmasin
  function applyPlace() {
    if (!panel || !place) return;
    const w = Math.min(place.width || panel.offsetWidth, innerWidth - 8);
    const h = Math.min(place.height || panel.offsetHeight, innerHeight - 8);
    const left = Math.max(0, Math.min(place.left, innerWidth - Math.min(w, 120)));
    const top = Math.max(0, Math.min(place.top, innerHeight - 40));
    Object.assign(panel.style, { left: left + "px", top: top + "px", right: "auto", bottom: "auto" });
    if (place.width) panel.style.width = w + "px";
    if (place.height) panel.style.height = h + "px";
  }
  function makeMovable(el) {
    const head = el.querySelector(".u4790-head");
    head.addEventListener("mousedown", (e) => {
      if (collapsed || e.button !== 0 || e.target.classList.contains("u4790-x")) return;
      const r = el.getBoundingClientRect();
      const dx = e.clientX - r.left, dy = e.clientY - r.top;
      let moved = false;
      const move = (ev) => {
        if (!moved && Math.abs(ev.clientX - e.clientX) + Math.abs(ev.clientY - e.clientY) < 4) return;
        moved = true;
        place = { ...(place || {}), left: ev.clientX - dx, top: ev.clientY - dy };
        applyPlace();
        ev.preventDefault();
      };
      const up = () => {
        document.removeEventListener("mousemove", move, true);
        document.removeEventListener("mouseup", up, true);
        if (moved) { dragged = true; setTimeout(() => { dragged = false; }, 0); }
      };
      document.addEventListener("mousemove", move, true);
      document.addEventListener("mouseup", up, true);
      e.preventDefault();
    });
    // O'lcham: istalgan chetidan yoki burchagidan tortiladi (8 ta tutqich)
    const MIN_W = 320, MIN_H = 220;
    el.querySelectorAll(".u4790-rs").forEach((h) => h.addEventListener("mousedown", (e) => {
      if (collapsed || e.button !== 0) return;
      const dir = h.dataset.rs;
      const r = el.getBoundingClientRect();
      const start = { x: e.clientX, y: e.clientY, left: r.left, top: r.top, width: r.width, height: r.height };
      const move = (ev) => {
        const dx = ev.clientX - start.x, dy = ev.clientY - start.y;
        let { left, top, width, height } = start;
        if (dir.includes("e")) width = Math.max(MIN_W, start.width + dx);
        if (dir.includes("s")) height = Math.max(MIN_H, start.height + dy);
        if (dir.includes("w")) { width = Math.max(MIN_W, start.width - dx); left = start.left + start.width - width; }
        if (dir.includes("n")) { height = Math.max(MIN_H, start.height - dy); top = start.top + start.height - height; }
        place = { left, top, width, height };
        applyPlace();
        ev.preventDefault();
      };
      const up = () => {
        document.removeEventListener("mousemove", move, true);
        document.removeEventListener("mouseup", up, true);
      };
      document.addEventListener("mousemove", move, true);
      document.addEventListener("mouseup", up, true);
      e.preventDefault();
      e.stopPropagation();
    }));
    applyPlace();
  }
  let collapsed = false;   // tepaga yig'ilgan (sahifa qayta chizilganda ham saqlanadi)
  // Ishonch ichida yig'ilgan panel sahifada ko'rinmaydi: holati tepadagi «≡» tugmasiga chiqadi (boshqa panellardagidek).
  // Brauzer kengaytmasida bunday tugma yo'q — u yerda sahifaning yuqori burchagida kichik sariq tugma qoladi.
  let hosted = false, lastBar = "";
  function pushBar() {
    const text = collapsed ? "4790" + (headStatus() ? " · " + headStatus() : "") : "";
    const alert = !!(panel && panel.classList.contains("alert"));
    const sig = collapsed + "|" + text + "|" + alert;
    if (sig === lastBar) return;
    lastBar = sig;
    bg({ cmd: "panelState", collapsed, text, alert }).then(() => {
      hosted = true;
      if (panel) panel.classList.toggle("hosted", collapsed);
    }).catch(() => {});
  }
  window.__u4790Expand = () => setCollapsed(false);
  function setCollapsed(on) {
    collapsed = on;
    if (panel && !on) panel.classList.remove("hosted");
    if (panel) { panel.classList.toggle("collapsed", on); if (!on) { panel.classList.remove("alert"); applyPlace(); } }
    render();
  }
  // Sarlavhadagi qisqa holat: yig'ilgan panelda ham nechta qator to'ldirilgani ko'rinib turadi
  function headStatus() {
    const picked = state.items.filter((x) => x.checked);
    if (!picked.length) return "";
    const done = picked.filter((x) => x.done).length;
    return (running ? "▶ " : "") + done + "/" + picked.length + " qator" + (done === picked.length ? " ✓" : "");
  }
  function log(t) {
    state.log.push(new Date().toLocaleTimeString() + "  " + t);
    state.log = state.log.slice(-200);
    const el = panel && panel.querySelector(".u4790-log");
    if (el) { el.textContent = state.log.join("\n"); el.scrollTop = el.scrollHeight; }
    // Yig'ilgan panelda xato ko'rinmay qolmasin: sarlavha qizil belgilanadi (ochilganda o'chadi)
    if (panel && collapsed && /^(XATO|TEKSHIRISH KERAK)|⚠/.test(t)) { panel.classList.add("alert"); pushBar(); }
  }

  function render() {
    if (!panel) return;
    const stat = panel.querySelector(".u4790-stat");
    if (stat) stat.textContent = headStatus();
    if (hosted && collapsed) panel.classList.add("hosted");
    pushBar();
    const tb = panel.querySelector("tbody");
    tb.innerHTML = "";
    state.items.forEach((it, i) => {
      const tr = document.createElement("tr");
      // Belgilangan (tanlangan) qator — yashil; to'ldirib bo'lingani — kulrang
      tr.className = it.done ? "done" : it.checked ? "picked" : "";
      tr.innerHTML =
        '<td><input type="checkbox" data-k="checked" ' + (it.checked ? "checked" : "") + (it.done ? " disabled" : "") + "></td>" +
        '<td><input data-k="dept"></td><td><input data-k="name"></td>' +
        '<td><input data-k="amount" class="num"></td><td>' + (it.done ? "✓" : "") + "</td>";
      tr.querySelector('[data-k="dept"]').value = it.dept || "";
      tr.querySelector('[data-k="name"]').value = it.name || "";
      tr.querySelector('[data-k="amount"]').value = it.amount ? fmt(it.amount) : "";
      tr.querySelectorAll("input").forEach((inp) => inp.addEventListener("change", () => {
        const k = inp.dataset.k;
        state.items[i][k] = k === "checked" ? inp.checked : k === "amount" ? parseNum(inp.value) : inp.value.trim();
        save(); render();
      }));
      tb.appendChild(tr);
    });
    const ktBox = panel.querySelector(".u4790-kt");
    if (ktBox) {
      ktBox.innerHTML = "";
      const manual = state.ktMode === "manual";
      // Rejim: o'tgan oydagidek (hujjatdan o'qiladi) yoki boshqa hisobga (qo'lda kiritiladi)
      const modes = document.createElement("div");
      modes.className = "u4790-mode";
      for (const [value, text] of [["auto", "O'tgan oydagidek"], ["manual", "Boshqa hisobga"]]) {
        const l = document.createElement("label");
        l.innerHTML = '<input type="radio" name="u4790-ktmode"><span></span>';
        const r = l.querySelector("input");
        r.checked = state.ktMode === value;
        if (r.checked) l.classList.add("on");
        l.querySelector("span").textContent = text;
        r.addEventListener("change", () => {
          if (!r.checked) return;
          state.ktMode = value;
          // «Boshqa hisobga»: hozir hujjatdan o'qilgan Кт to'liq (hisobi bilan) ko'chiriladi — foydalanuvchi shuning o'zini
          // o'zgartiradi (odatda faqat hisob yoki bitta subkonto almashadi). O'qilgani yo'q bo'lsa — oldingi kiritilgani qoladi.
          if (value === "manual") state.ktManual = state.kt ? { ...state.kt } : (state.ktManual || emptyKt());
          save(); render();
          log(value === "manual" ? "Rejim: boshqa hisobga — o'qilgan Кт ko'chirildi (" + (ktText(state.ktManual) || "bo'sh") + "), kerakli maydonni o'zgartiring." : "Rejim: o'tgan oydagidek — Кт hujjatdan o'qiladi.");
        });
        modes.appendChild(l);
      }
      ktBox.appendChild(modes);

      if (!manual && state.ktFound.length > 1) {
        // Hujjatda bir nechta har xil Кт bor: qaysi biri bilan yopilishini tanlash
        const pick = document.createElement("label");
        pick.innerHTML = "<span>Hujjatdagi Кт</span><select></select>";
        const sel = pick.querySelector("select");
        state.ktFound.forEach((k, i) => {
          const o = document.createElement("option");
          o.value = String(i); o.textContent = ktText(k); o.selected = sameKt(k, state.kt);
          sel.appendChild(o);
        });
        sel.addEventListener("change", () => { state.kt = state.ktFound[+sel.value] || state.kt; save(); render(); log("Кт tanlandi: " + ktText(state.kt)); });
        ktBox.appendChild(pick);
      }

      const kt = activeKt();
      if (kt) {
        for (const [k, , label] of KT_PARTS) {
          const row = document.createElement("label");
          row.innerHTML = "<span></span><input>";
          row.querySelector("span").textContent = label;
          const inp = row.querySelector("input");
          inp.value = kt[k] || "";
          // «O'tgan oydagidek» da qiymatlar hujjatdan keladi (qo'lda o'zgartirilsa 3 soniyada qayta o'qilardi) — faqat ko'rsatiladi
          inp.readOnly = !manual;
          if (manual) {
            if (k === "schet") { inp.placeholder = "masalan 5010"; inp.classList.add("edit-first"); }
            inp.addEventListener("change", () => { state.ktManual[k] = inp.value.trim(); save(); });
          }
          ktBox.appendChild(row);
        }
      } else {
        const none = document.createElement("div");
        none.className = "u4790-hint";
        none.textContent = "Кт hali noma'lum — 4790 qatori bor «Операция»ni (masalan o'tgan oy) bir marta oching, o'zi o'qiladi.";
        ktBox.appendChild(none);
      }
    }
    const total = state.items.filter((x) => x.checked).reduce((s, x) => s + (x.amount || 0), 0);
    panel.querySelector(".u4790-total").textContent = state.items.length ? "Belgilangan jami: " + fmt(total) : "";
  }

  function setItems(res) {
    state.items = res.red.map((r) => ({ dept: r.dept, name: r.name, amount: r.amount, dec: res.dec, checked: true, done: false }));
    save(); render();
    const sum = res.red.reduce((s, r) => s + r.amount, 0);
    log("ОСВ o'qildi: " + res.employees + " xodim, qizil qoldiqli — " + res.red.length + " ta, jami " + fmt(sum) + " (bo'limlar: " + (res.method || "?") + " bo'yicha).");
    if (res.totalVec) {
      const k = res.nCols - 2;
      const net = res.totalVec[k + 1] - res.totalVec[k];
      if (net > 0.004) log("   ОСВ «Total» oxirgi qoldiq (Кт): " + fmt(net) + (Math.abs(net - sum) < 0.01 ? " — mos ✓" : " — farq bor, ro'yxatni tekshiring"));
    }
    res.warnings.forEach((w) => log("Diqqat: " + w));
  }

  function diagnostics() {
    const out = [];
    const grid = findGrid();
    out.push("Versiya: 1.10.0");
    out.push("Операция jadvali: " + (grid ? grid.id : "topilmadi (yorliq ochiq emas)"));
    if (grid) {
      const r = selectedRow(grid);
      out.push("Tanlangan qator: " + (r ? lineNo(r) : "yo'q"));
      if (r) [...r.querySelectorAll(".gridBox")].forEach((b) => out.push("  col " + b.getAttribute("colindex") + ": " + b.innerText.trim().replace(/\n/g, " ")));
      out.push("Muharrirlar: " + [...document.querySelectorAll('input[id*="' + GRID_SUFFIX + '"]')].map((i) => i.id.replace(/^form\d+_/, "")).join(", "));
    }
    const cells = collectMoxelCells();
    out.push("Moxel kataklar (ko'rinib turgan): " + cells.length);
    const m = cells.length ? parseMoxelCells(cells) : null;
    if (!cells.length) {
      // 1C faqat OCHIQ turgan yorliqni chizadi: «Операция» yorlig'ida turganda ОСВ kataklari ko'rinmaydi — bu xato emas
      const tabs = [...document.querySelectorAll("#openedCell_cont .openedItem")].map((e) => (e.classList.contains("select") ? "▶ " : "") + e.textContent.replace(/\s+/g, " ").trim());
      out.push("ОСВ hozir ko'rinmayapti (ochiq yorliq ОСВ emas) — ОСВ ni tekshirish uchun uning yorlig'ida turib «Diagnostika» ni bosing.");
      out.push("Ochiq yorliqlar: " + (tabs.join(" | ") || "aniqlanmadi"));
    } else {
      out.push("ОСВ ustunlari: " + (m ? m.nCols : "topilmadi") + ", xodim/bo'lim qatorlari: " + (m ? m.items.length : 0) + ", guruh rangi: " + (m && m.groupColor));
    }
    out.push("O'qilgan ro'yxat (xotirada): " + state.items.length + " ta qator, Кт rejimi: " + state.ktMode + ", Кт: " + (ktText(activeKt()) || "yo'q"));
    out.push("Sahifa: " + innerWidth + "×" + innerHeight + ", til: " + navigator.language);
    if (m) m.items.slice(0, 6).forEach((it) => out.push("  " + it.name + " | " + it.vec.join(" ; ") + " | " + it.color));
    out.push("Faol element: " + (document.activeElement && (document.activeElement.id || document.activeElement.tagName)));
    const text = out.join("\n");
    log("DIAGNOSTIKA:\n" + text);
    bg({ cmd: "log", text: text + "\n--- LOG ---\n" + state.log.slice(-60).join("\n") }).catch(() => {});   // Ishonch jurnaliga (eski dasturda yo'q)
    copyText(text).then((ok) => { if (ok) log("(Diagnostika nusxalandi — Claude'ga joylashingiz mumkin.)"); });
  }

  function buildPanel() {
    panel = document.createElement("div");
    panel.id = "u4790-panel";
    panel.innerHTML = `
      <div class="u4790-head" title="Suring — joyini o'zgartirish"><b>4790 to'ldiruvchi</b><span class="u4790-stat"></span><span class="u4790-x" title="Tepaga yig'ish (ish to'xtamaydi)">×</span></div>
      <div class="u4790-body">
        <section>
          <div class="u4790-step"><span>1</span>Xodimlar<button data-a="reset" class="link right">tozalash</button></div>
          <button data-a="read" class="wide">«ОСВ по счету ${ACCOUNT}» dan o'qish</button>
          <table class="u4790-tbl"><thead><tr><th>✔</th><th>Bo'lim</th><th>Xodim (F.I.Sh.)</th><th>Summa</th><th></th></tr></thead><tbody></tbody></table>
          <div class="u4790-total"></div>
        </section>
        <section>
          <div class="u4790-step"><span>2</span>Qayerga yopiladi (Кт)<button data-a="ktget" class="link right" title="Ochiq «Операция»dagi tanlangan 4790 qatoridan Кт tomonini qayta oladi">hujjatdan olish</button></div>
          <div class="u4790-kt"></div>
        </section>
        <section class="u4790-run">
          <button data-a="one" title="Faqat bitta qator to'ldiriladi — to'g'ri chiqqanini ko'rish uchun">Sinov: 1 qator</button>
          <button data-a="all" class="primary">▶ Hammasini to'ldirish</button>
          <button data-a="stop" title="Joriy qatordan keyin to'xtaydi">■</button>
        </section>
        <details class="u4790-journal" open><summary>Jurnal</summary>
          <pre class="u4790-log"></pre>
        </details>
        <details class="u4790-more"><summary>Qo'shimcha</summary>
          <div class="u4790-hint">Hisobot o'qilmasa: hisobot ichiga bosing → Ctrl+A → Ctrl+C → shu yerga Ctrl+V</div>
          <textarea class="u4790-paste" rows="3"></textarea>
          <button data-a="parse">Tahlil qilish</button>
          <div><button data-a="ktclear" class="link">Кт ni tozalash</button><button data-a="diag" class="link">Diagnostika</button><button data-a="copylog" class="link">Logni nusxalash</button></div>
        </details>
      </div>
      <i class="u4790-rs n" data-rs="n"></i><i class="u4790-rs s" data-rs="s"></i><i class="u4790-rs w" data-rs="w"></i><i class="u4790-rs e" data-rs="e"></i>
      <i class="u4790-rs nw" data-rs="nw"></i><i class="u4790-rs ne" data-rs="ne"></i><i class="u4790-rs sw" data-rs="sw"></i><i class="u4790-rs se" data-rs="se"></i>`;
    document.body.appendChild(panel);
    // × — panel yopilmaydi: tepaga, kichik tugma holiga yig'iladi (to'ldirish to'xtamaydi); sarlavhaga bosilsa qayta ochiladi.
    // Butunlay yashirish — bazaning «4790 to'ldiruvchi» amalini qayta bosish.
    panel.classList.toggle("collapsed", collapsed);
    panel.querySelector(".u4790-x").onclick = (e) => { e.stopPropagation(); setCollapsed(true); };
    panel.querySelector(".u4790-head").onclick = () => { if (collapsed && !dragged) setCollapsed(false); };
    makeMovable(panel);
    panel.addEventListener("click", async (e) => {
      const a = e.target.dataset && e.target.dataset.a;
      if (!a) return;
      try {
        if (a === "read") setItems(readOsvFromPage());
        if (a === "parse") setItems(readOsvFromText(panel.querySelector(".u4790-paste").value));
        if (a === "ktget") {
          // Tanlangan (yoki birinchi to'liq) 4790 qatoridan: joriy rejimdagi Кт ga yoziladi
          const got = (selectedRow(findGrid() || document.createElement("div")) ? ktFromSelected() : scanKt());
          if (!got) throw new Error("Ochiq «Операция»da to'liq yozilgan 4790 qatori topilmadi.");
          if (state.ktMode === "manual") state.ktManual = { ...got }; else state.kt = got;
          await save(); render(); log("Кт namunasi saqlandi: " + ktText(got));
        }
        if (a === "ktclear") {
          if (state.ktMode === "manual") state.ktManual = emptyKt(); else { state.kt = null; state.ktFound = []; }
          await save(); render(); log("Кт tozalandi.");
        }
        if (a === "one") await runFill(true);
        if (a === "all") await runFill(false);
        if (a === "stop") { stopFlag = true; log("To'xtatish so'raldi — joriy qatordan keyin to'xtaydi."); }
        if (a === "reset") { state.items = []; save(); render(); log("Ro'yxat tozalandi."); }
        if (a === "diag") diagnostics();
        if (a === "copylog") log((await copyText(state.log.join("\n"))) ? "(Log nusxalandi.)" : "Logni nusxalab bo'lmadi.");
      } catch (err) { log("XATO: " + err.message); }
    });
    render();
    log("Panel tayyor (v1.10.0). Hujjat hech qachon avtomatik saqlanmaydi.");
  }

  // 1C login'dan keyin (va ba'zan oyna almashganda) <body> ni qayta chizadi — panel DOM'dan yo'qoladi.
  // Shuning uchun har safar panel sahifada haqiqatan bormi — tekshiramiz, yo'q bo'lsa qayta quramiz.
  const panelAlive = () => !!(panel && panel.isConnected && document.body && document.body.contains(panel));
  let wantOpen = false;
  chrome.runtime.onMessage.addListener((msg) => {
    if (msg.cmd !== "togglePanel") return;
    if (!panelAlive()) { panel = null; buildPanel(); wantOpen = true; return; }
    // Yig'ilgan bo'lsa — amal tugmasi panelni ochadi (yashirmaydi)
    if (collapsed && panel.style.display !== "none") { setCollapsed(false); return; }
    const hidden = panel.style.display === "none";
    panel.style.display = hidden ? "" : "none";
    wantOpen = hidden;
  });
  // Panel ochiq bo'lgan paytda 1C body'ni almashtirsa — avtomatik qaytaramiz.
  if (!window.__u4790_test) setInterval(() => { try { if (!running && findGrid()) autoKt(!panelAlive()); } catch (e) {} }, 3000);
  if (!window.__u4790_test) setInterval(() => { if (wantOpen && !panelAlive() && document.body) { panel = null; buildPanel(); } }, 1500);

  // Test uchun (oddiy sahifada ishlamaydi).
  if (window.__u4790_test) window.__u4790_test = { readOsvFromText, parseMoxelCells, finishParse, parseNum, amountText, sameKt, ktText };
  load();
})();
