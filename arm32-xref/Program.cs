using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// usage: patch <Il2CppInterop.Common.dll> <Arm32Xref.dll> <output dll>
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
var module = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver });
var helper = ModuleDefinition.ReadModule(args[1]).GetType("Arm32Xref.Arm32Scan").Methods.Single(m => m.Name == "JumpTargets");
var target = module.GetTypes().Single(t => t.Name == "XrefScannerLowLevel").Methods.Single(m => m.Name == "JumpTargets");
if (target.Parameters.Count != 3) throw new Exception("unexpected signature");

var il = target.Body.GetILProcessor();
var original = target.Body.Instructions[0];
var getSize = module.ImportReference(typeof(IntPtr).GetProperty("Size").GetGetMethod());
// ImportReference of a runtime method would point at System.Private.CoreLib, so reuse the module's own corlib
getSize.DeclaringType.Scope = module.TypeSystem.CoreLibrary;
foreach (var i in new[] {
    il.Create(OpCodes.Call, getSize),
    il.Create(OpCodes.Ldc_I4_4),
    il.Create(OpCodes.Bne_Un, original),
    il.Create(OpCodes.Ldarg_0),
    il.Create(OpCodes.Ldarg_1),
    il.Create(OpCodes.Ldarg_2),
    il.Create(OpCodes.Call, module.ImportReference(helper)),
    il.Create(OpCodes.Ret) })
    il.InsertBefore(original, i);
module.Write(args[2]);
Console.WriteLine("patched " + target.FullName);
