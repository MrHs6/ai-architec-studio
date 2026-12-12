using System.Text.Json;
using System.Text.RegularExpressions;
using Rhino;
using Rhino.Commands;

namespace Studio.Native;

internal static class RegisteredCommands
{
    private static readonly Regex CommandToken = new(@"^[A-Za-z][A-Za-z0-9]{0,79}$", RegexOptions.CultureInvariant);
    internal static readonly object[] Tools =
    [
        new { name="search_rhino_commands", description="Search English native commands registered in the current Rhino installation. Reports which commands are loaded. Registered commands may require a plug-in or interactive input.",
            inputSchema=new { type="object", properties=new { document_id=new {type="integer"}, query=new {type="string",maxLength=120}, offset=new {type="integer",minimum=0} },
                required=new[]{"document_id","query"}, additionalProperties=false } },
        new { name="open_rhino_command", description="Open one registered Rhino command interactively when explicitly requested. Pass its exact English name. Rhino handles its prompts. A queued receipt is not a completed edit. Prefer execute_plan for automated modeling.",
            inputSchema=new { type="object", properties=new { document_id=new {type="integer"}, command=new {type="string"} },
                required=new[]{"document_id","command"}, additionalProperties=false } }
    ];

    internal static object Search(JsonElement args)
    {
        var query = (args.GetProperty("query").GetString() ?? "").Trim();
        int offset = args.TryGetProperty("offset", out var value) ? value.GetInt32() : 0;
        if (query.Length > 120 || offset < 0) throw new ArgumentException("Supply a query up to 120 characters and a nonnegative offset.");
        var all = Command.GetCommandNames(true, false).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var loaded = Command.GetCommandNames(true, true).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = all.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        const int pageSize = 80;
        return new { registered_count=all.Length, total=matches.Length, next_offset=offset < matches.Length-pageSize ? (int?)(offset+pageSize) : null,
            commands=matches.Skip(offset).Take(pageSize).Select(name => new {name, loaded=loaded.Contains(name), interactive=CommandToken.IsMatch(name)}).ToArray() };
    }

    internal static object Open(RhinoDoc doc, string requested)
    {
        if (!CommandToken.IsMatch(requested)) throw new ArgumentException("Supply one English command name without switches or arguments.");
        var command = Command.GetCommandNames(true, false).FirstOrDefault(name => name.Equals(requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("This Rhino session does not recognize that command.");
        if (Command.InCommand()) throw new InvalidOperationException("Finish the current Rhino command first.");
        if (!RhinoApp.RunScript(doc.RuntimeSerialNumber, "_"+command+" ", true))
            throw new InvalidOperationException("Rhino did not accept the command.");
        return new {command, status="queued", document_id=doc.RuntimeSerialNumber, next="Follow the prompts in Rhino for interactive input."};
    }
}
