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

foreach (var n in il2cpp.Methods.Where(m => m.IsPInvokeImpl && m.Name.StartsWith("il2cpp_")).Select(m => m.Name).ToList())
    Wrap(n, false);
Wrap("GetIl2CppClass", true);
var hook = module.GetTypes().Single(t => t.Name == "Class_FromIl2CppType_Hook").Methods.Single(m => m.Name == "Hook");
var hil = hook.Body.GetILProcessor();
// Fix: on 32-bit, real pointers can be negative, so "negative data" does not mean "injected token".
// When the lookup misses, go on to the game's own function instead of returning null.
var code = hook.Body.Instructions;
var pop = code.Single(i => i.OpCode == OpCodes.Pop && i.Previous.Operand is MethodReference r && r.Name == "TryGetValue");
var fallback = pop.Next.Next.Next; // ldloc, ret, then the original call
if (pop.Next.Next.OpCode != OpCodes.Ret || fallback.OpCode != OpCodes.Ldarg_0) throw new Exception("unexpected hook body");
pop.OpCode = OpCodes.Brfalse;
pop.Operand = fallback;
var fromType = module.ImportReference(trace.Methods.Single(m => m.Name == "FromType"));
var rets = hook.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
foreach (var ret in rets)
{
    // turn the ret itself into the first new instruction so that branches to it still log
    ret.OpCode = OpCodes.Ldarg; ret.Operand = hook.Parameters[0];
    var call = hil.Create(OpCodes.Call, fromType);
    hil.InsertAfter(ret, call);
    hil.InsertAfter(call, hil.Create(OpCodes.Ret));
}
Console.WriteLine("hook returns logged: " + rets.Count);
module.Write(args[2]);
Console.WriteLine("methods now: " + il2cpp.Methods.Count(m => m.Name.EndsWith("_inner")));

void Wrap(string name, bool isLookup)
{
    var inner = il2cpp.Methods.Single(m => m.Name == name);
    var wrapper = new MethodDefinition(name, inner.Attributes & ~MethodAttributes.PInvokeImpl, inner.ReturnType);
    foreach (var p in inner.Parameters) wrapper.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, p.ParameterType));
    inner.Name = name + "_inner";
    var il = wrapper.Body.GetILProcessor();
    MethodReference Log(string hook) => module.ImportReference(trace.Methods.Single(m => m.Name == hook));
    if (!isLookup) { il.Emit(OpCodes.Ldstr, name); il.Emit(OpCodes.Call, Log("Call")); }
    foreach (var p in wrapper.Parameters)
    {
        il.Emit(OpCodes.Ldarg, p);
        if (!isLookup && p.ParameterType.FullName == "System.IntPtr") { il.Emit(OpCodes.Ldstr, p.Name); il.Emit(OpCodes.Call, Log("Arg")); }
    }
    if (name == "il2cpp_runtime_invoke") { il.Emit(OpCodes.Ldarg, wrapper.Parameters[2]); il.Emit(OpCodes.Call, Log("Params")); }
    il.Emit(OpCodes.Call, inner);
    if (isLookup)
    {
        il.Emit(OpCodes.Ldarg, wrapper.Parameters[1]);
        il.Emit(OpCodes.Ldarg, wrapper.Parameters[2]);
        il.Emit(OpCodes.Call, Log("ClassResult"));
    }
    else if (inner.ReturnType.FullName == "System.IntPtr") { il.Emit(OpCodes.Ldstr, name); il.Emit(OpCodes.Call, Log("Ret")); }
    il.Emit(OpCodes.Ret);
    // point calls inside this assembly at the wrapper too
    foreach (var body in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && m != wrapper).Select(m => m.Body))
        foreach (var i in body.Instructions)
            if (ReferenceEquals(i.Operand, inner)) i.Operand = wrapper;
    il2cpp.Methods.Add(wrapper);
}
