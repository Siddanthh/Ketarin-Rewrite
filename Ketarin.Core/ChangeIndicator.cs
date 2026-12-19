using System.Xml.Linq;

internal static class ChangeIndicator
{
    internal static readonly XName ValueAttribute = XName.Get("changeIndicatorValue", "urn:ketarin:rewrite");
    internal static readonly XName NameAttribute = XName.Get("changeIndicatorName", "urn:ketarin:rewrite");

    internal static string? Name(XElement job) =>
        ((string?)job.Element("VariableChangeIndicator"))?.Trim().Trim('{', '}');

    internal static async Task<(string Name, string Value)?> ResolveAsync(
        XElement job, JobVariables variables, CancellationToken token)
    {
        var name = Name(job);
        if (string.IsNullOrEmpty(name))
            return null;
        var expression = "{" + name + "}";
        var value = await variables.ExpandAsync(expression, token);
        return value == expression ? null : (name, value);
    }

    internal static string? Previous(XElement job, string name) =>
        (string?)job.Attribute(NameAttribute) == name ? (string?)job.Attribute(ValueAttribute) : null;

    internal static void Save(XElement job, (string Name, string Value) indicator)
    {
        job.SetAttributeValue(NameAttribute, indicator.Name);
        job.SetAttributeValue(ValueAttribute, indicator.Value);
    }
}
