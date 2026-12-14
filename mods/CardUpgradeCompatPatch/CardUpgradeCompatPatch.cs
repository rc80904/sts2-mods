using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;

namespace CardUpgradeCompatPatch;

/// <summary>
/// 在 Mod 程序集加载进入 CLR 之前拦截并重写已失效的 0 参数 CardModel.UpgradeInternal() / DowngradeInternal() 调用，
/// 补全 v0.114.0 新增的默认参数，避免 CoreCLR JIT 提前抛出 MissingMethodException。
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class CardUpgradeCompatMod
{
    private const string ModId = "CardUpgradeCompatPatch";
    private const string DefaultTargetTypeName = "MegaCrit.Sts2.Core.Models.CardModel";
    private const string DefaultTargetAssemblyName = "sts2";

    // 旧版 0 参数实例方法签名：HASTHIS (0x20), ParamCount (0x00), ReturnType = VOID (0x01)
    private static readonly byte[] ZeroArgVoidInstanceSig = [0x20, 0x00, 0x01];

    private static readonly MethodInfo LoadFromAssemblyPathMethod =
        AccessTools.Method(typeof(AssemblyLoadContext), nameof(AssemblyLoadContext.LoadFromAssemblyPath), [typeof(string)])!;

    private static readonly MethodInfo LoadModAssemblyMethod =
        AccessTools.Method(typeof(CardUpgradeCompatMod), nameof(LoadModAssembly), [typeof(AssemblyLoadContext), typeof(string)])!;

    private static MethodInfo? _realUpgradeInternal1;
    private static MethodInfo? _realDowngradeInternal1;

    public static void Initialize()
    {
        _realUpgradeInternal1 = AccessTools.Method(typeof(CardModel), nameof(CardModel.UpgradeInternal), [typeof(bool)]);
        _realDowngradeInternal1 = AccessTools.Method(typeof(CardModel), nameof(CardModel.DowngradeInternal), [typeof(int)]);

        if (_realUpgradeInternal1 is null && _realDowngradeInternal1 is null)
        {
            Log.Info($"[{ModId}] Target 1-arg methods not found on CardModel; compatibility patch skipped.");
            return;
        }

        MethodInfo? tryLoadMod = AccessTools.Method(typeof(ModManager), "TryLoadMod");
        if (tryLoadMod is null)
        {
            Log.Warn($"[{ModId}] Could not locate ModManager.TryLoadMod; compatibility patch disabled.");
            return;
        }

        var harmony = new Harmony(ModId);
        harmony.Patch(
            tryLoadMod,
            transpiler: new HarmonyMethod(typeof(CardUpgradeCompatMod), nameof(TryLoadModTranspiler)));
    }

    internal static IEnumerable<CodeInstruction> TryLoadModTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        bool replaced = false;
        foreach (CodeInstruction ci in instructions)
        {
            if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call)
                && Equals(ci.operand, LoadFromAssemblyPathMethod))
            {
                ci.opcode = OpCodes.Call;
                ci.operand = LoadModAssemblyMethod;
                replaced = true;
            }

            yield return ci;
        }

        if (!replaced)
        {
            Log.Warn($"[{ModId}] Could not find AssemblyLoadContext.LoadFromAssemblyPath call in ModManager.TryLoadMod.");
        }
    }

    public static Assembly LoadModAssembly(AssemblyLoadContext alc, string assemblyPath)
    {
        try
        {
            if (!string.IsNullOrEmpty(assemblyPath)
                && File.Exists(assemblyPath)
                && HasBrokenCardUpgradeCalls(assemblyPath, DefaultTargetTypeName, DefaultTargetAssemblyName))
            {
                using MemoryStream? rewritten = RewriteAssemblyInMemory(
                    assemblyPath,
                    _realUpgradeInternal1,
                    _realDowngradeInternal1,
                    DefaultTargetTypeName,
                    msg => Log.Info($"[{ModId}] {msg}"));

                if (rewritten is not null)
                {
                    rewritten.Position = 0;
                    Log.Info($"[{ModId}] Loading patched in-memory assembly for {Path.GetFileName(assemblyPath)}.");
                    return alc.LoadFromStream(rewritten);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModId}] Failed to rewrite {assemblyPath}, falling back to normal load: {ex}");
        }

        return alc.LoadFromAssemblyPath(assemblyPath);
    }

    internal static bool HasBrokenCardUpgradeCalls(
        string assemblyPath,
        string targetTypeFullName = DefaultTargetTypeName,
        string? targetAssemblyName = DefaultTargetAssemblyName)
    {
        using FileStream fs = File.OpenRead(assemblyPath);
        using PEReader pe = new(fs);
        if (!pe.HasMetadata)
        {
            return false;
        }

        MetadataReader mr = pe.GetMetadataReader();
        foreach (MemberReferenceHandle handle in mr.MemberReferences)
        {
            MemberReference member = mr.GetMemberReference(handle);
            string memberName = mr.GetString(member.Name);
            if (memberName != nameof(CardModel.UpgradeInternal) && memberName != nameof(CardModel.DowngradeInternal))
            {
                continue;
            }

            byte[] sigBytes = mr.GetBlobBytes(member.Signature);
            if (!sigBytes.AsSpan().SequenceEqual(ZeroArgVoidInstanceSig))
            {
                continue;
            }

            (string? asmName, string fullTypeName) = ResolveParentType(mr, member.Parent);
            if (fullTypeName != targetTypeFullName)
            {
                continue;
            }

            if (targetAssemblyName is not null && asmName != targetAssemblyName)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    internal static MemoryStream? RewriteAssemblyInMemory(
        string assemblyPath,
        MethodInfo? realUpgrade1,
        MethodInfo? realDowngrade1,
        string targetTypeFullName = DefaultTargetTypeName,
        Action<string>? log = null)
    {
        if (realUpgrade1 is null && realDowngrade1 is null)
        {
            return null;
        }

        var cecil = CecilApi.Instance;
        object? resolver = null;
        IDisposable? asmDefDisposable = null;

        try
        {
            resolver = cecil.CreateResolver(assemblyPath, realUpgrade1, realDowngrade1);
            object readerParams = cecil.CreateReaderParameters(resolver);
            object asmDef = cecil.ReadAssembly(assemblyPath, readerParams);
            asmDefDisposable = asmDef as IDisposable;

            object mainModule = cecil.GetMainModule(asmDef);
            object? upRef = realUpgrade1 is not null ? cecil.ImportMethod(mainModule, realUpgrade1) : null;
            object? downRef = realDowngrade1 is not null ? cecil.ImportMethod(mainModule, realDowngrade1) : null;

            int rewrittenMethods = 0;
            int rewrittenCalls = 0;

            foreach (object type in cecil.EnumerateAllTypes(mainModule))
            {
                string typeFullName = cecil.GetTypeFullName(type);
                foreach (object method in cecil.GetMethods(type))
                {
                    if (!cecil.HasBody(method))
                    {
                        continue;
                    }

                    object body = cecil.GetBody(method);
                    List<(object Instruction, bool IsUpgrade)> matches = [];

                    foreach (object instr in cecil.GetInstructions(body))
                    {
                        if (!cecil.IsCallOrCallvirt(instr))
                        {
                            continue;
                        }

                        object? operand = cecil.GetOperand(instr);
                        if (operand is null || !cecil.IsMethodReference(operand))
                        {
                            continue;
                        }

                        if (!cecil.MatchesTargetZeroArgCall(operand, targetTypeFullName, out bool isUpgrade))
                        {
                            continue;
                        }

                        if ((isUpgrade && upRef is not null) || (!isUpgrade && downRef is not null))
                        {
                            matches.Add((instr, isUpgrade));
                        }
                    }

                    if (matches.Count == 0)
                    {
                        continue;
                    }

                    cecil.SimplifyMacros(body);
                    object il = cecil.GetILProcessor(body);

                    foreach ((object instr, bool isUpgrade) in matches)
                    {
                        object origOpCode = cecil.GetOpCode(instr);
                        cecil.SetInstruction(instr, isUpgrade ? cecil.LdcI4_0 : cecil.LdcI4_1, null);
                        object newCall = cecil.CreateCallInstruction(il, origOpCode, isUpgrade ? upRef! : downRef!);
                        cecil.InsertAfter(il, instr, newCall);
                        rewrittenCalls++;
                    }

                    cecil.OptimizeMacros(body);
                    rewrittenMethods++;
                    log?.Invoke($"Rewrote {typeFullName}.{cecil.GetMethodName(method)} ({matches.Count} call(s)).");
                }
            }

            if (rewrittenCalls == 0)
            {
                return null;
            }

            log?.Invoke($"Finished rewriting {Path.GetFileName(assemblyPath)}: {rewrittenCalls} call(s) across {rewrittenMethods} method(s).");
            var output = new MemoryStream();
            cecil.WriteAssembly(asmDef, output);
            output.Position = 0;
            return output;
        }
        finally
        {
            asmDefDisposable?.Dispose();
            (resolver as IDisposable)?.Dispose();
        }
    }

    private static (string? AssemblyName, string FullTypeName) ResolveParentType(MetadataReader mr, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeReference)
        {
            TypeReference tr = mr.GetTypeReference((TypeReferenceHandle)handle);
            string name = mr.GetString(tr.Name);
            string ns = mr.GetString(tr.Namespace);

            if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                (string? asm, string parentName) = ResolveParentType(mr, tr.ResolutionScope);
                return (asm, $"{parentName}+{name}");
            }

            string fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            string? asmName = null;
            if (tr.ResolutionScope.Kind == HandleKind.AssemblyReference)
            {
                AssemblyReference ar = mr.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope);
                asmName = mr.GetString(ar.Name);
            }

            return (asmName, fullName);
        }

        if (handle.Kind == HandleKind.TypeDefinition)
        {
            TypeDefinition td = mr.GetTypeDefinition((TypeDefinitionHandle)handle);
            string name = mr.GetString(td.Name);
            string ns = mr.GetString(td.Namespace);
            TypeDefinitionHandle decl = td.GetDeclaringType();
            if (!decl.IsNil)
            {
                (string? asm, string parentName) = ResolveParentType(mr, decl);
                return (asm, $"{parentName}+{name}");
            }

            return (null, string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}");
        }

        return (null, string.Empty);
    }

    /// <summary>
    /// 通过反射封装 0Harmony.dll 内嵌的 Mono.Cecil，避免引入额外第三方依赖 DLL。
    /// </summary>
    private sealed class CecilApi
    {
        public static readonly CecilApi Instance = new();

        private readonly Type _resolverType;
        private readonly MethodInfo _addSearchDirectory;
        private readonly Type _readerParametersType;
        private readonly PropertyInfo _assemblyResolverProp;
        private readonly MethodInfo _readAssembly;
        private readonly MethodInfo _writeAssembly;
        private readonly PropertyInfo _mainModuleProp;
        private readonly MethodInfo _importReference;
        private readonly PropertyInfo _moduleTypesProp;
        private readonly PropertyInfo _typeFullNameProp;
        private readonly PropertyInfo _typeNestedTypesProp;
        private readonly PropertyInfo _typeMethodsProp;
        private readonly PropertyInfo _methodNameProp;
        private readonly PropertyInfo _methodHasBodyProp;
        private readonly PropertyInfo _methodBodyProp;
        private readonly PropertyInfo _bodyInstructionsProp;
        private readonly MethodInfo _getILProcessor;
        private readonly MethodInfo _simplifyMacros;
        private readonly MethodInfo _optimizeMacros;
        private readonly PropertyInfo _instrOpCodeProp;
        private readonly PropertyInfo _instrOperandProp;
        private readonly PropertyInfo _opCodeNameProp;
        private readonly Type _methodReferenceType;
        private readonly PropertyInfo _methodRefNameProp;
        private readonly PropertyInfo _methodRefDeclaringTypeProp;
        private readonly PropertyInfo _methodRefParametersProp;
        private readonly PropertyInfo _typeRefFullNameProp;
        private readonly MethodInfo _ilCreateCall;
        private readonly MethodInfo _ilInsertAfter;

        public readonly object LdcI4_0;
        public readonly object LdcI4_1;

        private CecilApi()
        {
            Assembly asm = typeof(Harmony).Assembly;
            Type asmDefType = asm.GetType("Mono.Cecil.AssemblyDefinition", throwOnError: true)!;
            Type modDefType = asm.GetType("Mono.Cecil.ModuleDefinition", throwOnError: true)!;
            Type typeDefType = asm.GetType("Mono.Cecil.TypeDefinition", throwOnError: true)!;
            Type typeRefType = asm.GetType("Mono.Cecil.TypeReference", throwOnError: true)!;
            Type methodDefType = asm.GetType("Mono.Cecil.MethodDefinition", throwOnError: true)!;
            Type bodyType = asm.GetType("Mono.Cecil.Cil.MethodBody", throwOnError: true)!;
            Type instrType = asm.GetType("Mono.Cecil.Cil.Instruction", throwOnError: true)!;
            Type opCodeType = asm.GetType("Mono.Cecil.Cil.OpCode", throwOnError: true)!;
            Type opCodesType = asm.GetType("Mono.Cecil.Cil.OpCodes", throwOnError: true)!;
            Type ilProcType = asm.GetType("Mono.Cecil.Cil.ILProcessor", throwOnError: true)!;
            Type rocksType = asm.GetType("Mono.Cecil.Rocks.MethodBodyRocks", throwOnError: true)!;

            _resolverType = asm.GetType("Mono.Cecil.DefaultAssemblyResolver", throwOnError: true)!;
            _addSearchDirectory = _resolverType.GetMethod("AddSearchDirectory", [typeof(string)])!;
            _readerParametersType = asm.GetType("Mono.Cecil.ReaderParameters", throwOnError: true)!;
            _assemblyResolverProp = _readerParametersType.GetProperty("AssemblyResolver")!;

            _readAssembly = asmDefType.GetMethod("ReadAssembly", [typeof(string), _readerParametersType])!;
            _writeAssembly = asmDefType.GetMethod("Write", [typeof(Stream)])!;
            _mainModuleProp = asmDefType.GetProperty("MainModule")!;

            _importReference = modDefType.GetMethod("ImportReference", [typeof(MethodBase)])!;
            _moduleTypesProp = modDefType.GetProperty("Types")!;

            _typeFullNameProp = typeDefType.GetProperty("FullName")!;
            _typeNestedTypesProp = typeDefType.GetProperty("NestedTypes")!;
            _typeMethodsProp = typeDefType.GetProperty("Methods")!;

            _methodNameProp = methodDefType.GetProperty("Name")!;
            _methodHasBodyProp = methodDefType.GetProperty("HasBody")!;
            _methodBodyProp = methodDefType.GetProperty("Body")!;

            _bodyInstructionsProp = bodyType.GetProperty("Instructions")!;
            _getILProcessor = bodyType.GetMethod("GetILProcessor", Type.EmptyTypes)!;

            const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            _simplifyMacros = rocksType.GetMethod("SimplifyMacros", AnyStatic, null, [bodyType], null)!;
            _optimizeMacros = rocksType.GetMethod("OptimizeMacros", AnyStatic, null, [bodyType], null)!;

            _instrOpCodeProp = instrType.GetProperty("OpCode")!;
            _instrOperandProp = instrType.GetProperty("Operand")!;
            _opCodeNameProp = opCodeType.GetProperty("Name")!;

            _methodReferenceType = asm.GetType("Mono.Cecil.MethodReference", throwOnError: true)!;
            _methodRefNameProp = _methodReferenceType.GetProperty("Name")!;
            _methodRefDeclaringTypeProp = _methodReferenceType.GetProperty("DeclaringType")!;
            _methodRefParametersProp = _methodReferenceType.GetProperty("Parameters")!;
            _typeRefFullNameProp = typeRefType.GetProperty("FullName")!;

            _ilCreateCall = ilProcType.GetMethod("Create", [opCodeType, _methodReferenceType])!;
            _ilInsertAfter = ilProcType.GetMethod("InsertAfter", [instrType, instrType])!;

            LdcI4_0 = opCodesType.GetField("Ldc_I4_0")!.GetValue(null)!;
            LdcI4_1 = opCodesType.GetField("Ldc_I4_1")!.GetValue(null)!;
        }

        public object CreateResolver(string assemblyPath, MethodInfo? realUpgrade1, MethodInfo? realDowngrade1)
        {
            object resolver = Activator.CreateInstance(_resolverType)!;
            HashSet<string> dirs = new(StringComparer.OrdinalIgnoreCase);

            void AddDir(string? dir)
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && dirs.Add(dir))
                {
                    _addSearchDirectory.Invoke(resolver, [dir]);
                }
            }

            AddDir(Path.GetDirectoryName(assemblyPath));
            AddDir(Path.GetDirectoryName(realUpgrade1?.DeclaringType?.Assembly.Location));
            AddDir(Path.GetDirectoryName(realDowngrade1?.DeclaringType?.Assembly.Location));

            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!loaded.IsDynamic && !string.IsNullOrEmpty(loaded.Location))
                {
                    AddDir(Path.GetDirectoryName(loaded.Location));
                }
            }

            return resolver;
        }

        public object CreateReaderParameters(object resolver)
        {
            object rp = Activator.CreateInstance(_readerParametersType)!;
            _assemblyResolverProp.SetValue(rp, resolver);
            return rp;
        }

        public object ReadAssembly(string path, object readerParams) => _readAssembly.Invoke(null, [path, readerParams])!;

        public void WriteAssembly(object asmDef, Stream stream) => _writeAssembly.Invoke(asmDef, [stream]);

        public object GetMainModule(object asmDef) => _mainModuleProp.GetValue(asmDef)!;

        public object ImportMethod(object mainModule, MethodBase method) => _importReference.Invoke(mainModule, [method])!;

        public IEnumerable<object> EnumerateAllTypes(object mainModule)
        {
            var stack = new Stack<object>();
            foreach (object t in (IEnumerable)_moduleTypesProp.GetValue(mainModule)!)
            {
                stack.Push(t);
            }

            while (stack.Count > 0)
            {
                object current = stack.Pop();
                yield return current;

                foreach (object nested in (IEnumerable)_typeNestedTypesProp.GetValue(current)!)
                {
                    stack.Push(nested);
                }
            }
        }

        public string GetTypeFullName(object typeDef) => (string)_typeFullNameProp.GetValue(typeDef)!;

        public IEnumerable GetMethods(object typeDef) => (IEnumerable)_typeMethodsProp.GetValue(typeDef)!;

        public string GetMethodName(object methodDef) => (string)_methodNameProp.GetValue(methodDef)!;

        public bool HasBody(object methodDef) => (bool)_methodHasBodyProp.GetValue(methodDef)!;

        public object GetBody(object methodDef) => _methodBodyProp.GetValue(methodDef)!;

        public IEnumerable GetInstructions(object body) => (IEnumerable)_bodyInstructionsProp.GetValue(body)!;

        public object GetILProcessor(object body) => _getILProcessor.Invoke(body, null)!;

        public void SimplifyMacros(object body) => _simplifyMacros.Invoke(null, [body]);

        public void OptimizeMacros(object body) => _optimizeMacros.Invoke(null, [body]);

        public object GetOpCode(object instr) => _instrOpCodeProp.GetValue(instr)!;

        public object? GetOperand(object instr) => _instrOperandProp.GetValue(instr);

        public void SetInstruction(object instr, object opCode, object? operand)
        {
            _instrOpCodeProp.SetValue(instr, opCode);
            _instrOperandProp.SetValue(instr, operand);
        }

        public bool IsCallOrCallvirt(object instr)
        {
            string? opName = (string?)_opCodeNameProp.GetValue(GetOpCode(instr));
            return opName == "call" || opName == "callvirt";
        }

        public bool IsMethodReference(object operand) => _methodReferenceType.IsInstanceOfType(operand);

        public bool MatchesTargetZeroArgCall(object methodRef, string targetTypeFullName, out bool isUpgrade)
        {
            isUpgrade = false;
            string? name = (string?)_methodRefNameProp.GetValue(methodRef);
            if (name == nameof(CardModel.UpgradeInternal))
            {
                isUpgrade = true;
            }
            else if (name != nameof(CardModel.DowngradeInternal))
            {
                return false;
            }

            object? declType = _methodRefDeclaringTypeProp.GetValue(methodRef);
            if (declType is null || (string?)_typeRefFullNameProp.GetValue(declType) != targetTypeFullName)
            {
                return false;
            }

            ICollection? parameters = _methodRefParametersProp.GetValue(methodRef) as ICollection;
            return parameters is not null && parameters.Count == 0;
        }

        public object CreateCallInstruction(object ilProcessor, object opCode, object methodRef) =>
            _ilCreateCall.Invoke(ilProcessor, [opCode, methodRef])!;

        public void InsertAfter(object ilProcessor, object target, object instruction) =>
            _ilInsertAfter.Invoke(ilProcessor, [target, instruction]);
    }
}
