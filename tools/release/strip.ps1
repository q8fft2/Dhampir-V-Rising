# The library a player gets has nothing of the bench in it. The entry points of the bench are not compiled into it (BENCH in
# Dhampir.csproj); what nothing leads to any more is taken out here, whatever file it is written in.
#   strip.ps1 -Dll FILE       rewrites it, and says what is left
param([Parameter(Mandatory)][string]$Dll)
$ErrorActionPreference = 'Stop'
$core = "$PSScriptRoot\..\..\env\game\BepInEx\core"
Add-Type -Path "$core\Mono.Cecil.dll"
Add-Type -ReferencedAssemblies "$core\Mono.Cecil.dll", 'System.Collections', 'System.Linq', 'System.Runtime', 'System.Linq.Expressions', 'netstandard', 'System.Console' -TypeDefinition @'
using System; using System.Collections.Generic; using System.Linq; using Mono.Cecil; using Mono.Cecil.Cil;
public static class Strip {
  static HashSet<MethodDefinition> kept = new(); static HashSet<TypeDefinition> types = new(), whole = new(); static HashSet<FieldDefinition> fields = new();
  static Queue<MethodDefinition> next = new(); static ModuleDefinition mod; static HashSet<string> said = new();
  static void Type(TypeReference r, bool all) {
    if (r == null) return;
    if (r is GenericInstanceType g) foreach (var a in g.GenericArguments) Type(a, true);   // may be read by reflection, or made by the engine
    if (r is TypeSpecification s && r is not GenericInstanceType) { Type(s.ElementType, all); return; }
    var t = (r is GenericInstanceType gg ? gg.ElementType : r) as TypeDefinition; if (t == null || t.Module != mod) return;
    if (types.Add(t)) {
      Type(t.DeclaringType, false); Type(t.BaseType, false); foreach (var i in t.Interfaces) Type(i.InterfaceType, false);
      foreach (var m in t.Methods) if (m.IsConstructor && m.IsStatic || m.IsVirtual || m.IsRuntime) Keep(m);
      foreach (var f in t.Fields) if (t.IsValueType || t.IsEnum) Field(f);
      Attributes(t);
    }
    if (all && whole.Add(t)) { foreach (var m in t.Methods) Keep(m); foreach (var f in t.Fields) Field(f); foreach (var n in t.NestedTypes) if (!n.Name.StartsWith("<")) Type(n, true); }
  }
  static void Attributes(ICustomAttributeProvider p) { foreach (var a in p.CustomAttributes) { if (a.Constructor is MethodDefinition d) Keep(d); foreach (var x in a.ConstructorArguments) if (x.Value is TypeReference t) Type(t, true); } }
  static void Field(FieldDefinition f) { if (fields.Add(f)) { Type(f.DeclaringType, false); Type(f.FieldType, false); Attributes(f); } }
  static void Keep(MethodDefinition m) { if (kept.Add(m)) next.Enqueue(m); }
  static void Method(MethodReference r) {
    if (r is GenericInstanceMethod g) { foreach (var a in g.GenericArguments) Type(a, true); r = g.ElementMethod; }
    Type(r.DeclaringType, false); Type(r.ReturnType, false); foreach (var p in r.Parameters) Type(p.ParameterType, false);
    if (r.DeclaringType.GetElementType() is TypeDefinition t && t.Module == mod) { var d = r as MethodDefinition ?? t.Methods.FirstOrDefault(m => m.Name == r.Name && m.Parameters.Count == r.Parameters.Count && m.Resolve() == r.Resolve()); if (d != null) Keep(d); }
  }
  public static string Run(string file) {
    var res = new DefaultAssemblyResolver();
    using var a = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { InMemory = true, AssemblyResolver = res }); mod = a.MainModule;
    int before = mod.GetTypes().Sum(t => t.Methods.Count);
    foreach (var t in mod.GetTypes().Where(t => t.Name is "Plugin" or "Driver" or "<Module>" || !t.IsNested && t.Namespace != "" && t.Namespace != "Dhampir")) Type(t, true);
    var byName = mod.GetTypes().SelectMany(t => t.Methods).Where(m => !m.Name.StartsWith("<") && !m.IsConstructor).ToLookup(m => m.Name);
    while (next.Count > 0) {
      var m = next.Dequeue(); Method(m); Attributes(m); if (!m.HasBody) continue;
      foreach (var v in m.Body.Variables) Type(v.VariableType, false);
      foreach (var h in m.Body.ExceptionHandlers) Type(h.CatchType, false);
      foreach (var i in m.Body.Instructions) switch (i.Operand) {
        case MethodReference r: Method(r); break;
        case FieldReference f: Type(f.DeclaringType, false); if ((f as FieldDefinition ?? (f.DeclaringType.GetElementType() is TypeDefinition ft && ft.Module == mod ? ft.Fields.FirstOrDefault(x => x.Name == f.Name) : null)) is { } d) Field(d); break;
        case TypeReference t: Type(t, i.OpCode == OpCodes.Ldtoken); break;
        case string s: foreach (var n in byName[s]) if (n.DeclaringType == m.DeclaringType) Keep(n); break;  // a patch is named by nameof, in the class it belongs to
      }
    }
    foreach (var t in mod.GetTypes().ToArray()) {
      if (!types.Contains(t)) { if (t.DeclaringType != null) t.DeclaringType.NestedTypes.Remove(t); else mod.Types.Remove(t); continue; }
      foreach (var m in t.Methods.ToArray()) if (!kept.Contains(m)) t.Methods.Remove(m);
      foreach (var f in t.Fields.ToArray()) if (!fields.Contains(f) && !t.IsValueType) t.Fields.Remove(f);
      foreach (var p in t.Properties.ToArray()) { if (p.GetMethod != null && !kept.Contains(p.GetMethod)) p.GetMethod = null; if (p.SetMethod != null && !kept.Contains(p.SetMethod)) p.SetMethod = null; if (p.GetMethod == null && p.SetMethod == null) t.Properties.Remove(p); }
      foreach (var e in t.Events.ToArray()) if (e.AddMethod == null || !kept.Contains(e.AddMethod)) t.Events.Remove(e);
    }
    using var made = new System.IO.MemoryStream(); a.Write(made); System.IO.File.WriteAllBytes(file, made.ToArray()); // whole, or not at all
    return $"{before} methods, {mod.GetTypes().Sum(t => t.Methods.Count)} left, in: " + string.Join(" ", mod.Types.Where(t => t.Namespace == "Dhampir").Select(t => t.Name));
  }
}
'@
[Strip]::Run((Resolve-Path $Dll))
# Every reference inside it must still lead somewhere.
$b = [IO.File]::ReadAllBytes((Resolve-Path $Dll))
$a = [Mono.Cecil.AssemblyDefinition]::ReadAssembly([IO.MemoryStream]::new($b)); $lost = 0
foreach ($t in $a.MainModule.GetTypes()) { foreach ($m in $t.Methods) { if ($m.HasBody) { foreach ($i in $m.Body.Instructions) { $o = $i.Operand; if ($o -is [Mono.Cecil.MemberReference] -and $o -isnot [Mono.Cecil.TypeReference] -and $o.DeclaringType.Scope -eq $a.MainModule -and $null -eq $o.Resolve()) { $lost++; "LOST $($m.FullName) -> $($o.FullName)" } } } } }
"$lost references lead nowhere"
$text = [Text.Encoding]::Unicode.GetString($b) + [Text.Encoding]::Latin1.GetString($b)
foreach ($w in 'DHAMPIR_DEV', 'DHAMPIR_TEST', 'cmd.txt', 'ffmpeg', 'answers.txt', 'prefabs.txt', '.png' , 'ClientCommands', 'Recorder') { "$w $($text.Contains($w))" }
if ($lost) { exit 1 }
