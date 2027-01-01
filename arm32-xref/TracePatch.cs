using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// usage: trace <Il2CppInterop.Runtime.dll> <Arm32Xref.dll> <output dll>
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
var module = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver });
var trace = ModuleDefinition.ReadModule(args[1]).GetType("Arm32Xref.Trace");
var il2cpp = module.GetType("Il2CppInterop.Runtime.IL2CPP");

Wrap("il2cpp_class_get_type", "ClassArg", before: true);
Wrap("GetIl2CppClass", "ClassResult", before: false);
module.Write(args[2]);

void Wrap(string name, string hook, bool before)
{
    var inner = il2cpp.Methods.Single(m => m.Name == name);
    var wrapper = new MethodDefinition(name, inner.Attributes & ~MethodAttributes.PInvokeImpl, inner.ReturnType);
    foreach (var p in inner.Parameters) wrapper.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, p.ParameterType));
    inner.Name = name + "_inner";
    var il = wrapper.Body.GetILProcessor();
    var log = module.ImportReference(trace.Methods.Single(m => m.Name == hook));
    foreach (var p in wrapper.Parameters) { il.Emit(OpCodes.Ldarg, p); if (before) il.Emit(OpCodes.Call, log); }
    il.Emit(OpCodes.Call, inner);
    if (!before)
    {
        il.Emit(OpCodes.Ldarg, wrapper.Parameters[1]);
        il.Emit(OpCodes.Ldarg, wrapper.Parameters[2]);
        il.Emit(OpCodes.Call, log);
    }
    il.Emit(OpCodes.Ret);
    // point calls inside this assembly at the wrapper too
    foreach (var body in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).Select(m => m.Body))
        foreach (var i in body.Instructions)
            if (ReferenceEquals(i.Operand, inner)) i.Operand = wrapper;
    il2cpp.Methods.Add(wrapper);
    Console.WriteLine("wrapped " + name);
}
