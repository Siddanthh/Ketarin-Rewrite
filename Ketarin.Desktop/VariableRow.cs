using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Xml.Linq;

namespace Ketarin.Desktop;

internal sealed class VariableTypeChoice : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}

internal sealed class VariableRow(XElement item) : INotifyPropertyChanged, IDataErrorInfo
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal XElement Item { get; } = item;
    internal string OriginalName { get; set; } = (string?)item.Element("key")?.Element("string") ?? "";
    internal XElement Variable => Item.Element("value")!.Element("UrlVariable")!;
    internal (string Url, string PostData, string Text)? PastedPreviewPage { get; set; }

    public string Name
    {
        get => (string?)Item.Element("key")?.Element("string") ?? "";
        set
        {
            Item.Element("key")!.SetElementValue("string", value.Trim());
            Variable.SetElementValue("Name", value.Trim());
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    public string Type
    {
        get => (string?)Variable.Element("VariableType")
            ?? (string.IsNullOrEmpty(Url) ? "Textual" : "");
        set
        {
            // Migrate older JSONPath definitions that stored their path in SelectorExpression.
            if (Type == "JsonPath" && Variable.Element("JsonPathExpression") is null)
            {
                Variable.SetElementValue("JsonPathExpression", Read("SelectorExpression"));
                Variable.Element("SelectorExpression")?.Remove();
            }
            if (value == "JsonPath" && Variable.Element("JsonPathExpression") is null)
                Variable.SetElementValue("JsonPathExpression", "");
            Write("VariableType", value);
            PropertyChanged?.Invoke(this, new(nameof(JsonPathExpression)));
            PropertyChanged?.Invoke(this, new(nameof(SelectorExpression)));
        }
    }

    public string Text { get => Read("TextualContent"); set => Write("TextualContent", value); }
    public string Url { get => Read("Url"); set => Write("Url", value); }
    public string Regex { get => Read("Regex"); set => Write("Regex", value); }
    public string RegexMatchIndex
    {
        get => Variable.Element("RegexMatchIndex")?.Value ?? "1";
        set => Write("RegexMatchIndex", value);
    }
    string IDataErrorInfo.Error => ((IDataErrorInfo)this)[nameof(RegexMatchIndex)];
    string IDataErrorInfo.this[string property] => property == nameof(RegexMatchIndex) && !JobVariables.TryRegexMatchIndex(RegexMatchIndex, out _)
        ? "Enter a positive whole number (1 or greater)." : "";
    public string SelectorExpression { get => Read("SelectorExpression"); set => Write("SelectorExpression", value); }
    public string JsonPathExpression
    {
        get => Variable.Element("JsonPathExpression")?.Value ?? (Type == "JsonPath" ? Read("SelectorExpression") : "");
        set
        {
            if (Type == "JsonPath" && Variable.Element("JsonPathExpression") is null) Variable.Element("SelectorExpression")?.Remove();
            Write("JsonPathExpression", value);
        }
    }
    internal string StructuredExpression => Type == "JsonPath" ? JsonPathExpression : SelectorExpression;
    public string SelectorAttribute { get => Read("SelectorAttribute"); set => Write("SelectorAttribute", value); }
    public string Start { get => Read("StartText"); set => Write("StartText", value); }
    public string End { get => Read("EndText"); set => Write("EndText", value); }
    public bool UseBrowser
    {
        get => bool.TryParse(Read("UseBrowser"), out var value) ? value : Name == "url" && (bool?)Item.Parent?.Parent?.Element("UseWebView2") == true;
        set { PastedPreviewPage = null; Write("UseBrowser", value ? "true" : "false"); }
    }
    public int BrowserDelay
    {
        get => JobVariables.BrowserDelay(Variable);
        set { PastedPreviewPage = null; Write("BrowserDelay", Math.Clamp(value, 0, 60).ToString(CultureInfo.InvariantCulture)); }
    }
    internal void RefreshBrowserSetting() { PastedPreviewPage = null; PropertyChanged?.Invoke(this, new(nameof(UseBrowser))); }
    public string PostData { get => Read("PostData"); set => Write("PostData", value); }
    public bool RightToLeft
    {
        get => bool.TryParse(Read("RegexRightToLeft"), out var value) && value;
        set => Write("RegexRightToLeft", value ? "true" : "false");
    }

    private string Read(string name) => (string?)Variable.Element(name) ?? "";
    private void Write(string name, string value, [CallerMemberName] string property = "")
    {
        if ((string?)Variable.Element(name) == value)
            return;
        Variable.SetElementValue(name, value);
        PropertyChanged?.Invoke(this, new(property));
    }
}
