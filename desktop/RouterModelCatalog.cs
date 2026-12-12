namespace Studio;

internal sealed class RouterModelCatalog(RouterModel[] models)
{
    const int ModelsPerProvider = 3;
    static readonly (string Provider, string[] Families)[] Featured =
    [
        ("openai", ["-astra", "-sol", "-terra", "-luna", "-mini"]),
        ("anthropic", ["opus", "sonnet", "haiku"]),
        ("google", ["-neon", "-carbon", "-hydrogen", "-pro", "-flash"]),
        ("deepseek", ["-pro", "-flash", "-vision"])
    ];

    internal bool HasBuildModels => models.Any(model => model.Tools);

    internal RouterModel[] Options(bool build, bool browseAll, string search = "")
    {
        var eligible = models.Where(model => !build || model.Tools);
        if (browseAll)
        {
            search = search.Trim();
            return eligible.Where(model => model.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
                || model.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        var candidates = eligible.Where(model => !model.Id.StartsWith('~') && !model.Id.Contains(':'));
        var recommended = Featured.SelectMany(provider =>
        {
            var familyModels = candidates.Where(model => model.Id.StartsWith(provider.Provider + "/", StringComparison.Ordinal)).ToArray();
            var preferred = provider.Families.Select(family => familyModels.FirstOrDefault(model =>
                model.Id.Contains(family, StringComparison.Ordinal))).OfType<RouterModel>();
            return preferred.Concat(familyModels).DistinctBy(model => model.Id).Take(ModelsPerProvider);
        }).ToArray();

        // A restricted key can exclude every featured provider.
        return recommended.Length > 0 ? recommended : eligible
            .GroupBy(model => model.Id.TrimStart('~').Split('/')[0], StringComparer.Ordinal)
            .SelectMany(provider => provider.Take(ModelsPerProvider))
            .Take(Featured.Length * ModelsPerProvider).ToArray();
    }

    internal bool CanUse(string id, bool build) =>
        models.Any(model => model.Id == id && (!build || model.Tools));

    internal bool SupportsVision(string id) =>
        models.Any(model => model.Id == id && model.Vision);

    internal string? Validate(Preferences.Models selection)
    {
        if (selection.Chat.Length == 0 || selection.Build.Length == 0)
            return "Choose both models before confirming.";
        if (!CanUse(selection.Chat, build: false))
            return "Choose a Chat model available to this OpenRouter key, or enter its exact ID.";
        if (!CanUse(selection.Build, build: true))
            return "Choose a Build model available to this key that supports tool calling.";
        return null;
    }
}
