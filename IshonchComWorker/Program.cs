using System;
using System.IO;
using System.Text;

namespace Ishonch.ComWorker
{
    internal static class Program
    {
        /// <summary>1C COM STA ipda yaxshiroq ishlaydi.</summary>
        [STAThread]
        private static int Main()
        {
            // Console.InputEncoding/OutputEncoding o'rnatilmaydi: worker konsolsiz (CreateNoWindow) ishlaydi va
            // .NET Framework da SetConsoleCP xato beradi. Oqimlar to'g'ridan-to'g'ri UTF-8 bilan o'qiladi/yoziladi.
            var utf8 = new UTF8Encoding(false);
            var input = new StreamReader(Console.OpenStandardInput(), utf8);
            var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
            return WorkerLoop.Run(input, output, new ComBackend());
        }
    }
}
