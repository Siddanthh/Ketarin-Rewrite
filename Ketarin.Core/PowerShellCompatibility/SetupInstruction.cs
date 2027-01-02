using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Xml;

namespace Ketarin
{
    public enum ScriptType { CS, Batch, PowerShell, Python }

    public class SetupInstruction : ICloneable
    {
        private const string SchemaInstance = "http://www.w3.org/2001/XMLSchema-instance";
        private XmlElement definition;

        protected SetupInstruction()
        {
            definition = new XmlDocument().CreateElement("SetupInstruction");
            var type = definition.OwnerDocument.CreateAttribute("xsi", "type", SchemaInstance);
            type.Value = GetType().Name;
            definition.Attributes.Append(type);
        }

        public ApplicationJob Application { get; set; }
        public virtual string Name { get { return "Setup instruction"; } }
        public static Action<SetupInstruction> ExecuteStep { get; set; }

        public virtual void Execute()
        {
            if (Application == null) throw new InvalidOperationException("Assign the instruction to a job before executing it.");
            ExecuteStep(this);
        }

        public object Clone() { return ReadXml(GetDefinition(), Application); }

        public void Save(IDbTransaction transaction, int position)
        {
            var step = GetDefinition();
            var type = step.GetAttribute("type", SchemaInstance);
            if (type.Length == 0) throw new InvalidDataException("The setup instruction has no type.");
            var legacy = step.OwnerDocument.CreateElement(type);
            foreach (XmlNode node in step.ChildNodes)
                if (node is XmlElement) legacy.AppendChild(node.CloneNode(true));
            LegacyScriptRows.SaveSetupInstruction(transaction, Application == null ? Guid.Empty : Application.Guid,
                position, legacy.OuterXml);
        }

        public static SetupInstruction ReadXml(XmlElement element, ApplicationJob job)
        {
            SetupInstruction instruction;
            switch (element.GetAttribute("type", SchemaInstance))
            {
                case "CopyFileInstruction": instruction = new CopyFileInstruction(); break;
                case "CloseProcessInstruction": instruction = new CloseProcessInstruction(); break;
                case "CustomSetupInstruction": instruction = new CustomSetupInstruction(); break;
                case "StartProcessInstruction": instruction = new StartProcessInstruction(); break;
                default: instruction = new SetupInstruction(); break;
            }
            instruction.definition = (XmlElement)element.CloneNode(true);
            instruction.Application = job;
            return instruction;
        }

        public virtual XmlElement GetDefinition() { return (XmlElement)definition.CloneNode(true); }
        public override string ToString() { return Name; }
        protected string Read(string field, string fallback = "") { return definition[field] == null ? fallback : definition[field].InnerText; }
        protected void Write(string field, string value)
        {
            var element = definition[field] ?? (XmlElement)definition.AppendChild(definition.OwnerDocument.CreateElement(field));
            element.InnerText = value ?? "";
        }
    }

    public sealed class CopyFileInstruction : SetupInstruction
    {
        public override string Name { get { return "Copy file"; } }
        public string Source { get { return Read("Source", "{file}"); } set { Write("Source", value); } }
        public string Target { get { return Read("Target"); } set { Write("Target", value); } }
        public override string ToString() { return string.Format("Copy \"{0}\" to \"{1}\"", Source, Target); }
    }

    public sealed class CloseProcessInstruction : SetupInstruction
    {
        public override string Name { get { return "Close process"; } }
        public string ProcessName { get { return Read("ProcessName"); } set { Write("ProcessName", value); } }
        public override string ToString() { return "Close " + ProcessName; }
    }

    public sealed class CustomSetupInstruction : SetupInstruction
    {
        public override string Name { get { return "Custom script"; } }
        public string Code { get { return Read("Code"); } set { Write("Code", value); } }
        public override string ToString() { return Code.Split(new[] { '\n' }, 2)[0]; }
        public ScriptType Type
        {
            get { ScriptType result; return Enum.TryParse(Read("Type"), out result) ? result : ScriptType.Batch; }
            set { Write("Type", value.ToString()); }
        }
    }

    public sealed class StartProcessInstruction : SetupInstruction
    {
        private Dictionary<string, string> environment;
        public override string Name { get { return "Start process"; } }
        public string FileName { get { return Read("FileName"); } set { Write("FileName", value); } }
        public string Parameters { get { return Read("Parameters"); } set { Write("Parameters", value); } }
        public override string ToString()
        {
            return string.IsNullOrEmpty(Parameters) ? FileName
                : string.Format("Start \"{0}\" with following parameters: {1}", FileName, Parameters);
        }
        public bool WaitForExit
        {
            get
            {
                var value = Read("WaitForExit");
                bool wait;
                return value.Trim() != "0" && (!bool.TryParse(value, out wait) || wait);
            }
            set { Write("WaitForExit", XmlConvert.ToString(value)); }
        }
        public Dictionary<string, string> EnvironmentVariables
        {
            get
            {
                if (environment != null) return environment;
                environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (XmlElement item in GetDefinition().SelectNodes("EnvironmentVariables/item"))
                {
                    var name = item.SelectSingleNode("key/string");
                    var value = item.SelectSingleNode("value/string");
                    if (name != null && name.InnerText.Length > 0)
                        environment[name.InnerText] = value == null ? "" : value.InnerText;
                }
                return environment;
            }
            set { environment = value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
        }

        public override XmlElement GetDefinition()
        {
            var element = base.GetDefinition();
            if (environment == null) return element;
            var document = element.OwnerDocument;
            var previous = element["EnvironmentVariables"];
            if (previous != null) element.RemoveChild(previous);
            var variables = element.AppendChild(document.CreateElement("EnvironmentVariables"));
            foreach (var entry in environment)
            {
                var item = variables.AppendChild(document.CreateElement("item"));
                var key = item.AppendChild(document.CreateElement("key"));
                key.AppendChild(document.CreateElement("string")).InnerText = entry.Key;
                var value = item.AppendChild(document.CreateElement("value"));
                value.AppendChild(document.CreateElement("string")).InnerText = entry.Value ?? "";
            }
            return element;
        }
    }
}
