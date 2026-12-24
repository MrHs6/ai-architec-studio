using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

internal static class DynamoRunner
{
    // Use the Dynamo assemblies that belong to the running Revit edition.
    internal static object Run(UIApplication app, string path, string sampleDirectory, string? source = null, IReadOnlyDictionary<string,string>? inputs = null)
    {
        var document = app.ActiveUIDocument?.Document ??
            throw new InvalidOperationException("Open a Revit project before running Dynamo.");
        var displayPath = source ?? path;
        if (!displayPath.StartsWith(sampleDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var choice = TaskDialog.Show("Run Dynamo graph", $"Run this local graph in {document.Title}?\n\n{displayPath}",
                TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No, TaskDialogResult.No);
            if (choice != TaskDialogResult.Yes) throw new OperationCanceledException("Graph execution cancelled.");
        }

        var install = Path.GetDirectoryName(typeof(UIApplication).Assembly.Location)!;
        var core = Path.Combine(install, "AddIns", "DynamoForRevit");
        var revit = Path.Combine(core, "Revit");
        Assembly? Resolve(object? sender, ResolveEventArgs args)
        {
            var requested = new AssemblyName(args.Name).Name!;
            if (requested != Path.GetFileName(requested)) return null;
            foreach (var directory in new[] { revit, core })
            {
                var candidate = Path.Combine(directory, requested + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
            }
            return null;
        }
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "DynamoRevitDS")
                ?? Assembly.LoadFrom(Path.Combine(revit, "DynamoRevitDS.dll"));
            var entry = assembly.GetType("Dynamo.Applications.DynamoRevit", true)!;
            var modelProperty = entry.GetProperty("RevitDynamoModel") ??
                throw new InvalidOperationException("This Dynamo installation does not expose a Revit model.");
            dynamic? existing = modelProperty.GetValue(null);
            if (existing is not null && existing.State?.ToString() == "StartedUI")
                throw new InvalidOperationException("Save and close the open Dynamo editor before running a graph from Studio.");

            dynamic data = Activator.CreateInstance(assembly.GetType("Dynamo.Applications.DynamoRevitCommandData", true)!)!;
            data.Application = app;
            data.JournalData = new Dictionary<string, string> {
                ["dynShowUI"]="false", ["dynAutomation"]="true", ["dynModelShutDown"]="true",
                ["dynPath"]=path, ["dynForceManualRun"]="true"
            };
            dynamic entryPoint = Activator.CreateInstance(entry)!;
            Result result = entryPoint.ExecuteCommand(data);
            dynamic? model = modelProperty.GetValue(null);
            if (result != Result.Succeeded || model is null) throw new InvalidOperationException("Dynamo did not start the graph.");
            dynamic workspace = model.CurrentWorkspace ??
                throw new InvalidOperationException("Dynamo has no active workspace.");
            if (!string.Equals(path, (string)workspace.FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dynamo did not open the requested graph.");
            if (workspace.EvaluationCount == 0) workspace.Run();
            if (workspace.EvaluationCount == 0) throw new InvalidOperationException("Dynamo did not complete an evaluation.");

            var nodes = new List<object>();
            var issues = new List<string>();
            foreach (dynamic node in workspace.Nodes)
            {
                string state = node.State.ToString();
                if (state.Contains("Error") || state.Contains("Warning") || node.GetType().Name == "DummyNode")
                    issues.Add($"{node.Name} ({state})");
                var ports = new List<object>();
                for (int i = 0; i < node.OutPorts.Count; i++)
                {
                    dynamic? mirror = node.GetValue(i, model.EngineController);
                    ports.Add(new { port = (string)node.OutPorts[i].Name, value = (string?)mirror?.StringData });
                }
                nodes.Add(new { id = (Guid)node.GUID, name = (string)node.Name, state, ports });
            }
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AI Archi-Tec", "Exports", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var report = Path.Combine(directory, "dynamo-result.json");
            var status = issues.Count == 0 ? "evaluated" : "evaluated_with_issues";
            File.WriteAllText(report, JsonSerializer.Serialize(new { graph = displayPath, inputs, project = document.Title, status, issues, nodes }, new JsonSerializerOptions { WriteIndented = true }));
            return new { graph = displayPath, inputs, status, node_count = nodes.Count, issues, report };
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= Resolve; }
    }
}
