using System.Xml.Linq;

internal sealed class WorkspaceDefaults(XElement settings)
{
    private readonly XElement defaultsRoot = settings;
    private static readonly XName Override = XName.Get("overrideGlobalSettings", "urn:ketarin:rewrite");

    private static readonly XName Individual = XName.Get("individualSettings", "urn:ketarin:rewrite");
    internal static bool UsesIndividualOverrides(XElement root) => (bool?)root.Attribute(Individual) == true;
    internal static void SetIndividualOverrides(XElement root) => root.SetAttributeValue(Individual, true);

    internal static bool IsSectionOverridden(XElement root, string section) => UsesIndividualOverrides(root)
        ? root.Element(section) is not null
        : ReadOverride(root) ?? root.Element(section) is { HasElements: true };

    private static bool? ReadOverride(XElement root) =>
        bool.TryParse((string?)root.Attribute(Override), out var value) ? value : null;

    internal static bool IsCustomized(XElement root) =>
        ReadOverride(root) ?? root.Elements().Any(element =>
            element.Name.LocalName is "DownloadSettings" or "GlobalHooks" or "CustomColumns" or "Snippets" or "GlobalVariables"
            && element.HasElements);

    internal static void SetCustomized(XElement root, bool customized)
    {
        root.SetAttributeValue(Individual, null);
        root.SetAttributeValue(Override, customized);
    }

    internal static bool HasExplicitOverrides(XElement? root) => root is not null && ReadOverride(root) == true;

    internal static XElement? Section(XElement? root, string section)
    {
        if (root is null)
            return null;
        var defaults = root.Document?.Annotation<WorkspaceDefaults>();
        var local = root.Element(section);
        if (defaults is null)
            return local;
        // A job template saved in this profile belongs to the profile independently of settings inheritance.
        if (section == "JobDefaults")
            return local ?? defaults.defaultsRoot.Element(section);
        if (UsesIndividualOverrides(root) && section != "GlobalVariables")
        {
            var inherited = defaults.defaultsRoot.Element(section);
            if (section != "DownloadSettings") return local ?? inherited;
            if (local is null) return inherited;
            var merged = new XElement(inherited ?? new XElement(section));
            foreach (var element in local.Elements())
            {
                merged.Elements(element.Name).Remove();
                merged.Add(new XElement(element));
            }
            return merged;
        }
        return ReadOverride(root) switch
        {
            false => defaults.defaultsRoot.Element(section),
            true => local,
            _ => local is { HasElements: true } ? local : defaults.defaultsRoot.Element(section),
        };
    }

    internal static void Attach(XDocument workspace, XElement settings)
    {
        workspace.RemoveAnnotations<WorkspaceDefaults>();
        workspace.AddAnnotation(new WorkspaceDefaults(settings));
    }
}
