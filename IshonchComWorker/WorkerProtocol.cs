using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

// Ishonch ↔ IshonchComWorker protokoli: har qatorda bitta JSON (stdin → so'rov, stdout → javob), UTF-8.
// Bu fayl worker (net48) va testdagi soxta worker (net10) da bir xil — protokol bir joyda.
// Ishonch tomoni: IshonchCore/OneC/Com/ComWorkerRunner.cs.
//
// So'rovlar: {"op":"connect","progId":"","dll":"C:\\…\\comcntr.dll","connection":"Srvr=…"} (dll bo'lsa — ro'yxatdan o'tmasdan) · {"op":"registers"} · {"op":"background","method":"Modul.Metod","text":"1C kodi","args":"{…}"} ·
//            {"op":"bgstart",…background kabi} → info: vazifa id · {"op":"bgpoll","text":"id"} → info: "active"/"done", items: yangi xabarlar · {"op":"bgcancel","text":"id"} ·
//            {"op":"query","text":"ВЫБРАТЬ…","params":[{"name":"Начало","type":"date","value":"2026-10-01T00:00:00"}]} · {"op":"quit"}
// Javob:     {"ok":true,"error":null,"info":"V83.COMConnector","items":[…],"columns":[…],"rows":[["s:…","n:12.5","d:…","b:1","z:"]]}

