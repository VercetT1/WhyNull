using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WhyNull
{
    /// <summary>
    /// Turns "the value produced by instruction 12" into source-like text such as order.Customer.Address.
    /// Returns null whenever it is not sure. A missing name is fine, a wrong name is not.
    /// </summary>
    internal sealed class ExpressionNamer
    {
        private const int MaxDepth = 24;
        private const string This = "this";

        private readonly MethodDefinition _method;
        private readonly StackAnalysis _stack;
        private readonly List<LocalName> _localNames = new List<LocalName>();
        private readonly Dictionary<VariableDefinition, List<int>> _stores = new Dictionary<VariableDefinition, List<int>>();
        private readonly HashSet<VariableDefinition> _addressTaken = new HashSet<VariableDefinition>();

        public ExpressionNamer(MethodDefinition method, StackAnalysis stack)
        {
            _method = method;
            _stack = stack;

            if (method.DebugInformation?.Scope is { } scope)
                CollectLocalNames(scope, int.MaxValue);

            for (var i = 0; i < stack.Instructions.Count; i++)
            {
                if (!(stack.Instructions[i].Operand is VariableDefinition variable))
                    continue;
                if (stack.Instructions[i].OpCode.Code == Code.Stloc)
                {
                    if (!_stores.TryGetValue(variable, out var list))
                        _stores[variable] = list = new List<int>();
                    list.Add(i);
                }
                else if (stack.Instructions[i].OpCode.Code == Code.Ldloca)
                {
                    _addressTaken.Add(variable);
                }
            }
        }

        public string? Name(int[] producers, int depth = 0)
        {
            if (depth > MaxDepth || producers.Length != 1 || producers[0] == StackAnalysis.CaughtException)
                return null;

            var index = producers[0];
            var instruction = _stack.Instructions[index];
            string? Input(int fromTop) => Name(_stack.Producers(index, fromTop), depth + 1);

            switch (instruction.OpCode.Code)
            {
                case Code.Ldarg:
                case Code.Ldarga:
                    return ParameterName((ParameterDefinition)instruction.Operand);

                case Code.Ldloc:
                case Code.Ldloca:
                    return LocalNameAt((VariableDefinition)instruction.Operand, index, depth);

                case Code.Ldfld:
                case Code.Ldflda:
                    return FieldName((FieldReference)instruction.Operand, Input(0))
                        ?? TemporaryFieldName((FieldReference)instruction.Operand, depth);

                case Code.Ldsfld:
                case Code.Ldsflda:
                    var field = (FieldReference)instruction.Operand;
                    return StaticOwner(field.DeclaringType) + CleanFieldName(field.Name);

                case Code.Call:
                case Code.Callvirt:
                    return CallName(index, (MethodReference)instruction.Operand, depth);

                case Code.Newobj:
                    return "new " + TypeName(((MethodReference)instruction.Operand).DeclaringType) + "(...)";

                case Code.Dup:
                case Code.Castclass:
                case Code.Box:
                case Code.Unbox_Any:
                case Code.Conv_I:
                case Code.Conv_I4:
                case Code.Conv_I8:
                case Code.Conv_U:
                case Code.Conv_Ovf_I:
                case Code.Conv_Ovf_I_Un:
                    return Input(0);

                case Code.Isinst:
                    return Input(0) is { } source ? "(" + source + " as " + TypeName((TypeReference)instruction.Operand) + ")" : null;

                case Code.Ldelem_Any:
                case Code.Ldelem_Ref:
                case Code.Ldelem_I4:
                case Code.Ldelem_I8:
                case Code.Ldelem_U1:
                case Code.Ldelema:
                    return Input(1) is { } array ? array + "[" + (Input(0) ?? "...") + "]" : null;

                case Code.Ldstr:
                    var text = (string)instruction.Operand;
                    return "\"" + (text.Length > 40 ? text.Substring(0, 40) + "..." : text) + "\"";

                case Code.Ldc_I4:
                    return ((int)instruction.Operand).ToString(CultureInfo.InvariantCulture);
                case Code.Ldc_I8:
                    return ((long)instruction.Operand).ToString(CultureInfo.InvariantCulture);

                default:
                    return null;
            }
        }

        /// <summary>True when the value can not be null, so a check would be wasted.</summary>
        public bool IsNeverNull(int[] producers, int depth = 0)
        {
            if (depth > MaxDepth)
                return false;

            foreach (var index in producers)
            {
                if (index == StackAnalysis.CaughtException)
                    continue;

                var instruction = _stack.Instructions[index];
                switch (instruction.OpCode.Code)
                {
                    case Code.Newobj:
                    case Code.Newarr:
                    case Code.Ldstr:
                        continue;
                    case Code.Ldarg when IsThis((ParameterDefinition)instruction.Operand):
                        continue;
                    case Code.Ldloc when IsClosure(((VariableDefinition)instruction.Operand).VariableType):
                        continue;
                    case Code.Ldfld when IsAlwaysSetField((FieldReference)instruction.Operand):
                    case Code.Ldsfld when IsAlwaysSetField((FieldReference)instruction.Operand):
                        continue;
                    case Code.Dup when IsNeverNull(_stack.Producers(index, 0), depth + 1):
                    case Code.Castclass when IsNeverNull(_stack.Producers(index, 0), depth + 1):
                        continue;
                    default:
                        return false;
                }
            }
            return true;
        }

        private bool IsThis(ParameterDefinition parameter) =>
            _method.HasThis && parameter == _method.Body.ThisParameter;

        private static bool IsAlwaysSetField(FieldReference field) =>
            field.Name.EndsWith("__this", StringComparison.Ordinal) || IsClosure(field.FieldType);

        private static bool IsClosure(TypeReference type) =>
            type.Name.StartsWith("<>c", StringComparison.Ordinal);

        private string ParameterName(ParameterDefinition parameter)
        {
            if (IsThis(parameter))
                return This;
            return string.IsNullOrEmpty(parameter.Name) ? "argument " + parameter.Index : parameter.Name;
        }

        private string? LocalNameAt(VariableDefinition variable, int index, int depth)
        {
            var offset = _stack.Instructions[index].Offset;

            // One slot can hold different variables in different scopes, so use the innermost scope around this instruction.
            var named = _localNames
                .Where(n => n.Variable == variable.Index && n.Start <= offset && offset < n.End)
                .OrderBy(n => n.End - n.Start)
                .FirstOrDefault();
            if (named != null)
                return IsClosure(variable.VariableType) ? This : named.Name;
            if (IsClosure(variable.VariableType))
                return This;

            // A compiler temporary. If it is written once, it is just another name for what was stored in it.
            if (!_stores.TryGetValue(variable, out var stores))
                return null;
            if (stores.Count == 1 && !_addressTaken.Contains(variable) && _stack.IsReachable(stores[0]))
                return Name(_stack.Producers(stores[0], 0), depth + 1);
            return null;
        }

        private static string? FieldName(FieldReference field, string? owner)
        {
            // Fields of closures and async state machines are really the user's own variables.
            if (field.Name.EndsWith("__this", StringComparison.Ordinal) || IsClosure(field.FieldType))
                return This;
            var name = CleanFieldName(field.Name);
            if (name.Length == 0)
                return null;
            if (IsClosure(field.DeclaringType) || owner == This)
                return name;
            return owner == null ? null : owner + "." + name;
        }

        /// <summary>
        /// Async methods keep compiler temporaries in fields such as &lt;&gt;s__1. If a real value is stored there only once,
        /// the field is another name for it. (The compiler also stores null there, to release the object.)
        /// </summary>
        private string? TemporaryFieldName(FieldReference field, int depth)
        {
            if (!field.Name.StartsWith("<>", StringComparison.Ordinal))
                return null;

            string? found = null;
            for (var i = 0; i < _stack.Instructions.Count; i++)
            {
                if (_stack.Instructions[i].OpCode.Code != Code.Stfld || !_stack.IsReachable(i) ||
                    ((FieldReference)_stack.Instructions[i].Operand).FullName != field.FullName)
                    continue;
                var value = _stack.Producers(i, 0);
                if (value.Length == 1 && value[0] >= 0 && _stack.Instructions[value[0]].OpCode.Code == Code.Ldnull)
                    continue;
                if (found != null || (found = Name(value, depth + 1)) == null)
                    return null;
            }
            return found;
        }

        /// <summary>&lt;Customer&gt;k__BackingField and &lt;order&gt;5__2 become Customer and order.</summary>
        internal static string CleanFieldName(string name)
        {
            if (name.Length == 0 || name[0] != '<')
                return name;
            var end = name.IndexOf('>');
            return end > 1 ? name.Substring(1, end - 1) : "";
        }

        private string? CallName(int index, MethodReference method, int depth)
        {
            var parameterCount = method.Parameters.Count;
            string? Argument(int i) => Name(_stack.Producers(index, parameterCount - 1 - i), depth + 1);

            string prefix;
            var firstArgument = 0;
            if (method.HasThis)
            {
                var owner = Name(_stack.Producers(index, parameterCount), depth + 1);
                if (method.Name == "GetResult" && method.DeclaringType.Name.Contains("Awaiter"))
                    return AwaitName(index, parameterCount, depth);
                if (owner == null)
                    return null;
                prefix = owner == This ? "" : owner + ".";
            }
            else if (parameterCount > 0 && IsExtensionMethod(method))
            {
                if (!(Argument(0) is { } owner))
                    return null;
                prefix = owner + ".";
                firstArgument = 1;
            }
            else
            {
                if (method.Name == "Await" && method.DeclaringType.Name == "AsyncHelpers" && parameterCount == 1)
                    return Argument(0) is { } awaited ? "(await " + awaited + ")" : null;
                prefix = StaticOwner(method.DeclaringType);
            }

            if (method.DeclaringType is ArrayType && method.Name == "Get")
                return prefix.TrimEnd('.') + "[" + Arguments(0) + "]";
            if (method.Name == "get_Item" && parameterCount > 0)
                return (prefix.Length == 0 ? This : prefix.TrimEnd('.')) + "[" + Arguments(0) + "]";
            if (method.Name.StartsWith("get_", StringComparison.Ordinal) && parameterCount == 0)
                return prefix + method.Name.Substring(4);

            var name = CleanMethodName(method.Name);
            return name == null ? null : prefix + name + (parameterCount > firstArgument ? "(...)" : "()");

            string Arguments(int from) =>
                string.Join(", ", Enumerable.Range(from, parameterCount - from).Select(i => Argument(i) ?? "..."));
        }

        /// <summary>Finds what was awaited: the awaiter local is filled by a GetAwaiter() call.</summary>
        private string? AwaitName(int index, int parameterCount, int depth)
        {
            var producers = _stack.Producers(index, parameterCount);
            if (producers.Length != 1 || producers[0] < 0 || !(_stack.Instructions[producers[0]].Operand is VariableDefinition awaiter))
                return null;
            if (!_stores.TryGetValue(awaiter, out var stores))
                return null;

            string? found = null;
            foreach (var store in stores.Where(_stack.IsReachable))
            {
                var source = _stack.Producers(store, 0);
                if (source.Length != 1 || source[0] < 0 || !(_stack.Instructions[source[0]].Operand is MethodReference { Name: "GetAwaiter" }))
                    continue;
                if (found != null)
                    return null;
                found = Name(_stack.Producers(source[0], 0), depth + 1);
                if (found == null)
                    return null;
            }
            return found == null ? null : "(await " + found + ")";
        }

        private static bool IsExtensionMethod(MethodReference method)
        {
            var definition = Resolver.TryResolve(method);
            return definition != null && definition.HasCustomAttributes &&
                   definition.CustomAttributes.Any(a => a.AttributeType.Name == "ExtensionAttribute");
        }

        /// <summary>Local functions are compiled as &lt;Outer&gt;g__Inner|0_1.</summary>
        internal static string? CleanMethodName(string name)
        {
            if (name.Length == 0 || name[0] != '<')
                return name;
            var start = name.IndexOf(">g__", StringComparison.Ordinal);
            var end = name.IndexOf('|');
            return start > 0 && end > start ? name.Substring(start + 4, end - start - 4) : null;
        }

        /// <summary>"Settings." for another type, nothing for the type the code is written in.</summary>
        private string StaticOwner(TypeReference type)
        {
            if (type.Name.StartsWith("<", StringComparison.Ordinal))
                return "";
            for (var current = _method.DeclaringType; current != null; current = current.DeclaringType)
            {
                if (current.FullName == type.GetElementType().FullName)
                    return "";
            }
            return TypeName(type) + ".";
        }

        internal static string TypeName(TypeReference type)
        {
            if (type is GenericInstanceType generic)
            {
                if (generic.ElementType.FullName == "System.Nullable`1")
                    return TypeName(generic.GenericArguments[0]) + "?";
                return Strip(generic.Name) + "<" + string.Join(", ", generic.GenericArguments.Select(TypeName)) + ">";
            }
            if (type is ArrayType array)
                return TypeName(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";
            switch (type.MetadataType)
            {
                case MetadataType.String: return "string";
                case MetadataType.Object: return "object";
                case MetadataType.Int32: return "int";
                case MetadataType.Int64: return "long";
                case MetadataType.Boolean: return "bool";
                case MetadataType.Double: return "double";
            }
            switch (type.FullName)
            {
                case "System.String": return "string";
                case "System.Object": return "object";
                case "System.Int32": return "int";
                case "System.Int64": return "long";
                case "System.Boolean": return "bool";
                case "System.Double": return "double";
                case "System.Decimal": return "decimal";
            }
            return Strip(type.Name);

            static string Strip(string name)
            {
                var tick = name.IndexOf('`');
                return tick < 0 ? name : name.Substring(0, tick);
            }
        }

        private void CollectLocalNames(ScopeDebugInformation scope, int parentEnd)
        {
            var start = scope.Start.Offset;
            var end = scope.End.IsEndOfMethod ? parentEnd : scope.End.Offset;
            foreach (var variable in scope.Variables)
            {
                if (!variable.IsDebuggerHidden && !string.IsNullOrEmpty(variable.Name))
                    _localNames.Add(new LocalName(variable.Index, variable.Name, start, end));
            }
            foreach (var child in scope.Scopes)
                CollectLocalNames(child, end);
        }

        private sealed class LocalName
        {
            public LocalName(int variable, string name, int start, int end)
            {
                Variable = variable;
                Name = name;
                Start = start;
                End = end;
            }

            public int Variable { get; }
            public string Name { get; }
            public int Start { get; }
            public int End { get; }
        }
    }

    internal static class Resolver
    {
        public static MethodDefinition? TryResolve(MethodReference method)
        {
            try { return method.Resolve(); }
            catch (AssemblyResolutionException) { return null; }
        }

        /// <summary>Null means "could not find out".</summary>
        public static bool? IsValueType(TypeReference type)
        {
            if (type is ArrayType)
                return false;
            if (type.IsGenericParameter || type is PointerType || type is ByReferenceType)
                return null;
            try { return type.Resolve()?.IsValueType; }
            catch (AssemblyResolutionException) { return null; }
        }
    }
}
