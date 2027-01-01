using System;
using System.IO;

namespace Arm32Xref
{
    // Temporary breadcrumbs: the last lines before a native crash show which call caused it.
    public static class Trace
    {
        private const string Path = "/storage/emulated/0/BepInEx_Android/arm32-trace.txt";
        private static readonly object Gate = new object();
        private static StreamWriter writer;
        private static int lines;

        private static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    if (lines++ > 200000) return;
                    writer ??= new StreamWriter(Path, false) { AutoFlush = true };
                    writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} t{Environment.CurrentManagedThreadId} {line}");
                }
            }
            catch { }
        }

        public static void Call(string function) => Write("> " + function);

        public static IntPtr Arg(IntPtr value, string name)
        {
            uint v = (uint)value.ToInt64();
            Write($"    {name} = 0x{v:x8}");
            if (v <= 0x100 && (name == "klass" || name == "type")) Write("BAD POINTER from:\n" + Environment.StackTrace);
            return value;
        }

        public static IntPtr Ret(IntPtr value, string function)
        {
            Write($"< {function} = 0x{(uint)value.ToInt64():x8}");
            return value;
        }

        public static IntPtr ClassResult(IntPtr result, string ns, string name)
        {
            Write($"GetIl2CppClass {ns}.{name} = 0x{(uint)result.ToInt64():x8}");
            if (result == IntPtr.Zero) Write("NOT FOUND from:\n" + Environment.StackTrace);
            return result;
        }
    }
}
