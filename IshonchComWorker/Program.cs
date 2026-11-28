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
            var utf8 = new UTF8Encoding(false);
            Console.InputEncoding = utf8;
            Console.OutputEncoding = utf8;
            var input = new StreamReader(Console.OpenStandardInput(), utf8);
            var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false };
            return WorkerLoop.Run(input, output, new ComBackend());
        }
    }
}
