using System.Xml.Linq;

// Keep changes made to the live job during an editor session unless the draft edits the same field.
internal static class JobDraftMerge
{
    internal static XElement Merge(XElement original, XElement current, XElement draft)
    {
        if (XNode.DeepEquals(current, original))
            return new XElement(draft);
        var merged = new XElement(current);
        foreach (var name in original.Elements().Concat(draft.Elements()).Select(field => field.Name).Distinct())
        {
            var next = draft.Elements(name).ToArray();
            if (original.Elements(name).SequenceEqual(next, XNode.EqualityComparer))
                continue;
            merged.Elements(name).Remove();
            merged.Add(next.Select(field => new XElement(field)));
        }
        foreach (var name in original.Attributes().Concat(draft.Attributes()).Select(attribute => attribute.Name).Distinct())
        {
            var next = (string?)draft.Attribute(name);
            if ((string?)original.Attribute(name) != next)
                merged.SetAttributeValue(name, next);
        }
        return merged;
    }
}
