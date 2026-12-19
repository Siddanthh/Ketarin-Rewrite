#nullable enable
using System;
using System.Collections.Generic;
using System.Data;

internal static class LegacyScriptRows
{
    internal static void SaveVariable(IDbTransaction transaction, Guid job, string name, string url, string start,
        string end, string regex, string? cache, int type, string text, bool rightToLeft, string postData)
    {
        Insert(transaction, "variables", new Dictionary<string, object>
        {
            { "JobGuid", job.ToString("D").ToUpperInvariant() }, { "VariableName", name }, { "Url", url },
            { "StartText", start }, { "EndText", end }, { "RegularExpression", regex },
            { "CachedContent", (object?)cache ?? DBNull.Value }, { "VariableType", type },
            { "TextualContent", text }, { "RegexRightToLeft", rightToLeft }, { "PostData", postData },
        });
    }

    internal static void SaveSetupInstruction(IDbTransaction transaction, Guid job, int position, string xml)
    {
        if (job == Guid.Empty)
            throw new InvalidOperationException("Assign the instruction to a job with a GUID before saving it to a legacy database.");
        Insert(transaction, "setupinstructions", new Dictionary<string, object>
        {
            { "JobGuid", job.ToString("D").ToUpperInvariant() }, { "Position", position }, { "Data", xml },
        });
    }

    private static void Insert(IDbTransaction transaction, string table, Dictionary<string, object> fields)
    {
        if (transaction == null)
            throw new ArgumentNullException(nameof(transaction));
        var connection = transaction.Connection ?? throw new InvalidOperationException("The transaction has no active connection.");
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO {table} ({string.Join(", ", fields.Keys)}) VALUES (@{string.Join(", @", fields.Keys)})";
            foreach (var field in fields)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@" + field.Key;
                parameter.Value = field.Value;
                command.Parameters.Add(parameter);
            }
            command.ExecuteNonQuery();
        }
    }
}
