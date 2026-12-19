using System.Data;
using System.Xml.Linq;

namespace Ketarin;

internal class SetupInstruction : ICloneable
{
    protected readonly XElement Definition;

    protected SetupInstruction(XElement? definition = null)
    {
        Definition = definition is null
            ? new XElement("SetupInstruction", new XAttribute(SetupPlan.InstructionType, GetType().Name))
            : new XElement(definition);
    }

    public ApplicationJob? Application { get; set; }
    public virtual string Name => "Setup instruction";
    public virtual void Execute() => (Application ?? throw new InvalidOperationException("Assign the setup instruction to a job."))
        .RunSetupInstruction(ToXml());

    public void Save(IDbTransaction transaction, int position)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var id = Application?.Guid ?? Guid.Empty;
        if (id == Guid.Empty)
            throw new InvalidOperationException("Assign the instruction to a job with a GUID before saving it to a legacy database.");
        var connection = transaction.Connection ?? throw new InvalidOperationException("The transaction has no active connection.");
        var definition = ToXml();
        var type = (string?)definition.Attribute(SetupPlan.InstructionType)
            ?? throw new InvalidDataException("The setup instruction has no type.");
        var data = new XElement(type, definition.Elements()).ToString();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO setupinstructions (JobGuid, Position, Data) VALUES (@JobGuid, @Position, @Data)";
        void Parameter(string name, object value, DbType type)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        Parameter("@JobGuid", id.ToString("D").ToUpperInvariant(), DbType.String);
        Parameter("@Position", position, DbType.Int32);
        Parameter("@Data", data, DbType.String);
        command.ExecuteNonQuery();
    }

    public object Clone()
    {
        var copy = FromXml(ToXml());
        copy.Application = Application;
        return copy;
    }
    public override string ToString() => Name;

    internal virtual XElement ToXml() => new(Definition);
    protected string Read(string field) => (string?)Definition.Element(field) ?? "";
    protected void Write(string field, object value) => Definition.SetElementValue(field, value);
    internal static SetupInstruction FromXml(XElement definition) => (string?)definition.Attribute(SetupPlan.InstructionType) switch
    {
        nameof(CopyFileInstruction) => new CopyFileInstruction(definition),
        nameof(StartProcessInstruction) => new StartProcessInstruction(definition),
        nameof(CloseProcessInstruction) => new CloseProcessInstruction(definition),
        nameof(CustomSetupInstruction) => new CustomSetupInstruction(definition),
        _ => new SetupInstruction(definition),
    };
}

internal sealed class CopyFileInstruction(XElement? definition = null) : SetupInstruction(definition)
{
    public override string Name => "Copy file";
    public string Source
    {
        get => (string?)Definition.Element("Source") ?? SetupPlan.DefaultCopySource;
        set => Write("Source", value);
    }
    public string Target { get => Read("Target"); set => Write("Target", value); }
    public override string ToString() => $"Copy \"{Source}\" to \"{Target}\"";
}

internal sealed class CloseProcessInstruction(XElement? definition = null) : SetupInstruction(definition)
{
    public override string Name => "Close process";
    public string ProcessName { get => Read("ProcessName"); set => Write("ProcessName", value); }
    public override string ToString() => $"Close {ProcessName}";
}

internal sealed class CustomSetupInstruction(XElement? definition = null) : SetupInstruction(definition)
{
    public override string Name => "Custom script";
    public string Code { get => Read("Code"); set => Write("Code", value); }
    public override string ToString() => Code.Split('\n', 2)[0];
    public ScriptType Type
    {
        get => Enum.TryParse<ScriptType>(Read("Type"), out var kind) ? kind : ScriptType.Batch;
        set => Write("Type", value);
    }
}

internal sealed class StartProcessInstruction(XElement? definition = null) : SetupInstruction(definition)
{
    private Dictionary<string, string>? environment;
    public override string Name => "Start process";
    public string FileName { get => Read("FileName"); set => Write("FileName", value); }
    public string Parameters { get => Read("Parameters"); set => Write("Parameters", value); }
    public override string ToString() => string.IsNullOrEmpty(Parameters)
        ? FileName : $"Start \"{FileName}\" with following parameters: {Parameters}";
    public bool WaitForExit
    {
        get => !bool.TryParse(Read("WaitForExit"), out var wait) || wait;
        set => Write("WaitForExit", value);
    }

    public Dictionary<string, string> EnvironmentVariables
    {
        get
        {
            if (environment is not null)
                return environment;
            environment = new(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Definition.Element("EnvironmentVariables")?.Elements("item") ?? [])
            {
                if ((string?)entry.Element("key")?.Element("string") is { Length: > 0 } key)
                    environment[key] = (string?)entry.Element("value")?.Element("string") ?? "";
            }
            return environment;
        }
        set => environment = value ?? new(StringComparer.OrdinalIgnoreCase);
    }

    internal override XElement ToXml()
    {
        var xml = base.ToXml();
        if (environment is not null)
        {
            xml.Element("EnvironmentVariables")?.Remove();
            xml.Add(new XElement("EnvironmentVariables", environment.Select(entry => new XElement("item",
                new XElement("key", new XElement("string", entry.Key)), new XElement("value", new XElement("string", entry.Value))))));
        }
        return xml;
    }
}
