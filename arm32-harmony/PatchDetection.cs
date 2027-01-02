// On 32-bit Android MonoMod reads the chip name from getauxval(AT_PLATFORM), which says "v7l" or "v8l",
// but it only recognises names containing "ARM". Map those two to "ARM".
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory("/home/claude/work/zz/core");
var asm = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
var method = asm.MainModule.GetType("MonoMod.Utils.PlatformDetection").Methods.Single(m => m.Name == "DetectInfoPosix");
method.Body.SimplifyMacros();
var code = method.Body.Instructions;
var get = code.Single(i => i.Operand is MethodReference m && m.Name == "GetMachineNamePosix");
var upper = get.Next;
if (upper.Operand is not MethodReference { Name: "ToUpperInvariant" } u) throw new Exception("unexpected code");
var replace = new MethodReference("Replace", asm.MainModule.TypeSystem.String, asm.MainModule.TypeSystem.String) { HasThis = true };
replace.Parameters.Add(new ParameterDefinition(asm.MainModule.TypeSystem.String));
replace.Parameters.Add(new ParameterDefinition(asm.MainModule.TypeSystem.String));
var il = method.Body.GetILProcessor();
var last = upper;
foreach (var name in new[] { "V7L", "V8L" })
    foreach (var i in new[] { il.Create(OpCodes.Ldstr, name), il.Create(OpCodes.Ldstr, "ARM"), il.Create(OpCodes.Callvirt, replace) })
    {
        il.InsertAfter(last, i);
        last = i;
    }
method.Body.Optimize();
asm.Write(args[1]);
Console.WriteLine("patched " + args[1]);
