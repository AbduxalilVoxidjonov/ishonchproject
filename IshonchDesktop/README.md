# Ishonch (Windows dastur, C# / WinForms / WebView2)

Bosh sahifada 101 ta 1C bazasi ro'yxati (Excel `0001.xlsx` dan). Baza tanlanadi (qidiruv bilan), ikki marta bosilsa 1C web-mijoz yangi tabda ochiladi.
`my.soliq.uz` tugmasi shu firma uchun alohida profilda kabinetni ochadi. Har bir baza/firma o'z cookie va loginini saqlaydi; tablar tepada, yopish — ×, o'rta tugma yoki Ctrl+W, almashtirish — Ctrl+Tab.

Baza ro'yxati: `%APPDATA%\Ishonch\bases.json` (tahrirlash: «Ro'yxat faylini ochish», keyin «Qayta yuklash»).

## Yangi interfeys va .NET 10 (tayyorlanmoqda, `net10-yangi-interfeys` branch)

- Dastur **.NET 10** ga o'tkazildi (barcha loyihalar va GitHub Actions).
- **Bosh sahifa yangilandi**: chap menyu (Bazalar, Savdo va markirovka, Hisob-kitob, Soliq, Ilovalar, Yordam va sozlamalar),
  bazalar jadvali (qidiruv, Ctrl+bosish filtri, ★ qadash, o'ng tugma menyusi — avvalgidek), tanlangan firma kartasi va amallar,
  **Ctrl+K** — baza yoki amalni tez topish, yorug'/qorong'i rejim, tor oynada menyu belgilarga qisqaradi.
- Amallar bitta joyda: tanlangan bazaga oidlari — o'ng panelda (Asosiy, Savdo va markirovka, Hisob-kitob),
  bazaga bog'liq bo'lmaganlari — chap menyuning «Vositalar» qismida (bosilsa o'z tabi ochiladi).
- 1C tabi yonidagi panellar, tab qatori va manzil qatori yangi interfeys ranglariga o'tkazildi (`UI/PanelStyle.cs`).
- **Hisobotlar** (chap menyu): ОСВ, kassa va bank kunma-kun (manfiy kunlar ajratiladi), debitor/kreditor qarzlar —
  1C dan OData orqali to'g'ridan-to'g'ri, faqat o'qish; «Excel uchun nusxalash». Har baza uchun 1C login va parol
  (Windows foydalanuvchisiga DPAPI bilan shifrlangan). Bazada «Standart OData interfeysi» nashr qilingan bo'lishi kerak.
  Mantiq `../IshonchCore` da (Windows ga bog'liq emas, `tests/CoreTests`). Haqiqiy bazada hali tekshirilmagan.
- **AI yordamchi** (chap menyu): Claude (claude-opus-5-5) tanlangan baza bo'yicha savollarga javob beradi — ОСВ, kassa/bank,
  qarzlar, 1C obyektlaridan o'qish (≤200 qator) va bilimlar bazasi (Obsidian vault). **Faqat o'qiydi**, 1C ga yozmaydi.
  API kaliti va bilimlar papkasi — Yordam va sozlamalar → AI yordamchi (kalit DPAPI bilan shifrlanadi).
- **Telegram**: hisobotni bir tugma bilan yuborish (jami va izohlar — xabar, jadval — CSV fayl). Bot tokeni va chat ID —
  Yordam va sozlamalar → Telegram, «Saqlash va sinov xabari».
- **Bank importi** (Hisobotlar → «Bank importi»): bank-klientning 1C formatidagi fayli (`1CClientBankExchange`, Windows-1251/DOS/UTF-8)
  o'qiladi, har to'lov kirim/chiqim va kontragent 1C da INN bo'yicha topilgan-topilmagani ko'rsatiladi. «1C da qoralama yaratish» —
  tasdiqlashdan keyin kontragenti topilganlar uchun **o'tkazilmagan** «Поступление/Списание с расчетного счета» yaratiladi
  (maydonlar shu turdagi oxirgi hujjatdan; takroriy to'lov yaratilmaydi; izohda «Ishonch: bank ko'chirmasidan»).
- **Soliq cheklari** (Hisobotlar → «Soliq cheklari»): my.soliq.uz eksporti (Excel/CSV) → kunma-kun cheklar, naqd, karta, jami, QQS.
- **Sotib bo'lmaydigan markirovkalar** endi yangi interfeysdagi sahifa (WinForms tabi olib tashlandi).
- **1C ulanish — COM yoki OData** (Hisobotlar → «1C ulanish»): «Avtomatik» (avval COM, ishlamasa OData), «COM», «OData».
  COM kompyuterdagi 1C platformasi (V83/V85/V82.COMConnector) orqali, 1C so'rov tili bilan — OData yoqish shart emas.
  COM alohida jarayonda ishlaydi (`../IshonchComWorker`, .NET Framework 4.8, x86 va x64 exe ichiga joylangan; 1C bitligiga qarab
  tanlanadi; qotsa o'chiriladi). comcntr.dll ro'yxatdan o'tmagan bo'lsa — «COM ni ro'yxatdan o'tkazish» (administrator ruxsati).
  COM server/baza nomi sukut bo'yicha baza manzilidan (http://<server>/<baza>/) olinadi, kerak bo'lsa o'zgartiriladi.
  Hisobotlar va AI hisobot vositalari COM dan; bank importi va AI ning umumiy 1C so'rovi — OData.
- Interfeys React'da (`../shell-ui`), exe ichiga joylangan va WebView2 da ochiladi — internet kerak emas.
  1C tablari, markirovka/E-POS avtomatikasi, o'ng paneldagi bo'limlar va tablar o'zgarmagan.
- Testlar: `dotnet run --project tests/ShellTests` (protokol), `cd ../shell-ui && npm test`.

## Yig'ish

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
Natija `publish\Ishonch.exe` (.NET runtime ichida; kompyuterda faqat Edge WebView2 Runtime bo'lishi kerak, Windows 11 da bor).

## Keyingi bosqich
Markirovkali chek va MXIK amallari: WebView2 `CoreWebView2.CallDevToolsProtocolMethodAsync` orqali ishonchli (trusted) klaviatura/sichqoncha, `ExecuteScriptAsync` orqali sahifa o'qish. Hozirgi kengaytma mantiqi shu yerga ko'chiriladi.

## Markirovkali chek (0.2.0)

Bosh sahifada bazani tanlab «Markirovkali chek tayyorlash» bosilsa, 1C tabi ochiladi va o'ng tomonda kengaytmadagi bilan bir xil panel (Olish, Boshlash, Pauza, Tekshirish, ovozli xabar...) chiqadi. Kengaytma fayllari (`markirovkani togirlash` va `tasnifsoliq\extension`) o'zgarishsiz exe ichiga joylanadi, shuning uchun mantiq bitta joyda yangilanadi.

- 1C sahifasiga `chrome.*` o'rnini bosuvchi ko'prik (`Marking\shim.js`) kiritiladi; ishonchli klaviatura/sichqoncha WebView2 DevTools Protocol orqali (`CdpInput.cs`).
- Holat: `%APPDATA%\Ishonch\marking\<baza>.json`. Jurnal: `%APPDATA%\Ishonch\app.log`.
- Soliq tekshiruvi shu firma INN dagi `my.soliq.uz` tabida orqa fonda bajariladi: avval shu tabda kabinetga kirib qo'ying.
- ``my.soliq.uz`` tabi to'g'ridan-to'g'ri «Юридик шахс» kirish sahifasida ochiladi: ERI (E-IMZO) kalitini va parolni foydalanuvchi o'zi tanlaydi/kiritadi, dastur parol va kalitlarga tegmaydi.

## Qidiruv, masshtab, oyna o'lchami (0.3.0)

- **Qidiruv.** Yozgan sari ro'yxat darhol filtrlanadi; bir nechta so'z yozilsa hammasi mos kelishi kerak (masalan `baza8 Артамонов`). Pastga yoki Enter — birinchi natijaga o'tadi, Esc — tozalaydi. Ro'yxatdagi istalgan qiymatni **Ctrl+bosish** yoki **o'ng tugma** menyusi bilan shu qiymat bo'yicha filtrlash mumkin (masalan bitta buxgalterning barcha firmalari); filtr tepada belgi bilan ko'rinadi va "Filtrni olib tashlash" bilan o'chadi.
- **Masshtab.** Har bir tab (har bir baza, soliq, markirovka paneli) va Bosh sahifa o'z masshtabini eslab qoladi. Tab panelida `−  100%  +` tugmalari, Ctrl+g'ildirak, Ctrl+`+` / `-` / `0` ishlaydi. Masshtab 100% dan boshqa bo'lsa, 1C da bosish joylari avtomatik moslashadi (jurnalda ogohlantirish chiqadi); baribir 1C tabini 100% da ushlash ishonchliroq.
- **Oyna o'lchami.** Birinchi ishga tushishda oyna ekran ish maydonining 90% ida ochiladi, keyin oxirgi joy va o'lchamda (monitor ajratilgan bo'lsa ekranga qaytariladi). Juda tor oynada Bosh sahifada aylantirish chizig'i chiqadi, panel kengligi oyna kengligiga mos (taxminan 1/3). DPI 100–200% ekranlarda ishlaydi.
- **my.soliq.uz tili.** Markirovka tekshiruvi sayt qaysi tilda ochiq bo'lishidan qat'i nazar (kirill o'zbekcha, ruscha, inglizcha, qoraqalpoqcha) ishlaydi: qidirishdan oldin sayt o'zi lotin o'zbekchaga o'tkaziladi (sahifadagi til tanlagich orqali, kerak bo'lsa `i18nextLng` orqali). Bu `tasnifsoliq\extension` (0.4.6) dagi o'zgarish, shuning uchun Chrome kengaytmasida ham ishlaydi.

## E-POS Communicator orqali sotish (0.4.0)

Bosh sahifadagi **E-POS orqali sotish** tugmasi shu bazaning tayyor markirovkali chekini E-POS Communicator (`localhost:8347`, UzPOS protokoli) orqali fiskal chek qilib sotadi. Batafsil: `docsPOS-integratsiya.md`. Sotish haqiqiy fiskal chek yaratadi: alohida tasdiq belgisi va savol oynasi bor, bir 1C cheki ikki marta sotilmaydi. Testlar: `dotnet run --project tests\UzposTests -c Release`.

## E-POS Communicator orqali sotish (0.4.0)

Bosh sahifadagi **E-POS orqali sotish** tugmasi shu bazaning tayyor markirovkali chekini E-POS Communicator (`localhost:8347`, UzPOS protokoli) orqali fiskal chek qilib sotadi. Batafsil: `docs/EPOS-integratsiya.md`. Sotish haqiqiy fiskal chek yaratadi: alohida tasdiq belgisi va savol oynasi bor, bir 1C cheki ikki marta sotilmaydi. Testlar: `dotnet run --project tests/UzposTests -c Release`.

## 0.5.0

- 1C paneldagi **E-POS orqali sotish** tugmasi (Bosh sahifadagi alohida E-POS tabi olib tashlandi).
- Xato markirovkalar doimiy bazasi (kengaytma 1.1.9).

## 0.6.0
- **Elektr** bo'limi: HET kabinetlari login/parollari (shifrlangan), parallel yig'ish, oylik tarix.
- **Yangilanish**: GitHub Release dan tekshirish/yuklash/almashtirish (Yordam → Yangilanishni tekshirish), ma'lumotlar zaxirasi, ochiq tablar tiklanadi.
- Bosh sahifa: raqam yonidagi ☆ bilan bazani tepaga qadash, № bo'yicha tartib.

## 0.7.8 — Xatolar jurnali, inventarizatsiya sanasi
- **Xatolar jurnali**: har bir ogohlantirish va xato `%APPDATA%\Ishonch\problems.jsonl` ga yoziladi: vaqt, baza/firma/INN, bo'lim (markirovkali avto, markirovkasiz, E-POS, soliq, Elektr…), matn, stack trace va oldingi `app.log` qatorlari.
- **Yordam → «Xatolar jurnali (yig'uvchi)…»** da manzil berilsa, yozuvlar egasining kompyuteridagi **IshonchLogs.exe** ga yuboriladi (HTTP, kalit bilan). Manzil va kalit release da GitHub `LOG_COLLECTOR_URL` / `LOG_COLLECTOR_KEY` dan exe ga yoziladi — kompyuterlarda qo'lda kiritish shart emas. Ular berilmasa jurnal faqat kompyuterda yoziladi, dastur odatdagidek ishlaydi. Batafsil: `../IshonchLogs/README.md`.
- **Inventarizatsiya sanasi va vaqti**: markirovkali avtomatika panelida va markirovkasiz bo'limda tepada so'raladi (odatiy — bugun 23:30:00); 1C hujjatiga soniyasigacha shu sana yoziladi.

## 0.7.7 — Markirovkali avtomatika: bitta chek, pauza, davom etish
- «▶ Avto boshlash» har safar **bitta chek** yaratadi («Maqsad summa» — shu chek summasi; bir tovardan nechta — «Bir tovardan, dona»).
- **⏸ Pauza / ▶ Davom**: jarayon (panel Podbor'i ham) shu joyida to'xtaydi va davom etadi; to'xtatilgan chekni keyingi «Avto boshlash» **qolgan joyidan davom ettirishni** taklif qiladi.
- **⟲ Boshiga qaytarish**: qotib qolsa majburan to'xtatib, joriy chekni tozalaydi (ombor ma'lumoti, ishlatilgan kodlar va xato bazasi saqlanadi).
- Ombor (inventarizatsiya + «Olish») **kuniga bir marta** o'qiladi; keyingi cheklar sotilganlarni ayirib, darhol boshlanadi.
- «Olish»da «Jadval tanlanmadi» xatosi kamaydi (qayta urinadi); panel tugmalari va holat qatori endi to'g'ri yangilanadi.

## 0.7.6 — E-POS markirovkasiz sotishda, pastki qatorlar
- **Markirovkasiz sotish**: «🧾 E-POS orqali sotish» tugmasi — provesti qilingan chekni fiskal chek qiladi. O'zi bosilmaydi: faqat siz bosganda (bir nechta chek bo'lsa ro'yxatdan tanlanadi), sotilgani qayta taklif qilinmaydi. Gramm tovarlar ham to'g'ri (8,33 g).
- Markirovkali panelda «E-POS orqali sotish» faqat ko'rinadi, avtomatika uni bosmaydi.
- 2-, 3-cheklarda jadvalning pastki qatorlariga o'tishda xato chiqib to'xtash tuzatildi: uzoq masofaga g'ildirak bilan aylantirib, qatorni bosib o'tiladi.

## 0.7.5 — Markirovkali avtomatika, yangi dizayn, fiskal modul
- **Markirovkali avtomatika** (panelda «▶ Avto boshlash»): inventarizatsiya bir marta (sana bugun 23:30), «Olish», har chek uchun «Товары, услуги, комиссия» (sklad + «Товар маркирован») → Podbor → provesti; oxirida inventarizatsiya qayta yangilanadi. Oldingi cheklarda ishlatilgan, sotilgan yoki soliqda topilmagan markirovkalar qayta olinmaydi.
- my.soliq.uz ga **yuridik shaxs** sifatida (ERI kalit bilan) kirilmagan bo'lsa boshlanmaydi: «Avval … ERI kalitdan birini tanlang» deydi.
- «Markirovka topilmadi» kodlari darhol tashlanadi; chek rejasi yuzlab tovarda ham bir-ikki soniyada tuziladi (oldin daqiqalab 1C ni band qilardi).
- Panel bosqichma-bosqich: ① Sozlamalar, ② Ishga tushirish; qo'lda boshqarish yashirildi; chek oxiridagi ovoz olib tashlandi.
- **Yangi dizayn**: bosh sahifa lentasi va belgisi, oyna nomi «Ishonch-Abduxalil»; «Yordam» (telefon, Telegram) Elektr ostida; pastda fiskal modul holati (aktiv / aktiv emas, modul raqami).
- **E-POS orqali sotish** qaytdi; fiskal port (3448/3449/3450) o'zi topiladi.
- Markirovkasiz sotish: **gramm** bilan sotiladigan tovarlar (oltin) avtomatik aniqlanadi; qatorga o'tishda qotib qolmaydi; sana yozishda qayta urinadi.

## 0.7.4 — Pauza va barqaror ishlash (markirovkasiz sotish)
- **⏸ Pauza**: jarayon keyingi 1C amalidan oldin to'xtab turadi, **▶ Davom etish** aynan shu joydan davom ettiradi.
- ■ To'xtatish yoki xatodan keyin **▶ Boshlash** — qolgan cheklardan davom etish (yoki boshidan) taklif qilinadi.
- Eng oxirgi inventarizatsiyani qidirishda ro'yxat oxiriga bir marta o'tiladi, qatorlar chizilmasa o'zi aylantiradi (qotib qolmaydi).
- Tovarlarni o'qishda 1C ortiqcha aylantirsa ham joy topiladi («joy yo'qoldi» xatosi chiqmaydi).
- NDS allaqachon to'g'ri bo'lsa «Выполнить» dan keyin ortiqcha kutilmaydi; jurnalga har qadam vaqti yoziladi.

## 0.7.3 — Sinov bazasi ro'yxatda
- Bazalar ro'yxatiga **TestDB11** (sinov bazasi, `tas-1cbuxapp-01`) qo'shildi. Ro'yxati allaqachon bor kompyuterlarga yangilanishdan keyin bir marta o'zi qo'shiladi; o'chirib tashlansa qayta qo'shilmaydi.

## 0.7.2 — Inventarizatsiya sanasi va eng oxirgi hujjat
- Inventarizatsiyani yangilashda sana doim **bugun 23:30:00** qilinadi, keyin sklad qoldig'i bo'yicha to'ldirilib provesti qilinadi.
- «Добавить из документа → Инвентаризация товаров» va inventarizatsiya ro'yxatida butun ro'yxat ko'rilib, skladning sana/vaqt bo'yicha **eng oxirgi** hujjati tanlanadi.

## 0.7.1 — Markirovkali avtomatika panel ichida
- Markirovkali chek panelidagi **«Avtomatik cheklar»** bo'limi: avval **sklad** (bo'sh bo'lsa boshlanmaydi), cheklar soni, provesti; umumiy summa — «Maqsad summa» maydonidan. Panel endi ikkiga bo'linmaydi.
- Avtomatika panel qayta chizilganda o'zi to'xtab qolmaydi; «To'xtatildi» faqat ■ bosilganda.
- Markirovka kodlari my.soliq.uz API orqali tezroq tekshiriladi; bir nechta firma bir vaqtda ishlasa bir-biriga halaqit bermaydi.
- Summa maydonlarida minglik ajratgich.
- «E-POS orqali sotish» vaqtincha o'chirildi.

## 0.7.0 — Markirovkasiz sotish
Bosh sahifada bazani tanlab **«Markirovkasiz sotish»** — 1C tabining o'ng tomonida panel ochiladi (har baza uchun sozlamalar alohida saqlanadi):
- **Umumiy summa** va **cheklar soni** — summa cheklarga har xil (±25%) bo'linadi, yig'indisi aynan umumiy summa.
- **Har chekda tovar qatorlari soni** va **bir tovardan ko'pi bilan necha dona**.
- **Narxga foiz**, **sklad** nomi, **provesti qilish** va **inventarizatsiyani yangilash** belgilari.

Jarayon: boshida skladning oxirgi «Инвентаризация товаров» hujjati «Заполнить по остаткам на складе» bilan to'ldirilib provesti qilinadi;
har chek uchun Реализация (накладная) → Изменить → Добавить из документа → Без НДС → +foiz → NDS 12% → rejadagi qatorlar qoldiriladi
(qolgani bloklab o'chiriladi) → miqdorlar → Перенести → Провести и закрыть. 1C «Остаток» xatosi bersa o'sha qator o'chirilib qayta provesti qilinadi.
Menyu «Markirovkasiz sotish → Barcha ochiq panellarda boshlash» — ochiq bazalarning hammasida bir vaqtda. Ish paytida 1C oynasiga tegmang.
Summa maydonlari minglarga ajratiladi (markirovkali panelda ham).

## 0.8.4 — «Подбор» ochilmasa aniq tashxis; «Olish» da keraksiz yuqoriga qaytish yo'q

- «Olish»: jadval 1-qatordan uzluksiz o'qilgan bo'lsa (qator soni yorliqda ko'rinmasa ham), yuqoriga qaytilmaydi — vaqt tejaladi.
- «Подбор» ochilmasa: birinchi bosishdan keyin 25 s kutiladi (sekin 1C da oyna kech ochiladi), keyin bir marta haqiqiy bosish va 60 s kutish; soxta «1C dialogi» belgisi olib tashlandi.
- Xato xabarida ekran holati: tab, formalar, 1C dialogi (matn va tugmalar), 1C xabarlar oynasidagi oxirgi xatolar.
- 1C «hujjatni yozing» deb so'rasa, «Да» bosiladi va yangi formada davom etiladi; boshqa dialog bo'lsa ish matni bilan to'xtaydi (tovarlar tashlab ketilmaydi).

## 0.8.3 — IKPU qidiruvi faqat kerak bo'lganda; «Подбор» ochilmay qolishi tuzatildi

- 1C nomenklaturasidan IKPU o'qish endi har tovarda emas, faqat bir tovarning kodlari turli MXIK da chiqqandagina ishlaydi: shunda «Подбор» yopiladi, IKPU o'qiladi va tovar qaytadan olinadi. Qolgan tovarlarda ~30 soniya yo'qotilmaydi.
- «Подбор» tugmasi bosilishi 1C da yo'qolsa, haqiqiy bosish bilan takrorlanadi (oyna ekranda bo'lsa — qayta bosilmaydi); kutish tugasa xabarda ekran holati ko'rsatiladi.
- Nomenklaturadan qaytganda hujjat tabi o'z o'rni bo'yicha topiladi va «Подбор» tugmasi ko'ringuncha kutiladi.
- IKPU ketma-ket 2 marta o'qilmasa, qidiruv shu ishga tushirishda o'chiriladi.

## 0.8.2 — Natsenka 1C orqali, ochiq hujjatni sotish, har bazaning o'z E-POS i

- Markirovkali panelda «Natsenka, %»: Подбор dan keyin hujjat «Провести» qilinadi, so'ng 1C «Заполнить → Заполнить цены (себестоимость + %)» bilan natsenka qo'yiladi (ishlamasa «Сумма» = «Сумма списания» + natsenka). 1C formani qayta ochsa ham panel davom etadi.
- Ikkala panelda «📄 Ochiq 1C hujjatini E-POS orqali sotish»: 1C da ochiq istalgan Реализация (dastur yaratmagan bo'lsa ham) — narx, QQS, MXIK va markirovka kodlari («маркирован» oynasidan) bilan.
- Har bazaga o'z Communicator manzili; birinchi sotuvda baza fiskal modulga biriktiriladi, boshqa modulga chek yuborilmaydi.
- «Ushbu markirovka kodi topilmadi» — kod kutmasdan tashlanadi va xato bazasiga yoziladi.

## 0.8.1 — Markirovkasiz chek ham E-POS orqali 1C bilan bir xil sotiladi

- Markirovkasiz chek provesti qilinishidan oldin 1C hujjatidan har qatorning MXIK (ИКПУ), narxi, summasi, QQS va «Всего» si o'qiladi; E-POS cheki shular bilan, markirovka va shtrix kodsiz yuboriladi («Narxga foiz» qo'yilgan bo'lsa ham 1C bilan tiyingacha bir xil).
- O'lchov birligi: dona tovarda «dona», gramm tovarda «gramm» qadog'i tanlanadi.
- Provesti qilingan markirovkasiz cheklar faylga saqlanadi — dastur qayta ochilsa ham «E-POS orqali sotish» ro'yxatida qoladi, sotilgani belgilanadi.

## 0.8.0 — Markirovkali chek: narx, IKPU va E-POS 1C bilan bir xil

- Подбор dan keyin «Товары, услуги, комиссия» hujjatining har qatoriga inventarizatsiya narxi yoziladi (avval narx bo'sh, hujjat 0 so'm bilan provesti bo'lardi). 1C QQS ni ustiga qo'shadi, shuning uchun chek jami maqsad summaga teng chiqadi.
- Tovarning IKPU si 1C nomenklatura kartochkasidan («Код из классификатора») bir marta o'qiladi va eslab qolinadi. Подбор da MXIK i boshqa IKPU dagi markirovka olinmaydi — o'rniga keyingisi olinadi, rad etilgan kod «Sotib bo'lmaydigan markirovkalar» ga yoziladi.
- To'xtatilib davom ettirilgan chekning kodlari E-POS oynasidan yo'qolmaydi.
- E-POS orqali sotish: IKPU 1C dan, har bir kodning MXIK i tekshiriladi, «Markirovkalar» ochiladigan ro'yxati; jadvalda 1C dagi kabi Narx, Summa, QQS %, QQS, Jami; chek jami 1C dagi «Всего» bilan tiyingacha bir xil; sotishdan oldin kodlar Communicator orqali avtomatik tekshiriladi.

## 0.7.9 — Inventarizatsiya qoldig‘ini qayta ishlatish

Markirovkali cheklar orasida ombor qoldig‘i va ishlatilgan kodlar saqlanadi, kun almashishi yoki «Boshiga qaytarish» ularni yangilamaydi. «Inventarizatsiyani yangilash» keyingi «Avto boshlash» uchun qayta o‘qishni belgilaydi. Birinchi o‘qish va sklad almashtirishda yangi inventarizatsiya olinadi. Xato markirovkalar bosh sahifadagi tugmadan ilova ichidagi alohida tabda ochiladi.

## 0.8.5 — 4790 to'ldiruvchisi masshtab (zoom) ga moslanadi
- 4790 bosishlari brauzer masshtabi 100% bo'lmaganda ham aniq nuqtaga tushadi (masshtab o'lchanadi).

## 0.9.0 — Dovernis yaratish (Excel) va 4790 masshtab
- Yangi yon panel «Dovernis yaratish (Excel)»: bank ko'chirmasi (Список.xls) o'qiladi, kontragentlar ro'yxatidan kerakligi tanlanadi, bank komissiyasi yashirilishi mumkin.
- Reja: bir kontragentning to'lovlari bitta dovernisga (birinchi sana, summa yig'indisi). Raqam 1C dagidek (0000-000034), eski sanaga 25/1, 25/2; shu kunda hujjat bo'lsa vaqt 12:00:01. Shu sana va kontragentda hujjat bor bo'lsa — qayta yaratilmaydi.
- Tovar nomi to'lov maqsadidan («…асосан … учун» orasi yoki ruscha «за …»), shartnoma (Договор) raqami bo'yicha tanlanadi, topilmasa 1C qo'ygani qoladi; Срок действия — shu yilning 31.12.
- 1C da oxirgi hujjatdan nusxa (F9) olinadi, «Записать» bilan saqlanadi (provesti qilinmaydi). Kontragent topilmasa yangi yaratilmaydi, o'tkazib yuboriladi.
- Yaratilgan dovernislar eslab qolinadi va 1C ro'yxatida belgilanadi (ЭДО orqali yuborishni foydalanuvchi o'zi bajaradi).
- 4790 to'ldiruvchi bosishlari brauzer masshtabiga (zoom) moslanadi.

## 0.11.7

- **Yangi bo'lim — «🔎 Markirovka tekshirish (soliq.uz)»** (bosh sahifada): markirovka kodlari ro'yxati matn yoki fayldan (.xlsx / .xls / .txt) olinib my.soliq.uz da tekshiriladi — oxirgi operatsiyasi ulgurji va oxirgi olgan STIR bizniki bo'lsa «Sotsa bo'ladi». Jadvalda mahsulot, oxirgi operatsiya, sana, oxirgi egasi, MXIK va tasnif.soliq.uz dagi MXIK bilan mosligi; natija .xlsx ga saqlanadi, sotsa bo'ladigan kodlar nusxalanadi. Chekka va 1C ga bog'liq emas. (Ilgari alohida brauzer kengaytmasi edi.)
- **E-POS orqali sotish oynasi**:
  - asosiy oynani to'smaydi (alohida oyna) — u ochiq turganda my.soliq.uz tabiga o'tib ERI kalit bilan kirish mumkin;
  - my.soliq.uz ga kirilmagan bo'lsa «aylanib» qolmaydi: 1C hujjatida IKPU bor bo'lsa kirish talab qilinmaydi, IKPU yo'q tovar bo'lsa buni aytadi;
  - fiskal modul chekni rad etsa, chek endi «sotilgan» deb belgilanmaydi — xatoni tuzatib qayta yuborish mumkin. Javob kelmagan bo'lsa «natija noaniq» deb ko'rsatiladi va qayta yuborishdan oldin so'raladi;
  - kodlar avval my.soliq.uz da tekshiriladi (u aniq javob bermasa — fiskal modulda); «Sotib bo'lmaydigan markirovkalar» ro'yxatiga faqat my.soliq.uz tasdiqlagan kod yoziladi.
- Sotish oynasi ish tugamasdan yopilganda va hali ochilmagan tabda ⟳ bosilganda chiqadigan «Kutilmagan xato» lar tuzatildi.

## 0.11.6

- **Yangilanish**: «GitHub so'rovlar limitiga yetildi» xatosi. GitHub API tokensiz bir IP manzildan soatiga 60 ta so'rovga ruxsat beradi, ofisda esa hamma kompyuter bitta IP dan chiqadi. Limit tugasa dastur endi API siz tekshiradi (github.com dagi so'nggi reliz sahifasi orqali) va yangilanishni odatdagidek yuklaydi.
- Markirovkali chek: bir «Подбор» da bir nechta tovar terish kodi qo'shildi, lekin hozircha o'chiq (1C da sinalgach yoqiladi) — tovarlar avvalgidek bittadan teriladi.

## 0.11.5

- Markirovkali chek, natsenka («Заполнить цены»): 1C narxlarni oyna yopilgach bir necha soniya kechikib qo'yadi — dastur erta tekshirib zaxira usulga o'tar va chek «Реализация jadvalida tanlangan katak topilmadi» deb to'xtab qolishi mumkin edi. Endi qatorlarda summa paydo bo'lishi kutiladi (10 soniyagacha), keyin hujjat qayta o'tkazilib jami 1C dan o'qiladi.

## 0.11.4

Markirovkali chek:

- **«Nechta chek»** maydoni («Maqsad summa» yonida): umumiy summa shuncha chekka har xil bo'linadi va cheklar ketma-ket teriladi — «▶ Avto boshlash» bir marta bosiladi. «Provesti qilish» o'chiq bo'lsa ham to'xtamaydi: har chek «Записать» qilinib yopiladi va keyingisiga o'tiladi.
- **«Bir tovardan, dona»** endi sukut bo'yicha bo'sh (cheklovsiz): son yozilsa shunga rioya qilinadi, yozilmasa summaga qarab qoldiqqacha olinadi.
- **«■ To'xtatish»**: bir marta — joriy tovar tugagach chek terilgani bilan yopiladi va o'tkaziladi, terilmagan summa «Maqsad summa» ga qaytadi; ikki marta — chekni yopmasdan darhol to'xtaydi (panel ham pauzaga olinadi). Qo'lda boshqarishda «✂ Chekni shu yerda yakunlash».
- **Bitta tugma**: «⟲ Boshiga qaytarish va inventarizatsiyani yangilash» (ikki tugma birlashtirildi).
- **Natsenka («Заполнить цены»)**: 1C rus tilida foizni «1,000» ko'rinishida yozadi — dastur o'qiy olmay har chekda ~35 soniya kutardi; tuzatildi. 1C «Всего» ni hujjat yozilmaguncha 0 ko'rsatgani uchun narx qo'yilmagan deb hisoblanardi — endi hujjat qayta o'tkazilib jami 1C dan o'qiladi. Oyna ochiq qolsa yopiladi.
- **Подбор**: «По остаткам расширенный коды маркировки» belgisi qo'yilmasa qayta bosiladi (ilgari tovar tashlab ketilardi). Har tovardan keyin jurnalga «⏱ Подбор · belgi · qidiruv · kodlar · o'tkazish» vaqtlari yoziladi.
- 1C sekin bo'lganda hujjat tabi orqaga o'tib qolsa, dastur uni o'zi oldinga chiqarib davom etadi.
- **«⛔ To'liq to'xtatish»** dan keyin panel «1C sahifasiga ulanmoqda…» da qotib qolmaydi (1C ning «Saytdan chiqilsinmi?» so'rovi o'zi tasdiqlanadi).

Markirovkasiz sotish: oyna ikki kartaga ajratildi («① Sozlamalar», «② Cheklar»); summa bilan cheklar soni, qatorlar bilan «bir tovardan» yonma-yon.

## 0.11.3

- **1C rus tilida ochiladi** (brauzer tili ru-RU): avval Windows tili inglizcha bo'lsa 1C en_US rejimida ochilib, sana «oy/kun/yil AM/PM» shaklida bo'lardi va inventarizatsiya sanasi buzilib yozilardi (2623-yil). Sana yozish/o'qish ikkala shaklni ham tushunadi (inventarizatsiya, dovernis, debitor). Yangilanishdan keyin 1C har bazada bir marta qayta kirishni so'raydi.
- **1C oynasiga moslashish**: oyna kichik, masshtab katta yoki yonda panel ochiq bo'lsa, 1C sahifasi kamida 1360×680 chizilib oynaga sig'diriladi (tugma va ustunlar yashirinmaydi); oyna o'lchami o'zgarsa qayta moslanadi.
- **Ochiq 1C hujjatini E-POS orqali sotish**: hamma tovar qatorlari va hamma markirovka kodlari o'qiladi (jadvallar aylantiriladi; avval faqat ko'ringan ~8 tasi). To'liq o'qilmagan bo'lsa ogohlantirish.
- E-POS oynasi: «reentrant call to SetCurrentCellAddressCore» xatosi tuzatildi. Kutilmagan xatolar «Continue/Quit» oynasi o'rniga jurnalga yoziladi.
- **Bitta nusxa**: Ishonch tray'da turganda qayta ishga tushirilsa, ikkinchi nusxa ochilmaydi — ishlab turgani ko'rsatiladi.
- Didox: kirish xatosida saqlangan parol o'chirilmaydi; firma Didox'da topilmasa aniq xabar. Kesh faqat imzolangan shartnomalar uchun. Firma nomi avval qavsdagi izoh bilan aniq taqqoslanadi.
- 4790 to'ldiruvchi v1.9.2: log va diagnostikani nusxalash ishlaydi, diagnostika Ishonch jurnaliga ham yoziladi.

## 0.11.2

- Solishtiruv o'rnatilmagan kompyuterlarda ham shartnoma Didox'dan olinadi: Didox paroli (barcha firmalar uchun bir xil) bir marta so'raladi va shu kompyuterda Windows hisobi bilan shifrlab (DPAPI) saqlanadi; firma sessiyalari ham saqlanadi (har safar qayta kirilmaydi). Parol noto'g'ri bo'lsa qayta so'raladi; tray menyusida «Didox parolini o'zgartirish».
- Firma STIRi Ishonch bazalar ro'yxatidan ham topiladi: qavs ichidagi izoh va tutuq belgisi farqi hisobga olinmaydi.

## 0.11.1

- Reliz Gemini kaliti bilan yig'iladi (GitHub secret `GEMINI_API_KEY`): shartnoma maqsadi shartnoma tilida aniqlanadi va 👁 oynasida manbasi sariq bilan belgilanadi.

## 0.11.0 — Main Ishonch (CRM): shartnoma to'ldirish va Бухгалтерия kuzatuvi

- Bosh sahifada **«Main Ishonch (shartnoma)»**: main.ishonchsale.uz alohida tabda (login/parolni brauzer bir marta saqlashni taklif qiladi).
- **«Шартнома яратиш»** ochilishi bilan firma Didox'idan shu hamkor bilan shartnoma qidiriladi (007 shartnoma va erkin shakl 000) va maydonlar to'ldiriladi: hamkor nomi, MFO (bank nomi bilan), hisob raqami, Didox ID, raqam, summa, sanalar, maqsad, PDF fayl. «Яратиш» va «tasdiqlayman» bosilmaydi.
- Bir nechta shartnoma bo'lsa ro'yxat; **👁** — shartnoma alohida oynada: maqsad olingan joy sariq va qizil ramkada, summa/sana/muddat/hisob/MFO o'z rangida; u yerdan «Shu shartnomani tanlash».
- Didox'da yo'q maydonlar shartnoma PDF idan **OCR** (Windows, rus tili) va shablon bilan olinadi; maqsad **Gemini** orqali shartnoma tilida (kalit relizda GitHub secret `GEMINI_API_KEY`). Natijalar keshlanadi — qayta so'rov yuborilmaydi (tugma bosilsa yangilanadi).
- **Бухгалтерия kuzatuvi**: har daqiqada «Масъул бўлим: Бухгалтерия» arizalari tekshiriladi; yangi yoki holati o'zgargan bo'lsa Windows bildirishnomasi («Main'dan yangi xabar — shartnomani ko'ring»), tab nomida son, sahifa tepasida ro'yxat; o'zgargan qatorlar holati yana o'zgarmaguncha qizil ramkada. Filtr o'zi «Бухгалтерияда» qilinadi.
- Main Ishonch tabi ochiq bo'lsa ✕ dasturni yopmaydi — tray'da ishlashda davom etadi (chiqish: tray menyusi → «Chiqish»).

## 0.10.3

- Ishonch kutilmaganda yopilsa, Solishtiruv jarayoni yetim qolmaydi: keyingi ochilishda eskisi o'chiriladi (bir ma'lumotlar papkasida ikkita nusxa ishlamasin).

## 0.10.2

- **Solishtiruv alohida o'rnatilmaydi.** Bo'lim birinchi ochilganda dastur Solishtiruv serveridan yuklanib `%APPDATA%\Ishonch\solishtiruv` ga qo'yiladi (bir marta, ~35 MB); keyingi versiyalarni Solishtiruv o'zi tab ichida «Yangilash» bilan yangilaydi. Buxgalterga alohida Solishtiruv.exe kerak emas.

## 0.10.1

- Solishtiruv tabi bir nechta o'rnatmadan **eng yangisini** tanlaydi (Programs, Ishonch yonida, Desktop\Solishtiruv); eski Solishtiruv `--embed` ni bilmasa oddiy veb rejimda yoqiladi.
- Bosh sahifadagi bo'limlar paneli past oynada pastga aylantiriladi.

## 0.10.0 — Solishtiruv bo'limi

Bosh sahifada **Solishtiruv (ombor va Didox)** tugmasi: o'rnatilgan `Solishtiruv.exe` ni `--embed` rejimida orqa fonda yoqadi va sahifasini shu tab ichida ko'rsatadi. Kirish va rollar (buxgalter / admin / bosh rahbar) Solishtiruv serveri tomonidan hal qilinadi. Tab yopilganda yoki dastur chiqqanda Solishtiruv jarayoni to'xtatiladi. Dastur topilmasa tab o'rnatish haqida xabar beradi (qidiruv: `SOLISHTIRUV_EXE`, `%LOCALAPPDATA%\Programs\Solishtiruv`, Ishonch.exe yonida, Desktop). Solishtiruv `--embed` bilan yig'ilgan versiyasi kerak.

## 0.9.1 — Debitor / kreditor
- Yangi yon panel «Debitor / kreditor»: davr tanlanadi, dastur 1C da «Оборотно-сальдовая ведомость» ni har safar o'zi sozlaydi (sozlamalar saqlanmaydi): guruhlash 4010, 4310, 6010, 6310; «Развернутое сальдо» — shu hisoblar subschyotsiz, faqat «Контрагенты» bo'yicha; «Дополнительные поля» — «В отдельных колонках».
- Natija panelda jadval (kontragent, Dt, Kt, qoldiq, debitor/kreditor) va «Excelga saqlash» — 1C ning o'z «Сохранить» oynasi orqali «baza Firma.xls» nomi bilan tanlangan papkaga.
- «Hamma bazalar»: bir nechta bazani belgilab, login ro'yxatdan tanlanadi va parol bir marta yoziladi; kirilgan har bir bazada hisobot tuziladi va baza nomli .xls ga saqlanadi (kira olmaganlari o'tkazib yuboriladi). Parol saqlanmaydi.
- E-POS: to'lov faqat karta (naqd tanlovi olib tashlandi).

## 0.11.8

- **Main CRM «Шартнома яратиш» oynasi o'zi yopilib qolmaydi**: filtr («Бухгалтерияда») va ro'yxatlarni bosish endi oyna ochilganini tekshiradi — bosish oynadan tashqariga tushadigan bo'lsa bekor qilinadi; kerakli variant topilmasa 2 martadan keyin to'xtaydi.
- **Oyna ochilganda o'zi to'ldirmaydi**: Didox'dan faqat yashil qatordagi «Didox'dan to'ldirish» tugmasi bosilganda olinadi.
- **Didox ID katagi**: yashil qatorda «Didox ID (ixtiyoriy)» katagi — ID (yoki didox.uz havolasi) yozilib tugma yoki Enter bosilsa, aynan o'sha shartnoma olinadi.
- **To'ldirish tezlashdi**: matn maydonlari va fayl bir zumda, sanalar va MFO kutish vaqtlari qisqartirilgan (≈1 soniya).
- Sahifada nima bo'layotgani jurnalga yoziladi («CRM sahifa: …») — boshqa xodimda xato bo'lsa sababini topish uchun.
## 0.12.0

- **Markirovkasiz sotish — qatorlarni tanlash o'zini tuzatadi**: chekda ortiqcha qator qolsa (masalan «jadvalda 21 ta, kerak 20»), jadval qayta o'qilib ortiqchasi o'chiriladi; qatorga o'tib bo'lmasa yoki tuzatib bo'lmasa, hujjat saqlanmasdan yopilib chek qaytadan quriladi (3 martagacha) — jarayon to'xtab qolmaydi.
- **Markirovkasiz sotish — kichik oynada inventarizatsiyani topadi**: «Добавить из документа» dagi tur ro'yxati sahifa-sahifa aylantiriladi (pastiga yetsa tepaga qaytadi); inventarizatsiyalar ro'yxatida kerakli sklad ekranda ko'rinmasa ro'yxat surib qidiriladi.
- **Markirovkali chek — natsenka qo'yilmaydi**: «Процент наценки» oynasiga kirilmaydi, paneldagi «Natsenka, %» katagi olib tashlandi; hujjat provesti qilinib ochiq qoladi, kirim natsenkasini foydalanuvchi o'zi qo'yadi.
- **Markirovkali chek paneli sarlavhasida «✕»**: panelni yopadi (jarayon ketayotgan bo'lsa avval to'xtatish so'raladi).
## 0.13.0

- **Markirovkali avto chek — ketma-ket terish**: tovarlar inventarizatsiya tartibida olinadi, chek maqsad summaga yetganda (yoki biroz oshganda) to'xtaydi; oxirgi tovardan faqat kerakli miqdor olinadi (48 mln + 3 mln = 51 mln). Keyingi chek oldingisi to'xtagan joydan davom etadi; kodlar yetmasa chek maqsadga yetguncha keyingi tovarlar qo'shiladi.
- **Reja sotib bo'lmaydigan donalarni hisobga olmaydi**: xato bazasidagi (soliq.uz da sotilgan, boshqa STIR, boshqa IKPU) kodlar qoldiqdan ayriladi.
- **Bitta chekda faqat bir turdagi tovar**: markirovkali chek Подбор da kodi chiqmagan tovarni «markirovkasiz» deb eslab qoladi va keyingi rejalarga kiritmaydi; markirovkasiz chek markirovkali tovarni (o'rganilgani yoki IKPU/nom bo'yicha: maishiy texnika, televizor, kompyuter, mebel) olmaydi. Telefonlar markirovkasiz.
- **To'xtab qolgan chek**: tovar terilgan bo'lsa — terilgani bilan yakunlanib provesti qilinadi (noaniq o'tkazish 1C hujjatidan tekshirib tasdiqlanadi), qolgan summa keyingi chekka qo'shiladi; terilmagan bo'lsa — bekor qilinadi (kodlar qaytariladi, hujjat saqlanmasdan yopiladi) va yangisi boshlanadi. Bo'sh chek provesti qilinmaydi. Panelda «⏭ Chekni bekor qilish».
- **«■ To'xtatish» chekni yakunlaydi** (ikkinchi bosish ham chekni tashlab ketmaydi); «⏸ Pauza» shu joyidan davom etadi.
- **1C «Эти коды уже использовались ранее»**: OK bosilib «Провести и закрыть» qayta bosiladi va keyingi chekka o'tiladi.
- **Yon panel ochiq bo'lsa 1C bir xil o'lchamda**: sahifa 1360 kenglikda chizilib oynaga sig'diriladi (masshtab qotadi) — hamma kompyuterda bir xil ishlaydi.
- **E-POS sotish oynasi qayta chizildi**: kartochkalar, Excel'dagidek jadval — bitta katakni Ctrl+C bilan nusxalash, o'ng tugma menyusi (qator, markirovka kodlari). 1C dagi IKPU markirovkaga mos kelmasa my.soliq.uz dagi IKPU olinadi.
- **Hujjat kodlari**: «Потребительская упаковка» bo'sh bo'lsa kodlar «Групповая»/«Транспортная упаковка» ustunidan o'qiladi; ogohlantirishlarda haqiqiy qator raqami (N).
- **Markirovkasiz sotish**: jadvalning eng oxirgi qatoriga o'tib bo'lmasligi tuzatildi; «Без НДС» katta-kichik harfga qaramay topiladi, ro'yxat ochilmasa tugma qayta bosiladi.
- **IKPU qidiruvi**: «Справочники» bo'limi ochilmasa uzoq kutmaydi (4 urinish), panel IKPU ni kod bo'yicha oladi.
## 0.14.0

- **Brauzerdagidek ko'rinish**: Chrome'dagidek tablar (yumaloq, ✕, «+» — Bosh sahifa, belgilar: 1C / soliq / Main Ishonch), o'rta tugma — yopish, g'ildirak — tablar orasida; manzil qatori yumaloq, orqaga / oldinga / yangilash tugmalari, masshtab o'ngda.
- **Klaviatura**: Ctrl+Tab / Ctrl+PageDown — keyingi tab, Ctrl+Shift+Tab / Ctrl+PageUp — oldingi, Ctrl+1…8 — tab raqami, Ctrl+9 — oxirgisi, Ctrl+W / Ctrl+F4 — yopish, Ctrl+T — Bosh sahifa, Ctrl+L / F6 — manzil qatori.
- **1C ga yangi kirilganda panel toza boshlanadi**: oldingi chek, reja va jurnal unutiladi; provesti qilinmagan chek qaytariladi (tovar qoldiqqa, kodlar ishlatilmaganga). Ombor, ishlatilgan kodlar va xato bazasi saqlanadi.
- **Yon panel yonida 1C ni moslash**: tab hali tayyor bo'lmasa ham qo'llanadi, panel ochiq ekan qayta tekshiriladi.
- **Markirovka kodlari**: chakana sotilmagan kod egasi boshqa STIR bo'lsa ham olinadi; 1C dagi IKPU bilan solishtirilmaydi (E-POS da my.soliq.uz bo'yicha to'g'rilanadi) — faqat bitta chek qatoridagi kodlar bir MXIK da; «topilmadi» bo'lsa sahifa qidiruvi bilan qayta tekshiriladi va doimiy xato bazasiga yozilmaydi; 1C nomenklaturasidan IKPU qidiruvi ishlatilmaydi.
- **Markirovkali chek tezroq**: tovarning kodlari soliq.uz da oldindan, parallel tekshiriladi (tovar boshiga ~18 s → ~12 s).
- **my.soliq.uz seansi tugasa**: kodlar tashlab ketilmaydi — panel pauza qilib qayta kirishni so'raydi, avto chek «Davom» ni kutadi.
- **To'xtab qolgan chek**: tovar terilgan bo'lsa terilgani bilan yakunlanib provesti qilinadi (noaniq o'tkazish 1C hujjatidan tekshiriladi), qolgan summa keyingi chekka qo'shiladi.
- **Markirovkasiz sotish**: jadval oxiridagi yarim ko'rinadigan qator o'qiladi, oxirgi qatorga Ctrl+End bilan o'tiladi, sichqoncha bilan o'tib bo'lmasa ↓ bilan; miqdor yozishda qator tartib bo'yicha topiladi; natsenka foizi 1C qabul qilmasa qayta yoziladi; xato bo'lsa chek qaytadan quriladi.
- **Markirovkasiz — inventarizatsiya tez tanlanadi**: shu ishda tanlangan hujjat (sana va raqami bilan) keyingi cheklarda qidirmasdan olinadi.
## 0.14.1

- **my.soliq.uz ga kirish — firma kaliti o'zi tanlanadi**: kirish sahifasida shu bazaning firma STIR i yozilgan ERI kalit kartochkasining «Kiriş» tugmasi o'zi bosiladi — E-IMZO parol oynasi chiqadi, parolni foydalanuvchi kiritadi (dastur parolga tegmaydi).
- **Markirovkali avto chek kirishni kutadi**: my.soliq.uz ga kirilmagan bo'lsa soliq tabi oldinga chiqadi, kalit tanlanadi va parol kiritilguncha (3 daqiqagacha) kutiladi; kirilgach 1C tabiga qaytib ish o'zi davom etadi. Ish o'rtasida seans tugasa ham shunday — chek kutib turadi va kirilgach «Davom» o'zi bosiladi.
- **Kodlar faqat bizning firmanikilari**: hali chakana sotilmagan kod faqat uning oldi-berdi tarixida shu firma (STIR) qatnashgan bo'lsa olinadi; boshqa firmalar orasidagi kodlar «bizning firmada bo'lmagan» deb tashlanadi.