"""Exercise PowerShell transaction writers and single-step setup on disposable data."""

import json
import os
import sqlite3
import subprocess
from contextlib import closing
from pathlib import Path
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET


DLL = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
HOOK = r"""
$ErrorActionPreference = 'Stop'
Add-Type -ReferencedAssemblies System.Data -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;

public sealed class FixtureConnection : IDbConnection {
    public string ConnectionString {get;set;}
    public int ConnectionTimeout {get { return 0; }}
    public string Database {get { return "fixture"; }}
    public ConnectionState State {get { return ConnectionState.Open; }}
    public void Open() {}
    public void Close() {}
    public void Dispose() {}
    public void ChangeDatabase(string name) { throw new NotSupportedException(); }
    public IDbTransaction BeginTransaction() { return new FixtureTransaction(this); }
    public IDbTransaction BeginTransaction(IsolationLevel level) { return BeginTransaction(); }
    public IDbCommand CreateCommand() { return new FixtureCommand { Connection = this }; }
}
public sealed class FixtureTransaction : IDbTransaction {
    public FixtureTransaction(IDbConnection connection) { Connection = connection; }
    public IDbConnection Connection {get;private set;}
    public IsolationLevel IsolationLevel {get { return IsolationLevel.Serializable; }}
    public readonly List<object> Pending = new List<object>();
    public readonly List<object> Committed = new List<object>();
    public void Commit() { Committed.AddRange(Pending); Pending.Clear(); }
    public void Rollback() { Pending.Clear(); }
    public void Dispose() { Rollback(); }
}
public sealed class FixtureCommand : IDbCommand {
    private readonly SqlCommand parameters = new SqlCommand();
    public string CommandText {get;set;}
    public int CommandTimeout {get;set;}
    public CommandType CommandType {get;set;}
    public IDbConnection Connection {get;set;}
    public IDbTransaction Transaction {get;set;}
    public UpdateRowSource UpdatedRowSource {get;set;}
    public IDataParameterCollection Parameters {get { return parameters.Parameters; }}
    public IDbDataParameter CreateParameter() { return new SqlParameter(); }
    public void Dispose() { parameters.Dispose(); }
    public void Cancel() { throw new NotSupportedException(); }
    public void Prepare() { throw new NotSupportedException(); }
    public IDataReader ExecuteReader() { throw new NotSupportedException(); }
    public IDataReader ExecuteReader(CommandBehavior behavior) { throw new NotSupportedException(); }
    public object ExecuteScalar() { throw new NotSupportedException(); }
    public int ExecuteNonQuery() {
        var transaction = (FixtureTransaction)Transaction;
        if (transaction.Connection != Connection) throw new InvalidOperationException("Incorrect transaction");
        var values = new Dictionary<string,object>();
        foreach (IDataParameter parameter in Parameters) {
            values.Add(parameter.ParameterName.TrimStart('@'), parameter.Value == DBNull.Value ? null : parameter.Value);
        }
        transaction.Pending.Add(new { Sql = CommandText, Values = values });
        return 1;
    }
}
'@

$job = [Ketarin.ApplicationJob]::new()
$job.Guid = [guid]'6b1150e0-77ea-49fd-a04b-8f840957d372'
$job.Name = 'Standalone setup'
$job.PreviousLocation = Join-Path $env:KETARIN_TEST_ROWS_DIR 'package.bin'
$variable = [Ketarin.UrlVariable]::new('version', $job.Variables)
$variable.VariableType = 'RegularExpression'; $variable.Regex = 'version=(.*)'
$variable.Url = 'https://example.test/release'; $variable.PostData = 'page=2'

$step = [Ketarin.CopyFileInstruction]::new()
$step.Application = $job; $step.Target = 'standalone.bin'
$fileToken = '{' + 'file}'
if ($step.Source -cne $fileToken) { throw 'copy source did not default to the package' }
$other = $step.Clone(); $other.Target = 'should-not-run.bin'
$job.SetupInstructions.Add($other)
$step.Execute()
if ($step.Target -cne 'standalone.bin' -or ![object]::ReferenceEquals($other.Application, $job) -or
    [IO.File]::Exists((Join-Path $env:KETARIN_TEST_ROWS_DIR 'should-not-run.bin'))) { throw 'single-step execution or copy clone failed' }
$start = [Ketarin.StartProcessInstruction]::new()
$start.Application = $job
$start.FileName = 'fixture.exe'
$start.EnvironmentVariables.Add('stale', 'old')
$overrides = [System.Collections.Generic.Dictionary[string,string]]::new()
$overrides.Add('fixture', 'original')
$start.EnvironmentVariables = $overrides
if (!$start.WaitForExit -or ![object]::ReferenceEquals($start.EnvironmentVariables, $overrides) -or
    $start.ToString() -cne 'fixture.exe') { throw 'legacy process environment or description failed' }
$start.Parameters = '--quiet'
$close = [Ketarin.CloseProcessInstruction]::new()
$close.ProcessName = 'fixture'
$custom = [Ketarin.CustomSetupInstruction]::new()
$custom.Code = "first`nsecond"
if ($start.ToString() -cne 'Start "fixture.exe" with following parameters: --quiet' -or
    $step.ToString() -cne ('Copy "' + $fileToken + '" to "standalone.bin"') -or
    $close.ToString() -cne 'Close fixture' -or $custom.ToString() -cne 'first' -or
    $custom.Name -cne 'Custom script') { throw 'legacy setup step description failed' }
$startClone = $start.Clone()
$startClone.EnvironmentVariables['fixture'] = 'changed'
if ($start.EnvironmentVariables['fixture'] -cne 'original') { throw 'process environment clone reused its source' }

$connection = [FixtureConnection]::new()
$aborted = $connection.BeginTransaction()
$variable.Save($aborted, $job.Guid)
if ($aborted.Pending.Count -ne 1 -or $aborted.Committed.Count -ne 0) { throw 'variable writer owned the caller transaction' }
$rolledBack = @($aborted.Pending | ForEach-Object { $_ })
$aborted.Rollback()
if ($aborted.Pending.Count -ne 0) { throw 'fixture rollback failed' }
$committed = $connection.BeginTransaction()
$variable.Save($committed, $job.Guid)
$other.Save($committed, 2)
$step.Save($committed, 1)
$start.Save($committed, 3)
if ($committed.Pending.Count -ne 4 -or $committed.Committed.Count -ne 0) { throw 'setup writer owned the caller transaction' }
$committed.Commit()
$json = ConvertTo-Json -InputObject @{ RolledBack = $rolledBack; Committed = @($committed.Committed | ForEach-Object { $_ }) } -Depth 8
[IO.File]::WriteAllText((Join-Path $env:KETARIN_TEST_ROWS_DIR 'commands.json'), $json)
"""

