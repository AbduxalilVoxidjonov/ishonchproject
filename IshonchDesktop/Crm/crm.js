// Ishonch CRM (main.ishonchsale.uz): «Шартнома яратиш» oynasiga «Didox'dan to'ldirish» tugmasini qo'shadi.
// Maydonlarni faqat TO'LDIRADI: «Яратиш» tugmasini va «tasdiqlayman» belgisini hech qachon bosmaydi.
(() => {
  if (window.__ishCrm || !window.chrome || !chrome.webview) return;
  window.__ishCrm = true;
  const sl = (ms) => new Promise((r) => setTimeout(r, ms));
  const norm = (s) => String(s || '').replace(/\s+/g, ' ').trim();
  const vis = (e) => !!e && e.getClientRects().length > 0;

  const dialog = () => [...document.querySelectorAll('[role=dialog]')].filter(vis)
    .find((d) => /Шартнома яратиш|Shartnoma yaratish/i.test(d.textContent));
  // Har qanday ochiq oyna (faqat shartnoma oynasi emas): ochiq turganda sahifaning boshqa joyiga bosilmaydi
  const anyDialog = () => [...document.querySelectorAll('[role=dialog]')].some(vis);
  const diag = (text) => { try { chrome.webview.postMessage({ kind: 'crmDiag', text: String(text).slice(0, 300) }); } catch { /* yopilgan */ } };

  // Label matni bo'yicha maydon bloki (label + uning ostidagi input/tugma)
  const block = (dlg, re) => {
    const lab = [...dlg.querySelectorAll('label')].find((l) => re.test(norm(l.textContent)));
    if (!lab) return null;
    let p = lab.parentElement;
    for (let i = 0; i < 4 && p; i++, p = p.parentElement) if (p.querySelector('input,textarea,button')) return p;
    return null;
  };
  const field = (dlg, re, sel) => { const b = block(dlg, re); return b ? b.querySelector(sel || 'input,textarea') : null; };
  // Hamkor raqami: CRM da label bilan katak orasida «ИНН / ЖШШИР» tanlovi (tugma yoki radio) turadi — shuning uchun
  // labeldan KEYINGI birinchi matn katagi olinadi (o'zimizning «Didox ID» katagi hisobga olinmaydi)
  const partnerInput = (dlg) => {
    const lab = [...dlg.querySelectorAll('label')].find((l) => /СТИР|STIR|ИНН|ЖШШИР|JSHSHIR|ПИНФЛ/i.test(norm(l.textContent)));
    if (!lab) return null;
    return [...dlg.querySelectorAll('input')].find((i) => !/^(radio|checkbox|hidden|file|button|submit)$/i.test(i.type)
      && !/Didox ID/i.test(i.placeholder) && !!(lab.compareDocumentPosition(i) & Node.DOCUMENT_POSITION_FOLLOWING)) || null;
  };
  const partnerNumber = (dlg) => norm((partnerInput(dlg) || {}).value).replace(/\D/g, '');

  const setValue = (el, v) => {
    const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, v);
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
    el.dispatchEvent(new Event('blur', { bubbles: true }));
  };

  const waitFor = async (fn, ms = 4000, step = 100) => {
    for (let t = 0; t < ms; t += step) { const r = fn(); if (r) return r; await sl(step); }
    return null;
  };

  // ---- Bank MFO (qidiruvli ro'yxat) ----
  // Haqiqiy sichqoncha bosishi (CDP, C# orqali): bank ro'yxati oddiy JS click() ni qabul qilmaydi
  let clickSeq = 0;
  const clickWaits = new Map();
  // Bosish Ishonch'ga borib qaytguncha sahifa o'zgarishi mumkin (masalan «Шартнома яратиш» oynasi ochiladi): Ishonch
  // bosishdan oldin shu yerdan so'raydi — nuqtada hali o'sha element turibdimi. Aks holda bosish oyna tashqarisiga
  // tushib, ochiq oynani yopib yuboradi.
  const clickTargets = new Map();
  window.__ishCrmClickOk = (id, x, y) => {
    const t = clickTargets.get(id);
    if (!t || !t.el.isConnected || !vis(t.el)) return false;
    if (t.noDialog && anyDialog()) return false;
    const hit = document.elementFromPoint(x, y);
    return !!hit && (t.el === hit || t.el.contains(hit));
  };
  function trustedClick(el, noDialog) {
    el.scrollIntoView({ block: 'nearest' });
    const r = el.getBoundingClientRect();
    const id = ++clickSeq;
    clickTargets.set(id, { el, noDialog: !!noDialog });
    return new Promise((resolve) => {
      const done = (ok) => { clickTargets.delete(id); resolve(ok); };
      clickWaits.set(id, done);
      chrome.webview.postMessage({ kind: 'crmClick', id, x: r.left + r.width / 2, y: r.top + r.height / 2 });
      setTimeout(() => { if (clickWaits.delete(id)) done(false); }, 4000);
    });
  }

  async function pickMfo(dlg, mfo) {
    const btn = field(dlg, /МФО|MFO/i, 'button');
    if (!btn) return 'MFO maydoni topilmadi';
    const chosen = () => norm(btn.textContent).includes(mfo);
    const re = new RegExp('MFO:\\s*' + mfo + '(?!\\d)');
    const optText = () => [...document.querySelectorAll('[role=option]')].filter(vis).map((o) => o.innerText).join('|');
    let seen = false;
    for (let attempt = 0; attempt < 3 && !chosen(); attempt++) {
      // Ro'yxat ochiq bo'lmasa ochiladi va qidiruvga MFO yoziladi
      let inp = [...document.querySelectorAll('input[role=combobox]')].find(vis);
      if (!inp) { btn.click(); inp = await waitFor(() => [...document.querySelectorAll('input[role=combobox]')].find(vis), 4000, 25); }
      if (!inp) continue;
      if (inp.value !== mfo) setValue(inp, mfo);
      // Natija serverdan keladi: ro'yxat ikki marta ketma-ket bir xil bo'lguncha (tinchlanguncha) kutiladi
      let prev = '';
      for (let i = 0; i < 75; i++) {
        await sl(100);
        const cur = optText();
        if (cur && cur === prev && re.test(cur)) break;
        prev = cur;
      }
      const opt = [...document.querySelectorAll('[role=option]')].filter(vis).find((o) => re.test(o.innerText));
      if (!opt) continue;
      seen = true;
      await trustedClick(opt);
      await waitFor(chosen, 2500, 25);
    }
    if (chosen()) return null;
    return seen ? 'MFO ' + mfo + ' tanlanmadi, qo\'lda tanlang' : 'MFO ' + mfo + ' CRM bank ro\'yxatida topilmadi';
  }

  // ---- Sana (o'zgacha kalendar) ----
  const MONTHS = ['янв', 'фев', 'мар', 'апр', 'май', 'июн', 'июл', 'авг', 'сен', 'окт', 'ноя', 'дек'];
  const MONTHS_L = ['yan', 'fev', 'mar', 'apr', 'may', 'iyun', 'iyul', 'avg', 'sen', 'okt', 'noy', 'dek'];
  const monthOf = (t) => {
    const s = t.toLowerCase();
    for (let i = 11; i >= 0; i--) if (s.startsWith(MONTHS[i]) || s.startsWith(MONTHS_L[i])) return i;
    return -1;
  };
  async function pickDate(dlg, re, iso) {
    const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso || '');
    if (!m) return "Didox hujjatida yo'q, qo'lda tanlang";
    const [y, mo, d] = [+m[1], +m[2] - 1, +m[3]];
    const btn = field(dlg, re, 'button');
    if (!btn) return 'sana maydoni topilmadi';
    btn.click();
    const panel = await waitFor(() => [...document.querySelectorAll('[id^=headlessui-popover-panel]')].filter(vis).pop(), 4000, 20);
    if (!panel) return 'kalendar ochilmadi';
    const headOf = () => [...panel.querySelectorAll('span')].map((s) => norm(s.textContent)).find((t) => /^\S+ \d{4}$/.test(t));
    for (let k = 0; k < 400; k++) {
      const head = headOf();
      if (!head) return 'kalendar sarlavhasi topilmadi';
      const [mn, yr] = head.split(' ');
      const cur = +yr * 12 + monthOf(mn), want = y * 12 + mo;
      if (monthOf(mn) < 0) return 'oy nomi tanilmadi: ' + head;
      if (cur === want) break;
      const icon = cur < want ? 'chevron-right' : 'chevron-left';
      const b = [...panel.querySelectorAll('button')].find((x) => x.querySelector('[class*="i-heroicons:' + icon + '"]'));
      if (!b) return 'kalendar tugmasi topilmadi';
      b.click();
      // Belgilangan vaqt emas — sarlavha (oy) almashishi kutiladi
      await waitFor(() => headOf() !== head, 600, 10);
    }
    const day = [...panel.querySelectorAll('button')].filter(vis)
      .find((b) => norm(b.textContent) === String(d) && !/\/50\b/.test(b.className));
    if (!day) return 'kun topilmadi';
    day.click();
    // Kalendar yopilishi kutiladi (keyingi sana maydoni eski panelni topib olmasin)
    await waitFor(() => !vis(panel) || !panel.isConnected, 400, 10);
    return null;
  }

  // ---- Fayl ----
  function putFile(dlg, b64, name) {
    const inp = dlg.querySelector('input[type=file]');
    if (!inp) return 'fayl maydoni topilmadi';
    const bin = atob(b64), arr = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
    const dt = new DataTransfer();
    dt.items.add(new File([arr], name, { type: 'application/pdf' }));
    inp.files = dt.files;
    inp.dispatchEvent(new Event('input', { bubbles: true }));
    inp.dispatchEvent(new Event('change', { bubbles: true }));
    return null;
  }

  let stage = '';
  async function fill(c, pdf, pdfName) {
    try { return await fillCore(c, pdf, pdfName); } finally { stage = ''; }
  }
  async function fillCore(c, pdf, pdfName) {
    const dlg = dialog();
    if (!dlg) return ['oyna yopilgan'];
    const errs = [];
    stage = 'matn maydonlari';
    const set = (re, v, what) => {
      if (v === undefined || v === null || v === '') return;
      const el = field(dlg, re);
      if (!el) { errs.push(what + ': maydon topilmadi'); return; }
      setValue(el, String(v));
    };
    set(/фирма номи|firma nomi/i, c.partnerName, 'Hamkor nomi');
    set(/ҳисоб рақами|hisob raqami/i, c.partnerAccount, 'Hisob raqam');
    set(/Didox/i, c.docId, 'Didox ID');
    set(/Шартнома рақами|Shartnoma raqami/i, c.number, 'Shartnoma raqami');
    if (c.sum > 0) set(/суммаси|summasi/i, String(c.sum), 'Summa'); else errs.push("Summa: Didox hujjatida yo'q, qo'lda kiriting");
    if (!c.partnerAccount) errs.push("Hisob raqam va MFO: Didox'da topilmadi");
    set(/мақсади|maqsadi/i, c.purpose, 'Maqsad');
    // Avval bir zumda yoziladiganlari (matn maydonlari va fayl) — hammasi birdan; keyin ro'yxat/kalendar talab qiladiganlari
    let e;
    if (pdf) { e = putFile(dlg, pdf, pdfName); if (e) errs.push('Fayl: ' + e); }
    else errs.push('Fayl: Didox PDF olinmadi, qo\'lda yuklang');
    const t0 = Date.now();
    stage = 'boshlanish sanasi';
    e = await pickDate(dlg, /бошланиш|boshlanish/i, c.date); if (e) errs.push('Boshlanish sanasi: ' + e);
    stage = 'amal qilish muddati';
    e = await pickDate(dlg, /амал қилиш|amal qilish/i, c.expireDate); if (e) errs.push('Amal qilish muddati: ' + e);
    const t1 = Date.now();
    stage = 'bank MFO';
    // Oyna yopilgan bo'lsa bank ro'yxatiga tegilmaydi (bosish sahifaning boshqa joyiga tushmasin)
    if (c.partnerMfo && dialog() === dlg) { e = await pickMfo(dlg, c.partnerMfo); if (e) errs.push('MFO: ' + e); }
    diag('to\'ldirish: sanalar ' + (t1 - t0) + ' ms, MFO ' + (Date.now() - t1) + ' ms');
    return errs;
  }

  // ---- tugma va holat qatori ----
  let bar = null, btn = null, msg = null, idBox = null, busy = false, list = null, lastReq = null;
  // Oyna CRM tomonidan qayta ishlatiladi: o'zi to'ldirish «hamkor STIRi + firma hisobi» o'zgarganda qayta boshlanadi
  let autoKey = '';
  const dialogKey = (dlg) => {
    const v = partnerNumber(dlg);
    const a = (/\d{20}/.exec(dlg.textContent) || [''])[0];
    return /^\d{9}$|^\d{14}$/.test(v) && a ? v + '|' + a : '';
  };
  function say(text, kind) {
    if (!msg) return;
    msg.textContent = text;
    msg.style.color = kind === 'err' ? '#b91c1c' : kind === 'ok' ? '#166534' : '#374151';
  }

  // Tashxis (Ishonch jurnaliga): oyna tanilmasa, tugma qo'yilmasa yoki oyna ochilib darrov yopilsa — sababi yoziladi
  let seenAt = 0, diagSaid = '';
  const diagOnce = (text) => { if (diagSaid !== text) { diagSaid = text; diag(text); } };
  function ensureBar() {
    const dlg = dialog();
    if (!dlg) {
      // To'ldirish paytida oyna yopilib qolsa — qaysi bosqichda ekani jurnalga yoziladi
      if (busy && stage) { diag('to\'ldirish paytida oyna yopildi, bosqich: ' + stage); stage = ''; }
      if (seenAt && Date.now() - seenAt < 3000) diag('«Шартнома яратиш» oynasi ochilib ' + (Date.now() - seenAt) + ' ms da yopildi');
      seenAt = 0;
      const other = [...document.querySelectorAll('[role=dialog]')].filter(vis).find((d) => /шартнома|shartnoma/i.test(d.textContent));
      if (other) diagOnce('shartnoma oynasi tanilmadi: ' + norm(other.textContent).slice(0, 120));
      closeViewer();
      bar = btn = msg = idBox = list = null; autoKey = ''; return;
    }
    if (!seenAt) seenAt = Date.now();
    placePanels();
    if (!(bar && dlg.contains(bar))) createBar(dlg);
    if (!bar) diagOnce('«Шартнома яратиш» oynasida «фирма номи» maydoni topilmadi: ' + [...dlg.querySelectorAll('label')].map((l) => norm(l.textContent)).join(' | ').slice(0, 200));
    if (!bar || busy) return;
    // Oyna o'zi to'ldirilmaydi: Didox'dan faqat tugma bosilganda olinadi. Oyna boshqa hamkor bilan qayta ishlatilsa —
    // oldingi hamkorning ro'yxati va xabari tozalanadi
    const k = dialogKey(dlg);
    if (k && k !== autoKey) {
      autoKey = k;
      filledId = '';
      if (idBox) idBox.value = '';
      closeViewer();
      clearList();
      say(HINT);
    }
  }
  const HINT = 'Tugmani bosing: firma Didox\'idan shu hamkor bilan shartnoma olinadi. Yonidagi katakka Didox ID yozilsa — aynan o\'sha shartnoma. «Яратиш» ni o\'zingiz bosasiz.';
  // «Didox ID» maydonidagi qiymat (havola qo'yilgan bo'lsa — undagi ID). O'zimiz to'ldirgan ID hisobga olinmaydi:
  // to'ldirilgandan keyin tugma yana bosilsa ro'yxat qaytadan olinadi
  let filledId = '';
  const idOf = (raw) => (norm(raw).match(/[0-9A-Za-z][0-9A-Za-z-]{14,}[0-9A-Za-z]/g) || []).pop() || '';
  const typedDocId = (dlg) => {
    // Yashil qatordagi katakka yozilgani har doim hisobga olinadi; CRM ning o'z maydonidagisi — o'zimiz to'ldirmagan bo'lsa
    const own = idOf(idBox && idBox.value);
    if (own) return own;
    const id = idOf((field(dlg, /Didox/i) || {}).value);
    return id && id.toUpperCase() !== filledId.toUpperCase() ? id : '';
  };

  function createBar(dlg) {
    const firstLabel = [...dlg.querySelectorAll('label')].find((l) => /фирма номи|firma nomi/i.test(l.textContent));
    if (!firstLabel) return;
    bar = document.createElement('div');
    bar.style.cssText = 'display:flex;flex-wrap:wrap;gap:10px;align-items:center;margin:4px 0 10px;padding:8px 10px;border:1px dashed #16a34a;border-radius:8px;background:#f0fdf4;font:13px Inter,Segoe UI,sans-serif';
    btn = document.createElement('button');
    btn.type = 'button';
    btn.textContent = '⬇ Didox\'dan to\'ldirish';
    btn.style.cssText = 'background:#16a34a;color:#fff;border:0;border-radius:6px;padding:6px 12px;font-weight:600;cursor:pointer;white-space:nowrap';
    // Didox ID katagi: yozilsa (ID yoki Didox havolasi) ro'yxat o'rniga aynan shu hujjat olinadi; Enter — tugma bilan bir xil
    idBox = document.createElement('input');
    idBox.type = 'text';
    idBox.placeholder = 'Didox ID (ixtiyoriy)';
    idBox.title = "Didox'dagi hujjat ID si yoki havolasi. Yozilsa aynan shu shartnoma olinadi; bo'sh bo'lsa hamkor bo'yicha qidiriladi.";
    idBox.autocomplete = 'off';
    idBox.style.cssText = 'width:270px;border:1px solid #86efac;border-radius:6px;padding:5px 8px;font:13px Inter,Segoe UI,sans-serif;background:#fff;color:#14532d';
    idBox.onkeydown = (e) => { if (e.key === 'Enter') { e.preventDefault(); e.stopPropagation(); start(true); } };
    msg = document.createElement('span');
    msg.style.flexBasis = '100%';
    msg.textContent = HINT;
    bar.append(btn, idBox, msg);
    // «Ҳамкор: … Фирма ҳисоб рақами: …» kartochkasidan keyin (u bo'lmasa — birinchi maydon oldidan)
    const info = [...dlg.querySelectorAll('div')]
      .filter((e) => /Фирма ҳисоб рақами|Firma hisob raqami/i.test(e.textContent) && !e.querySelector('input,textarea,label'))
      .sort((a, b) => b.textContent.length - a.textContent.length)[0];
    if (info) info.insertAdjacentElement('afterend', bar);
    else firstLabel.parentElement.insertAdjacentElement('beforebegin', bar);
    // Qo'lda bosilsa — kesh chetlab o'tiladi va Didox'dan yangidan olinadi
    btn.onclick = () => start(true);
  }

  function start(force) {
    if (busy) return;
    const dlg = dialog();
    if (!dlg) return;
    const inn = partnerNumber(dlg);
    if (!/^\d{9}$|^\d{14}$/.test(inn)) { say('Hamkor STIR (9 raqam) yoki JSHSHIR (14 raqam) bo\'sh yoki noto\'g\'ri', 'err'); return; }
    // «Фирма ҳисоб рақами: EXCELLENT SERVICE TRADE - 20208000905324182001 (ID: 45)»
    const txt = norm(dlg.innerText);
    const m = /(?:Фирма ҳисоб рақами|Firma hisob raqami):?\s*(.+?)\s*-\s*(\d{20})/i.exec(txt);
    if (!m) { say('Oynadan firma nomi va hisob raqami o\'qilmadi', 'err'); return; }
    busy = true; btn.disabled = true; btn.style.opacity = '.6';
    const byId = typedDocId(dlg);
    say(byId ? 'Didox ID ' + byId + ' bo\'yicha shartnoma olinmoqda…' : 'Didox\'dan qidirilmoqda…');
    closeViewer();
    clearList();
    lastReq = { inn, firm: m[1], account: m[2], force: !!force, key: dialogKey(dlg) };
    chrome.webview.postMessage({ kind: 'crmFill', ...lastReq, ...(byId ? { docId: byId } : {}) });
  }

  function clearList() { if (list) { list.remove(); list = null; } }

  // Hamkorda bir nechta shartnoma bo'lsa: ro'yxat chiqadi, bosilgani Didox'dan o'qilib maydonlar to'ldiriladi
  function showList(items) {
    clearList();
    if (!bar) return;
    list = document.createElement('div');
    list.style.cssText = 'flex-basis:100%;display:flex;flex-direction:column;gap:4px;max-height:190px;overflow:auto';
    items.forEach((it, i) => {
      const line = document.createElement('div');
      line.style.cssText = 'display:flex;gap:4px;align-items:stretch';
      const row = document.createElement('button');
      row.type = 'button';
      row.textContent = (i + 1) + '.  №' + (it.number || '—') + '  ·  ' + it.date + '  ·  ' + it.status + '  ·  ' + it.type + (i === 0 ? '  (eng yangisi)' : '');
      row.style.cssText = 'flex:1;text-align:left;background:#fff;border:1px solid #86efac;border-radius:6px;padding:6px 10px;cursor:pointer;font:13px Inter,Segoe UI,sans-serif;color:#14532d';
      // 👁 — tanlashdan oldin shartnoma PDF ini shu sahifada, oynaning chap yonida ko'rish
      const eye = document.createElement('button');
      eye.type = 'button';
      eye.title = "Shartnomani ko'rish";
      eye.textContent = '👁';
      eye.style.cssText = 'background:#fff;border:1px solid #86efac;border-radius:6px;padding:0 10px;cursor:pointer;font-size:15px';
      eye.onmouseenter = () => { eye.style.background = '#dcfce7'; };
      eye.onmouseleave = () => { eye.style.background = '#fff'; };
      eye.onclick = (e) => { e.stopPropagation(); preview(it); };
      line.append(row, eye);
      row.onmouseenter = () => { row.style.background = '#dcfce7'; };
      row.onmouseleave = () => { row.style.background = '#fff'; };
      row.onclick = () => pick(it);
      list.append(line);
    });
    bar.append(list);
    shownItems = items;
  }

  // ---- shartnomani ko'rish: «Шартнома яратиш» oynasining yonida, shu sahifaning o'zida ----
  // Chapda — PDF asl ko'rinishida (brauzerning o'z PDF ko'rsatkichi), o'ngda — yuboruvchi va uning ostida qabul qiluvchi.
  let shownItems = [];
  let side = null; // { left, right, tabL, tabR, url, docId, narrow, open }
  // Rekvizitlar javobi panel ochilishidan oldin kelishi mumkin (to'ldirish paytida): saqlab qo'yiladi, panel ochilganda chiziladi
  const sidesSeen = new Map();
  const SIDE_FONT = '13px Inter,Segoe UI,sans-serif';
  // Panellar oynadan tashqarida turadi: CRM ularga bosilishini «oyna tashqarisiga bosildi» deb oynani yopib yubormasligi,
  // fokusni tortib olmasligi va g'ildirakni to'smasligi uchun hodisalar sahifaga yetmasdan shu yerda to'xtatiladi.
  const inPanel = (t) => !!(side && t instanceof Node && [side.left, side.right, side.tabL, side.tabR].some((x) => x && x.contains(t)));
  ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'click', 'dblclick', 'touchstart', 'touchend', 'wheel', 'focusin', 'focusout', 'keydown', 'keyup', 'contextmenu']
    .forEach((type) => window.addEventListener(type, (e) => {
      if (!inPanel(e.target)) return;
      e.stopPropagation();
      if (type !== 'click') return;
      const b = e.target.closest && e.target.closest('[data-ish-act]');
      if (b && b.__act) b.__act();
    }, true));
  window.addEventListener('resize', () => placePanels());

  function closeViewer() {
    if (!side) return;
    [side.left, side.right, side.tabL, side.tabR].forEach((x) => { if (x) x.remove(); });
    if (side.url) URL.revokeObjectURL(side.url);
    side = null;
  }
  const el = (tag, css, text) => { const e = document.createElement(tag); if (css) e.style.cssText = css; if (text !== undefined) e.textContent = text; return e; };
  function actBtn(text, title, css, act) {
    const b = el('button', 'border:0;border-radius:999px;padding:6px 13px;cursor:pointer;white-space:nowrap;flex:none;transition:filter .12s;font:600 12px Inter,Segoe UI,sans-serif;' + css, text);
    b.type = 'button'; b.title = title || ''; b.dataset.ishAct = '1'; b.__act = act;
    b.onmouseenter = () => { b.style.filter = 'brightness(1.12)'; };
    b.onmouseleave = () => { b.style.filter = ''; };
    return b;
  }
  const closeBtn = (act) => actBtn('✕', 'Yopish', 'background:rgba(255,255,255,.12);color:#fff;font-size:13px;padding:5px 9px', act);
  // Uslub panel birinchi ochilganda qo'shiladi: skript hujjat yaratilayotganda ishlaydi, unda documentElement hali yo'q
  function sideCss() {
    if (document.getElementById('ish-side-css') || !document.head) return;
    const st = el('style');
    st.id = 'ish-side-css';
    st.textContent = '@keyframes ishSideIn{from{transform:translateY(8px)}to{transform:none}}'
      + '.ish-side-scroll::-webkit-scrollbar{width:8px}.ish-side-scroll::-webkit-scrollbar-thumb{background:#cbd5e1;border-radius:8px}';
    document.head.append(st);
  }
  function panel(icon, title, sub) {
    const box = el('div', 'position:fixed;z-index:2147483000;pointer-events:auto;display:flex;flex-direction:column;background:#fff;border-radius:16px;'
      + 'box-shadow:0 0 0 1px rgba(15,47,43,.14),0 24px 60px rgba(15,47,43,.38);overflow:hidden;color:#0f172a;animation:ishSideIn .18s ease-out;font:' + SIDE_FONT);
    const head = el('div', 'display:flex;align-items:center;gap:10px;padding:10px 12px 10px 14px;background:linear-gradient(135deg,#0f2f2b,#115e59);color:#fff;flex:none');
    head.append(el('div', 'flex:none;width:32px;height:32px;border-radius:10px;background:rgba(255,255,255,.14);display:flex;align-items:center;justify-content:center;font-size:16px', icon));
    const text = el('div', 'flex:1;min-width:0;display:flex;flex-direction:column;gap:1px');
    const name = el('div', 'font:700 14px Inter,Segoe UI,sans-serif;white-space:nowrap;overflow:hidden;text-overflow:ellipsis', title);
    name.title = title;
    text.append(name);
    if (sub) text.append(el('div', 'font-size:11.5px;color:#99f6e4;white-space:nowrap;overflow:hidden;text-overflow:ellipsis', sub));
    head.append(text);
    box.append(head);
    return { box, head };
  }
  // Oynaning ko'rinadigan oq qutisi. CRM da role=dialog — oynadan kengroq qobiq bo'lishi mumkin, shuning uchun quti
  // sarlavha («Шартнома яратиш») bilan pastdagi «Яратиш» tugmasini o'z ichiga olgan eng kichik element bo'yicha olinadi.
  function dialogRect(dlg) {
    const title = [...dlg.querySelectorAll('h1,h2,h3,h4,h5,h6,div,span,p')]
      .find((e) => !e.children.length && /^(Шартнома яратиш|Shartnoma yaratish)$/i.test(norm(e.textContent)));
    const go = [...dlg.querySelectorAll('button')].filter(vis).find((b) => /^(Яратиш|Yaratish)$/i.test(norm(b.textContent)));
    let box = null;
    if (title && go) { box = title.parentElement; while (box && box !== dlg && !box.contains(go)) box = box.parentElement; }
    let r = (box || dlg).getBoundingClientRect();
    // Topilmasa yoki baribir juda keng bo'lsa — ichkariga, eng tor ko'rinadigan bolasigacha tushiladi
    for (let e = box || dlg, i = 0; i < 6 && r.width > innerWidth * 0.8 && e.firstElementChild; i++) { e = e.firstElementChild; r = e.getBoundingClientRect(); }
    return r;
  }
  // Panellar oynaning ikki yonidagi butun bo'sh joyni egallaydi: chapda — ekran chetidan oynagacha, o'ngda — oynadan ekran chetigacha.
  // Har qanday ekran va masshtabga moslashadi: yonlarda joy yetmasa (kichik ekran, katta masshtab) panellar ekran chetidagi
  // «PDF» / «Rekvizitlar» tugmalariga yig'iladi va bosilganda oyna ustida ochiladi — o'rtadagi oyna to'silib qolmaydi.
  const MIN_SIDE = 320;
  function placePanels() {
    if (!side) return;
    const dlg = dialog();
    if (!dlg) { closeViewer(); return; }
    const r = dialogRect(dlg), gap = 10, vw = innerWidth, vh = innerHeight;
    const roomL = r.left - 2 * gap, roomR = vw - r.right - 2 * gap;
    side.narrow = roomL < MIN_SIDE || roomR < MIN_SIDE;
    const size = { top: gap + 'px', height: (vh - 2 * gap) + 'px', maxHeight: '' };
    if (!side.narrow) {
      if (side.left) Object.assign(side.left.style, size, { display: 'flex', left: gap + 'px', width: roomL + 'px' });
      if (side.right) Object.assign(side.right.style, size, { display: 'flex', left: (vw - gap - roomR) + 'px', width: roomR + 'px' });
      [side.tabL, side.tabR].forEach((t) => { if (t) t.style.display = 'none'; });
      return;
    }
    if (side.left) Object.assign(side.left.style, size, { display: side.open === 'left' ? 'flex' : 'none', left: gap + 'px', width: Math.min(vw - 2 * gap, 820) + 'px' });
    if (side.right) {
      const w = Math.min(vw - 2 * gap, 500);
      Object.assign(side.right.style, size, { display: side.open === 'right' ? 'flex' : 'none', left: (vw - gap - w) + 'px', width: w + 'px' });
    }
    if (side.tabL) side.tabL.style.display = side.left && side.open !== 'left' ? 'flex' : 'none';
    if (side.tabR) side.tabR.style.display = side.right && side.open !== 'right' ? 'flex' : 'none';
  }
  // Tor ekranda: chetdagi tugma (vertikal yozuv)
  function edgeTab(where, icon, text, act) {
    const t = el('div', 'position:fixed;z-index:2147483000;top:50%;transform:translateY(-50%);display:none;flex-direction:column;align-items:center;gap:6px;'
      + 'padding:14px 8px;cursor:pointer;color:#fff;background:linear-gradient(180deg,#0f2f2b,#115e59);box-shadow:0 8px 24px rgba(15,47,43,.35);'
      + 'font:700 13px Inter,Segoe UI,sans-serif;' + (where === 'left' ? 'left:0;border-radius:0 12px 12px 0' : 'right:0;border-radius:12px 0 0 12px'));
    t.append(el('span', 'font-size:16px', icon), el('span', 'writing-mode:vertical-rl;transform:rotate(180deg);letter-spacing:.04em', text));
    t.title = text + ' — ochish';
    t.dataset.ishAct = '1';
    t.__act = act;
    document.body.append(t);
    return t;
  }
  // Panelni yopish: keng ekranda — butunlay, tor ekranda — chetdagi tugmaga yig'iladi
  function hidePanel(which) {
    if (!side) return;
    if (side.narrow) { side.open = null; placePanels(); return; }
    const box = side[which];
    if (box) box.remove();
    side[which] = null;
    if (which === 'right') side.rightBody = null;
  }

  // Tomon kartochkasi: sarlavha (yuboruvchi / qabul qiluvchi), nomi va rekvizitlari. Raqamli qiymat bosilsa — nusxalanadi.
  function partyCard(role, arrow, p, color) {
    const card = el('div', 'position:relative;border-radius:14px;background:#fff;box-shadow:0 0 0 1px #e2e8f0,0 2px 6px rgba(15,23,42,.06);overflow:hidden');
    card.append(el('div', 'position:absolute;left:0;top:0;bottom:0;width:4px;background:' + color.main));
    const top = el('div', 'display:flex;align-items:center;gap:10px;padding:12px 12px 10px 16px');
    top.append(el('div', 'flex:none;width:38px;height:38px;border-radius:12px;display:flex;align-items:center;justify-content:center;font:700 17px Inter,Segoe UI,sans-serif;background:' + color.bg + ';color:' + color.fg, arrow));
    const who = el('div', 'flex:1;min-width:0;display:flex;flex-direction:column;gap:2px');
    const tag = el('div', 'display:flex;align-items:center;gap:6px');
    tag.append(el('span', 'font:700 10.5px Inter,Segoe UI,sans-serif;letter-spacing:.08em;color:' + color.fg, role.toUpperCase()));
    tag.append(el('span', 'font:600 10.5px Inter,Segoe UI,sans-serif;padding:1px 8px;border-radius:999px;background:' + (p.ours ? '#ccfbf1;color:#0f766e' : '#f1f5f9;color:#475569'), p.ours ? 'Bizning firma' : 'Hamkor'));
    who.append(tag, el('div', 'font:700 14.5px/1.25 Inter,Segoe UI,sans-serif;color:#0f172a;word-break:break-word', p.name || '—'));
    top.append(who);
    const body = el('div', 'margin:0 12px 12px 16px;border-radius:10px;background:#f8fafc;box-shadow:inset 0 0 0 1px #eef2f6');
    const rows = [['STIR', p.tin, true], ['Hisob raqam (Х/Р)', p.account, true], ['MFO', p.mfo, true], ['Manzil', p.address], ['Rahbar', p.director], ['Telefon', p.phone]]
      .filter(([, v, mono]) => v || mono);
    rows.forEach(([k, v, mono], i) => {
      const line = el('div', 'display:flex;gap:10px;align-items:baseline;padding:7px 10px' + (i ? ';border-top:1px solid #eef2f6' : ''));
      line.append(el('span', 'flex:none;width:118px;color:#64748b;font-size:12px', k));
      const val = el('span', 'flex:1;min-width:0;word-break:break-word;border-radius:5px;transition:background .15s;color:' + (v ? '#0f172a' : '#94a3b8')
        + (mono && v ? ';font:600 13px Consolas,ui-monospace,monospace;letter-spacing:.02em;cursor:copy' : ';font-size:12.5px'), v || '—');
      if (mono && v) {
        val.title = 'Nusxalash uchun bosing';
        val.dataset.ishAct = '1';
        val.__act = () => {
          const done = () => { val.style.background = '#99f6e4'; setTimeout(() => { val.style.background = ''; }, 600); };
          try { navigator.clipboard.writeText(String(v)).then(done, () => {}); } catch { /* ruxsat yo'q */ }
        };
      }
      line.append(val);
      body.append(line);
    });
    card.append(top, body);
    return card;
  }

  function openPanels(d) {
    closeViewer();
    sideCss();
    const dlg = dialog();
    if (!dlg) return;
    side = { left: null, right: null, tabL: null, tabR: null, url: '', docId: d.docId || '', narrow: false, open: null };
    const sub = [d.date, d.status].filter(Boolean).join(' · ');
    if (d.pdf) {
      const bytes = Uint8Array.from(atob(d.pdf), (c) => c.charCodeAt(0));
      side.url = URL.createObjectURL(new Blob([bytes], { type: 'application/pdf' }));
      const p = panel('📄', 'Shartnoma №' + (d.number || '—'), sub);
      const it = shownItems.find((x) => x.docId === d.docId);
      if (it && !d.filled) p.head.append(actBtn('✓ Shu shartnomani tanlash', "Maydonlarni shu shartnomadan to'ldirish", 'background:#14b8a6;color:#fff;box-shadow:0 2px 8px rgba(20,184,166,.45)', () => pick(it)));
      p.head.append(actBtn('Belgilar bilan', "Alohida oynada: maqsad, summa, sana, hisob raqam va MFO olingan joylar rangda belgilangan", 'background:rgba(255,255,255,.12);color:#ccfbf1', () => {
        if (!lastReq) return;
        say('Belgilangan ko\'rinish alohida oynada ochilmoqda…');
        chrome.webview.postMessage({ kind: 'crmPreview', docId: d.docId, marks: true, ...lastReq });
      }));
      p.head.append(closeBtn(() => hidePanel('left')));
      // Asl PDF: brauzerning o'z ko'rsatkichida — hujjat Didox'da qanday bo'lsa shunday (imzo belgilari, muhrlar, jadvallar bilan)
      const frame = el('iframe', 'flex:1;width:100%;border:0;background:#525659');
      frame.src = side.url + '#view=FitH&navpanes=0';
      frame.title = 'Shartnoma PDF';
      p.box.append(frame);
      side.left = p.box;
      document.body.append(p.box);
    }
    if (d.sides) {
      // O'ng panel: shartnoma oxiridagi rekvizitlar (Ishonch PDF ni o'qib bo'lgach «crmSides» bilan to'ldiradi)
      const p = panel('⇄', 'Rekvizitlar', 'Shartnoma №' + (d.number || '—') + (sub ? ' · ' + sub : ''));
      p.head.append(closeBtn(() => hidePanel('right')));
      const body = el('div', 'padding:12px;display:flex;flex-direction:column;gap:10px;overflow:auto;flex:1;background:#f1f5f9');
      body.className = 'ish-side-scroll';
      body.append(el('div', 'padding:24px 8px;text-align:center;color:#64748b', "Shartnomadan rekvizitlar o'qilmoqda…"));
      p.box.append(body);
      side.right = p.box;
      side.rightBody = body;
      document.body.append(p.box);
    }
    const toggle = (which) => { if (!side) return; side.open = side.open === which ? null : which; placePanels(); };
    if (side.left) side.tabL = edgeTab('left', '📄', 'Shartnoma PDF', () => toggle('left'));
    if (side.right) side.tabR = edgeTab('right', '⇄', 'Rekvizitlar', () => toggle('right'));
    if (side.right && sidesSeen.has(side.docId)) showSides(sidesSeen.get(side.docId));
    placePanels();
  }

  // Raqamlar (STIR, hisob raqam, MFO, telefon …) bosilsa — faqat o'sha raqam nusxalanadi (bo'sh joylarsiz)
  const NUM = /\d[\d ]{3,}\d/g;
  function copyText(text, flashEl) {
    const done = () => { if (!flashEl) return; flashEl.style.background = '#99f6e4'; setTimeout(() => { flashEl.style.background = ''; }, 600); };
    try { navigator.clipboard.writeText(text).then(done, () => {}); } catch { /* ruxsat yo'q */ }
  }
  function reqLine(text) {
    const line = el('div', 'padding:3px 0;word-break:break-word');
    let at = 0;
    for (const m of text.matchAll(NUM)) {
      if (m.index > at) line.append(document.createTextNode(text.slice(at, m.index)));
      const n = el('span', 'font:700 15px Consolas,ui-monospace,monospace;color:#0f766e;border-radius:4px;padding:0 2px;cursor:copy;transition:background .15s', m[0]);
      n.title = 'Raqamni nusxalash';
      n.dataset.ishAct = '1';
      n.__act = () => copyText(m[0].replace(/\s+/g, ''), n);
      line.append(n);
      at = m.index + m[0].length;
    }
    if (at < text.length) line.append(document.createTextNode(text.slice(at)));
    return line;
  }
  // Bir tomon: sarlavhasi hujjatdagidek, ostida rekvizit qatorlari (belgilab nusxalasa ham bo'ladi)
  function reqCard(r, color, n) {
    const card = el('div', 'position:relative;border-radius:14px;background:#fff;box-shadow:0 0 0 1px #e2e8f0,0 2px 6px rgba(15,23,42,.06);overflow:hidden;flex:none');
    card.append(el('div', 'position:absolute;left:0;top:0;bottom:0;width:4px;background:' + color.main));
    const top = el('div', 'display:flex;align-items:center;gap:10px;padding:10px 12px 8px 16px;border-bottom:1px solid #eef2f6');
    top.append(el('div', 'flex:none;width:30px;height:30px;border-radius:10px;display:flex;align-items:center;justify-content:center;font:700 14px Inter,Segoe UI,sans-serif;background:' + color.bg + ';color:' + color.fg, String(n)));
    top.append(el('div', 'flex:1;min-width:0;font:800 15px Inter,Segoe UI,sans-serif;letter-spacing:.06em;color:' + color.fg, r.title));
    top.append(actBtn('⧉ Nusxalash', "Shu tomonning hamma rekvizitlarini nusxalash", 'background:' + color.bg + ';color:' + color.fg, function () { copyText(r.lines.join('\n'), card); }));
    const body = el('div', 'padding:10px 16px 12px 18px;font:15px/1.55 Inter,Segoe UI,sans-serif;color:#0f172a;user-select:text;cursor:text');
    (r.lines.length ? r.lines : ['—']).forEach((t) => body.append(reqLine(t)));
    card.append(top, body);
    return card;
  }
  function showSides(d) {
    if (!side || !side.rightBody || side.docId !== d.docId) return;
    const body = side.rightBody;
    body.textContent = '';
    const teal = { main: '#0d9488', bg: '#ccfbf1', fg: '#0f766e' }, blue = { main: '#2563eb', bg: '#dbeafe', fg: '#1d4ed8' };
    const rq = d.requisites;
    if (rq && rq.length >= 2) {
      body.append(el('div', 'color:#475569;font-size:12px', "Shartnomaning oxiridagi rekvizitlar — hujjatda qanday yozilgan bo'lsa shunday."));
      body.append(reqCard(rq[0], teal, 1));
      body.append(reqCard(rq[1], blue, 2));
      body.append(el('div', 'text-align:center;color:#94a3b8;font-size:11px', 'Raqam bosilsa — nusxalanadi. Matnni belgilab ham nusxalash mumkin.'));
    } else {
      body.append(el('div', 'padding:8px 10px;border-radius:10px;background:#fef3c7;color:#92400e;font-size:12px',
        "Shartnomada rekvizitlar bloki topilmadi — chapdagi PDF dan qarang." + (d.parties ? " Pastda — Didox'dagi hujjat ma'lumoti." : '')));
      const ps = d.parties;
      if (ps && ps.sender && ps.receiver) {
        body.append(partyCard('Yuboruvchi', '↗', ps.sender, teal));
        body.append(partyCard('Qabul qiluvchi', '↙', ps.receiver, blue));
      }
    }
  }

  function preview(it) {
    if (!lastReq) return;
    say('№' + (it.number || '—') + " shartnomasi ochilmoqda…");
    chrome.webview.postMessage({ kind: 'crmPreview', docId: it.docId, ...lastReq });
  }
  function pick(it) {
    if (busy || !lastReq) return;
    busy = true; if (btn) { btn.disabled = true; btn.style.opacity = '.6'; }
    say('№' + it.number + " Didox'dan o'qilmoqda…");
    chrome.webview.postMessage({ kind: 'crmPick', docId: it.docId, ...lastReq });
  }
  function showPdf(d) {
    if (d.error) { say(d.error, 'err'); return; }
    if (d.opened) { say('№' + d.number + " belgilangan ko'rinishda alohida oynada ochildi."); return; }
    openPanels(d);
    say('№' + (d.number || '—') + " chapda ochildi, o'ngda — shartnoma rekvizitlari. Tanlash uchun paneldagi «Shu shartnomani tanlash» ni yoki ro'yxatdagi qatorni bosing.");
  }

  chrome.webview.addEventListener('message', async (ev) => {
    const d = ev.data || {};
    if (d.kind === 'crmClicked') { const f = clickWaits.get(d.id); if (f) { clickWaits.delete(d.id); f(d.ok !== false); } return; }
    // Oyna yopilib boshqa hamkor bilan ochilgan bo'lsa — eski so'rov javobi yangi oynaga yozilmaydi
    const cur = dialog();
    if (d.key && (!cur || dialogKey(cur) !== d.key)) {
      if (d.kind === 'crmData' || d.kind === 'crmList' || d.done) { busy = false; if (btn) { btn.disabled = false; btn.style.opacity = '1'; } }
      return;
    }
    if (d.kind === 'crmStatus') { say(d.text, d.level); if (d.done) { busy = false; if (btn) { btn.disabled = false; btn.style.opacity = '1'; } } return; }
    if (d.kind === 'crmPdf') { showPdf(d); return; }
    if (d.kind === 'crmSides') { if (sidesSeen.size > 30) sidesSeen.clear(); sidesSeen.set(d.docId, d); showSides(d); return; }
    if (d.kind === 'crmChoose') { const it = shownItems.find((x) => x.docId === d.docId); if (it) pick(it); return; }
    if (d.kind === 'crmList') {
      busy = false; if (btn) { btn.disabled = false; btn.style.opacity = '1'; }
      showList(d.items || []);
      say('Hamkor bilan ' + (d.items || []).length + " ta shartnoma topildi. Keraklisini tanlang: maydonlar o'shandan to'ldiriladi.");
      return;
    }
    if (d.kind !== 'crmData') return;
    clearList();
    try {
      const errs = await fill(d.contract, d.pdf, d.pdfName);
      filledId = d.contract.docId || '';
      // To'ldirilgach: tekshirish uchun chapda shartnoma PDF i, o'ngda tomonlar
      openPanels({ docId: d.contract.docId, number: d.contract.number, date: d.contract.date, status: d.contract.status, pdf: d.pdf, sides: d.sides, filled: true });
      const head = '№' + d.contract.number + ' (' + d.contract.date + ', ' + d.contract.status + ')' + (d.note ? ' — ' + d.note : '');
      if (errs.length) say('To\'ldirildi: ' + head + '. Qo\'lda tekshiring: ' + errs.join('; '), 'err');
      else say('To\'ldirildi: ' + head + '. Tekshirib, «tasdiqlayman» belgisini qo\'yib, «Яратиш» ni o\'zingiz bosing.', /tekshiring/.test(d.note || '') ? 'err' : 'ok');
    } catch (e) { say('To\'ldirishda xato: ' + e, 'err'); }
    busy = false; if (btn) { btn.disabled = false; btn.style.opacity = '1'; }
  });

  // ---- Бухгалтерия kuzatuvi: holati o'zgargan arizalar (Ishonch har daqiqada tekshiradi) ----
  let changes = [];
  let banner = null;
  // Tepada banner chiqarilmaydi: o'zgargan arizalar jadvalda qizil ramka bilan, soni — tab nomida «Main Ishonch (N)»
  function renderChanges() {
    if (!document.body) return;
    if (banner) { banner.remove(); banner = null; }
    markRows();
  }
  // Jadvalda o'zgargan qatorlar to'q sariq chiziq bilan belgilanadi (T.ID bo'yicha)
  // Holati o'zgargan ariza qatori — holati yana o'zgarmaguncha (yoki Бухгалтерия'dan chiqmaguncha) qizil ramkada turadi.
  // Qator «Юник ID» (c_2325) bo'yicha topiladi: bo'lingan arizada birinchi katakda «О: c_2316 Б: c_2322» — o'zinikisi oxirgisi.
  function rowUid(tr) {
    const all = ((tr.cells[0] && tr.cells[0].textContent) || '').match(/c_\d+/g);
    return all ? all[all.length - 1] : '';
  }
  function markRows() {
    const uids = new Set(changes.map((c) => c.uid).filter(Boolean));
    const pids = new Set(changes.filter((c) => !c.uid).map((c) => String(c.partnerId)));
    for (const tr of document.querySelectorAll('tbody tr')) {
      const hit = uids.has(rowUid(tr)) || [...tr.cells].some((td) => pids.has(td.textContent.trim()));
      if (hit && !tr.dataset.ishChanged) {
        tr.dataset.ishChanged = '1';
        tr.style.outline = '3px solid #dc2626';
        tr.style.outlineOffset = '-3px';
        for (const td of tr.cells) { td.dataset.ishBg = td.style.background || ''; td.style.background = '#fef2f2'; }
      }
      if (!hit && tr.dataset.ishChanged) {
        delete tr.dataset.ishChanged;
        tr.style.outline = '';
        for (const td of tr.cells) { td.style.background = td.dataset.ishBg || ''; delete td.dataset.ishBg; }
      }
    }
  }
  chrome.webview.addEventListener('message', (ev) => {
    const d = ev.data || {};
    if (d.kind === 'crmChanges') {
      const grew = (d.items || []).length > changes.length;
      changes = d.items || [];
      renderChanges();
      // Yangi o'zgarish kelsa jadval yangilanadi (forma ochiq bo'lmasa — buxgalter ishiga xalal bermasin)
      if (grew && !dialog()) [...document.querySelectorAll('button')].find((b) => /^\s*(Янгилаш|Yangilash)\s*$/.test(b.textContent))?.click();
    }
  });
  setInterval(() => { if (changes.length) { if (!banner || !document.body.contains(banner)) renderChanges(); else markRows(); } }, 2000);

  // «Масъул бўлим» filtri: sahifa ochilganda bo'sh bo'lsa — o'zi «Бухгалтерияда» qilinadi (foydalanuvchi boshqasini
  // tanlagan bo'lsa tegilmaydi). Ro'yxat oddiy JS bosishini qabul qilmaydi — haqiqiy sichqoncha bosishi (C#) ishlatiladi.
  let filterPath = '', filterBusy = false, filterTries = 0;
  async function autoFilter() {
    // Sahifa ko'rinib turganda (tab faol) — yashirin sahifaga sichqoncha bosishi yetmaydi
    if (filterBusy || document.visibilityState !== 'visible' || !/\/new-payments/.test(location.pathname) || anyDialog()) return;
    if (filterPath === location.pathname) return;
    const b = [...document.querySelectorAll('main button')].find((x) => norm(x.textContent) === 'Масъул бўлим');
    if (!b) {
      // Filtr allaqachon tanlangan (yoki sahifa hali chizilmagan): tanlangan bo'lsa qaytib urinilmaydi
      if ([...document.querySelectorAll('main button')].some((x) => /Бухгалтерияда|Бош офис|Юристда|Таъминотчида|Банк клиентда|Таминотчилар/.test(x.textContent))) filterPath = location.pathname;
      return;
    }
    filterBusy = true;
    try {
      // Ikki marta urinib bo'lmasa (ro'yxatda «Бухгалтерияда» yo'q — boshqa bo'lim xodimi) qayta-qayta bosilmaydi
      if (++filterTries > 2) { filterPath = location.pathname; diag('filtr: «Бухгалтерияда» tanlanmadi, qayta urinilmaydi'); return; }
      const opts = () => [...document.querySelectorAll('[role=option]')].filter(vis);
      if (!(await trustedClick(b, true))) return;
      const o = await waitFor(() => opts().find((x) => norm(x.textContent) === 'Бухгалтерияда'), 3000);
      if (o && !anyDialog()) { if (await trustedClick(o, true)) filterPath = location.pathname; }
      // Topilmasa ochilgan ro'yxat yopiladi (ochiq qolsa keyingi bosishlarni to'sadi)
      else if (opts().length && !anyDialog()) await trustedClick(b, true);
    } finally { filterBusy = false; }
  }
  setInterval(() => { if (!/\/new-payments/.test(location.pathname)) { filterPath = ''; filterTries = 0; } else autoFilter(); }, 1500);
  // ---- «Ишончномани юбориш» oynasi: Didox'da ishonchnoma QORALAMASINI yaratish ----
  // Oynadagi ma'lumot (firma, ta'minotchi, shartnoma, summa, maqsad) Ishonch'ga yuboriladi; Didox'da qoralama yaratilgach
  // «Ишончнома рақами» katagiga shu raqam yoziladi. «Юбориш» ni o'zingiz bosasiz.
  const dovDialog = () => [...document.querySelectorAll('[role=dialog]')].filter(vis)
    .find((d) => /Ишончномани юбориш|Ishonchnomani yuborish/i.test(d.textContent));
  let dovBar = null, dovBtn = null, dovMsg = null, dovBusy = false;
  const dovSay = (text, kind) => {
    if (!dovMsg) return;
    dovMsg.textContent = text;
    dovMsg.style.color = kind === 'err' ? '#b91c1c' : kind === 'ok' ? '#166534' : kind === 'warn' ? '#92400e' : '#374151';
  };
  // «Label: qiymat» — qiymat shu qatorda yoki keyingi qatorda bo'lishi mumkin
  const dovGet = (txt, re) => { const m = re.exec(txt); return m ? norm(m[1]) : ''; };
  const dovRead = (dlg) => {
    const t = dlg.innerText.replace(/\r/g, '');
    const L = (label) => dovGet(t, new RegExp('(?:' + label + ')\\s*:?\\s*\\n?\\s*([^\\n]+)', 'i'));
    const contract = L('Шартнома рақами ва санаси|Shartnoma raqami va sanasi');
    const cm = /^(.+?)\s*[•·\-–]\s*(\d{2}\.\d{2}\.\d{4})\s*$/.exec(contract) || [];
    const sum = L('Умумий қиймат|Umumiy qiymat').replace(/UZS/i, '').replace(/\s/g, '').replace(',', '.');
    // «Таъминотчи фирмаси» va «Таъминотчи фирмаси ИНН» alohida qatorlar: INN uchun aniq label olinadi
    const tin = (L('Таъминотчи фирмаси ИНН|Ta.minotchi firmasi INN').match(/\d{9,14}/) || [''])[0];
    const sup = dovGet(t, /Таъминотчи фирмаси\s*:?\s*\n?\s*([^\n]+?)\s*\n+\s*Таъминотчи фирмаси ИНН/i) || L('Таъминотчи фирмаси');
    return {
      firm: L('Фирма номи|Firma nomi'), supplierName: sup, supplierTin: tin,
      contractNo: norm(cm[1] || ''), contractDate: cm[2] || '', amount: parseFloat(sum) || 0,
      purpose: L('Тўлов мақсади|To.lov maqsadi'),
    };
  };
  function dovEnsure() {
    const dlg = dovDialog();
    if (!dlg) { dovBar = dovBtn = dovMsg = null; return; }
    if (dovBar && dlg.contains(dovBar)) return;
    // Ma'lumot kartochkasidan keyin (u topilmasa — «Ишончнома рақами» maydoni oldidan)
    const card = [...dlg.querySelectorAll('div')]
      .filter((e) => /Умумий қиймат|Umumiy qiymat/i.test(e.textContent) && /Таъминотчи|Ta.minotchi/i.test(e.textContent) && !e.querySelector('input,textarea,label'))
      .sort((a, b) => a.textContent.length - b.textContent.length)[0];
    const lab = [...dlg.querySelectorAll('label')].find((l) => /Ишончнома рақами|Ishonchnoma raqami/i.test(norm(l.textContent)));
    if (!card && !lab) return;
    dovBar = document.createElement('div');
    dovBar.style.cssText = 'display:flex;flex-wrap:wrap;gap:10px;align-items:center;margin:10px 0;padding:8px 10px;border:1px dashed #16a34a;border-radius:8px;background:#f0fdf4;font:13px Inter,Segoe UI,sans-serif';
    dovBtn = document.createElement('button');
    dovBtn.type = 'button';
    dovBtn.textContent = '📝 Didox\'da qoralama yaratish';
    dovBtn.style.cssText = 'background:#16a34a;color:#fff;border:0;border-radius:6px;padding:6px 12px;font-weight:600;cursor:pointer;white-space:nowrap';
    dovMsg = document.createElement('span');
    dovMsg.style.flexBasis = '100%';
    dovMsg.textContent = 'Firma Didox\'ida ishonchnoma qoralamasi yaratiladi (bugungi sana, oy oxirigacha), raqam pastdagi katakka yoziladi. Imzolanmaydi va yuborilmaydi.';
    dovMsg.style.color = '#374151';
    dovBar.append(dovBtn, dovMsg);
    if (card) card.insertAdjacentElement('afterend', dovBar);
    else lab.parentElement.insertAdjacentElement('beforebegin', dovBar);
    dovBtn.onclick = () => {
      if (dovBusy) return;
      const d = dovDialog();
      if (!d) return;
      const x = dovRead(d);
      if (!x.firm || !/^\d{9,14}$/.test(x.supplierTin)) { dovSay('Oynadan firma yoki ta\'minotchi INN o\'qilmadi.', 'err'); diag('ishonchnoma oynasi o\'qilmadi: ' + JSON.stringify(x)); return; }
      if (!x.contractNo || !x.contractDate) { dovSay('Shartnoma raqami va sanasi o\'qilmadi.', 'err'); return; }
      if (!(x.amount > 0)) { dovSay('Umumiy qiymat o\'qilmadi.', 'err'); return; }
      dovBusy = true; dovBtn.disabled = true; dovBtn.style.opacity = '.6';
      dovSay('Didox\'ga kirilmoqda…');
      chrome.webview.postMessage({ kind: 'crmDovernost', ...x });
    };
  }
  chrome.webview.addEventListener('message', (ev) => {
    const d = ev.data || {};
    if (!dovBusy || (d.kind !== 'crmDovStatus' && d.kind !== 'crmStatus')) return;
    if (d.text) dovSay(d.text, d.level);
    if (d.done) {
      dovBusy = false;
      if (dovBtn) { dovBtn.disabled = false; dovBtn.style.opacity = ''; }
      if (d.kind === 'crmDovStatus' && d.number) {
        const dlg = dovDialog();
        const inp = dlg && [...dlg.querySelectorAll('input')].find((i) => /Ишончнома рақами|Ishonchnoma raqami/i.test(i.placeholder));
        if (inp) setValue(inp, d.number);
      }
    }
  });
  setInterval(dovEnsure, 1000);

  addEventListener('DOMContentLoaded', () => chrome.webview.postMessage({ kind: 'crmReady' }));

  // Skript hujjat yaratilayotganda ishlaydi (documentElement hali yo'q bo'lishi mumkin): document kuzatiladi, zaxira — taymer
  let pending = false;
  new MutationObserver(() => { if (pending) return; pending = true; setTimeout(() => { pending = false; ensureBar(); }, 150); })
    .observe(document, { childList: true, subtree: true });
  setInterval(ensureBar, 1500);
})();
