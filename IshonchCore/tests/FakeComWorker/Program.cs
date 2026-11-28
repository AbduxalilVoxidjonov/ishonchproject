using System;
using System.Collections.Generic;
using System.Threading;
using Ishonch.ComWorker;

// FAKE_MODE: ok (odatiy) · notregistered (komponent yo'q) · hang (so'rovda qotib qoladi) · loginfail (1C xatosi)
var mode = Environment.GetEnvironmentVariable("FAKE_MODE") ?? "ok";
return WorkerLoop.Run(Console.In, Console.Out, new FakeBackend(mode));

sealed class FakeBackend(string mode) : IWorkerBackend
{
    public string Connect(string progId, string connection)
    {
        if (mode == "notregistered") throw new System.Runtime.InteropServices.COMException("Класс не зарегистрирован", unchecked((int)0x80040154));
        if (mode == "loginfail") throw new InvalidOperationException("Идентификация пользователя не выполнена");
        if (!connection.Contains("Usr=\"Админ\"")) throw new InvalidOperationException("login kelmadi: " + connection);
        return "V83.COMConnector (fake)";
    }

    public string[] AccountingRegisters() => ["Хозрасчетный"];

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
