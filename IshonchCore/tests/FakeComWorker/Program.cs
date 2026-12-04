using System;
using System.Collections.Generic;
using System.Threading;
using Ishonch.ComWorker;

// FAKE_MODE: ok (odatiy) · notregistered (komponent yo'q) · hang (so'rovda qotib qoladi) · loginfail (1C xatosi)
//            failonce (FAKE_MARKER fayli yo'q bo'lsa — yaratadi va ulanishda xato beradi; keyingi jarayon ulanadi)
//            directonly (ProgID ro'yxatdan o'tmagan, DLL yo'li bilan ulanadi) · needversion (faqat 8.3.24 DLL bilan ulanadi)
var mode = Environment.GetEnvironmentVariable("FAKE_MODE") ?? "ok";
// Haqiqiy worker (IshonchComWorker) kabi: oqimlar to'g'ridan-to'g'ri UTF-8 — konsol kod sahifasi (866, 437…) kirill
// matnlarni (login, registr nomlari, 1C xatolari) buzmasin
var utf8 = new System.Text.UTF8Encoding(false);
var input = new System.IO.StreamReader(Console.OpenStandardInput(), utf8);
var output = new System.IO.StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
return WorkerLoop.Run(input, output, new FakeBackend(mode));

sealed class FakeBackend(string mode) : IWorkerBackend
{
    public string Connect(string progId, string dll, string connection)
    {
        if (mode == "directonly" && string.IsNullOrEmpty(dll)) throw new System.Runtime.InteropServices.COMException("Класс не зарегистрирован", unchecked((int)0x80040154));
        if (mode == "needversion" && !(dll ?? "").Contains("8.3.24"))
            throw new InvalidOperationException("Версия клиента 8.3.22.1709 не соответствует версии сервера. Используйте версию 8.3.24.1500");
        if (mode == "notregistered") throw new System.Runtime.InteropServices.COMException("Класс не зарегистрирован", unchecked((int)0x80040154));
        if (mode == "loginfail") throw new InvalidOperationException("Идентификация пользователя не выполнена");
        if (mode == "licenseonce")
        {
            var marker = Environment.GetEnvironmentVariable("FAKE_MARKER");
            if (!System.IO.File.Exists(marker)) { System.IO.File.WriteAllText(marker, "1"); throw new InvalidOperationException("Не обнаружено свободной лицензии!"); }
        }
        if (mode == "failonce")
        {
            var marker = Environment.GetEnvironmentVariable("FAKE_MARKER");
            if (!System.IO.File.Exists(marker)) { System.IO.File.WriteAllText(marker, "1"); throw new InvalidOperationException("Сервер 1С:Предприятия не обнаружен"); }
        }
        if (!connection.Contains("Usr=\"Админ\"")) throw new InvalidOperationException("login kelmadi: " + connection);
        return string.IsNullOrEmpty(dll) ? "V83.COMConnector (fake)" : "direct (fake): " + dll;
    }

    public string[] AccountingRegisters() => ["Хозрасчетный"];
    public string[] Background(string method, string code, string args) => ["bg:" + method + ":" + args, "STATE: Задание выполнено"];
    public string BackgroundStart(string method, string code, string args) => "job1";
    public string[] BackgroundPoll(string id, out bool active) { active = false; return ["bg:" + id]; }
    public void BackgroundCancel(string id) { }

    public void Query(string text, WorkerParam[] parameters, out string[] columns, out List<string[]> rows)
    {
        if (mode == "hang") Thread.Sleep(Timeout.Infinite);
        columns = ["Код", "Сумма", "Дата", "Флаг", "Пусто", "Ссылка", "Параметр"];
        rows =
        [
            [ValueCodec.Encode("4010", null), ValueCodec.Encode(1234.5m, null), ValueCodec.Encode(new DateTime(2026, 10, 1), null),
             ValueCodec.Encode(true, null), ValueCodec.Encode(DBNull.Value, null), ValueCodec.Encode(new object(), _ => "Ishonch Savdo"),
             ValueCodec.Encode(ValueCodec.Decode(parameters[0]), null)],
        ];
    }
}
