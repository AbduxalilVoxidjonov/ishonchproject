using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ishonch.ComWorker
{
    /// <summary>
    /// 1C «V8x.COMConnector» orqali ulanish (kech bog'lanish — IDispatch). 1C obyektlarining inglizcha nomlari ishlatiladi:
    /// Connect, NewObject("Query"), Text, SetParameter, Execute, Unload, Columns, Count, Get, Metadata.AccountingRegisters, String.
    /// Faqat O'QIYDI: so'rov tili SELECT dan boshqa narsani bajarmaydi.
    /// </summary>
    public sealed class ComBackend : IWorkerBackend
    {
        static readonly string[] ProgIds = { "V83.COMConnector", "V85.COMConnector", "V82.COMConnector" };
        object connection;

        public string Connect(string progId, string dll, string connectionString)
        {
            var bits = " (" + (IntPtr.Size * 8) + "-bit)";
            // To'g'ridan-to'g'ri DLL: ro'yxatdan o'tish shart emas
            if (!string.IsNullOrEmpty(dll))
            {
                var connector = ComDirect.Create(dll);
                connection = Call(connector, "Connect", connectionString);
                return "comcntr.dll to'g'ridan-to'g'ri" + bits + ": " + dll;
            }

            var ids = string.IsNullOrEmpty(progId) ? ProgIds : new[] { progId };
            Exception last = null;
            foreach (var id in ids)
            {
                var type = Type.GetTypeFromProgID(id, false);
                if (type == null) continue;
                try
                {
                    var connector = Activator.CreateInstance(type);
                    connection = Call(connector, "Connect", connectionString);
                    return id + bits;
                }
                catch (Exception e)
                {
                    last = e;
                    // Komponent bor, lekin ulanishda xato (login, server) — boshqa versiyani sinash befoyda
                    var inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                    if (inner.HResult != unchecked((int)0x80040154)) throw;
                }
            }
            if (last != null) throw last;
            throw new COMException("CLASS_NOT_REGISTERED: 1C COM komponenti (V83.COMConnector) bu bitlikda" + bits + " ro'yxatdan o'tmagan.",
                unchecked((int)0x80040154));
        }

        object Conn => connection ?? throw new InvalidOperationException("1C ga ulanilmagan.");

        public string[] AccountingRegisters()
        {
            var registers = Get(Get(Conn, "Metadata"), "AccountingRegisters");
            var n = Convert.ToInt32(Call(registers, "Count"));
            var list = new string[n];
            for (var i = 0; i < n; i++) list[i] = Convert.ToString(Get(Call(registers, "Get", i), "Name"));
            return list;
        }

        public void Query(string text, WorkerParam[] parameters, out string[] columns, out List<string[]> rows)
        {
            var trimmed = text.TrimStart();
            if (!(trimmed.StartsWith("ВЫБРАТЬ", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Faqat ВЫБРАТЬ/SELECT so'rovlari ruxsat etilgan.");

            var query = Call(Conn, "NewObject", "Query");
            Set(query, "Text", text);
            foreach (var p in parameters) Call(query, "SetParameter", p.Name, ValueCodec.Decode(p));
            var table = Call(Call(query, "Execute"), "Unload");

            var cols = Get(table, "Columns");
            var colCount = Convert.ToInt32(Call(cols, "Count"));
            columns = new string[colCount];
            for (var j = 0; j < colCount; j++) columns[j] = Convert.ToString(Get(Call(cols, "Get", j), "Name"));

            var count = Convert.ToInt32(Call(table, "Count"));
            rows = new List<string[]>(count);
            for (var i = 0; i < count; i++)
            {
                var row = Call(table, "Get", i);
                var values = new string[colCount];
                for (var j = 0; j < colCount; j++)
                    values[j] = ValueCodec.Encode(Call(row, "Get", j), v => Convert.ToString(Call(Conn, "String", v)));
                rows.Add(values);
                if (Marshal.IsComObject(row)) Marshal.ReleaseComObject(row);
            }
        }

        static int Count(object coll) => Convert.ToInt32(Call(coll, "Count"));
        string Str(object v) => Convert.ToString(Call(Conn, "String", v));

        /// <summary>
        /// 1C kodini server fon vazifasida bajaradi: `method` (masalan «ОбщегоНазначения.ВыполнитьВБезопасномРежиме») kodni va
        /// parametrlar satrini oladi. Hujjat yozish shu yo'l bilan: tashqi ulanishda kompilyatsiya qilinmaydigan umumiy modullar
        /// (obuna ishlovchilari) fon vazifasida — server sessiyasida — bor. Javob — fon vazifasining xabarlari (Сообщить),
        /// oxirida «STATE: …» va xato bo'lsa «ERROR: …».
        /// </summary>
        public string[] Background(string method, string code, string parameters)
        {
            var args = Call(Conn, "NewObject", "Массив");
            Call(args, "Добавить", code);
            Call(args, "Добавить", parameters);
            var job = Call(Get(Conn, "ФоновыеЗадания"), "Выполнить", method, args, "", "Ishonch");
            try { Call(job, "ОжидатьЗавершенияВыполнения", 3600); } catch { }
            var refreshed = Call(Get(Conn, "ФоновыеЗадания"), "НайтиПоУникальномуИдентификатору", Get(job, "УникальныйИдентификатор"));
            var list = new List<string>();
            try
            {
                var msgs = Call(refreshed, "ПолучитьСообщенияПользователю", true);
                for (var i = 0; i < Count(msgs); i++) list.Add(Convert.ToString(Get(Call(msgs, "Get", i), "Текст")));
            }
            catch { }
            list.Add("STATE: " + Str(Get(refreshed, "Состояние")));
            try
            {
                var err = Get(refreshed, "ИнформацияОбОшибке");
                if (err != null) list.Add("ERROR: " + Str(Call(Conn, "ПодробноеПредставлениеОшибки", err)));
            }
            catch { }
            return list.ToArray();
        }

        static object Call(object target, string method, params object[] args) =>
            target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args);

        static object Get(object target, string property) =>
            target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null);

        static void Set(object target, string property, object value) =>
            target.GetType().InvokeMember(property, BindingFlags.SetProperty, null, target, new[] { value });
    }
}
