using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WhyNull
{
    public sealed class WeaverOptions
    {
        public string AssemblyPath { get; set; } = "";
        public IReadOnlyList<string> ReferencePaths { get; set; } = Array.Empty<string>();
        public string? KeyFile { get; set; }
        public string? Exclude { get; set; }
        public Action<string> Debug { get; set; } = _ => { };
    }

    public sealed class WeaverResult
    {
        public int Checks { get; set; }
        public int Methods { get; set; }
        public int FailedMethods { get; set; }
        public string? SkippedReason { get; set; }
    }

    /// <summary>Opens a compiled assembly, adds the checks to every method and saves it with its PDB.</summary>
    public static class AssemblyWeaver
    {
        private const string HelperNamespace = "WhyNull";
        private const string HelperName = "NullReferenceMessage";
        private const string IgnoreAttribute = "WhyNullIgnoreAttribute";

        public static WeaverResult Weave(WeaverOptions options)
        {
            var path = options.AssemblyPath;
            var pdbPath = Path.ChangeExtension(path, ".pdb");
            var originalDll = File.ReadAllBytes(path);
            var originalPdb = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

            using var resolver = new ReferenceResolver(options.ReferencePaths);
            using var module = Read(path, resolver, options.Debug);

            if (module.GetType(HelperNamespace, HelperName) != null)
                return new WeaverResult { SkippedReason = "already processed" };
            if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
                return new WeaverResult { SkippedReason = "contains native code" };

            var result = new WeaverResult();
            var excluded = BuildExcludeFilter(options.Exclude);
            var types = module.GetTypes().ToList();
            var weaver = new MethodWeaver(module, AddHelper(module));

            foreach (var type in types)
            {
                if (IsIgnored(type, excluded))
                    continue;

                foreach (var method in type.Methods)
                {
                    if (!method.HasBody || HasIgnoreAttribute(method))
                        continue;

                    try
                    {
                        var checks = weaver.Weave(method);
                        if (checks == 0)
                            continue;
                        result.Checks += checks;
                        result.Methods++;
                    }
                    catch (AnalysisException ex)
                    {
                        // Thrown only before the method is modified, so the original code stays as it was.
                        result.FailedMethods++;
                        options.Debug(method.FullName + ": " + ex.Message);
                    }
                }
            }

            try
            {
                Write(module, path, options.KeyFile);
            }
            catch
            {
                File.WriteAllBytes(path, originalDll);
                if (originalPdb != null)
                    File.WriteAllBytes(pdbPath, originalPdb);
                throw;
            }
            return result;
        }

        /// <summary>
        /// Adds the only code that is shared by all checks, so that no extra DLL is needed at run time:
        /// internal static NullReferenceException Create(string subject, string action) =>
        ///     new NullReferenceException(subject + " was null when " + action);
        /// Its presence also marks the assembly as processed.
        /// </summary>
        private static MethodDefinition AddHelper(ModuleDefinition module)
        {
            var types = module.TypeSystem;
            var exception = new TypeReference("System", "NullReferenceException", module, types.CoreLibrary);
            var constructor = new MethodReference(".ctor", types.Void, exception) { HasThis = true };
            constructor.Parameters.Add(new ParameterDefinition(types.String));
            var concat = new MethodReference("Concat", types.String, types.String);
            for (var i = 0; i < 3; i++)
                concat.Parameters.Add(new ParameterDefinition(types.String));

            var create = new MethodDefinition("Create", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, exception)
            {
                ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.NoInlining,
            };
            create.Parameters.Add(new ParameterDefinition("subject", ParameterAttributes.None, types.String));
            create.Parameters.Add(new ParameterDefinition("action", ParameterAttributes.None, types.String));
            var il = create.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, " was null when ");
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, concat);
            il.Emit(OpCodes.Newobj, constructor);
            il.Emit(OpCodes.Ret);

            var helper = new TypeDefinition(HelperNamespace, HelperName,
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, types.Object);
            helper.Methods.Add(create);
            module.Types.Add(helper);
            return create;
        }

        private static ModuleDefinition Read(string path, IAssemblyResolver resolver, Action<string> debug)
        {
            try
            {
                return ModuleDefinition.ReadModule(path, new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    InMemory = true,
                    ReadSymbols = true,
                    SymbolReaderProvider = new DefaultSymbolReaderProvider(throwIfNoSymbol: false),
                });
            }
            catch (Exception ex) when (ex is SymbolsNotMatchingException || ex is InvalidOperationException)
            {
                debug("symbols were not loaded: " + ex.Message);
                return ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver, InMemory = true });
            }
        }

        private static void Write(ModuleDefinition module, string path, string? keyFile)
        {
            var parameters = new WriterParameters();
            if (module.HasSymbols)
            {
                parameters.WriteSymbols = true;
                parameters.SymbolWriterProvider = module.SymbolReader.GetWriterProvider();
            }
            if (keyFile != null && File.Exists(keyFile))
                parameters.StrongNameKeyBlob = File.ReadAllBytes(keyFile);
            module.Write(path, parameters);
        }

        private static bool IsIgnored(TypeDefinition type, Func<string, bool> excluded)
        {
            for (TypeDefinition? t = type; t != null; t = t.DeclaringType)
            {
                if (HasIgnoreAttribute(t) || excluded(t.FullName))
                    return true;
            }
            return false;
        }

        private static bool HasIgnoreAttribute(ICustomAttributeProvider provider) =>
            provider.HasCustomAttributes && provider.CustomAttributes.Any(a => a.AttributeType.Name == IgnoreAttribute);

        private static Func<string, bool> BuildExcludeFilter(string? exclude)
        {
            var patterns = (exclude ?? "")
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .Select(p => new Regex("^" + Regex.Escape(p).Replace("\\*", ".*") + "$"))
                .ToArray();
            return name => patterns.Any(p => p.IsMatch(name));
        }
    }

    /// <summary>Finds referenced assemblies by using exactly the files the compiler used.</summary>
    internal sealed class ReferenceResolver : IAssemblyResolver
    {
        private readonly Dictionary<string, string> _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AssemblyDefinition> _loaded = new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);

        public ReferenceResolver(IEnumerable<string> paths)
        {
            foreach (var path in paths)
                _paths[Path.GetFileNameWithoutExtension(path)] = path;
        }

        public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());

        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
        {
            if (_loaded.TryGetValue(name.Name, out var assembly))
                return assembly;
            if (!_paths.TryGetValue(name.Name, out var path) || !File.Exists(path))
                throw new AssemblyResolutionException(name);

            assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = this, InMemory = true });
            _loaded[name.Name] = assembly;
            return assembly;
        }

        public void Dispose()
        {
            foreach (var assembly in _loaded.Values)
                assembly.Dispose();
        }
    }
}
