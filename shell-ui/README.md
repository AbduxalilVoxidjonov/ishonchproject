# Ishonch — yangi interfeys (shell-ui)

Bosh sahifa: chap menyu (Bazalar, Savdo va markirovka, Hisob-kitob, Soliq, Ilovalar, Yordam), bazalar jadvali,
Ctrl+K qidiruv, yorug'/qorong'i rejim. React + TypeScript + Tailwind, Vite bilan yig'iladi.

Ishonch.exe ichida WebView2 da ochiladi (`IshonchDesktop/Shell/ShellHost.cs`). 1C tablari, markirovka/E-POS
avtomatikasi va o'ng paneldagi bo'limlar o'zgarmagan: interfeys faqat MainForm dagi mavjud `Open…` metodlarini chaqiradi.

## Ishlab chiqish

```bash
npm install
npm run dev        # http://localhost:5180 — sinov rejimi: soxta bazalar, amallar faqat xabar chiqaradi
npm test           # qidiruv/saralash mantig'i
npm run build      # natija: ../IshonchDesktop/Shell/wwwroot (exe ichiga joylanadi)
```

`npm run build` dan keyin `wwwroot` ni ham commit qiling: Windows da Node'siz yig'ganda ham interfeys exe ga tushadi.
Relizda GitHub Actions uni baribir qaytadan yig'adi.

## C# bilan aloqa

`src/lib/bridge.ts` ↔ `IshonchDesktop/Shell/ShellProtocol.cs`. So'rov `{id, method, args}`, javob `{id, ok, result|error}`,
C# hodisalari `{event, data}` (`state.changed`, `update.status`, `base.selected`, `notice`).

Yangi amal qo'shish:
1. `src/lib/types.ts` dagi `BaseAction` / `AppTarget` / `HelpAction` ga nom qo'shing.
2. `ShellProtocol.cs` dagi mos ro'yxatga xuddi shu nomni qo'shing (ShellTests ikkalasi bir xilligini tekshiradi).
3. `ShellHost.OpenForBase` / `OpenApp` da uni MainForm dagi metodga ulang.
4. `src/lib/actions.ts` ga karta (sarlavha, tavsif, belgi, bo'lim) qo'shing.

Testlar: `dotnet run --project IshonchDesktop/tests/ShellTests` (Windows shart emas).
