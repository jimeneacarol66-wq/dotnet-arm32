// il2cpp's array length is pointer-sized; Il2CppInterop declares it ulong, which is wrong on 32-bit ARM
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory("/home/claude/work/zz/core");
var asm = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(args[0])), new ReaderParameters { AssemblyResolver = resolver });
var module = asm.MainModule;
var il2cpp = module.GetType("Il2CppInterop.Runtime.IL2CPP");
foreach (var name in new[] { "il2cpp_array_new", "il2cpp_array_new_specific" })
{
    var native = il2cpp.Methods.Single(m => m.HasPInvokeInfo && (m.Name == name + "_inner" || m.Name == name));
    var wrapper = il2cpp.Methods.Single(m => m.Name == name && !m.HasPInvokeInfo);
    native.Parameters[1].ParameterType = module.TypeSystem.UIntPtr;
    var il = wrapper.Body.GetILProcessor();
    var call = wrapper.Body.Instructions.Single(i => i.Operand == native);
    // the length is the last thing pushed before the call
    il.InsertBefore(call, il.Create(OpCodes.Conv_U));
    Console.WriteLine($"fixed {name}");
}
asm.Write(args[1]);
