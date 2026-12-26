# Variables and extraction
Use Job editor > Variables. Names are case-sensitive and references use {name}. Values and source URLs may reference other variables; circular definitions fail.

| Type | Extraction |
|---|---|
| Textual Content | Literal or nested values |
| URL (start/end) | Content between two markers |
| URL (Regular Expression) | Regex match or first successful capture group |
| CSS selector | First matching HTML element's text or attribute |
| JSONPath | First matching token in valid JSON |

Configure a source URL, Load, inspect the result, then Apply variables. Find searches within the preview; Go to match locates the current match. Ordinary HTTP retrieval supports POST data; browser retrieval is GET-only.

For a title Release v2.14.0, use Release v([\d.]+). The Match field selects the occurrence (1 = first; 3 = third). RTL counts matches from right to left. Leave Match blank to use 1. Non-positive or non-integer values cannot be saved; requesting a later match that does not exist reports an extraction error. Highlight the desired value in loaded source and use the regex suggestion context menu; review the generated pattern against future versions.

Global Settings > Downloads > Cache fetched pages is enabled by default. It reuses matching GET responses during a job run and within a variable editor session, without saving pages to disk. Load always requests a fresh response; POST requests are not cached.

JSON API example:
    
    {"tag_name":"v2.14.0","assets":[{"name":"tool-x64.zip","url":"https://example.org/tool-x64.zip"}]}

Use $.tag_name, $.assets[0].url or $.assets[?(@.name =~ /x64/)].url. Strings are returned without JSON quotes. A page containing HTML rather than JSON raises an invalid-JSON error.

CSS: for an anchor with class download, use a.download and attribute href (blank means element text). Combine relative URLs with the site base if necessary. The parser supports common tags, IDs, classes, attribute tests, descendant and child selectors and first-child/last-child/numeric nth-child, but is not a full browser CSS engine.

New definitions of previousversion, previousfile and downloadedversion are reserved; existing imported definitions can retain legacy behavior. Native version-producing sources supply their own version. See [reference](variable-reference.md) and [scope](profiles.md).

Use Insert, F2 or Delete in the variable list to add, rename or remove a variable. These are also available in its right-click menu; edits remain in the draft until Apply.
