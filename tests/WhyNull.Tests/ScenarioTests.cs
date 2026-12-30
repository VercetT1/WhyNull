extern alias plain;
extern alias woven;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace WhyNull.Tests
{
    public class ScenarioTests
    {
        private static readonly Type Plain = typeof(plain::TestCases.Scenarios);
        private static readonly Type Woven = typeof(woven::TestCases.Scenarios);

        public static IEnumerable<object[]> All() =>
            Plain.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => new object[] { m.Name });

        [Theory]
        [MemberData(nameof(All))]
        public void Behaves_the_same_and_names_the_null(string scenario)
        {
            var before = Run(Plain, scenario);
            var after = Run(Woven, scenario);
            var expected = Plain.GetMethod(scenario).GetCustomAttribute<plain::TestCases.ExpectAttribute>()?.Message;

            Same("side effects", before.Log, after.Log);
            Same("result", before.Result, after.Result);
            Same("exception type", before.Exception?.GetType(), after.Exception?.GetType());
            Same("message", expected ?? before.Exception?.Message, after.Exception?.Message);
            if (before.Exception != null)
            {
                Same("HResult", before.Exception.HResult, after.Exception.HResult);
                Same("stack trace", Frames(before.Exception), Frames(after.Exception));
            }
        }

        private static void Same(string what, object expected, object actual) =>
            Assert.True(Equals(expected, actual), $"DIFF {what}: expected [{expected}] but got [{actual}]");

        private static (string Result, Exception Exception, string Log) Run(Type type, string scenario)
        {
            var log = new List<string>();
            var instance = Activator.CreateInstance(type, log);
            var method = (Func<object>)type.GetMethod(scenario).CreateDelegate(typeof(Func<object>), instance);
            string result = null;
            Exception exception = null;
            try { result = method()?.ToString(); }
            catch (Exception ex) { exception = ex; }
            return (result, exception, string.Join("|", log));
        }

        /// <summary>The stack trace, with line numbers, down to the scenario itself.</summary>
        private static string Frames(Exception exception)
        {
#if !DEBUG && (NETFRAMEWORK || RUNTIME_ASYNC)
            // Line numbers here are approximate in optimized code, with or without WhyNull. On .NET Framework
            // a handwritten "if (x == null) throw" also reports the line after the call for its caller.
            return "";
#else
            return string.Join(" < ", new StackTrace(exception, true).GetFrames()
                .Where(f => f.GetMethod()?.DeclaringType?.FullName?.StartsWith("TestCases.") == true)
                .Select(f => f.GetMethod().Name + ":" + f.GetFileLineNumber()));
#endif
        }
    }
}
