using System.Diagnostics;
using WhyNull;

// Usage: WeaveFiles <reference folder>[;<reference folder>...] <dll> [<dll>...]
var references = args[0].Split(';').SelectMany(folder => Directory.GetFiles(folder, "*.dll")).ToArray();
var failed = false;

foreach (var path in args.Skip(1))
{
    var sizeBefore = new FileInfo(path).Length;
    var timer = Stopwatch.StartNew();
    var reasons = new List<string>();
    var result = AssemblyWeaver.Weave(new WeaverOptions { AssemblyPath = path, ReferencePaths = references, Debug = reasons.Add });
    var sizeAfter = new FileInfo(path).Length;

    Console.WriteLine($"{Path.GetFileName(path)}: {result.SkippedReason ?? $"{result.Checks:N0} checks in {result.Methods:N0} methods"}, " +
        $"{result.FailedMethods} methods not understood, {timer.ElapsedMilliseconds:N0} ms, " +
        $"{sizeBefore / 1024:N0} KB -> {sizeAfter / 1024:N0} KB (+{100.0 * (sizeAfter - sizeBefore) / sizeBefore:F1}%)");
    foreach (var reason in reasons.Take(5))
        Console.WriteLine("   " + reason);
    failed |= result.FailedMethods > 0;
}
return failed ? 1 : 0;
