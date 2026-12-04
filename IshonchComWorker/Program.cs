using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Ishonch.ComWorker
{
    internal static class Program
    {
        /// <summary>1C COM STA ipda yaxshiroq ishlaydi.</summary>
        [STAThread]
        private static int Main(string[] args)
        {
            // Console.InputEncoding/OutputEncoding o'rnatilmaydi: worker konsolsiz (CreateNoWindow) ishlaydi va
            // .NET Framework da SetConsoleCP xato beradi. Oqimlar to'g'ridan-to'g'ri UTF-8 bilan o'qiladi/yoziladi.
            var utf8 = new UTF8Encoding(false);
            var pipe = Arg(args, "--pipe");
            if (pipe != null) return ServePipe(pipe, TimeSpan.FromMinutes(int.TryParse(Arg(args, "--idle"), out var m) && m > 0 ? m : 60), utf8);
            var input = new StreamReader(Console.OpenStandardInput(), utf8);
            var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
            return WorkerLoop.Run(input, output, new ComBackend());
        }

        static string Arg(string[] args, string name)
        {
            for (var i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        /// <summary>
        /// Saqlanadigan rejim: 1C ulanishi jarayon bilan birga yashaydi, Ishonch nomli kanal (named pipe) orqali ulanadi.
        /// Ishonch yopilsa — kanal bo'shaydi, ulanish qoladi; keyingi Ishonch darhol ulanadi (1C ga qayta ulanish 2–3 daqiqa emas).
        /// `idle` davomida hech kim ulanmasa — chiqadi (1C litsenziyasi bo'shaydi). Kanalga faqat shu Windows foydalanuvchisi, faqat shu kompyuterdan.
        /// </summary>
        static int ServePipe(string name, TimeSpan idle, Encoding utf8)
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            var backend = new ComBackend();
            var last = DateTime.UtcNow;
            while (true)
            {
                NamedPipeServerStream server;
                try
                {
                    server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                }
                catch (IOException)
                {
                    return 3; // shu nomli kanal band — boshqa worker ishlayapti
                }
                using (server)
                {
                    var wait = server.BeginWaitForConnection(null, null);
                    var left = idle - (DateTime.UtcNow - last);
                    if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                    if (!wait.AsyncWaitHandle.WaitOne(left)) return 0; // uzoq ishlatilmadi
                    server.EndWaitForConnection(wait);
                    var quit = WorkerLoop.RunSession(new StreamReader(server, utf8), new StreamWriter(server, utf8) { AutoFlush = false }, backend);
                    last = DateTime.UtcNow;
                    if (quit) return 0;
                }
            }
        }
    }
}
