import os
import sqlite3
import subprocess
import xml.etree.ElementTree as ET
from contextlib import closing
from pathlib import Path
from tempfile import TemporaryDirectory
from uuid import UUID


dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"

with TemporaryDirectory() as temp:
    folder = Path(temp)
    source = folder / "old.db"
    destination = folder / "migrated.xml"
    globals_file = folder / "globals.xml"
    with closing(sqlite3.connect(source)) as db:
        db.executescript("""
            CREATE TABLE jobs (JobId INTEGER PRIMARY KEY, ApplicationName TEXT, FixedDownloadUrl TEXT,
                               VariableChangeIndicator TEXT, VariableChangeIndicatorLastContent TEXT);
            CREATE TABLE variables (JobId INTEGER, VariableName TEXT, Url TEXT, RegularExpression TEXT, CachedContent TEXT);
            CREATE TABLE snippets (SnippetGuid TEXT, Name TEXT, Type TEXT, Text TEXT);
            CREATE TABLE settings (SettingPath TEXT, SettingValue TEXT);
            INSERT INTO jobs VALUES(10, 'Old job', 'https://example.test/package.zip', 'release', '');
            INSERT INTO variables VALUES(0, 'global', '', '', 'café');
            INSERT INTO variables VALUES(10, 'release', 'https://example.test', 'version=(.*)', '');
            INSERT INTO variables VALUES(99, 'orphan', 'https://example.test', 'ignore', '');
            INSERT INTO snippets VALUES('96faf008-f72a-4997-8cc7-e9799c6fea83', 'Legacy', '2', 'echo snippet');
        """)
        db.execute("INSERT INTO settings VALUES (?, ?)", ("DefaultApplication", """System.String:
            <Jobs><ApplicationJob Guid="729d00b7-3074-4305-b819-90b71dd74709">
              <Name>Default application</Name><Category>Tools</Category><TargetPath>downloads</TargetPath>
              <PreviousLocation>old.zip</PreviousLocation>
            </ApplicationJob></Jobs>"""))
        db.execute("ALTER TABLE jobs ADD COLUMN JobGuid TEXT")
        db.execute("UPDATE jobs SET JobGuid='5d11d9c8-e6fd-488d-978e-d39efb2fe4a3' WHERE JobId=10")
        db.executescript("""
            CREATE TABLE setuplists (ListGuid TEXT UNIQUE, Name TEXT);
            CREATE TABLE setuplists_applications (ListGuid TEXT, JobGuid TEXT, UNIQUE(ListGuid, JobGuid));
            INSERT INTO setuplists VALUES('b19d5aed-65f7-475c-bf94-91d50d08ea93', 'Shared');
            INSERT INTO setuplists VALUES('fdd5c2c0-356d-4295-a79a-dc76fb78f9e1', 'Shared');
            INSERT INTO setuplists VALUES('17ede574-1eb4-408b-8ef8-c11f2b20c613', 'shared');
            INSERT INTO setuplists_applications VALUES
                ('b19d5aed-65f7-475c-bf94-91d50d08ea93', '5d11d9c8-e6fd-488d-978e-d39efb2fe4a3'),
                ('17ede574-1eb4-408b-8ef8-c11f2b20c613', '5d11d9c8-e6fd-488d-978e-d39efb2fe4a3');
        """)
        db.execute("CREATE TABLE setupinstructions (JobGuid TEXT, Position INTEGER, Data TEXT)")
        db.execute("INSERT INTO setupinstructions VALUES (?, ?, ?)", ("5d11d9c8-e6fd-488d-978e-d39efb2fe4a3", 0,
            "<CopyFileInstruction><Source>package.zip</Source><Target>installed.zip</Target></CopyFileInstruction>"))
        db.executemany("INSERT INTO settings VALUES (?, ?)", [
            ("CustomColumn", "System.String:{version}"),
            ("CustomColumn2", "System.String:{category}"),
            ("ThreadCount", "System.Int32:20"),
            ("SegmentCount", "System.Int32:20"),
            ("RetryCount", "System.Int32:20"),
            ("ConnectionTimeout", "AAEAAAD/////AQAAAAAAAAAEAQAAAA5TeXN0ZW0uRGVjaW1hbAQAAAAFZmxhZ3MCaGkCbG8DbWlkAAAAAAgICAgAAAAAAAAAAC0AAAAAAAAACw=="),
        ])
        db.commit()

    def invoke(*args, exit_code=0):
        result = subprocess.run(["dotnet", str(dll), *map(str, args)], capture_output=True, text=True, timeout=20,
                                env=os.environ | {"KETARIN_SHARED_VARIABLES": str(globals_file)})
        assert result.returncode == exit_code, result
        return result.stdout

    original = source.read_bytes()
    invoke("import-legacy", source, destination)
    restored = ET.parse(destination)
    job = restored.find("ApplicationJob")
    assert UUID(job.attrib["Guid"]).int
    assert job.attrib["{urn:ketarin:rewrite}changeIndicatorValue"] == ""
    assert job.attrib["{urn:ketarin:rewrite}changeIndicatorName"] == "release"
    variables = job.findall("Variables/item/value/UrlVariable")
    assert [(variable.findtext("Name"), variable.findtext("VariableType")) for variable in variables] == [
        ("release", "RegularExpression")
    ]
    assert restored.findtext("GlobalVariables/item/value/UrlVariable/TextualContent") == "café"
    assert restored.find("Snippets/Snippet").attrib["Guid"] == "96faf008-f72a-4997-8cc7-e9799c6fea83"
    defaults = restored.find("JobDefaults/ApplicationJob")
    assert defaults is not None and defaults.findtext("Name") == "Default application"
    assert defaults.findtext("TargetPath") == "downloads" and defaults.findtext("Category") == "Tools"
    assert defaults.find("PreviousLocation") is None and "Guid" not in defaults.attrib
    assert [(column.get("Name"), column.text) for column in restored.findall("CustomColumns/Column")] == [
        ("Custom Value", "{version}"), ("Custom Value 2", "{category}"),
    ]
    assert [restored.findtext(f"DownloadSettings/{name}") for name in
            ("ThreadCount", "SegmentCount", "RetryCount", "ConnectionTimeout")] == ["20", "20", "19", "45"]
    assert "Imported 1" in invoke("import-globals", source)
    first_import = globals_file.read_bytes()
    assert "Imported 0" in invoke("import-globals", source)
    assert globals_file.read_bytes() == first_import
    assert source.read_bytes() == original
    assert ET.parse(globals_file).findtext("item/value/UrlVariable/TextualContent") == "café"
    ET.SubElement(job, "UserNotes").text = "Edited after migration"
    restored.write(destination, encoding="utf-8")
    migrated_db = folder / "migrated.db"
    exported = folder / "exported.xml"
    reimported = folder / "reimported.db"
    checked = folder / "checked.xml"
    invoke("convert", destination, migrated_db)
    invoke("convert", migrated_db, exported)
    invoke("convert", exported, reimported)
    invoke("convert", reimported, checked)
    final = ET.parse(checked).find("ApplicationJob")
    assert final.attrib == job.attrib
    assert final.findtext("UserNotes") == "Edited after migration"
    assert final.findtext("Variables/item/value/UrlVariable/Regex") == "version=(.*)"
    assert final.findtext("SetupInstructions/SetupInstruction/Target") == "installed.zip"
    for profile in (restored, ET.parse(checked)):
        lists = [(entry.get("Name"), bool(entry.findall("Job"))) for entry in profile.findall("InstallLists/List")]
        assert sorted(lists) == [("Shared", False), ("Shared", True), ("shared", True)]
    print("PASS: legacy SQLite migration, settings, snippets, globals, and edited job round-trip with its variables and setup steps.")
