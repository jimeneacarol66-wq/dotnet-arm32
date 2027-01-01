using System;
using System.IO;

namespace Arm32Xref
{
    // Temporary breadcrumbs: the last lines before a native crash show which class was asked for.
    public static class Trace
    {
        private const string Path = "/storage/emulated/0/BepInEx_Android/arm32-trace.txt";
        private static readonly object Gate = new object();

        private static void Write(string line)
        {
            try { lock (Gate) File.AppendAllText(Path, DateTime.Now.ToString("HH:mm:ss.fff ") + line + "\n"); }
            catch { }
        }

        public static IntPtr ClassArg(IntPtr klass)
        {
            Write($"class_get_type(0x{(uint)klass.ToInt64():x8})");
            if (klass == IntPtr.Zero) Write("NULL CLASS from:\n" + Environment.StackTrace);
            return klass;
        }

        public static IntPtr ClassResult(IntPtr result, string ns, string name)
        {
            Write($"GetIl2CppClass {ns}.{name} = 0x{(uint)result.ToInt64():x8}");
            if (result == IntPtr.Zero) Write("NOT FOUND from:\n" + Environment.StackTrace);
            return result;
        }
    }
}
