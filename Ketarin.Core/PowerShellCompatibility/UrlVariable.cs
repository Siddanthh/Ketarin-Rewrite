using System;
using System.Collections.Generic;
using System.Data;

namespace Ketarin
{
    public sealed class UrlVariable : ICloneable
    {
        public enum Type { StartEnd, RegularExpression, Textual }

        public UrlVariable(string name, ApplicationJob.UrlVariableCollection collection)
        {
            Name = name;
            Parent = collection;
        }

        public static Func<string, string, bool> FindPlaceholder { get; set; }
        public static Func<string, string, string, ApplicationJob, string> ReplacePlaceholder { get; set; }
        public static Action<UrlVariable, Dictionary<string, string>> HydrateVariable { get; set; }

        public void Hydrate(IDataReader reader) { HydrateVariable(this, ApplicationJob.ReadLegacyRow(reader)); }

        public void Save(IDbTransaction transaction, Guid parentJobGuid)
        {
            LegacyScriptRows.SaveVariable(transaction, parentJobGuid, Name ?? "", Url ?? "", StartText ?? "", EndText ?? "",
                Regex ?? "", CachedContent, (int)VariableType, TextualContent ?? "", RegexRightToLeft, PostData ?? "");
        }

        public void ApplyHydratedFields(UrlVariable source)
        {
            Name = source.Name;
            VariableType = source.VariableType;
            Url = source.Url;
            Regex = source.Regex;
            RegexRightToLeft = source.RegexRightToLeft;
            StartText = source.StartText;
            EndText = source.EndText;
            TextualContent = source.TextualContent;
            CachedContent = source.CachedContent;
            PostData = source.PostData;
        }

        public static bool IsVariableUsedInString(string name, string formatString) { return FindPlaceholder(name, formatString); }

        public static string Replace(string formatString, string varname, string content, ApplicationJob context = null)
        {
            return ReplacePlaceholder(formatString, varname, content, context);
        }

        public string Name { get; set; }
        public sealed class GlobalUrlVariableCollection : ApplicationJob.UrlVariableCollection
        {
            public static Action<GlobalUrlVariableCollection> SaveVariables { get; set; }
            public void Save() { SaveVariables(this); }
        }

        public static GlobalUrlVariableCollection GlobalVariables { get; set; }
        public static Action ReloadGlobals { get; set; }
        public static void ReloadGlobalVariables() { ReloadGlobals(); }
        public ApplicationJob.UrlVariableCollection Parent { get; set; }
        public Type VariableType { get; set; }
        public string Url { get; set; }
        public string Regex { get; set; }
        public bool RegexRightToLeft { get; set; }
        public string StartText { get; set; }
        public string EndText { get; set; }
        public string TextualContent { get; set; }
        public string CachedContent { get; set; }
        public string PostData { get; set; }
        public bool IsEmpty { get { return string.IsNullOrEmpty(Url) && VariableType != Type.Textual; } }
        public bool WasFetched { get; private set; }

        public void SetFetchState(bool fetched) { WasFetched = fetched; }

        public object Clone() { return MemberwiseClone(); }
        public override string ToString() { return Name; }
    }
}
