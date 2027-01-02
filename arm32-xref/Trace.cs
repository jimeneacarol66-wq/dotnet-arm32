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
                    // keep the newest lines: at the limit the file moves to .prev and a new one starts
                    if (lines++ >= 100000 && writer != null)
                    {
                        writer.Dispose();
                        writer = null;
                        File.Move(Path, Path.Replace(".txt", ".prev.txt"), true);
                        lines = 1;
                    }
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

        private static int invokes;

        // first argument of runtime_invoke, and who is asking
        public static void Params(IntPtr param)
        {
            if (invokes++ >= 20) return;
            if (param != IntPtr.Zero)
            {
                IntPtr slot = System.Runtime.InteropServices.Marshal.ReadIntPtr(param);
                Write($"    params = 0x{(uint)param.ToInt64():x8} params[0] = 0x{(uint)slot.ToInt64():x8}");
                if ((uint)slot.ToInt64() > 0xffff)
                    Write($"    *params[0] = 0x{(uint)System.Runtime.InteropServices.Marshal.ReadInt32(slot):x8}");
            }
            Write("CALLED from:\n" + Environment.StackTrace);
            if (param != IntPtr.Zero && Environment.StackTrace.Contains("internal_from_handle")) Probe(System.Runtime.InteropServices.Marshal.ReadIntPtr(System.Runtime.InteropServices.Marshal.ReadIntPtr(param)));
        }

        [System.Runtime.InteropServices.DllImport("libil2cpp.so")]
        private static extern IntPtr il2cpp_class_from_type(IntPtr type);

        private static int lookups;

        private static string Describe(IntPtr type)
        {
            uint data = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(type));
            uint bits = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(type, 4));
            return $"type 0x{(uint)type.ToInt64():x8} data=0x{data:x8} kind=0x{(bits >> 16) & 0xff:x2}";
        }

        // If the value looks like a pointer to a Type, show it and ask the game for its class
        private static void Probe(IntPtr type)
        {
            if (invokes > 1 || (uint)type.ToInt64() <= 0xffff) return;
            try
            {
                Write("PROBE " + Describe(type));
                Write($"PROBE class_from_type = 0x{(uint)il2cpp_class_from_type(type).ToInt64():x8}");
            }
            catch (Exception e) { Write("PROBE failed: " + e.Message); }
        }

        // result of Il2CppInterop's Class::FromIl2CppType hook: the first few calls, and every injected type
        public static IntPtr FromType(IntPtr result, IntPtr type)
        {
            bool injected = System.Runtime.InteropServices.Marshal.ReadInt32(type) is < 0 and > -0x10000;
            if (lookups++ < 3 || injected) Write($"HOOK {Describe(type)} -> 0x{(uint)result.ToInt64():x8}");
            return result;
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
