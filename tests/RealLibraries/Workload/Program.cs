using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Usage: Workload <folder with C# sources> <rounds>
// Prints a hash of everything the libraries produced, and how long each round took.
var sources = Directory.GetFiles(args[0], "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
    .OrderBy(f => f, StringComparer.Ordinal)
    .Select(File.ReadAllText).ToArray();
var rounds = int.Parse(args[1]);
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(';')
    .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
    .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
    .Select(p => MetadataReference.CreateFromFile(p)).ToArray();

Run("Roslyn", Compile);
Run("Json", Json);

void Run(string name, Func<byte[]> work)
{
    string? hash = null;
    var times = new List<double>();
    for (var i = 0; i < rounds; i++)
    {
        GC.Collect();
        var timer = Stopwatch.StartNew();
        var output = work();
        times.Add(timer.Elapsed.TotalMilliseconds);
        var current = Convert.ToHexString(SHA256.HashData(output))[..16];
        if (hash != null && hash != current)
            throw new InvalidOperationException(name + " is not deterministic");
        hash = current;
    }
    var steady = times.Skip(rounds / 2).OrderBy(t => t).ToArray();
    Console.WriteLine($"{name}|{hash}|{times[0]:F0}|{steady[steady.Length / 2]:F1}");
}

// Parses, binds, reports every error and warning (in a fixed order, since Roslyn does not promise one), and emits a DLL and a PDB.
byte[] Compile()
{
    var output = new MemoryStream();
    foreach (var optimization in new[] { OptimizationLevel.Debug, OptimizationLevel.Release })
    {
        var trees = sources.Select((s, i) => CSharpSyntaxTree.ParseText(s, path: i + ".cs", encoding: Encoding.UTF8,
            options: new CSharpParseOptions(LanguageVersion.Latest))).ToArray();
        var compilation = CSharpCompilation.Create("Output", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: optimization, deterministic: true, allowUnsafe: true, concurrentBuild: false));
        using var dll = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(dll, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        dll.WriteTo(output);
        pdb.WriteTo(output);
        output.Write(Encoding.UTF8.GetBytes(result.Success + string.Join("\n", result.Diagnostics.Select(d => d.ToString()).Order(StringComparer.Ordinal))));
        // Broken code, to go through the compiler's error handling as well.
        var broken = CSharpSyntaxTree.ParseText(sources[0].Replace(";", "").Replace("(", "(("));
        output.Write(Encoding.UTF8.GetBytes(string.Join("\n", broken.GetDiagnostics().Select(d => d.ToString()))));
    }
    return output.ToArray();
}

byte[] Json()
{
    var text = new StringBuilder();
    for (var i = 0; i < 300; i++)
    {
        var people = Enumerable.Range(0, 50).Select(n => new Person
        {
            Name = n % 5 == 0 ? null : "Person " + n,
            Born = new DateTime(1980, 1, 1).AddDays(n * 37),
            Tags = n % 3 == 0 ? null : new() { "a", "b" + n },
            Boss = n % 4 == 0 ? new Person { Name = "Boss" } : null,
            Scores = new() { ["x"] = n * 1.5m, ["y"] = i },
        }).ToList();
        var json = JsonConvert.SerializeObject(people, Formatting.Indented);
        var back = JsonConvert.DeserializeObject<List<Person>>(json)!;
        text.Append(JsonConvert.SerializeObject(back));
        var root = JArray.Parse(json);
        text.Append(root.SelectTokens("$[?(@.Name == 'Person 7')].Scores.x").First());
        try { JsonConvert.DeserializeObject<List<Person>>("[{\"Name\": }"); }
        catch (JsonException ex) { text.Append(ex.Message); }
    }
    return Encoding.UTF8.GetBytes(text.ToString());
}

public class Person
{
    public string? Name { get; set; }
    public DateTime Born { get; set; }
    public List<string>? Tags { get; set; }
    public Person? Boss { get; set; }
    public Dictionary<string, decimal>? Scores { get; set; }
}
