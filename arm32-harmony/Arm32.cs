// 32-bit ARM support that MonoMod.Core lacks. MonoMod.Core.dll is patched to call into this.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using MonoMod.Core.Platforms;
using MonoMod.Core.Utils;
using MonoMod.Utils;

namespace Arm32Harmony
{
    public static class Arm32
    {
        public static bool IsArm => PlatformDetection.Architecture == ArchitectureKind.Arm;

        public static IArchitecture CreateArchitecture(ISystem system) => new Arm32Arch(system);

        // .NET on Android arm32 is softfp: everything goes through r0-r3 and the stack
        public static Abi DefaultAbi() => new(
            new[] { SpecialArgumentKind.ThisPointer, SpecialArgumentKind.ReturnBuffer,
                    SpecialArgumentKind.GenericContext, SpecialArgumentKind.UserArguments },
            Classify, false);

        public static TypeClassification Classify(Type type, bool isReturn)
        {
            // structs are passed by value; only a returned struct over 4 bytes needs a hidden buffer
            if (!isReturn || type.IsPrimitive || type.IsEnum) return TypeClassification.InRegister;
            return type.GetManagedSize() <= 4 ? TypeClassification.InRegister : TypeClassification.ByReference;
        }

        // an address without the Thumb bit, for reading and writing code
        public static IntPtr Code(IntPtr address) => IsArm ? (IntPtr)(int)((uint)address & ~1u) : address;

        [DllImport("libc", EntryPoint = "syscall")]
        private static extern int Syscall(int number, IntPtr start, IntPtr end, int flags);

        // the CPU does not see new instructions until its caches are told
        public static void Flush(IntPtr address, int length)
        {
            if (!IsArm || length <= 0) return;
            IntPtr start = Code(address);
            Syscall(0x0f0002 /* cacheflush */, start, start + length, 0);
        }

        // Odd means Thumb. .NET also hands out even addresses of Thumb code (from its JIT),
        // so only an even address inside a native library is treated as ARM.
        internal static bool IsThumb(IntPtr address)
        {
            uint a = (uint)address;
            if ((a & 1) != 0) return true;
            try
            {
                foreach (string line in File.ReadLines("/proc/self/maps"))
                {
                    int dash = line.IndexOf('-'), space = line.IndexOf(' ');
                    if (a >= Convert.ToUInt64(line[..dash], 16) && a < Convert.ToUInt64(line[(dash + 1)..space], 16))
                        return !line.EndsWith(".so", StringComparison.Ordinal);
                }
            }
            catch (IOException) { }
            return true;
        }

        // .NET 10's precode stubs for arm (vm/arm/thunktemplates.S); each reads its data 4096 bytes ahead
        private static readonly byte[] StubPrecode = { 0xDF, 0xF8, 0xFC, 0xCF, 0xDF, 0xF8, 0xFC, 0xFF };
        private static readonly byte[] FixupPrecode =
            { 0xDF, 0xF8, 0xFC, 0xFF, 0xBF, 0xF3, 0x5F, 0x8F, 0xDF, 0xF8, 0xF8, 0xCF, 0xDF, 0xF8, 0xF8, 0xFF };
        private static readonly byte[] CallCounting =
            { 0x01, 0xB4, 0xDF, 0xF8, 0xFC, 0xCF, 0xBC, 0xF8, 0x00, 0x00, 0x01, 0x38 };

        public enum Stub { None, Precode, Fixup, CallCounting }

        public static Stub Identify(ReadOnlySpan<byte> code) =>
            code.StartsWith(StubPrecode) ? Stub.Precode :
            code.StartsWith(FixupPrecode) ? Stub.Fixup :
            code.StartsWith(CallCounting) ? Stub.CallCounting : Stub.None;

        // follow .NET's stubs from a method's entry point to its compiled code
        public static unsafe IntPtr GetNativeMethodBody(PlatformTriple triple, MethodBase method)
        {
            IntPtr entry = triple.Runtime.GetMethodEntryPoint(method);
            bool compiled = false;
            for (int step = 0; step < 32; step++)
            {
                IntPtr code = Code(entry);
                int readable = (int)Math.Min(16, (long)triple.System.GetSizeOfReadableMemory(code, 16));
                if (readable < 8) return entry;

                switch (Identify(new ReadOnlySpan<byte>((void*)code, readable)))
                {
                    case Stub.Precode:
                    case Stub.CallCounting:
                        entry = Marshal.ReadIntPtr(code + 4096 + 4);
                        break;
                    case Stub.Fixup:
                        IntPtr target = Marshal.ReadIntPtr(code + 4096);
                        if (Code(target) == code + 4) // still points back into itself: not compiled yet
                        {
                            if (compiled) throw new InvalidOperationException($"{method} did not compile");
                            triple.Compile(method);
                            compiled = true;
                            entry = triple.Runtime.GetMethodEntryPoint(method);
                        }
                        else entry = target;
                        break;
                    default:
                        return entry;
                }
            }
            throw new InvalidOperationException($"too many stubs in front of {method}");
        }
    }

    public sealed class Arm32Arch : IArchitecture
    {
        private readonly ISystem system;
        public Arm32Arch(ISystem system) => this.system = system;

        public ArchitectureKind Target => ArchitectureKind.Arm;
        public ArchitectureFeature Features => ArchitectureFeature.None;
        // MonoMod will not build an empty collection. This lists one stub; Arm32.GetNativeMethodBody does the real walk.
        public BytePatternCollection KnownMethodThunks { get; } = new BytePatternCollection(new BytePattern(
            new AddressMeaning(AddressKind.Abs32), true,
            0xDF, 0xF8, 0xFC, 0xCF, 0xDF, 0xF8, 0xFC, 0xFF));
        public IAltEntryFactory AltEntryFactory { get; } = new NoAltEntry();

