using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace WhyNull
{
    /// <summary>
    /// Adds "is it null? then throw with a name" in front of every instruction that would fail on null.
    /// The check must happen at the same moment as the original failure: after the arguments have been
    /// evaluated, so that customer.Save(CreateInvoice()) still creates the invoice first.
    /// </summary>
    internal sealed class MethodWeaver
    {
        private readonly ModuleDefinition _module;
        private readonly MethodReference _createException;

        /// <param name="createException">Builds the exception from (what was null, what the code was doing).</param>
        public MethodWeaver(ModuleDefinition module, MethodReference createException)
        {
            _module = module;
            _createException = createException;
        }

        /// <returns>The number of checks that were added.</returns>
        public int Weave(MethodDefinition method)
        {
            var body = method.Body;
            if (!body.Instructions.Any(MayFailOnNull))
                return 0;

            // Long forms only, so that added code can not push a short branch out of range.
            body.SimplifyMacros();
            try
            {
                var stack = new StackAnalysis(body);
                var edits = Plan(method, stack);
                if (edits.Count > 0)
                    Apply(body, stack, edits);
                return edits.Count(e => e.Subject != null);
            }
            finally
            {
                body.OptimizeMacros();
            }
        }

        // ---------------------------------------------------------------- finding the places

        private static bool MayFailOnNull(Instruction instruction)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Callvirt:
                case Code.Ldfld:
                case Code.Ldflda:
                case Code.Stfld:
                case Code.Ldlen:
                case Code.Unbox:
                case Code.Unbox_Any:
                    return true;
                case Code.Call:
                    return IsArrayAccessor(instruction) || IsRuntimeAwait(instruction);
                default:
                    return IsArrayElement(instruction.OpCode.Code);
            }
        }

        private static bool IsArrayAccessor(Instruction instruction) =>
            instruction.Operand is MethodReference { HasThis: true, DeclaringType: ArrayType _ };

        /// <summary>With .NET 11 runtime async, "await task" is compiled as AsyncHelpers.Await(task).</summary>
        private static bool IsRuntimeAwait(Instruction instruction) =>
            instruction.Operand is MethodReference { Name: "Await", HasThis: false } method &&
            method.DeclaringType.FullName == "System.Runtime.CompilerServices.AsyncHelpers" &&
            method.Parameters.Count == 1 &&
            method.Parameters[0].ParameterType.Name is "Task" or "Task`1";

        private static bool IsArrayElement(Code code) =>
            code >= Code.Ldelema && code <= Code.Stelem_Any;

        /// <summary>How deep the object that must not be null is, or -1 when this instruction can not fail on null.</summary>
        private static int TargetDepth(Instruction instruction)
        {
            var code = instruction.OpCode.Code;
            switch (code)
            {
                case Code.Callvirt:
                    // "constrained." works on an address, not on an object.
                    if (instruction.Previous?.OpCode.Code == Code.Constrained)
                        return -1;
                    return ((MethodReference)instruction.Operand).Parameters.Count;
                case Code.Call:
                    if (IsRuntimeAwait(instruction))
                        return 0;
                    return IsArrayAccessor(instruction) ? ((MethodReference)instruction.Operand).Parameters.Count : -1;
                case Code.Ldfld:
                case Code.Ldflda:
                    return Resolver.IsValueType(((FieldReference)instruction.Operand).DeclaringType) == false ? 0 : -1;
                case Code.Stfld:
                    return Resolver.IsValueType(((FieldReference)instruction.Operand).DeclaringType) == false ? 1 : -1;
                case Code.Ldlen:
                    return 0;
                case Code.Unbox:
                case Code.Unbox_Any:
                    var type = (TypeReference)instruction.Operand;
                    var isNullable = type.GetElementType().FullName == "System.Nullable`1";
                    return !isNullable && Resolver.IsValueType(type) == true ? 0 : -1;
            }
            if (!IsArrayElement(code))
                return -1;
            return instruction.OpCode.StackBehaviourPush == StackBehaviour.Push0 ? 2 : 1;
        }

        private List<Edit> Plan(MethodDefinition method, StackAnalysis stack)
        {
            var namer = new ExpressionNamer(method, stack);
            var edits = new List<Edit>();
            var alreadyChecked = new HashSet<int>();
            var temporaries = new TemporaryPool(method.Body, _module.TypeSystem.Object);

            for (var i = 0; i < stack.Instructions.Count; i++)
            {
                var instruction = stack.Instructions[i];
                if (!stack.IsReachable(i) || !MayFailOnNull(instruction))
                    continue;
                var depth = TargetDepth(instruction);
                if (depth < 0)
                    continue;

                var producers = stack.Producers(i, depth);
                if (namer.IsNeverNull(producers) || producers.Contains(StackAnalysis.CaughtException))
                    continue;
                // The same value was already checked by an earlier use (x.Count++ reads and then writes).
                if (producers.Length == 1 && !alreadyChecked.Add(producers[0]))
                    continue;

                var (unnamed, action) = Describe(instruction);
                PlanCheck(stack, i, depth, producers, namer.Name(producers) ?? unnamed, action, edits, temporaries);
            }
            return edits;
        }

        /// <summary>Chooses the cheapest place for the check that still behaves exactly like the original.</summary>
        private static void PlanCheck(StackAnalysis stack, int user, int depth, int[] producers, string subject, string action,
            List<Edit> edits, TemporaryPool temporaries)
        {
            var first = FirstPrefix(stack, user);

            if (producers.Length == 1 && OnlySimpleLoadsBetween(stack, producers[0], first))
            {
                // Nothing observable happens between loading the object and using it: check it right away.
                var producer = stack.Instructions[producers[0]];
                edits.Add(new Edit(producers[0], after: true, subject, action) { Reload = IsPlainLoad(producer) ? producer : null });
                return;
            }
            if (depth == 0)
            {
                edits.Add(new Edit(first, after: false, subject, action));
                return;
            }

            // The arguments do real work, so remember the object and check it only once they are done.
            var temporary = temporaries.Rent(producers.Min(), user);
            foreach (var producer in producers)
                edits.Add(new Edit(producer, after: true, null, null) { SaveTo = temporary });
            edits.Add(new Edit(first, after: false, subject, action) { LoadFrom = temporary });
        }

        private static int FirstPrefix(StackAnalysis stack, int index)
        {
            while (index > 0 && stack.Instructions[index - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                index--;
            return index;
        }

        private static bool IsPlainLoad(Instruction instruction) =>
            instruction.OpCode.Code == Code.Ldloc || instruction.OpCode.Code == Code.Ldarg;

        /// <summary>True when the instructions between the two can neither fail nor change anything.</summary>
        private static bool OnlySimpleLoadsBetween(StackAnalysis stack, int from, int to)
        {
            if (from >= to || stack.BranchTargets.Contains(stack.Instructions[to]))
                return false;
            for (var i = from + 1; i < to; i++)
            {
                var instruction = stack.Instructions[i];
                if (stack.BranchTargets.Contains(instruction))
                    return false;
                switch (instruction.OpCode.Code)
                {
                    case Code.Ldloc:
                    case Code.Ldloca:
                    case Code.Ldarg:
                    case Code.Ldarga:
                    case Code.Ldc_I4:
                    case Code.Ldc_I8:
                    case Code.Ldc_R4:
                    case Code.Ldc_R8:
                    case Code.Ldstr:
                    case Code.Ldnull:
                    case Code.Ldftn:
                    case Code.Conv_I:
                    case Code.Conv_I1:
                    case Code.Conv_I2:
                    case Code.Conv_I4:
                    case Code.Conv_I8:
                    case Code.Conv_R4:
                    case Code.Conv_R8:
                    case Code.Conv_U:
                    case Code.Conv_U1:
                    case Code.Conv_U2:
                    case Code.Conv_U4:
                    case Code.Conv_U8:
                    case Code.Add:
                    case Code.Sub:
                    case Code.Mul:
                    case Code.Nop:
                        continue;
                    default:
                        return false;
                }
            }
            return true;
        }

        // ---------------------------------------------------------------- the message

        /// <summary>What to call the value when it has no name, and what the code was doing with it.</summary>
        private static (string Unnamed, string Action) Describe(Instruction instruction)
        {
            string action;
            string unnamed;
            switch (instruction.Operand)
            {
                case MethodReference _ when IsRuntimeAwait(instruction):
                    unnamed = "A task";
                    action = "awaiting it";
                    break;
                case MethodReference method:
                    unnamed = "A value of type " + ExpressionNamer.TypeName(method.DeclaringType);
                    action = MethodAction(method);
                    break;
                case FieldReference field:
                    unnamed = "A value of type " + ExpressionNamer.TypeName(field.DeclaringType);
                    action = (instruction.OpCode.Code == Code.Stfld ? "setting " : "reading ") + ExpressionNamer.CleanFieldName(field.Name);
                    break;
                case TypeReference target when instruction.OpCode.Code == Code.Unbox || instruction.OpCode.Code == Code.Unbox_Any:
                    unnamed = "A value";
                    action = "converting it to " + ExpressionNamer.TypeName(target);
                    break;
                default:
                    unnamed = "An array";
                    action = instruction.OpCode.Code == Code.Ldlen ? "reading Length"
                        : instruction.OpCode.StackBehaviourPush == StackBehaviour.Push0 ? "setting an item"
                        : "reading an item";
                    break;
            }
            return (unnamed, action);
        }

        private static string MethodAction(MethodReference method)
        {
            var name = method.Name;
            if (method.DeclaringType is ArrayType)
                return name == "Set" ? "setting an item" : "reading an item";
            switch (name)
            {
                case "get_Item": return "reading an item";
                case "set_Item": return "setting an item";
                case "GetEnumerator": return "enumerating it";
                case "GetAwaiter": return "awaiting it";
                case "Invoke" when IsDelegate(method.DeclaringType): return "invoking it";
            }
            if (name.StartsWith("get_", StringComparison.Ordinal)) return "reading " + name.Substring(4);
            if (name.StartsWith("set_", StringComparison.Ordinal)) return "setting " + name.Substring(4);
            if (name.StartsWith("add_", StringComparison.Ordinal)) return "subscribing to " + name.Substring(4);
            if (name.StartsWith("remove_", StringComparison.Ordinal)) return "unsubscribing from " + name.Substring(7);
            return "calling " + (ExpressionNamer.CleanMethodName(name) ?? "a method") + "()";
        }

        private static bool IsDelegate(TypeReference type)
        {
            try { return type.Resolve()?.BaseType?.FullName == "System.MulticastDelegate"; }
            catch (AssemblyResolutionException) { return false; }
        }

        // ---------------------------------------------------------------- changing the code

        private void Apply(MethodBody body, StackAnalysis stack, List<Edit> edits)
        {
            var original = body.Instructions.ToArray();
            var redirects = new Dictionary<Instruction, Instruction>();
            var pendingBranches = new List<(Instruction Branch, Instruction Throw)>();

            // From the end to the start, so earlier positions stay valid. At one position, "before" code goes in first.
            foreach (var group in edits.GroupBy(e => e.After ? e.Index + 1 : e.Index).OrderByDescending(g => g.Key))
            {
                // Code that belongs after the previous instruction runs before code that belongs in front of this one.
                var after = group.Where(e => e.After).SelectMany(e => Build(e, pendingBranches)).ToList();
                var before = group.Where(e => !e.After).SelectMany(e => Build(e, pendingBranches)).ToList();

                if (before.Count > 0)
                    redirects[original[group.Key]] = before[0];

                var position = group.Key;
                foreach (var instruction in after.Concat(before))
                    body.Instructions.Insert(position++, instruction);
            }

            // Jumps to an instruction must also go through the check that now sits in front of it.
            if (redirects.Count > 0)
            {
                foreach (var instruction in original)
                {
                    if (instruction.Operand is Instruction target && redirects.TryGetValue(target, out var replacement))
                        instruction.Operand = replacement;
                    else if (instruction.Operand is Instruction[] targets)
                        instruction.Operand = targets.Select(t => redirects.TryGetValue(t, out var r) ? r : t).ToArray();
                }
            }

            foreach (var (branch, @throw) in pendingBranches)
                branch.Operand = @throw.Next;
        }

        private IEnumerable<Instruction> Build(Edit edit, List<(Instruction, Instruction)> pendingBranches)
        {
            if (edit.SaveTo != null)
            {
                yield return Instruction.Create(OpCodes.Dup);
                yield return Instruction.Create(OpCodes.Stloc, edit.SaveTo);
                yield break;
            }

            if (edit.LoadFrom != null)
                yield return Instruction.Create(OpCodes.Ldloc, edit.LoadFrom);
            else if (edit.Reload == null)
                yield return Instruction.Create(OpCodes.Dup);

            var @throw = Instruction.Create(OpCodes.Throw);
            var branch = Instruction.Create(OpCodes.Brtrue, @throw);
            pendingBranches.Add((branch, @throw));

            yield return branch;
            // Two short texts that many checks share take much less space than one full message per check.
            // The exception is thrown here and not in the helper, so that the stack trace starts in the user's method.
            yield return Instruction.Create(OpCodes.Ldstr, edit.Subject);
            yield return Instruction.Create(OpCodes.Ldstr, edit.Action);
            yield return Instruction.Create(OpCodes.Call, _createException);
            yield return @throw;

            // The branch consumed the value that was loaded, so load it again. The JIT handles this better than dup.
            if (edit.Reload?.Operand is VariableDefinition variable)
                yield return Instruction.Create(OpCodes.Ldloc, variable);
            else if (edit.Reload?.Operand is ParameterDefinition parameter)
                yield return Instruction.Create(OpCodes.Ldarg, parameter);
        }

        private sealed class Edit
        {
            public Edit(int index, bool after, string? subject, string? action)
            {
                Index = index;
                After = after;
                Subject = subject;
                Action = action;
            }

            public int Index { get; }
            public bool After { get; }
            public string? Subject { get; }
            public string? Action { get; }
            public Instruction? Reload { get; set; }
            public VariableDefinition? SaveTo { get; set; }
            public VariableDefinition? LoadFrom { get; set; }
        }

        /// <summary>Hands out temporaries and reuses them once their range of instructions is over.</summary>
        private sealed class TemporaryPool
        {
            private readonly MethodBody _body;
            private readonly TypeReference _type;
            private readonly List<(VariableDefinition Variable, List<(int From, int To)> Ranges)> _slots =
                new List<(VariableDefinition, List<(int, int)>)>();

            public TemporaryPool(MethodBody body, TypeReference type)
            {
                _body = body;
                _type = type;
            }

            public VariableDefinition Rent(int from, int to)
            {
                foreach (var slot in _slots)
                {
                    if (slot.Ranges.All(r => r.To < from || to < r.From))
                    {
                        slot.Ranges.Add((from, to));
                        return slot.Variable;
                    }
                }
                // Methods without locals do not carry this flag, but valid IL needs it as soon as there is one.
                if (_body.Variables.Count == 0)
                    _body.InitLocals = true;
                var variable = new VariableDefinition(_type);
                _body.Variables.Add(variable);
                _slots.Add((variable, new List<(int, int)> { (from, to) }));
                return variable;
            }
        }
    }
}
