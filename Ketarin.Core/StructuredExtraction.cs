using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class StructuredExtraction
{
    internal static string? Extract(string type, XElement variable, string content, string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) throw new InvalidDataException("Enter a selector or JSONPath expression.");
        try
        {
            if (type == "JsonPath")
            {
                JToken root;
                try
                {
                    using var reader = new JsonTextReader(new StringReader(content)) { MaxDepth = 128, DateParseHandling = DateParseHandling.None };
                    root = JToken.Load(reader);
                    while (reader.Read())
                        if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Unexpected content after the JSON document.");
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException("The source did not return valid JSON. Use a JSON API URL or select CSS selector / regular expression for an HTML page.", error);
                }
                var value = root.SelectTokens(expression, errorWhenNoMatch: false).FirstOrDefault();
                return value is null ? null : value.Type == JTokenType.String ? (string?)value : value.ToString(Formatting.None);
            }
            var rootNode = ParseHtml(content);
            var selectors = SplitGroups(expression).Select(ParseSelector).ToArray();
            var selected = Descendants(rootNode).FirstOrDefault(node => selectors.Any(selector => Matches(node, selector, selector.Length - 1)));
            if (selected is null) return null;
            var attribute = ((string?)variable.Element("SelectorAttribute") ?? "").Trim();
            return attribute.Length > 0 ? selected.Attributes.GetValueOrDefault(attribute) : selected.Text.Trim();
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid JSONPath expression: " + error.Message, error); }
        catch (RegexMatchTimeoutException error) { throw new InvalidDataException("HTML selector parsing timed out.", error); }
    }

    private sealed class Node(string name, Node? parent)
    {
        public string Name { get; } = name;
        public Node? Parent { get; } = parent;
        public Dictionary<string,string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<object> Children { get; } = [];
        public string Text => string.Concat(Children.Select(child => child is Node node ? node.Text : (string)child));
    }
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly Regex Tokens = new("<!--[\\s\\S]*?-->|<![^>]*>|</?[A-Za-z][A-Za-z0-9:_-]*(?:[^>\"']|\"[^\"]*\"|'[^']*')*>|[^<]+|<", RegexOptions.Compiled, Timeout);
    private static readonly Regex Tag = new(@"^</?([\w:-]+)", RegexOptions.Compiled, Timeout);
    private static readonly Regex Attr = new("([^\\s=/>]+)(?:\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+)))?", RegexOptions.Compiled, Timeout);
    private static readonly HashSet<string> Void = new("area base br col embed hr img input link meta param source track wbr".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static Node ParseHtml(string html)
    {
        var root = new Node("#document", null); var current = root;
        int count = 0, depth = 0;
        foreach (Match token in Tokens.Matches(html))
        {
            if (++count > 1000000) throw new InvalidDataException("HTML page has too many elements.");
            var raw = token.Value;
            if (current.Name is "script" or "style" && !raw.StartsWith("</" + current.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (raw.StartsWith("<!", StringComparison.Ordinal)) continue;
            var tag = Tag.Match(raw);
            if (!tag.Success) { current.Children.Add(WebUtility.HtmlDecode(raw)); continue; }
            var name = tag.Groups[1].Value.ToLowerInvariant();
            if (raw.StartsWith("</", StringComparison.Ordinal))
            {
                var open = current;
                while (open.Parent is not null && open.Name != name) open = open.Parent;
                if (open.Parent is not null) { current = open.Parent; depth = Depth(current); }
                continue;
            }
            if (name is "li" or "p" or "tr" or "td" or "th" or "option" && current.Name == name && current.Parent is not null)
            { current = current.Parent; depth--; }
            var node = new Node(name, current); current.Children.Add(node);
            foreach (Match attr in Attr.Matches(raw[tag.Length..^1]))
            {
                var value = attr.Groups[2].Success ? attr.Groups[2].Value : attr.Groups[3].Success ? attr.Groups[3].Value : attr.Groups[4].Value;
                node.Attributes.TryAdd(attr.Groups[1].Value, WebUtility.HtmlDecode(value));
            }
            if (!Void.Contains(name) && !raw.EndsWith("/>", StringComparison.Ordinal))
            { if (++depth > 256) throw new InvalidDataException("HTML nesting exceeds 256 elements."); current = node; }
        }
        return root;
    }
    private static int Depth(Node node) { int depth = 0; while (node.Parent is not null) { depth++; node = node.Parent; } return depth; }
    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (var child in node.Children.OfType<Node>())
        { yield return child; foreach (var descendant in Descendants(child)) yield return descendant; }
    }
    private sealed record Part(char Relation, Func<Node,bool> Test);
    private static IEnumerable<string> SplitGroups(string selector)
    {
        var start = 0; int bracket = 0; char quote = '\0';
        for (int i = 0; i < selector.Length; i++)
        {
            var c = selector[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (c is '[' or '(') bracket++;
            if (c is ']' or ')') bracket--;
            if (c == ',' && bracket == 0) { yield return selector[start..i]; start = i+1; }
        }
        if (bracket != 0 || quote != '\0') throw new InvalidDataException("Unbalanced CSS selector.");
        yield return selector[start..];
    }
    private static Part[] ParseSelector(string input)
    {
        input = input.Trim(); var parts = new List<Part>(); char relation = ' '; int i = 0;
        while (i < input.Length)
        {
            int start = i, nesting = 0; char quote = '\0';
            while (i < input.Length)
            {
                var c = input[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; i++; continue; }
                if (c is '"' or '\'') quote = c;
                if (c is '[' or '(') nesting++;
                if (c is ']' or ')') nesting--;
                if (nesting == 0 && (char.IsWhiteSpace(c) || c is '>' or '+' or '~')) break;
                i++;
            }
            if (i == start) throw new InvalidDataException("Invalid CSS selector near " + input[i..]);
            parts.Add(new(relation, Compound(input[start..i])));
            while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
            relation = ' ';
            if (i < input.Length && input[i] is '>' or '+' or '~') { relation = input[i++]; while (i < input.Length && char.IsWhiteSpace(input[i])) i++; if (i == input.Length) throw new InvalidDataException("Incomplete CSS selector."); }
        }
        if (parts.Count == 0) throw new InvalidDataException("Empty CSS selector.");
        return parts.ToArray();
    }
    private static readonly Regex CompoundToken = new(@"\G(?:([#.]?)([\w-]+|\*)|\[\s*([\w:-]+)\s*(?:(\^=|\$=|\*=|~=|\|=|=)\s*(?:""([^""]*)""|'([^']*)'|([^\]\s]+))\s*)?\]|:(first-child|last-child|nth-child\(\d+\)))", RegexOptions.Compiled, Timeout);
    private static Func<Node,bool> Compound(string selector)
    {
        var tests = new List<Func<Node,bool>>(); int i = 0;
        while (i < selector.Length)
        {
            var m = CompoundToken.Match(selector, i);
            if (!m.Success) throw new InvalidDataException("Unsupported CSS selector near " + selector[i..]);
            if (m.Groups[2].Success)
            {
                var name = m.Groups[2].Value;
                tests.Add(m.Groups[1].Value switch
                {
                    "#" => n => n.Attributes.GetValueOrDefault("id") == name,
                    "." => n => (n.Attributes.GetValueOrDefault("class") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(name),
                    _ => n => name == "*" || n.Name.Equals(name, StringComparison.OrdinalIgnoreCase),
                });
            }
            else if (m.Groups[3].Success)
            {
                var name = m.Groups[3].Value; var op = m.Groups[4].Value;
                var value = m.Groups[5].Success ? m.Groups[5].Value : m.Groups[6].Success ? m.Groups[6].Value : m.Groups[7].Value;
                tests.Add(n => n.Attributes.TryGetValue(name, out var text) && (op switch
                {
                    "" => true, "=" => text == value, "^=" => text.StartsWith(value, StringComparison.Ordinal),
                    "$=" => text.EndsWith(value, StringComparison.Ordinal), "*=" => text.Contains(value, StringComparison.Ordinal),
                    "~=" => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(value),
                    "|=" => text == value || text.StartsWith(value + "-", StringComparison.Ordinal), _ => false,
                }));
            }
            else
            {
                var pseudo = m.Groups[8].Value;
                tests.Add(n => { var siblings = n.Parent?.Children.OfType<Node>().ToArray() ?? []; var index = Array.IndexOf(siblings, n);
                    return pseudo == "first-child" ? index == 0 : pseudo == "last-child" ? index == siblings.Length - 1 : index+1 == int.Parse(pseudo[10..^1]); });
            }
            i += m.Length;
        }
        return n => tests.All(test => test(n));
    }
    private static bool Matches(Node node, Part[] selector, int index)
    {
        if (!selector[index].Test(node)) return false;
        if (index == 0) return true;
        var parent = node.Parent;
        if (parent is null) return false;
        switch (selector[index].Relation)
        {
            case '>': return parent.Parent is not null && Matches(parent, selector, index-1);
            case '+': case '~':
                var previous = parent.Children.OfType<Node>().TakeWhile(n => n != node).Reverse();
                if (selector[index].Relation == '+') previous = previous.Take(1);
                return previous.Any(n => Matches(n, selector, index-1));
            default:
                while (parent.Parent is not null) { if (Matches(parent, selector, index-1)) return true; parent = parent.Parent; }
                return false;
        }
    }
}