with TemporaryDirectory(prefix="ketarin transactional setup ") as scratch:
    folder = Path(scratch)
    profile = folder / "workspace.xml"
    root = ET.fromstring("<Jobs><GlobalHooks><ExecuteBatchCommandType>PowerShell</ExecuteBatchCommandType>"
                         "<ExecuteBatchCommand/></GlobalHooks></Jobs>")
    root.find("GlobalHooks/ExecuteBatchCommand").text = HOOK
    ET.ElementTree(root).write(profile)
    (folder / "package.bin").write_bytes(b"disposable package")
    env = os.environ | {"KETARIN_TEST_ROWS_DIR": str(folder), "KETARIN_SHARED_VARIABLES": str(folder / "globals.xml")}
    result = subprocess.run(["dotnet", str(DLL), "update-profile", str(profile), "--run-hooks"], env=env,
                            capture_output=True, text=True, timeout=45)
    assert result.returncode == 0, result
    assert (folder / "standalone.bin").read_bytes() == b"disposable package"
    captured = json.loads((folder / "commands.json").read_text(encoding="utf-8"))
    database = folder / "legacy.db"
    with closing(sqlite3.connect(database)) as connection:
        connection.executescript("""
            CREATE TABLE jobs (JobGuid TEXT, ApplicationName TEXT);
            INSERT INTO jobs VALUES ('6B1150E0-77EA-49FD-A04B-8F840957D372', 'Standalone setup');
            CREATE TABLE variables (JobGuid TEXT, VariableName TEXT, Url TEXT, StartText TEXT, EndText TEXT,
                RegularExpression TEXT, CachedContent TEXT, VariableType INTEGER, TextualContent TEXT,
                RegexRightToLeft INTEGER, PostData TEXT);
            CREATE TABLE setupinstructions (JobGuid TEXT, Position INTEGER, Data TEXT);
        """)
        for statement in captured["RolledBack"]:
            connection.execute(statement["Sql"], statement["Values"])
        connection.rollback()
        assert connection.execute("SELECT COUNT(*) FROM variables").fetchone() == (0,)
        for statement in captured["Committed"]:
            connection.execute(statement["Sql"], statement["Values"])
        connection.commit()
        assert connection.execute("SELECT CachedContent IS NULL, PostData FROM variables").fetchone() == (1, "page=2")
    imported = folder / "imported.xml"
    result = subprocess.run(["dotnet", str(DLL), "import-legacy", str(database), str(imported)], env=env,
                            capture_output=True, text=True, timeout=30)
    assert result.returncode == 0, result
    record = ET.parse(imported).find("ApplicationJob")
    assert record.findtext("Variables/item/value/UrlVariable/Regex") == "version=(.*)"
    steps = record.findall("SetupInstructions/SetupInstruction")
    assert [step.findtext("Target") for step in steps[:2]] == ["standalone.bin", "should-not-run.bin"]
    assert len(steps) == 3 and steps[2].findtext("Parameters") == "--quiet"
    assert [(entry.findtext("key/string"), entry.findtext("value/string"))
            for entry in steps[2].findall("EnvironmentVariables/item")] == [("fixture", "original")]
    print("PASS: transaction ownership, nullable cache, ordered setup import, direct execution and isolated clones.")
