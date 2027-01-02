using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// args: MonoMod.Core.dll  Arm32Harmony.dll  output.dll
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
var asm = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
var module = asm.MainModule;
var arm = AssemblyDefinition.ReadAssembly(args[1]).MainModule.GetType("Arm32Harmony.Arm32");
MethodReference Helper(string name) => module.ImportReference(arm.Methods.Single(m => m.Name == name));

var triple = module.GetType("MonoMod.Core.Platforms.PlatformTriple");
MethodDefinition Method(string type, string name) => module.GetType(type).Methods.Single(m => m.Name == name);

// put instructions in front of a method; "next" is the original first instruction
void Prepend(MethodDefinition method, Func<ILProcessor, Instruction, Instruction[]> build)
{
    var il = method.Body.GetILProcessor();
    var next = method.Body.Instructions[0];
    foreach (var i in build(il, next)) il.InsertBefore(next, i);
}

// new Arm32Arch on arm
var create = Method(triple.FullName, "CreateCurrentArchitecture");
Prepend(create, (il, next) => new[] {
    il.Create(OpCodes.Call, Helper("get_IsArm")), il.Create(OpCodes.Brfalse, next),
    il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, Helper("CreateArchitecture")), il.Create(OpCodes.Ret) });

// our own stub walker
var body = Method(triple.FullName, "GetNativeMethodBody");
Prepend(body, (il, next) => new[] {
    il.Create(OpCodes.Call, Helper("get_IsArm")), il.Create(OpCodes.Brfalse, next),
    il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Call, Helper("GetNativeMethodBody")), il.Create(OpCodes.Ret) });

// strip the Thumb bit before code is written, and flush afterwards
var detour = Method(triple.FullName, "CreateSimpleDetour");
Prepend(detour, (il, next) => new[] { detour.Parameters[0], detour.Parameters[3] }.SelectMany(p => new[] {
    il.Create(OpCodes.Ldarg, p), il.Create(OpCodes.Call, Helper("Code")), il.Create(OpCodes.Starg, p) }).ToArray());

void BeforeRet(MethodDefinition method, Func<ILProcessor, Instruction[]> build)
{
    var il = method.Body.GetILProcessor();
    var ret = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var added = build(il);
    // jumps that went to "ret" now reach the added code first
    ret.OpCode = added[0].OpCode; ret.Operand = added[0].Operand;
    var last = ret;
    foreach (var i in added.Skip(1).Append(il.Create(OpCodes.Ret))) { il.InsertAfter(last, i); last = i; }
}

var patchData = Method("MonoMod.Core.Platforms.Systems.AndroidSystem", "PatchData");
var spanLength = (MethodReference)patchData.Body.Instructions.First(i => i.Operand is MethodReference m && m.Name == "get_Length").Operand;
BeforeRet(patchData, il => new[] {
    il.Create(OpCodes.Ldarg, patchData.Parameters[1]), il.Create(OpCodes.Ldarga, patchData.Parameters[2]),
    il.Create(OpCodes.Call, spanLength), il.Create(OpCodes.Call, Helper("Flush")) });
BeforeRet(detour, FlushDetour);
Instruction[] FlushDetour(ILProcessor il)
{
    // the detour object is on the stack here; flush the address that gets executed
    var size = (MethodReference)detour.Body.Instructions.First(i => i.Operand is MethodReference m && m.Name == "get_Size").Operand;
    return new[] { il.Create(OpCodes.Ldarg, detour.Parameters[0]), il.Create(OpCodes.Ldloca, detour.Body.Variables[0]),
        il.Create(OpCodes.Call, size), il.Create(OpCodes.Call, Helper("Flush")) };
}

// calling convention: AndroidSystem and the runtime
var ctor = Method("MonoMod.Core.Platforms.Systems.AndroidSystem", ".ctor");
var code = ctor.Body.Instructions;
var architecture = code.First(i => i.Operand is MethodReference m && m.Name == "get_Architecture");
var store = code.First(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "defaultAbi");
{
    var il = ctor.Body.GetILProcessor();
    var at = architecture;
    var added = new[] {
        il.Create(OpCodes.Call, Helper("get_IsArm")), il.Create(OpCodes.Brfalse, at),
        il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, Helper("DefaultAbi")),
        il.Create(OpCodes.Stfld, (FieldReference)store.Operand),
        il.Create(OpCodes.Ret) };
    foreach (var i in added) il.InsertBefore(at, i);
}

var runtime = Method("MonoMod.Core.Platforms.Runtimes.CoreBaseRuntime", ".ctor");
{
    var il = runtime.Body.GetILProcessor();
    var list = runtime.Body.Instructions;
    var at = list.First(i => i.Operand is MethodReference m && m.Name == "get_Architecture");
    var wrap = (MethodReference)list.First(i => i.OpCode == OpCodes.Newobj).Operand;
    var field = (FieldReference)list.First(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "AbiCore").Operand;
    var added = new[] {
        il.Create(OpCodes.Call, Helper("get_IsArm")), il.Create(OpCodes.Brfalse, at),
        il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldloc_0), il.Create(OpCodes.Newobj, wrap), il.Create(OpCodes.Stfld, field),
        il.Create(OpCodes.Ret) };
    foreach (var i in added) il.InsertBefore(at, i);
}

foreach (var m in new[] { create, body, detour, patchData, ctor, runtime }) { m.Body.SimplifyMacrosSafe(); }
asm.Write(args[2]);
Console.WriteLine("patched " + args[2]);

static class Fix
{
    // short branches may no longer reach after inserting code
    public static void SimplifyMacrosSafe(this MethodBody body)
    {
        Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(body);
        Mono.Cecil.Rocks.MethodBodyRocks.Optimize(body);
    }
}
