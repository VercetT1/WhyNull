using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WhyNull
{
    /// <summary>The method has a shape we do not understand, so it must be left alone.</summary>
    internal sealed class AnalysisException : Exception
    {
        public AnalysisException(string message) : base(message) { }
    }

    /// <summary>
    /// Works out, for every instruction, which earlier instructions put each value on the stack.
    /// That is what lets us walk back from "read City" to "order.Customer.Address".
    /// </summary>
    internal sealed class StackAnalysis
    {
        /// <summary>Stands for a value that no instruction produced: the exception a catch block starts with.</summary>
        public const int CaughtException = -1;

        // _stacks[i][slot] = sorted indexes of the instructions that may have produced that slot. Null = unreachable.
        private readonly int[][]?[] _stacks;

        public IList<Instruction> Instructions { get; }
        public Dictionary<Instruction, int> IndexOf { get; }
        public HashSet<Instruction> BranchTargets { get; } = new HashSet<Instruction>();

        public StackAnalysis(MethodBody body)
        {
            Instructions = body.Instructions;
            IndexOf = new Dictionary<Instruction, int>(Instructions.Count);
            for (var i = 0; i < Instructions.Count; i++)
                IndexOf[Instructions[i]] = i;

            _stacks = new int[][]?[Instructions.Count];
            foreach (var instruction in Instructions)
            {
                if (instruction.Operand is Instruction target)
                    BranchTargets.Add(target);
                else if (instruction.Operand is Instruction[] targets)
                    BranchTargets.UnionWith(targets);
            }
            Run(body);
        }

        public bool IsReachable(int index) => _stacks[index] != null;

        /// <summary>Producers of the value that sits <paramref name="depth"/> below the top, before the instruction runs.</summary>
        public int[] Producers(int index, int depth)
        {
            var stack = _stacks[index] ?? throw new AnalysisException("unreachable code");
            var slot = stack.Length - 1 - depth;
            if (slot < 0)
                throw new AnalysisException("stack underflow");
            return stack[slot];
        }

        private void Run(MethodBody body)
        {
            var work = new Stack<int>();

            void Flow(int index, int[][] stack)
            {
                if (index >= Instructions.Count)
                    throw new AnalysisException("code runs past the end of the method");
                var known = _stacks[index];
                if (known == null)
                {
                    _stacks[index] = stack;
                    work.Push(index);
                    return;
                }
                if (known.Length != stack.Length)
                    throw new AnalysisException("inconsistent stack depth");

                int[][]? merged = null;
                for (var i = 0; i < known.Length; i++)
                {
                    if (ReferenceEquals(known[i], stack[i]) || stack[i].All(p => Array.BinarySearch(known[i], p) >= 0))
                        continue;
                    merged ??= (int[][])known.Clone();
                    merged[i] = known[i].Union(stack[i]).OrderBy(p => p).ToArray();
                }
                if (merged != null)
                {
                    _stacks[index] = merged;
                    work.Push(index);
                }
            }

            var empty = Array.Empty<int[]>();
            var exceptionOnly = new[] { new[] { CaughtException } };

            Flow(0, empty);
            foreach (var handler in body.ExceptionHandlers)
            {
                var hasException = handler.HandlerType == ExceptionHandlerType.Catch || handler.HandlerType == ExceptionHandlerType.Filter;
                Flow(IndexOf[handler.HandlerStart], hasException ? exceptionOnly : empty);
                if (handler.FilterStart != null)
                    Flow(IndexOf[handler.FilterStart], exceptionOnly);
            }

            while (work.Count > 0)
            {
                var index = work.Pop();
                var instruction = Instructions[index];
                var before = _stacks[index]!;
                var code = instruction.OpCode.Code;

                if (code == Code.Leave || code == Code.Leave_S)
                {
                    Flow(IndexOf[(Instruction)instruction.Operand], empty);
                    continue;
                }

                var pops = PopCount(instruction);
                var pushes = PushCount(instruction);
                if (pops > before.Length)
                    throw new AnalysisException("stack underflow");

                var after = new int[before.Length - pops + pushes][];
                Array.Copy(before, after, before.Length - pops);
                if (pushes > 0)
                {
                    var self = new[] { index };
                    for (var i = 0; i < pushes; i++)
                        after[before.Length - pops + i] = self;
                }

                switch (instruction.OpCode.FlowControl)
                {
                    case FlowControl.Branch:
                        Flow(IndexOf[(Instruction)instruction.Operand], after);
                        break;
                    case FlowControl.Cond_Branch:
                        if (instruction.Operand is Instruction[] targets)
                        {
                            foreach (var target in targets)
                                Flow(IndexOf[target], after);
                        }
                        else
                        {
                            Flow(IndexOf[(Instruction)instruction.Operand], after);
                        }
                        Flow(index + 1, after);
                        break;
                    case FlowControl.Return:
                    case FlowControl.Throw:
                        break;
                    default:
                        if (code == Code.Jmp)
                            break;
                        Flow(index + 1, after);
                        break;
                }
            }
        }

        private static int PopCount(Instruction instruction)
        {
            switch (instruction.OpCode.StackBehaviourPop)
            {
                case StackBehaviour.Pop0:
                    return 0;
                case StackBehaviour.Popi:
                case StackBehaviour.Popref:
                case StackBehaviour.Pop1:
                    return 1;
                case StackBehaviour.Pop1_pop1:
                case StackBehaviour.Popi_pop1:
                case StackBehaviour.Popi_popi:
                case StackBehaviour.Popi_popi8:
                case StackBehaviour.Popi_popr4:
                case StackBehaviour.Popi_popr8:
                case StackBehaviour.Popref_pop1:
                case StackBehaviour.Popref_popi:
                    return 2;
                case StackBehaviour.Popi_popi_popi:
                case StackBehaviour.Popref_popi_popi:
                case StackBehaviour.Popref_popi_popi8:
                case StackBehaviour.Popref_popi_popr4:
                case StackBehaviour.Popref_popi_popr8:
                case StackBehaviour.Popref_popi_popref:
                    return 3;
                case StackBehaviour.PopAll:
                    return 0;
                case StackBehaviour.Varpop:
                    // Nothing runs after ret. (With .NET 11 runtime async, a Task method returns with an empty stack.)
                    if (instruction.OpCode.Code == Code.Ret)
                        return 0;
                    if (instruction.Operand is IMethodSignature signature)
                    {
                        var count = signature.Parameters.Count;
                        if (signature.HasThis && !signature.ExplicitThis && instruction.OpCode.Code != Code.Newobj)
                            count++;
                        if (instruction.OpCode.Code == Code.Calli)
                            count++;
                        return count;
                    }
                    break;
            }
            throw new AnalysisException("unknown instruction " + instruction.OpCode.Name);
        }

        private static int PushCount(Instruction instruction)
        {
            switch (instruction.OpCode.StackBehaviourPush)
            {
                case StackBehaviour.Push0:
                    return 0;
                case StackBehaviour.Push1:
                case StackBehaviour.Pushi:
                case StackBehaviour.Pushi8:
                case StackBehaviour.Pushr4:
                case StackBehaviour.Pushr8:
                case StackBehaviour.Pushref:
                    return 1;
                case StackBehaviour.Push1_push1:
                    return 2;
                case StackBehaviour.Varpush:
                    if (instruction.Operand is IMethodSignature signature)
                        return IsVoid(signature.ReturnType) ? 0 : 1;
                    break;
            }
            throw new AnalysisException("unknown instruction " + instruction.OpCode.Name);
        }

        private static bool IsVoid(TypeReference type)
        {
            while (type is IModifierType modifier)
                type = modifier.ElementType;
            return type.MetadataType == MetadataType.Void;
        }
    }
}
