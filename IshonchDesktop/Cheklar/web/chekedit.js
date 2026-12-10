// Chekni tahrirlash (my.soliq.uz «Cheklar → Tahrirlash» bilan bir xil): dastur chekni topadi, o'zgarishni tayyorlaydi,
// zip'ni yuklaydi; captcha'ni foydalanuvchi o'zi kiritadi va «Yuborish» ni o'zi bosadi.
(() => {
  const $ = (id) => document.getElementById(id);
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  const nf = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 3 });
  const n = (v) => nf.format(+v || 0);
  const num = (v) => { const x = parseFloat(String(v == null ? "" : v).replace(/\s/g, "").replace(",", ".")); return isNaN(x) ? 0 : x; };
  const r2 = (v) => Math.round(v * 100 + 6e-8) / 100;
  const rpc = (msg) => window.App.hostRpc(msg);

  // E — ochilgan chek holati
  let E = null;

  const vatOf = (d) => {
    const p = num(d.vatPercent), s = num(d.price) - r2(num(d.discount) + num(d.other));
    return p === 0 ? 0 : r2((s <= 0 ? 0 : s) * p / (p + 100));
  };

  function open(line) {
    E = { line, busy: false };
    $("edTitle").textContent = `Chekni tahrirlash — FM ${line.fm} · № ${line.no}`;
    $("edSub").textContent = `${line.d} · ${line.name || ""} · chekda ${n(line.q)} ta`;
    $("edBody").innerHTML = `<div class="ed-wait">my.soliq.uz dan chek olinmoqda…<br><span class="muted">Kirilmagan bo'lsa — firma kaliti bilan kiriladi: E-IMZO oynasida kalit parolini kiriting</span></div>`;
    $("edFoot").hidden = true;
    $("edModal").hidden = false;
    rpc({ type: "edit.open", fm: line.fm, no: String(line.no), d: line.d }).then((j) => {
      if (!E || E.line !== line) return;
      if (!j || !j.ok) { $("edBody").innerHTML = `<div class="ed-err">${esc((j && j.error) || "Chek olinmadi")}</div>`; return; }
      const c = j.check || {};
      const det = (c.details || []).map((d) => Object.assign({}, d));
      E.check = c;
      E.orig = det.map((d) => Object.assign({}, d));
      E.det = det;
      // to'lov turi o'zgarmaydi: naqd — naqdligicha, karta — kartaligicha qoladi
      E.cash = num(c.cashTotal); E.card = num(c.cardTotal); E.payTouched = false;
      E.captcha = j.captcha; E.zip = j.zip || "";
      E.pk = {};   // qator → MXIK bo'yicha o'lchov birliklari
      render();
    });
  }

  function close() { E = null; $("edModal").hidden = true; }

  // VMQ 943 (23.11.2019), 1-ilova 38¹-band: tuzatuvchi chek QQS / aylanma soliq hisobotini topshirish muddatigacha.
  // Taxminiy muddat — chek oyidan keyingi oyning 20-sanasi (QQS oylik hisoboti); o'tgan bo'lsa soliq rad etishi mumkin.
  function deadlineOf(d) {
    const m = /^(\d{2})\.(\d{2})\.(\d{4})/.exec(d || "");
    if (!m) return null;
    const dl = new Date(+m[3], +m[2], 20, 23, 59, 59);   // oy 0 dan: +m[2] — keyingi oy
    return { date: dl, text: `${String(dl.getDate()).padStart(2, "0")}.${String(dl.getMonth() + 1).padStart(2, "0")}.${dl.getFullYear()}`, late: new Date() > dl };
  }

  // O'zgarishlar (oldin → keyin) — yuborishdan oldin ko'rsatiladi
  function changes() {
    const out = [];
    E.det.forEach((d, i) => {
      const o = E.orig[i], nm = o.name || `${i + 1}-qator`;
      if (num(d.amount) !== num(o.amount)) out.push(`${nm}: miqdor ${n(o.amount)} → ${n(d.amount)}`);
      if (num(d.price) !== num(o.price)) out.push(`${nm}: summa ${n(o.price)} → ${n(d.price)}`);
      if (String(d.productCode || "") !== String(o.productCode || "")) out.push(`${nm}: MXIK ${o.productCode || "—"} → ${d.productCode || "—"}`);
      if (String(d.packageCode || "") !== String(o.packageCode || "")) out.push(`${nm}: o'lchov birligi ${o.packageName || o.packageCode || "—"} → ${d.packageName || d.packageCode || "—"}`);
      if (String(d.vatPercent ?? "") !== String(o.vatPercent ?? "")) out.push(`${nm}: QQS ${o.vatPercent ?? "—"}% → ${d.vatPercent}%`);
    });
    if (E.cash !== num(E.check.cashTotal)) out.push(`naqd ${n(E.check.cashTotal)} → ${n(E.cash)}`);
    if (E.card !== num(E.check.cardTotal)) out.push(`karta ${n(E.check.cardTotal)} → ${n(E.card)}`);
    return out;
  }

  // Summa o'zgarsa — to'lov ham shunga mos o'zgaradi (qo'lda tegilmagan bo'lsa), lekin to'lov turi saqlanadi:
  // faqat naqd bo'lsa — naqd, faqat karta bo'lsa — karta; ikkalasi bo'lsa — avvalgi nisbatda
  function syncPay() {
    if (E.payTouched) return;
    const delta = r2(E.det.reduce((a, d) => a + num(d.price), 0) - E.orig.reduce((a, d) => a + num(d.price), 0));
    const cash0 = num(E.check.cashTotal), card0 = num(E.check.cardTotal), tot = r2(cash0 + card0 + delta);
    if (cash0 === 0) { E.cash = 0; E.card = tot; }
    else if (card0 === 0) { E.cash = tot; E.card = 0; }
    else { E.cash = r2(cash0 * tot / (cash0 + card0)); E.card = r2(tot - E.cash); }
  }

  function render() {
    const l = E.line;
    const rows = E.det.map((d, i) => {
      const o = E.orig[i];
      const hit = String(d.productCode || o.productCode || "") === String(l.ikpu || "") || (o.name && l.name && o.name === l.name);
      const ch = (k) => String(d[k] ?? "") !== String(o[k] ?? "") ? " chg" : "";
      const pk = E.pk[i];
      const pkCell = pk && pk.length
        ? `<select data-i="${i}" data-k="package">${pk.map((p) => `<option value="${esc(p.code)}" ${String(p.code) === String(d.packageCode) ? "selected" : ""}>${esc(p.name)}</option>`).join("")}</select>`
        : `<span class="muted">${esc(d.packageName || d.packageCode || "—")}</span>`;
      return `<tr class="${hit ? "hit" : ""}">
        <td class="c">${i + 1}</td>
        <td>${esc(o.name || "—")}${hit ? `<span class="tag">shu tovar</span>` : ""}</td>
        <td><input class="mx${ch("productCode")}" data-i="${i}" data-k="productCode" value="${esc(d.productCode || "")}" maxlength="17" inputmode="numeric"></td>
        <td class="pk${ch("packageCode")}">${pkCell}</td>
        <td><input class="nm${ch("amount")}" data-i="${i}" data-k="amount" value="${esc(d.amount ?? "")}" inputmode="decimal"></td>
        <td><input class="nm${ch("price")}" data-i="${i}" data-k="price" value="${esc(d.price ?? "")}" inputmode="decimal"></td>
        <td><select class="${ch("vatPercent")}" data-i="${i}" data-k="vatPercent">${["0", "12"].concat(["0", "12"].includes(String(d.vatPercent ?? "12")) ? [] : [String(d.vatPercent)])
          .map((v) => `<option value="${v}" ${String(d.vatPercent ?? "12") === v ? "selected" : ""}>${v}%</option>`).join("")}</select></td>
        <td class="n">${n(vatOf(d))}</td>
      </tr>`;
    }).join("");
    const sum = E.det.reduce((a, d) => a + num(d.price), 0);
    const pay = r2(E.cash + E.card);
    const ch = changes();
    const dl = deadlineOf(l.d);
    $("edBody").innerHTML = (dl && dl.late ? `<div class="ed-warn"><b>Muddat o'tgan bo'lishi mumkin.</b> VMQ 943-son qarori (1-ilova, 38¹-band) bo'yicha tuzatuvchi chek
        hisobot topshirish muddatigacha qilinadi. Bu chek ${esc(l.d.slice(0, 10))} kungi — muddat taxminan ${dl.text} da tugagan.
        Soliq «muddatigacha shakllantirilishi lozim» deb rad etsa, bu chekni tahrirlab bo'lmaydi.</div>` : "") + `
      <div class="ed-sec">
        <div class="ed-h">Chek qatorlari <span class="muted">— kerakli maydonni o'zgartiring; o'zgargani sariq bo'ladi</span></div>
        <div class="ed-tw"><table class="ik-t ed-t"><thead><tr><th>№</th><th>Mahsulot</th><th>MXIK</th><th>O'lchov birligi</th><th>Miqdor</th><th>Summa</th><th>QQS</th><th>QQS summasi</th></tr></thead>
        <tbody>${rows}</tbody></table></div>
        <div class="ed-pay">
          <label>Naqd <input class="nm${E.cash !== num(E.check.cashTotal) ? " chg" : ""}" id="edCash" value="${E.cash}" inputmode="decimal"></label>
          <label>Karta (terminal) <input class="nm${E.card !== num(E.check.cardTotal) ? " chg" : ""}" id="edCard" value="${E.card}" inputmode="decimal"></label>
          <span class="${Math.abs(pay - sum) > 0.009 ? "ed-bad" : "muted"}">Qatorlar summasi: <b>${n(sum)}</b> · to'lov: <b>${n(pay)}</b>${Math.abs(pay - sum) > 0.009 ? " — mos emas" : ""}</span>
        </div>
      </div>
      <div class="ed-sec ed-chg">
        <div class="ed-h">Nima o'zgaradi</div>
        ${ch.length ? `<ul>${ch.map((x) => `<li>${esc(x)}</li>`).join("")}</ul>` : `<div class="muted">Hali hech narsa o'zgartirilmagan</div>`}
      </div>
      <div class="ed-grid">
        <div class="ed-sec">
          <div class="ed-h">Asoslovchi hujjat (zip)</div>
          <div class="ed-zip"><span>Onlayn NKM-chek.zip</span><span class="muted">dastur ichida — o'zi yuklanadi</span></div>
        </div>
        <div class="ed-sec">
          <div class="ed-h">Captcha <span class="muted">— rasmdagi belgilarni o'zingiz kiriting</span></div>
          <div class="ed-cap">${E.captcha ? `<img src="data:image/png;base64,${E.captcha.img}" alt="captcha">` : ""}
            <button class="icon-btn" id="edCapNew" title="Yangi captcha">↻</button>
            <input id="edCap" placeholder="captcha" autocomplete="off" value="${esc(E.capVal || "")}"></div>
        </div>
      </div>`;
    $("edFoot").hidden = false;
    $("edSend").disabled = !ch.length || E.busy;
    $("edSend").textContent = E.busy ? "Yuborilmoqda…" : "Tahrirni yuborish";
  }

  // Maydon o'zgarishi: qiymat saqlanadi; jadval fokusni yo'qotmasligi uchun faqat «change» da qayta chiziladi
  function onChange(e) {
    const t = e.target;
    if (!E || !E.det) return;
    if (t.id === "edCap") { E.capVal = t.value; return; }
    if (t.id === "edCard") { E.card = num(t.value); E.payTouched = true; render(); return; }
    if (t.id === "edCash") { E.cash = num(t.value); E.payTouched = true; render(); return; }
    const i = +t.dataset.i, k = t.dataset.k;
    if (isNaN(i) || !k) return;
    const d = E.det[i];
    if (k === "package") {
      const p = (E.pk[i] || []).find((x) => String(x.code) === t.value);
      d.packageCode = t.value; if (p) d.packageName = p.name;
    } else if (k === "amount" || k === "price") {
      d[k] = String(t.value).trim() === "" ? E.orig[i][k] : num(t.value);
      if (k === "price") syncPay();
    } else if (k === "productCode") {
      const v = t.value.replace(/\D/g, "");
      d.productCode = v || E.orig[i].productCode;
      if (v.length === 17 && v !== String(E.orig[i].productCode || "")) loadPk(i, v);
      if (v === String(E.orig[i].productCode || "")) { d.packageCode = E.orig[i].packageCode; d.packageName = E.orig[i].packageName; delete E.pk[i]; }
    } else d[k] = t.value;
    render();
  }

  // Yangi MXIK ning o'lchov birliklari (firma savatidan)
  function loadPk(i, mxik) {
    rpc({ type: "edit.mxik", mxik }).then((j) => {
      if (!E || !E.det) return;
      if (!j || !j.ok) { window.App.toast((j && j.error) || "MXIK topilmadi", "err"); return; }
      const pk = packagesOf(j.data, mxik);
      if (!pk.length) { window.App.toast(`MXIK ${mxik} firma savatida topilmadi yoki o'lchov birligi yo'q — avval tasnif.soliq.uz da savatga qo'shing`, "err"); return; }
      E.pk[i] = pk;
      const d = E.det[i];
      if (!pk.some((p) => String(p.code) === String(d.packageCode))) { d.packageCode = pk[0].code; d.packageName = pk[0].name; }
      render();
    });
  }

  // Javob tuzilishi aniq emas — ichidan «code + name» li o'lchov birliklari qidiriladi
  function packagesOf(data, mxik) {
    const res = [], seen = new Set();
    const nameOf = (o) => o.nameUzLatn || o.nameUzLatin || o.name_uz_latn || o.nameLat || o.packageName || o.nameUz || o.nameRu || o.name || "";
    const walk = (o, inMxik) => {
      if (Array.isArray(o)) { o.forEach((x) => walk(x, inMxik)); return; }
      if (!o || typeof o !== "object") return;
      const own = String(o.mxikCode || o.mxik || o.code || "") === mxik;
      const code = o.packageCode ?? (inMxik && o.code != null && !own ? o.code : null);
      if (code != null && nameOf(o) && !seen.has(String(code))) { seen.add(String(code)); res.push({ code: String(code), name: nameOf(o) }); }
      Object.values(o).forEach((v) => { if (v && typeof v === "object") walk(v, inMxik || own); });
    };
    walk(data, false);
    return res;
  }

  function send() {
    if (!E || !E.det || E.busy) return;
    const ch = changes();
    if (!ch.length) return window.App.toast("Hech narsa o'zgartirilmagan", "err");
    const cap = ($("edCap").value || "").trim();
    if (!cap) return window.App.toast("Captcha'ni kiriting", "err");
    const edits = E.det.map((d, i) => {
      const o = E.orig[i], e = { i };
      let any = false;
      for (const k of ["amount", "price", "productCode", "packageCode", "packageName", "vatPercent"])
        if (String(d[k] ?? "") !== String(o[k] ?? "")) { e[k] = d[k]; any = true; }
      return any ? e : null;
    }).filter(Boolean);
    E.busy = true; render();
    rpc({ type: "edit.send", edits, cash: E.cash, card: E.card, captchaId: E.captcha && E.captcha.guid, captchaValue: cap }).then((j) => {
      if (!E) return;
      E.busy = false;
      if (j && j.ok) {
        window.App.toast("Chek my.soliq.uz da tahrirlandi. Jadvalda ko'rinishi uchun cheklarni qayta yuklang.", "ok");
        close();
        return;
      }
      window.App.toast((j && j.error) || "Yuborilmadi", "err");
      E.capVal = "";
      newCaptcha();   // captcha bir martalik — xatodan keyin yangisi olinadi
    });
  }

  function newCaptcha() {
    rpc({ type: "edit.captcha" }).then((j) => {
      if (!E) return;
      if (j && j.ok) E.captcha = j.captcha; else window.App.toast((j && j.error) || "Captcha olinmadi", "err");
      render();
    });
  }

  document.addEventListener("DOMContentLoaded", init);
  if (document.readyState !== "loading") init();
  let inited = false;
  function init() {
    if (inited) return; inited = true;
    $("edBody").addEventListener("change", onChange);
    $("edBody").addEventListener("input", (e) => { if (e.target.id === "edCap" && E) E.capVal = e.target.value; });
    $("edBody").addEventListener("click", (e) => {
      if (e.target.id === "edCapNew") newCaptcha();
    });
    $("edClose").onclick = $("edCancel").onclick = close;
    $("edSend").onclick = send;
    document.addEventListener("keydown", (e) => { if (!$("edModal").hidden && e.key === "Escape") { e.preventDefault(); e.stopPropagation(); close(); } }, true);
    // cheklar jadvalidagi «Tahrirlash» tugmasi
    document.addEventListener("click", (e) => {
      const b = e.target.closest(".ed-open");
      if (!b) return;
      e.stopPropagation();
      try { open(JSON.parse(b.dataset.line)); } catch { /* */ }
    });
  }

  window.ChekEdit = { open };
})();
