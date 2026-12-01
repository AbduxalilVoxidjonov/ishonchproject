// 1C veb-mijozi sahifasida ishlaydigan yordamchi funksiyalar (Markirovkasiz sotish uchun).
// Faqat o'qiydi va koordinatalarni qaytaradi; haqiqiy bosish va yozishni C# (CDP) bajaradi.
(() => {
  if (window.__ish) return;
  const vis = (e) => { if (!e) return false; const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const fnum = (e) => { const m = /^form(\d+)/.exec(e.id); return m ? +m[1] : 0; };
  const norm = (s) => String(s == null ? '' : s).replace(/[\s ]+/g, ' ').trim();
  const center = (e) => { const r = e.getBoundingClientRect(); return { x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) }; };
  // Eng yuqoridagi (eng katta formN) ko'rinib turgan element
  const bySuffix = (suffix, tag) => {
    const l = [...document.querySelectorAll((tag || '') + '[id$="' + suffix + '"]')].filter(vis);
    l.sort((a, b) => fnum(a) - fnum(b));
    return l[l.length - 1] || null;
  };

  window.__ish = {
    norm,
    pos: (suffix, tag) => { const e = bySuffix(suffix, tag); return e ? center(e) : null; },
    value: (suffix) => { const e = bySuffix(suffix, 'input'); return e ? e.value : null; },
    prefix: (suffix) => { const e = bySuffix(suffix); return e ? (/^form\d+/.exec(e.id) || [''])[0] : null; },
    has: (suffix) => !!bySuffix(suffix),
    // Matn bo'yicha: selector + aniq matn (oxirgi ko'rinadigani)
    posText: (selector, text, startsWith) => {
      const l = [...document.querySelectorAll(selector)].filter((e) => vis(e) && (startsWith ? norm(e.textContent).startsWith(text) : norm(e.textContent) === text));
      const e = l[l.length - 1];
      return e ? center(e) : null;
    },
    // Barg element: matni aniq shu, ichida xuddi shu matnli ko'rinadigan bola yo'q
    posLeaf: (text) => {
      const l = [...document.querySelectorAll('div,a,span,td,li')].filter((e) => vis(e) && norm(e.textContent) === text
        && ![...e.querySelectorAll('*')].some((c) => vis(c) && norm(c.textContent) === text));
      const e = l[l.length - 1];
      return e ? center(e) : null;
    },
    // Ochiq podmenyudagi band (har qanday teg; eng kichik ko'rinadigan element)
    menuItem: (text) => {
      const menus = [...document.querySelectorAll('[id$="_submenu"]')].filter(vis);
      for (const m of menus) {
        const l = [...m.querySelectorAll('*')].filter((e) => vis(e) && norm(e.textContent) === text);
        l.sort((x, y) => x.getBoundingClientRect().width * x.getBoundingClientRect().height - y.getBoundingClientRect().width * y.getBoundingClientRect().height);
        if (l.length) return center(l[0]);
      }
      return null;
    },
    // Chap tomondagi bo'lim (Продажи, Склад …)
    posSection: (text) => {
      const e = [...document.querySelectorAll('[id^="themesCell_theme_"]')].find((x) => vis(x) && norm(x.textContent) === text);
      return e ? center(e) : null;
    },
    modalButton: (text) => {
      const l = [...document.querySelectorAll('.pressButton')].filter((e) => vis(e) && norm(e.textContent) === text);
      const e = l[l.length - 1];
      return e ? center(e) : null;
    },
    // Modal oynadagi savol/xato matni (oxirgi formN_Message)
    modalText: () => {
      const l = [...document.querySelectorAll('[id$="_Message"]')].filter(vis);
      l.sort((a, b) => fnum(a) - fnum(b));
      return l.length ? norm(l[l.length - 1].textContent) : null;
    },
    messages: () => [...document.querySelectorAll('[id^="msg"].gridLine')].map((e) => norm(e.textContent)),
    // Ochiq tablar (1C yuqori qatori)
    openTabs: () => [...document.querySelectorAll('#openedCell_cont .openedItem')].map((e) => {
      const c = e.querySelector('[id$="_cmd_close"]') || document.getElementById(e.id + '_cmd_close');
      return { text: norm(e.textContent), selected: e.classList.contains('select'), pos: center(e), close: c ? center(c) : null };
    }),
    // Jadval: ustun nomlari va to'liq ko'rinib turgan qatorlar (id yoki eng yuqori formadagi "_nom" oxiri bo'yicha)
    grid: (id, bySuffixName, partial) => {
      const g = bySuffixName ? bySuffix("_" + id) : document.getElementById(id);
      if (!g) return null;
      const lines = [...g.querySelectorAll('.gridLine')];
      if (!lines.length) return null;
      const head = {};
      for (const b of lines[0].querySelectorAll('.gridBox')) head[b.getAttribute('colindex')] = norm(b.textContent);
      const gr = g.getBoundingClientRect();
      const hr = lines[0].getBoundingClientRect();
      const top = hr.bottom - 2, bottom = gr.bottom - 14;
      const rows = [];
      for (const l of lines.slice(1)) {
        const r = l.getBoundingClientRect();
        // qisman ko'rinadiganlar o'tkazib yuboriladi (partial — jadval oxirida yarim ko'rinadigan qator ham olinadi)
        if (r.height <= 0 || (partial ? (r.bottom <= top + 2 || r.top >= bottom + 12) : (r.top < top || r.bottom > bottom + 2))) continue;
        const cells = {};
        for (const b of l.querySelectorAll('.gridBox')) {
          const br = b.getBoundingClientRect();
          cells[b.getAttribute('colindex')] = { t: norm(b.textContent), x: Math.round(br.left + br.width / 2), y: Math.round(br.top + br.height / 2) };
        }
        rows.push({ y: Math.round(r.top + r.height / 2), sel: /\bselect\b/.test(l.className), cells });
      }
      return { head, rows, cx: Math.round(gr.left + gr.width / 2), cy: Math.round((top + bottom) / 2), rowH: rows.length > 1 ? Math.abs(rows[1].y - rows[0].y) : 31,
        left: Math.round(Math.max(0, gr.left)), right: Math.round(Math.min(innerWidth, gr.right) - 18) };
    },
    // Jadval katagidagi belgi (checkbox): holati va markazi. key — qatorni topish uchun 1-ustun matni, col — colindex
    gridCheck: (id, key, col) => {
      const g = bySuffix("_" + id);
      if (!g) return null;
      const l = [...g.querySelectorAll('.gridLine')].slice(1).find((x) => { const c = x.querySelector('[colindex="1"]'); return c && norm(c.textContent).split(' ')[0] === key; });
      const cb = l && l.querySelector('[colindex="' + col + '"] .checkbox');
      if (!cb || !vis(cb)) return null;
      return { on: /(^|\s)select(\s|$)/.test(cb.className), ...center(cb) };
    },
    // Belgili ro'yxat (masalan «Выберите виды субконто»): eng yuqoridagi formadagi jadval qatorlari
    checkList: (id) => {
      const g = bySuffix("_" + id);
      if (!g) return null;
      return [...g.querySelectorAll('.gridLine')].map((l) => {
        const cb = l.querySelector('.checkbox'), t = l.querySelector('.gridBoxText');
        return cb && t && vis(cb) ? { t: norm(t.textContent), on: /(^|\s)select(\s|$)/.test(cb.className), ...center(cb) } : null;
      }).filter(Boolean);
    },
    // Ro'yxat (ValueList) va ochiladigan ro'yxat (combo) satrlari
    listItems: () => [...document.querySelectorAll('li')].filter((e) => vis(e) && e.querySelector('.eddText')).map((e) => ({ t: norm(e.textContent), selected: e.classList.contains('select'), ...center(e) })),
    valueListRows: (id) => [...document.querySelectorAll('#' + id + ' .gridBoxText')].filter(vis).map((e) => ({ t: norm(e.textContent), selected: !!e.closest('.select'), ...center(e) })),
    // ---- hisobot varianti muharriri (Material hisobot) ----
    // Jadval/daraxtning to'liq ko'rinib turgan qatorlari (sarlavhasiz): matn, tanlangani, matn markazi, daraxt «+» belgisi markazi
    rows: (suffix) => {
      const g = bySuffix(suffix);
      if (!g) return null;
      const gr = g.getBoundingClientRect();
      const lines = [...g.querySelectorAll('.gridLine')];
      if (!lines.length) return null;
      const top = lines[0].getBoundingClientRect().bottom - 2, bottom = gr.bottom - 16;
      const out = [];
      for (const l of lines.slice(1)) {
        const r = l.getBoundingClientRect();
        if (r.height <= 0 || r.top < top || r.bottom > bottom + 2) continue;
        const t = l.querySelector('.gridBoxText'), tg = l.querySelector('div[tree="true"].dIB');
        const c = t && vis(t) ? center(t) : center(l);
        out.push({ t: norm(l.textContent), sel: /\bselect\b/.test(l.className), x: c.x, y: c.y, toggle: tg && vis(tg) ? center(tg) : null });
      }
      return { rows: out, cx: Math.round(gr.left + gr.width / 2), cy: Math.round((top + bottom) / 2) };
    },
    // Sahifa yorlig'i (tab sarlavhasi): id = thpage_formN_<nom>
    posTab: (name) => {
      const l = [...document.querySelectorAll('[id^="thpage_form"][id$="_' + name + '"]')].filter(vis);
      const e = l[l.length - 1];
      return e ? center(e) : null;
    },
    // «Параметр / Значение» jadvalidagi qator: qiymati, belgisi (checkbox) va ularning markazlari
    paramRow: (suffix, name) => {
      const g = bySuffix(suffix);
      if (!g) return null;
      const l = [...g.querySelectorAll('.gridLine')].slice(1).find((x) => { const c = x.querySelector('[colindex="1"]'); return c && norm(c.textContent) === name; });
      if (!l || !vis(l)) return null;
      const v = l.querySelector('[colindex="2"]'), cb = l.querySelector('.checkbox');
      if (!v) return null;
      const vr = v.getBoundingClientRect();
      return { value: norm(v.textContent), on: !!cb && /(^|\s)select(\s|$)/.test(cb.className), vx: Math.round(vr.left + Math.min(60, vr.width / 2)), vy: Math.round(vr.top + vr.height / 2), cb: cb && vis(cb) ? center(cb) : null };
    },
    // Hisobot natijasi ustidagi holat yozuvi («Отчет не сформирован…», «Отчет формируется…»); yo'q bo'lsa null — hisobot tayyor
    reportState: () => {
      const l = [...document.querySelectorAll('[id$="_Результат"] .stateWindowSupportSurface')].filter(vis);
      return l.length ? norm(l[l.length - 1].textContent) : null;
    },
    // Hisobot shaklidagi foydalanuvchi sozlamasi (sarlavhasi bo'yicha, masalan «Период:»): qiymat maydoni, «…» tugmasi va belgisi
    userSetting: (title) => {
      const l = [...document.querySelectorAll('[id$="#title_text"]')].filter((e) => vis(e) && norm(e.textContent) === title);
      l.sort((a, b) => fnum(a) - fnum(b));
      const e = l[l.length - 1];
      if (!e) return null;
      const base = e.id.replace(/(Использование|Значение)#title_text$/, '');
      const input = document.getElementById(base + 'Значение_i0'), btn = document.getElementById(base + 'Значение_CB'), cb = document.getElementById(base + 'Использование');
      const field = document.getElementById(base + 'Значение');
      return { value: input ? input.value : null, button: btn && vis(btn) ? center(btn) : null,
        // text — maydondagi hamma narsa (ro'yxatli otborda tanlangan qiymatlar «teg» bo'lib turadi, input.value bo'sh)
        text: field ? norm(field.textContent) : '', input: input && vis(input) ? center(input) : null,
        check: cb && vis(cb) ? { on: /(^|\s)select(\s|$)/.test(cb.className), ...center(cb) } : null };
    },
    watchMove: () => { window.__moved = null; window.addEventListener('mousemove', (e) => { if (e.isTrusted) window.__moved = { x: e.clientX, y: e.clientY }; }, true); },
    moved: () => window.__moved || null,
  };
})();