namespace Ishonch.ComWorker
{
    [DataContract]
    public sealed class WorkerParam
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "value")] public string Value { get; set; }
    }

    [DataContract]
    public sealed class WorkerRequest
    {
        [DataMember(Name = "op")] public string Op { get; set; }
        [DataMember(Name = "progId")] public string ProgId { get; set; }
        [DataMember(Name = "dll")] public string Dll { get; set; }
        [DataMember(Name = "connection")] public string Connection { get; set; }
        [DataMember(Name = "text")] public string Text { get; set; }
        [DataMember(Name = "params")] public WorkerParam[] Params { get; set; }
        /// <summary>«background»: fon vazifasi metodi (Modul.Metod).</summary>
        [DataMember(Name = "method")] public string Method { get; set; }
        /// <summary>«background»: kodga beriladigan parametrlar satri (odatda JSON).</summary>
        [DataMember(Name = "args")] public string Args { get; set; }
    }

    [DataContract]
    public sealed class WorkerResponse
    {
        [DataMember(Name = "ok")] public bool Ok { get; set; }
        [DataMember(Name = "error")] public string Error { get; set; }
        [DataMember(Name = "info")] public string Info { get; set; }
        [DataMember(Name = "items")] public string[] Items { get; set; }
        [DataMember(Name = "columns")] public string[] Columns { get; set; }
        [DataMember(Name = "rows")] public List<string[]> Rows { get; set; }
    }

    /// <summary>1C bilan haqiqiy ish (COM) — yoki testda soxtasi.</summary>
    public interface IWorkerBackend
    {
        /// <summary>Ulanadi; qaysi COM komponent (ProgID) ishlatilganini qaytaradi.</summary>
        string Connect(string progId, string dll, string connection);
        string[] AccountingRegisters();
        void Query(string text, WorkerParam[] parameters, out string[] columns, out List<string[]> rows);
        /// <summary>1C kodini server fon vazifasida bajaradi; javob — vazifa xabarlari (oxirida «STATE: …», xato bo'lsa «ERROR: …»).</summary>
        string[] Background(string method, string code, string args);
        /// <summary>Fon vazifasini boshlaydi (kutmaydi); vazifa id sini qaytaradi.</summary>
        string BackgroundStart(string method, string code, string args);
        /// <summary>~1 s kutadi; yangi xabarlar (tugagan bo'lsa xato «ERROR: …») va vazifa hali ishlayaptimi.</summary>
        string[] BackgroundPoll(string id, out bool active);
        void BackgroundCancel(string id);
    }

    public static class WorkerLoop
    {
        /// <summary>So'rovlarni o'qib, javob yozadi. «quit» yoki kirish tugaganda chiqadi.</summary>
        public static int Run(TextReader input, TextWriter output, IWorkerBackend backend)
        {
            RunSession(input, output, backend);
            return 0;
        }

        /// <summary>Bitta mijoz bilan ish: «quit» bo'lsa true, kirish tugasa (mijoz uzildi) false.</summary>
        public static bool RunSession(TextReader input, TextWriter output, IWorkerBackend backend)
        {
            var reqSer = new DataContractJsonSerializer(typeof(WorkerRequest));
            var resSer = new DataContractJsonSerializer(typeof(WorkerResponse));
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                WorkerResponse res;
                var quit = false;
                try
                {
                    WorkerRequest req;
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(line)))
                        req = (WorkerRequest)reqSer.ReadObject(ms);
                    switch (req.Op)
                    {
                        case "connect":
                            res = new WorkerResponse { Ok = true, Info = backend.Connect(req.ProgId, req.Dll, req.Connection) };
                            break;
                        case "registers":
                            res = new WorkerResponse { Ok = true, Items = backend.AccountingRegisters() };
                            break;
                        case "query":
                            backend.Query(req.Text ?? "", req.Params ?? new WorkerParam[0], out var cols, out var rows);
                            res = new WorkerResponse { Ok = true, Columns = cols, Rows = rows };
                            break;
                        case "background":
                            res = new WorkerResponse { Ok = true, Items = backend.Background(req.Method ?? "", req.Text ?? "", req.Args ?? "") };
                            break;
                        case "bgstart":
                            res = new WorkerResponse { Ok = true, Info = backend.BackgroundStart(req.Method ?? "", req.Text ?? "", req.Args ?? "") };
                            break;
                        case "bgpoll":
                            var msgs = backend.BackgroundPoll(req.Text ?? "", out var active);
                            res = new WorkerResponse { Ok = true, Info = active ? "active" : "done", Items = msgs };
                            break;
                        case "bgcancel":
                            backend.BackgroundCancel(req.Text ?? "");
                            res = new WorkerResponse { Ok = true };
                            break;
                        case "ping":
                            res = new WorkerResponse { Ok = true, Info = (IntPtr.Size * 8).ToString(CultureInfo.InvariantCulture) + "-bit" };
                            break;
                        case "quit":
                            res = new WorkerResponse { Ok = true };
                            quit = true;
                            break;
                        default:
                            res = new WorkerResponse { Ok = false, Error = "Noma'lum buyruq: " + req.Op };
                            break;
                    }
                }
                catch (Exception e)
                {
                    res = new WorkerResponse { Ok = false, Error = Describe(e) };
                }
                using (var ms = new MemoryStream())
                {
                    resSer.WriteObject(ms, res);
                    try
                    {
                        output.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
                        output.Flush();
                    }
                    catch (IOException)
                    {
                        return false; // mijoz uzildi (kanal yopildi)
                    }
                }
                if (quit) return true;
            }
            return false;
        }

        /// <summary>Ichki (COM/reflection) xatoning asl matni — 1C xabari odatda InnerException da.</summary>
        public static string Describe(Exception e)
        {
            while (e is System.Reflection.TargetInvocationException && e.InnerException != null) e = e.InnerException;
            var hr = e.HResult;
            var text = (e.Message ?? "").Trim();
            if (hr == unchecked((int)0x80040154) || hr == unchecked((int)0x800401F3) || hr == unchecked((int)0x8002801D))
                text = (text.StartsWith("CLASS_NOT_REGISTERED", StringComparison.Ordinal) || text.StartsWith("WRONG_BITNESS", StringComparison.Ordinal) ? "" : "CLASS_NOT_REGISTERED: ") + text;
            // HRESULT oxirida — Ishonch tomonida xato turini aniqlash uchun (IshonchCore/OneC/Com/ComErrors.cs)
            if (hr != 0 && hr != unchecked((int)0x80131500)) text += " [hr=0x" + hr.ToString("X8") + "]";
            return text;
        }
    }

    /// <summary>Qiymatni turi bilan matnga: s: matn, n: son (invariant), d: sana, b: mantiqiy, z: bo'sh.</summary>
    public static class ValueCodec
    {
        public static string Encode(object value, Func<object, string> presentation)
        {
            switch (value)
            {
                case null: return "z:";
                case DBNull _: return "z:";
                case string s: return "s:" + s;
                case bool b: return b ? "b:1" : "b:0";
                case DateTime d: return "d:" + d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                case decimal m: return "n:" + m.ToString(CultureInfo.InvariantCulture);
                case double x: return "n:" + ((decimal)x).ToString(CultureInfo.InvariantCulture);
                case float f: return "n:" + ((decimal)f).ToString(CultureInfo.InvariantCulture);
                case int i: return "n:" + i.ToString(CultureInfo.InvariantCulture);
                case long l: return "n:" + l.ToString(CultureInfo.InvariantCulture);
                case short sh: return "n:" + sh.ToString(CultureInfo.InvariantCulture);
                case byte by: return "n:" + by.ToString(CultureInfo.InvariantCulture);
                default: return "s:" + (presentation?.Invoke(value) ?? Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        /// <summary>So'rov parametri: date → DateTime, number → decimal, qolgani — matn.</summary>
        public static object Decode(WorkerParam p)
        {
            switch (p.Type)
            {
                case "date": return DateTime.ParseExact(p.Value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                case "number": return decimal.Parse(p.Value, CultureInfo.InvariantCulture);
                default: return p.Value ?? "";
            }
        }
    }
}
