using System;
using System.Collections.Specialized;
using System.Data;
using System.IO;
using System.Globalization;
using System.Net;
using System.Text;
using System.Collections.Generic;
using System.Xml;

namespace Ketarin
{
    public enum HashType { None, Md5, Crc, Sha1, Sha256, Sha512 }

    public sealed class ApplicationJob
    {
        public enum SourceType { FixedUrl, FileHippo, GitHubRelease, DotNetRelease, SourceForgeRelease, GitLabRelease, ForgejoRelease }
        public ApplicationJob() { InitializeJob(this); }

        private ApplicationJob(bool snapshot) { }

        public Guid Guid { get; set; }
        public string Name { get; set; }
        private UrlVariableCollection variables;
        public UrlVariableCollection Variables
        {
            get { return variables; }
            set
            {
                if (value == null) return;
                variables = value;
                variables.Parent = this;
                foreach (var entry in variables.Values)
                {
                    var variable = entry as UrlVariable;
                    if (variable != null) variable.Parent = variables;
                }
            }
        }

        public class UrlVariableCollection : OrderedDictionary
        {
            public UrlVariableCollection() : this(null) { }
            public UrlVariableCollection(ApplicationJob parent) : base(StringComparer.Ordinal) { Parent = parent; }
            public ApplicationJob Parent { get; set; }

            public static Func<UrlVariableCollection, string, DateTime, string, bool, bool, string> Expand { get; set; }

            public bool ContainsKey(string name) { return Contains(name); }
            public bool TryGetValue(string name, out UrlVariable value)
            {
                value = this[name] as UrlVariable;
                return value != null;
            }

            public bool HasVariableBeenDownloaded(string name)
            {
                UrlVariable variable;
                return TryGetValue(name, out variable) && variable.WasFetched;
            }

            public void ResetDownloadCount()
            {
                foreach (var entry in Values)
                {
                    var variable = entry as UrlVariable;
                    if (variable != null) variable.SetFetchState(false);
                }
            }

            public string ReplaceAllInString(string value) { return ReplaceAllInString(value, DateTime.MinValue); }
            public virtual string ReplaceAllInString(string value, DateTime fileDate, string filename = "",
                bool onlyCachedContent = false, bool skipGlobalVariables = false)
            {
                return Expand(this, value, fileDate, filename, onlyCachedContent, skipGlobalVariables);
            }
        }
        public List<SetupInstruction> SetupInstructions { get; set; } = new List<SetupInstruction>();
        public ScriptType ExecuteCommandType { get; set; } = ScriptType.Batch;
        public ScriptType ExecutePreCommandType { get; set; } = ScriptType.Batch;
        public HashType HashType { get; set; }
        public long LastFileSize { get; set; }
        public DateTime? LastFileDate { get; set; }
        public DateTime? LastUpdated { get; set; }
        public DateTime? DownloadDate { get; set; }
        public SourceType DownloadSourceType { get; set; }
        public bool CanBeShared { get; set; } = true;
        private bool shareApplication;
        public bool ShareApplication
        {
            get { return shareApplication && CanBeShared; }
            set { shareApplication = value && CanBeShared; }
        }
        public string SourceTemplate { get; set; }
        public XmlCDataSection SourceTemplateCdata
        {
            get { return new XmlDocument().CreateCDataSection(SourceTemplate ?? ""); }
            set { SourceTemplate = value == null ? "" : value.Data; }
        }

        public static DateTime? ReadMetadataDate(string value)
        {
            DateTime date;
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date)
                ? date : (DateTime?)null;
        }

        public static string FormatSavedValue(object value)
        {
            return value is DateTime
                ? ((DateTime)value).ToString("o", CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        // The Windows PowerShell host supplies the active profile's XML adapter.
        public static Action<ApplicationJob> InitializeJob { get; set; }
        public static Func<string, bool, bool, ApplicationJob[]> ReadJobs { get; set; }
        public static Func<object, string, ApplicationJob[], ApplicationJob> ImportTemplate { get; set; }
        public static Func<string, ApplicationJob> ReadPad { get; set; }
        public static Func<string, ApplicationJob> ReadPadXml { get; set; }
        public static Action ClearJobs { get; set; }
        public static Action<ApplicationJob, Dictionary<string, string>> HydrateJob { get; set; }
        public static Func<IEnumerable<ApplicationJob>, bool, Encoding, string> ExportJobs { get; set; }

        public static ApplicationJob ImportFromTemplateOrXml(object owner, string fileName, ApplicationJob[] jobs)
        {
            return ImportFromTemplateOrXml(owner, fileName, jobs, false);
        }

        public static ApplicationJob ImportFromTemplateOrXml(object owner, string xml, ApplicationJob[] jobs, bool isString)
        {
            return ImportTemplate(owner, isString ? xml : File.ReadAllText(xml), jobs);
        }

        public static ApplicationJob ImportFromPad(string fileName) { return ReadPad(fileName); }
        public static ApplicationJob ImportFromPad(HttpWebResponse response)
        {
            if (response == null) throw new ArgumentNullException("response");
            using (var reader = new StreamReader(response.GetResponseStream()))
                return ReadPadXml(reader.ReadToEnd());
        }

        public static void DeleteAll() { ClearJobs(); }

        public void Hydrate(IDataReader reader)
        {
            HydrateJob(this, ReadLegacyRow(reader));
        }

        internal static Dictionary<string, string> ReadLegacyRow(IDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException("reader");
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i);
                var value = reader.GetValue(i);
                var bytes = value as byte[];
                values[name] = value == DBNull.Value ? null
                    : bytes != null && bytes.Length == 16 && name.Equals("JobGuid", StringComparison.OrdinalIgnoreCase)
                        ? new Guid(bytes).ToString()
                        : value is DateTimeOffset ? ((DateTimeOffset)value).ToString("o", CultureInfo.InvariantCulture)
                        : FormatSavedValue(value);
            }
            return values;
        }

        public static DateTime GetLastModified(WebResponse response)
        {
            var http = response as HttpWebResponse;
            if (http == null) return DateTime.MaxValue;
            try { return http.LastModified; }
            catch (ProtocolViolationException) { return DateTime.Now; }
        }

        public static string GetXml(IEnumerable<ApplicationJob> jobs, bool isTemplate, Encoding encoding)
        {
            return ExportJobs(jobs, isTemplate, encoding);
        }

        public static ApplicationJob CreateSnapshot() { return new ApplicationJob(true); }

        public static ApplicationJob[] LoadFromXml(string xml) { return ReadJobs(xml, false, false); }

        public static ApplicationJob LoadOneFromXml(string xml)
        {
            var jobs = LoadFromXml(xml);
            return jobs.Length == 0 ? null : jobs[0];
        }

        public static ApplicationJob[] ImportFromXml(string path)
        {
            return ImportFromXmlString(File.ReadAllText(path), true);
        }

        public static ApplicationJob[] ImportFromXmlString(string xml, bool save)
        {
            return ReadJobs(xml, true, save);
        }

        public override string ToString() { return Name; }
    }
}
