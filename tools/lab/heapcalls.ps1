# Il2CppInterop hands "this" and every ref argument to the game as a bare address and pins nothing. If .NET tidies its
# memory during the call, a value kept in a field, an array or a captured variable moves and the game reads through a dead
# address. The server fell this way on 2026-12-27 (Phases.Clear, a query in a static field). What lies on the stack never moves.
#   heapcalls.ps1 -Dll FILE         counts the calls that are open to it; exits 1 if there are any
#   heapcalls.ps1 -Dll FILE -Pin    closes them: the address also goes into a pinned variable, as "fixed" would do. Every build runs this
param([string]$Dll = "$PSScriptRoot\..\..\env\game\VRising_Server\BepInEx\plugins\Dhampir\Dhampir.dll", [switch]$Pin, [switch]$List)
$b = (Resolve-Path "$PSScriptRoot\..\..\env\game\BepInEx").Path
Add-Type -Path "$b\core\Mono.Cecil.dll", "$b\core\Mono.Cecil.Rocks.dll"
Add-Type -ReferencedAssemblies "$b\core\Mono.Cecil.dll", "$b\core\Mono.Cecil.Rocks.dll", 'System.Collections', 'System.Runtime', 'System.Linq', 'System.Private.CoreLib', 'netstandard' -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Linq; using Mono.Cecil; using Mono.Cecil.Cil; using Mono.Cecil.Rocks;
public static class HeapCalls {
  static bool Calls(Instruction i) => i.OpCode.FlowControl == FlowControl.Call && i.Operand is MethodReference;
  static int Pops(Instruction i, MethodDefinition m) {
    if (Calls(i)) { var r = (MethodReference)i.Operand; return r.Parameters.Count + (r.HasThis && i.OpCode.Code != Code.Newobj ? 1 : 0); }
    switch (i.OpCode.StackBehaviourPop) {
      case StackBehaviour.Pop0: return 0;
      case StackBehaviour.Pop1: case StackBehaviour.Popi: case StackBehaviour.Popref: return 1;
      case StackBehaviour.Pop1_pop1: case StackBehaviour.Popi_pop1: case StackBehaviour.Popi_popi: case StackBehaviour.Popi_popi8: case StackBehaviour.Popi_popr4: case StackBehaviour.Popi_popr8: case StackBehaviour.Popref_pop1: case StackBehaviour.Popref_popi: return 2;
      case StackBehaviour.Varpop: case StackBehaviour.PopAll: return i.OpCode.Code == Code.Ret && m.ReturnType.MetadataType != MetadataType.Void ? 1 : 0;
      default: return 3;
    }
  }
  static int Pushes(Instruction i) {
    if (Calls(i)) return i.OpCode.Code == Code.Newobj || ((MethodReference)i.Operand).ReturnType.MetadataType != MetadataType.Void ? 1 : 0;
    switch (i.OpCode.StackBehaviourPush) { case StackBehaviour.Push0: case StackBehaviour.Varpush: return 0; case StackBehaviour.Push1_push1: return 2; default: return 1; }
  }
  // Who put the value there, so many values below the top? The way back is followed over what a "?:" between them jumps past.
  static Instruction Source(Instruction at, int depth, MethodDefinition m, Dictionary<Instruction, List<Instruction>> into) {
    for (var i = at.Previous; i != null; i = i.Previous) {
      if (i.Next != at && into.TryGetValue(i.Next, out var froms) || i.Next == at && into.TryGetValue(at, out froms)) {
        var first = froms.Where(f => f.Offset < i.Next.Offset).OrderBy(f => f.Offset).FirstOrDefault();
        // the arms of "?:" meet here and each left one value; go on from the test, of which the jumps over the arms are part
        if (first != null && i.OpCode.FlowControl != FlowControl.Branch) {
          var test = first; for (var again = true; again;) { again = false; for (var j = test; j != i.Next; j = j.Next) if (into.TryGetValue(j, out var more)) foreach (var f in more) if (f.Offset < test.Offset) { test = f; again = true; } }
          if (depth == 0) return null; // the value itself is chosen by the test
          depth--; if (test.OpCode.FlowControl == FlowControl.Cond_Branch) depth += Pops(test, m);
          i = test; continue;
        }
      }
      var p = Pushes(i);
      if (p > depth) { if (i.OpCode.Code != Code.Dup) return i; depth = 0; continue; } // the same value once more
      depth = depth - p + Pops(i, m);
    }
    return null;
  }
  // Only what is on the stack itself stays where it is.
  static bool Still(Instruction s, MethodDefinition m, Dictionary<Instruction, List<Instruction>> into) {
    switch (s.OpCode.Code) {
      case Code.Ldloca: case Code.Ldloca_S: case Code.Ldarga: case Code.Ldarga_S: return true;
      case Code.Ldflda: { var o = Source(s, 0, m, into); return o != null && Still(o, m, into); }
      default: return false;
    }
  }
  public static List<string> Run(string dll, string interop, bool pin) {
    var said = new List<string>(); var calls = 0; var unknown = 0;
    var game = new HashSet<string>(Directory.GetFiles(interop, "*.dll").Select(Path.GetFileNameWithoutExtension));
    var look = new DefaultAssemblyResolver(); look.AddSearchDirectory(interop); look.AddSearchDirectory(Path.Combine(interop, "..", "core")); look.AddSearchDirectory(Path.Combine(interop, "..", "..", "dotnet"));
    using (var a = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(dll)), new ReaderParameters { AssemblyResolver = look })) {
      foreach (var t in a.MainModule.GetTypes().ToList()) foreach (var m in t.Methods.Where(x => x.HasBody)) {
        var into = new Dictionary<Instruction, List<Instruction>>();
        foreach (var i in m.Body.Instructions) foreach (var to in i.Operand is Instruction one ? new[] { one } : i.Operand as Instruction[] ?? new Instruction[0]) { if (!into.TryGetValue(to, out var l)) into[to] = l = new List<Instruction>(); l.Add(i); }
        var open = new List<(Instruction source, int at, TypeReference type)>();
        foreach (var i in m.Body.Instructions) {
          if (!Calls(i)) continue;
          var r = (MethodReference)i.Operand; if (!game.Contains(r.DeclaringType.GetElementType().Scope.Name.Replace(".dll", ""))) continue;
          calls++;
          var n = r.Parameters.Count;
          for (var k = r.HasThis && i.OpCode.Code != Code.Newobj ? -1 : 0; k < n; k++) {
            if (k < 0 ? !r.DeclaringType.IsValueType && !(r.DeclaringType.Resolve()?.IsValueType ?? false) : !r.Parameters[k].ParameterType.IsByReference) continue;
            var s = Source(i, n - 1 - k, m, into);
            var where = t.FullName + "." + m.Name + " -> " + r.DeclaringType.Name + "." + r.Name;
            if (s == null) { unknown++; said.Add("UNREAD " + where); continue; }
            if (Still(s, m, into)) continue;
            if (s.Next?.OpCode.Code == Code.Dup && s.Next.Next != null && Kept(s.Next.Next, m)) continue; // closed already
            said.Add(where + " " + ((s.Operand as FieldReference)?.Name ?? s.OpCode.Name));
            var held = s.OpCode.Code == Code.Ldflda || s.OpCode.Code == Code.Ldsflda ? ((FieldReference)s.Operand).FieldType : s.OpCode.Code == Code.Ldelema ? (TypeReference)s.Operand : a.MainModule.TypeSystem.Byte;
            open.Add((s, k + 1, held));
          }
        }
        if (!pin || open.Count == 0) continue;
        m.Body.SimplifyMacros();
        var il = m.Body.GetILProcessor(); var kept = new Dictionary<(string, int), VariableDefinition>();
        foreach (var (source, at, type) in open) {
          if (!kept.TryGetValue((type.FullName, at), out var v)) { kept[(type.FullName, at)] = v = new VariableDefinition(new PinnedType(new ByReferenceType(type))); m.Body.Variables.Add(v); }
          var store = il.Create(OpCodes.Stloc, v); var twice = il.Create(OpCodes.Dup);
          il.InsertAfter(source, twice); il.InsertAfter(twice, store);
        }
        m.Body.OptimizeMacros();
      }
      if (pin && said.Any(x => !x.StartsWith("UNREAD"))) a.Write(dll);
    }
    said.Sort(StringComparer.Ordinal); said.Insert(0, calls + " calls into the game; " + (said.Count - unknown) + (pin ? " pinned" : " open") + "; " + unknown + " not understood"); return said;
  }
  static bool Kept(Instruction i, MethodDefinition m) {
    int at; switch (i.OpCode.Code) { case Code.Stloc_0: at = 0; break; case Code.Stloc_1: at = 1; break; case Code.Stloc_2: at = 2; break; case Code.Stloc_3: at = 3; break; case Code.Stloc: case Code.Stloc_S: return ((VariableDefinition)i.Operand).VariableType.IsPinned; default: return false; }
    return m.Body.Variables[at].VariableType.IsPinned;
  }
}
'@
$found = [HeapCalls]::Run((Resolve-Path $Dll).Path, "$b\interop", $Pin)
$found[0]
$rest = @($found | Select-Object -Skip 1)
if ($List) { $rest | Group-Object | ForEach-Object { "$($_.Count)x $($_.Name)" } }
elseif ($rest -match '^UNREAD') { $rest -match '^UNREAD' }
if ($Pin) { if ($rest -match '^UNREAD') { exit 1 } } elseif ($rest.Count) { exit 1 }