        private sealed class NoAltEntry : IAltEntryFactory
        {
            public IntPtr CreateAlternateEntrypoint(IntPtr entrypoint, int minLength, out IDisposable handle)
                => throw new NotSupportedException("Calling the original through a native detour is not supported on arm32 yet");
        }

        private sealed class Jump : INativeDetourKind
        {
            public readonly bool Thumb, Pad;
            public Jump(bool thumb, bool pad) { Thumb = thumb; Pad = pad; }
            public int Size => Pad ? 10 : 8;
        }

        // an absolute jump: ldr pc, [pc]; .word target   (loading pc switches ARM/Thumb by the target's low bit)
        public static void WriteJump(Span<byte> buffer, bool thumb, bool pad, uint target)
        {
            if (pad)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(buffer, 0xBF00); // nop, so that ldr is 4-byte aligned
                buffer = buffer[2..];
            }
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, thumb ? 0xF000F8DFu : 0xE51FF004u);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer[4..], target);
        }

        private static IntPtr Interworking(IntPtr target) => Arm32.IsThumb(target) ? (IntPtr)(int)((uint)target | 1) : target;

        public NativeDetourInfo ComputeDetourInfo(IntPtr from, IntPtr target, int maxSizeHint = -1)
        {
            bool thumb = Arm32.IsThumb(from);
            uint start = (uint)from & ~1u;
            var kind = new Jump(thumb, thumb && (start & 3) != 0);
            if (maxSizeHint >= 0 && kind.Size > maxSizeHint)
                throw new InvalidOperationException($"Method is too small to redirect ({maxSizeHint} bytes, need {kind.Size})");
            return new NativeDetourInfo((IntPtr)(int)start, Interworking(target), kind, null);
        }

        public int GetDetourBytes(NativeDetourInfo info, Span<byte> buffer, out IDisposable allocationHandle)
        {
            var kind = (Jump)info.InternalKind;
            allocationHandle = null;
            WriteJump(buffer, kind.Thumb, kind.Pad, (uint)info.To);
            return kind.Size;
        }

        public NativeDetourInfo ComputeRetargetInfo(NativeDetourInfo detour, IntPtr target, int maxSizeHint = -1)
            => new(detour.From, Interworking(target), detour.InternalKind, null);

        public int GetRetargetBytes(NativeDetourInfo original, NativeDetourInfo retarget, Span<byte> buffer,
            out IDisposable allocationHandle, out bool needsRepatch, out bool disposeOldAlloc)
        {
            needsRepatch = true;
            disposeOldAlloc = true;
            return GetDetourBytes(retarget, buffer, out allocationHandle);
        }

        private IAllocatedMemory Emit(ReadOnlySpan<byte> code)
        {
            if (!system.MemoryAllocator.TryAllocate(new AllocationRequest(code.Length) { Executable = true, Alignment = 4 }, out var memory))
                throw new InvalidOperationException("Could not allocate executable memory");
            system.PatchData(PatchTargetKind.Executable, memory.BaseAddress, code, default);
            return memory;
        }

        // ARM-state stubs: this = wrapper->wrapped, then jump to slot i of its vtable
        public static byte[] VtableStubs(int count)
        {
            if (count > 1024) throw new ArgumentOutOfRangeException(nameof(count));
            var code = new byte[count * 12];
            for (int i = 0; i < count; i++)
            {
                var stub = code.AsSpan(i * 12, 12);
                BinaryPrimitives.WriteUInt32LittleEndian(stub, 0xE5900004);                       // ldr r0, [r0, #4]
                BinaryPrimitives.WriteUInt32LittleEndian(stub[4..], 0xE590C000);                  // ldr r12, [r0]
                BinaryPrimitives.WriteUInt32LittleEndian(stub[8..], 0xE59CF000u | (uint)(i * 4)); // ldr pc, [r12, #i*4]
            }
            return code;
        }

        public ReadOnlyMemory<IAllocatedMemory> CreateNativeVtableProxyStubs(IntPtr vtableBase, int vtableSize)
        {
            byte[] code = VtableStubs(vtableSize);
            int perBlock = system.MemoryAllocator.MaxSize / 12; // an allocation cannot exceed a page
            var blocks = new List<IAllocatedMemory>();
            for (int first = 0; first < vtableSize; first += perBlock)
            {
                int count = Math.Min(perBlock, vtableSize - first);
                var memory = Emit(code.AsSpan(first * 12, count * 12));
                blocks.Add(memory);
                for (int i = 0; i < count; i++)
                    Marshal.WriteIntPtr(vtableBase, (first + i) * IntPtr.Size, memory.BaseAddress + i * 12);
            }
            return blocks.ToArray();
        }

        // r12 = argument, then jump to target
        public static byte[] EntryStub(uint target, uint argument)
        {
            var code = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(code, 0xE59FC000);         // ldr r12, [pc]
            BinaryPrimitives.WriteUInt32LittleEndian(code.AsSpan(4), 0xE59FF000); // ldr pc, [pc]
            BinaryPrimitives.WriteUInt32LittleEndian(code.AsSpan(8), argument);
            BinaryPrimitives.WriteUInt32LittleEndian(code.AsSpan(12), target);
            return code;
        }

        public IAllocatedMemory CreateSpecialEntryStub(IntPtr target, IntPtr argument)
            => Emit(EntryStub((uint)Interworking(target), (uint)argument));
    }
}
