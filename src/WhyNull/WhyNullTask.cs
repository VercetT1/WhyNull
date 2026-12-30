using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace WhyNull
{
    /// <summary>The build step. It never fails a build: if anything goes wrong, the original DLL is kept.</summary>
    public sealed class WhyNullTask : Task
    {
        [Required]
        public string AssemblyPath { get; set; } = "";

        public ITaskItem[] References { get; set; } = Array.Empty<ITaskItem>();

        public string? KeyFile { get; set; }

        public string? Exclude { get; set; }

        public override bool Execute()
        {
            var timer = Stopwatch.StartNew();
            try
            {
                var result = AssemblyWeaver.Weave(new WeaverOptions
                {
                    AssemblyPath = AssemblyPath,
                    ReferencePaths = References.Select(r => r.ItemSpec).ToArray(),
                    KeyFile = string.IsNullOrEmpty(KeyFile) ? null : Path.GetFullPath(KeyFile!),
                    Exclude = Exclude,
                    Debug = text => Log.LogMessage(MessageImportance.Low, "WhyNull: " + text),
                });

                if (result.SkippedReason != null)
                    Log.LogMessage(MessageImportance.Normal, "WhyNull: skipped {0} ({1})", Path.GetFileName(AssemblyPath), result.SkippedReason);
                else
                    Log.LogMessage(MessageImportance.High, "WhyNull: {0} checks in {1} methods, {2} ms -> {3}",
                        result.Checks, result.Methods, timer.ElapsedMilliseconds, Path.GetFileName(AssemblyPath));

                if (result.FailedMethods > 0)
                    Log.LogMessage(MessageImportance.Normal, "WhyNull: {0} methods were left unchanged because they could not be analyzed", result.FailedMethods);
            }
            catch (Exception ex)
            {
                Log.LogWarning("WhyNull: {0} was left unchanged. {1}: {2}", Path.GetFileName(AssemblyPath), ex.GetType().Name, ex.Message);
                Log.LogMessage(MessageImportance.Low, ex.ToString());
            }
            return true;
        }
    }
}
