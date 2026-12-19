from hashlib import md5, sha1, sha256, sha512
from os import utime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
from xml.etree.ElementTree import Element, SubElement, ElementTree, parse
from zlib import crc32

requests = []


class Origin(BaseHTTPRequestHandler):
    tag = '"new"'
    first_head = True
    tag_payload = b"old payload"
    retry_empty = 0

    def html_response(self, send_body):
        size = 500_000 if self.path == "/MislabeledPackage" else 12
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        if self.path != "/HtmlUnknown":
            self.send_header("Content-Length", str(size))
        self.end_headers()
        if send_body:
            self.wfile.write(b"x" * size)

    def do_HEAD(self):
        if self.path in ("/HtmlError", "/HtmlUnknown", "/MislabeledPackage"):
            self.html_response(False)
            return
        if self.path == "/Imported" and Origin.first_head:
            Origin.first_head = False
            self.send_response(503)
            self.send_header("Retry-After", "0")
            self.end_headers()
            return
        self.send_response(200)
        self.send_header("ETag", self.tag)
        self.send_header("Content-Length", str(len(self.tag_payload)) if self.path == "/TagCompare" else "0" if self.path == "/Empty" else "11")
        self.send_header("Last-Modified", "Thu, 12 Mar 2026 08:00:00 GMT")
        self.end_headers()

    def do_GET(self):
        if self.path == "/TagCompare":
            self.send_response(304 if self.headers.get("If-None-Match") == self.tag else 200)
            self.send_header("Content-Length", str(len(self.tag_payload)))
            self.send_header("ETag", self.tag)
            self.send_header("Last-Modified", "Thu, 12 Mar 2026 08:00:00 GMT")
            self.end_headers()
            if self.headers.get("If-None-Match") != self.tag:
                self.wfile.write(self.tag_payload)
            return
        if self.path == "/RetryEmpty":
            Origin.retry_empty += 1
            self.send_response(503 if self.retry_empty == 1 else 200)
            self.send_header("Content-Length", "0")
            self.send_header("Retry-After", "0")
            self.end_headers()
            return
        if self.path in ("/HtmlError", "/HtmlUnknown", "/MislabeledPackage"):
            self.html_response(True)
            return
        if self.path in ("/Empty", "/EmptyUnknown"):
            self.send_response(200)
            if self.path == "/Empty":
                self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if self.path == "/column":
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b'version=7')
            return
        requests.append(self.headers.get("If-None-Match"))
        if self.headers.get("If-None-Match") == '"new"' and self.path != "/Unconditional":
            self.send_response(304)
            self.end_headers()
            return
        self.send_response(200)
        self.send_header("Content-Length", "11")
        self.send_header("ETag", '"new"')
        self.send_header("Last-Modified", "Thu, 12 Mar 2026 08:00:00 GMT")
        self.end_headers()
        self.wfile.write(b"new payload")


dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"


def verify_checksum_parity(root, server):
    fixture = root / "checksum-contracts.xml"
    output = root / "checksum-contracts.bin"
    state = output.with_name(output.name + ".ketarin-state.json")
    package = b"new payload"
    old_package = b"old payload"
    wanted = sha256(package).hexdigest()
    wrong = sha256(old_package).hexdigest()
    source = f"http://127.0.0.1:{server.server_port}"

    def write_job(algorithm, variable, content, checking):
        job = Element("ApplicationJob")
        for field, value in {
            "Name": "Checksum fixture", "SourceType": "FixedUrl", "FixedDownloadUrl": f"{source}/Unconditional",
            "TargetPath": str(output), "PreviousLocation": str(output), "LastFileSize": str(len(package)),
            "LastFileDate": "2026-03-12T08:00:00Z", "IgnoreFileInformation": "true",
            "CheckForUpdatesOnly": str(checking).lower(), "HashType": algorithm, "HashVariable": variable,
        }.items():
            if value is not None:
                SubElement(job, field).text = value
        if content is not None:
            item = SubElement(SubElement(job, "Variables"), "item")
            SubElement(SubElement(item, "key"), "string").text = "digest"
            definition = SubElement(SubElement(item, "value"), "UrlVariable")
            if content == "<unmatched>":
                SubElement(definition, "VariableType").text = "RegularExpression"
                SubElement(definition, "Url").text = f"{source}/column"
                SubElement(definition, "Regex").text = "(no-match)"
            else:
                SubElement(definition, "VariableType").text = "Textual"
                SubElement(definition, "TextualContent").text = content
        document = Element("Jobs")
        document.append(job)
        ElementTree(document).write(fixture)

    matches = "matches the expected checksum"
    differs = "checksum differs"
    metadata = "No change found in file metadata"
    checks = [
        ("bad length", "Sha256", "digest", wanted[:-1], differs),
        ("non-hex text", "Sha256", "digest", "g" + wanted[1:], differs),
        ("unavailable variable", "Sha256", "digest", None, differs),
        ("unmatched extraction", "Sha256", "digest", "<unmatched>", metadata),
        ("wrong valid digest", "Sha256", "digest", wrong, differs),
        ("matching MD5", "Md5", "digest", md5(package).hexdigest(), matches),
        ("matching CRC", "Crc", "digest", f"{crc32(package):X}", matches),
        ("matching SHA-1", "Sha1", "digest", sha1(package).hexdigest(), matches),
        ("matching SHA-256", "Sha256", "digest", wanted.upper(), matches),
        ("matching SHA-512", "Sha512", "digest", sha512(package).hexdigest(), matches),
        ("function and braces", "Sha256", "{digest:trim:x}", f"x{wanted}x", matches),
        ("explicitly empty digest", "Sha256", "digest", "", metadata),
        ("white space digest", "Sha256", "digest", " \t ", metadata),
        ("no variable configured", "Sha256", None, None, metadata),
        ("disabled algorithm", "None", "digest", "not a digest", metadata),
    ]
    output.write_bytes(package)
    for label, algorithm, variable, content, report in checks:
        write_job(algorithm, variable, content, checking=True)
        result = run(["dotnet", str(dll), "check", str(fixture), "Checksum fixture"],
                     capture_output=True, text=True, timeout=15)
        assert result.returncode == 0 and report in result.stdout, (label, result)
        assert output.read_bytes() == package and not state.exists(), label

    invalid = "valid SHA256 checksum"
    transfers = [
        ("no variable configured", "Sha256", None, None, "has no checksum variable"),
        ("explicitly empty digest", "Sha256", "digest", "", invalid),
        ("white space digest", "Sha256", "digest", " \t ", invalid),
        ("non-hex text", "Sha256", "digest", "g" + wanted[1:], invalid),
        ("bad length", "Sha256", "digest", wanted[:-1], invalid),
        ("unavailable variable", "Sha256", "digest", None, "Expected one definition"),
        ("unmatched extraction", "Sha256", "digest", "<unmatched>", invalid),
        ("unknown algorithm", "Invalid", "digest", wanted, "Unsupported download hash type"),
        ("wrong valid digest", "Sha256", "digest", wrong, "checksum mismatch"),
        ("valid replacement", "Sha256", "digest", wanted, None),
    ]
    output.write_bytes(old_package)
    for label, algorithm, variable, content, error in transfers:
        write_job(algorithm, variable, content, checking=False)
        result = run(["dotnet", str(dll), "download", str(fixture), "Checksum fixture", str(output)],
                     capture_output=True, text=True, timeout=15)
        if error is None:
            assert result.returncode == 0 and output.read_bytes() == package and not state.exists(), (label, result)
        else:
            assert result.returncode == 1 and error in result.stderr, (label, result)
            assert output.read_bytes() == old_package and not state.exists(), label
    print("PASS: 25 checksum comparison and transfer checks.")


with ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        root = Path(scratch)
        config = root / "jobs.xml"
        legacy = root / "legacy.exe"
        unrelated = root / "unrelated.exe"
        edited = root / "edited.exe"
        for path in (legacy, unrelated, edited):
            path.write_bytes(b"old")

        document = Element("Jobs")
        columns = SubElement(document, "CustomColumns")
        SubElement(columns, "Column", Name="Version").text = "{release}"
        for name, output, previous, recorded_size in [
            ("Imported", legacy, legacy, 3),
            ("Unrelated", unrelated, root / "different.exe", 3),
            ("Edited", edited, edited, 9),
        ]:
            job = SubElement(document, "ApplicationJob")
            for field, value in {
                "Name": name, "SourceType": "FixedUrl",
                "FixedDownloadUrl": f"http://127.0.0.1:{server.server_port}/{name}",
                "TargetPath": str(output), "PreviousLocation": str(previous),
                "LastFileSize": str(recorded_size),
            }.items():
                SubElement(job, field).text = value
            if name == "Imported":
                item = SubElement(SubElement(job, "Variables"), "item")
                SubElement(SubElement(item, "key"), "string").text = "release"
                definition = SubElement(SubElement(item, "value"), "UrlVariable")
                SubElement(definition, "VariableType").text = "RegularExpression"
                SubElement(definition, "Url").text = f"http://127.0.0.1:{server.server_port}/column"
                SubElement(definition, "Regex").text = "version=(7)"
        ElementTree(document).write(config)

        args = ["dotnet", str(dll), "update-profile", str(config)]
        first = run(args, capture_output=True, text=True, timeout=15)
        assert first.returncode == 1 and "Recognized the previous download" in first.stdout, first
        assert "Retrying metadata request" in first.stdout, first
        assert first.stdout.count("could not be verified as belonging") == 2, first
        assert legacy.read_bytes() == b"new payload"
        assert unrelated.read_bytes() == b"old" and edited.read_bytes() == b"old"
        saved = parse(config).find("ApplicationJob")
        assert saved.findtext("LastFileSize") == "11"
        assert saved.findtext(".//CachedContent") == "7"
        assert saved.findtext("LastFileDate").startswith("2026-03-12T08:00:00")
        second = run(args, capture_output=True, text=True, timeout=15)
        assert second.returncode == 1 and "HTTP 304" in second.stdout, second
        assert requests == [None, '"new"'], requests
        check = ["dotnet", str(dll), "check", str(config), "Imported"]
        same = run(check, capture_output=True, text=True, timeout=15)
        assert same.returncode == 0 and "ETag matches" in same.stdout, same
        Origin.tag = '"different"'
        changed = run(check, capture_output=True, text=True, timeout=15)
        assert changed.returncode == 0 and "remote ETag changed" in changed.stdout, changed
        legacy.unlink()
        missing = run(check, capture_output=True, text=True, timeout=15)
        assert missing.returncode == 0 and "previous download is missing" in missing.stdout, missing
        for field in ("IgnoreFileInformation", "CheckForUpdatesOnly"):
            metadata_only = parse(config)
            imported = metadata_only.find("ApplicationJob")
            SubElement(imported, field).text = "true"
            metadata_only.write(config)
            unchanged = run(check, capture_output=True, text=True, timeout=15)
            assert unchanged.returncode == 0 and "No change found in file metadata" in unchanged.stdout, unchanged
            imported.remove(imported.find(field))
            metadata_only.write(config)
        checksum_config = root / "hash.xml"
        original = root / "hash.exe"
        original.write_bytes(b"new payload")
        check_file = Element("Jobs")
        entry = SubElement(check_file, "ApplicationJob")
        for field, value in {
            "Name": "Verified", "FixedDownloadUrl": f"http://127.0.0.1:{server.server_port}/Verified",
            "PreviousLocation": str(original), "TargetPath": str(original),
            "LastFileSize": "11", "HashType": "Sha256", "HashVariable": "{digest:trim:x}",
        }.items():
            SubElement(entry, field).text = value
        item = SubElement(SubElement(entry, "Variables"), "item")
        SubElement(SubElement(item, "key"), "string").text = "digest"
        definition = SubElement(SubElement(item, "value"), "UrlVariable")
        SubElement(definition, "VariableType").text = "Textual"
        SubElement(definition, "TextualContent").text = "x" + sha256(b"new payload").hexdigest() + "x"
        ElementTree(check_file).write(checksum_config)
        before = len(requests)
        verified = run(["dotnet", str(dll), "update-profile", str(checksum_config)],
                       capture_output=True, text=True, timeout=15)
        assert verified.returncode == 0 and "matches the expected SHA256 checksum" in verified.stdout, verified
        assert len(requests) == before, requests
        forced = run(["dotnet", str(dll), f"/database={checksum_config}", "/silent", "/force"],
                     capture_output=True, text=True, timeout=15)
        assert forced.returncode == 0 and len(requests) == before + 1, forced
        blank_checksum_config = root / "blank-checksum.xml"
        blank_checksum = parse(checksum_config)
        blank_entry = blank_checksum.find("ApplicationJob")
        blank_entry.find(".//TextualContent").text = ""
        blank_checksum.write(blank_checksum_config)
        blank_check = ["dotnet", str(dll), "check", str(blank_checksum_config), "Verified"]
        checked = run(blank_check, capture_output=True, text=True, timeout=15)
        assert checked.returncode == 0 and "remote ETag changed" in checked.stdout, checked
        rejected = run(["dotnet", str(dll), "download", str(blank_checksum_config), "Verified", str(original)],
                       capture_output=True, text=True, timeout=15)
        assert rejected.returncode == 1 and "valid SHA256 checksum" in rejected.stderr, rejected
        assert original.read_bytes() == b"new payload"
        blank_entry.remove(blank_entry.find("HashVariable"))
        blank_checksum.write(blank_checksum_config)
        checked = run(blank_check, capture_output=True, text=True, timeout=15)
        assert checked.returncode == 0 and "remote ETag changed" in checked.stdout, checked
        metadata_config = root / "metadata.xml"
        entry.remove(entry.find("HashType"))
        entry.remove(entry.find("HashVariable"))
        SubElement(entry, "IgnoreFileInformation").text = "true"
        absent = root / "absent.exe"
        entry.find("PreviousLocation").text = str(absent)
        entry.find("TargetPath").text = str(absent)
        ElementTree(check_file).write(metadata_config)
        args = ["dotnet", str(dll), "update-profile", str(metadata_config)]
        before = len(requests)
        unchanged = run(args, capture_output=True, text=True, timeout=15)
        assert unchanged.returncode == 0 and "remote metadata matches the saved file information" in unchanged.stdout, unchanged
        assert len(requests) == before and not absent.exists()
        entry.find("LastFileSize").text = "8"
        ElementTree(check_file).write(metadata_config)
        changed = run(args, capture_output=True, text=True, timeout=15)
        assert changed.returncode == 0 and len(requests) == before + 1 and absent.read_bytes() == b"new payload", changed
        moved_config = root / "moved.xml"
        migrated_job = parse(checksum_config)
        moved = migrated_job.find("ApplicationJob")
        moved.remove(moved.find("HashType"))
        moved.remove(moved.find("HashVariable"))
        target = root / "renamed.exe"
        moved.find("TargetPath").text = str(target)
        migrated_job.write(moved_config)
        check_args = ["dotnet", str(dll), "check", str(moved_config), "Verified"]
        before = len(requests)
        missing_target = run(check_args, capture_output=True, text=True, timeout=15)
        assert missing_target.returncode == 0 and "configured target file is missing" in missing_target.stdout, missing_target
        assert not target.exists() and len(requests) == before
        target.write_bytes(b"short")
        existing_target = run(check_args, capture_output=True, text=True, timeout=15)
        assert existing_target.returncode == 0 and "Remote file size differs" in existing_target.stdout, existing_target
        target.unlink()
        SubElement(moved, "DeletePreviousFile").text = "true"
        migrated_job.write(moved_config)
        Origin.tag = '"new"'
        previous_ok = run(check_args, capture_output=True, text=True, timeout=15)
        assert previous_ok.returncode == 0 and "remote ETag matches" in previous_ok.stdout, previous_ok
        before = len(requests)
        args = ["dotnet", str(dll), "update-profile", str(moved_config)]
        renamed = run(args, capture_output=True, text=True, timeout=15)
        assert renamed.returncode == 0 and "previous file still matches" in renamed.stdout, renamed
        assert len(requests) == before and not target.exists() and original.exists()
        assert parse(moved_config).findtext(".//PreviousLocation") == str(original)
        Origin.tag = '"changed"'
        replaced = run(args, capture_output=True, text=True, timeout=15)
        assert replaced.returncode == 0 and len(requests) == before + 1 and target.exists(), replaced

        adopted_config = root / "adopted.xml"
        adopted_path = root / "adopted.exe"
        adopted_path.write_bytes(b"old payload")
        adopted_job = parse(checksum_config)
        adopted = adopted_job.find("ApplicationJob")
        for field in ("HashType", "HashVariable"):
            adopted.remove(adopted.find(field))
        for field in ("PreviousLocation", "TargetPath"):
            adopted.find(field).text = str(adopted_path)
        adopted_job.write(adopted_config)
        args = ["dotnet", str(dll), "update-profile", str(adopted_config)]
        before = len(requests)
        unchanged = run(args, capture_output=True, text=True, timeout=15)
        assert unchanged.returncode == 0 and "remote metadata matches the imported package" in unchanged.stdout, unchanged
        assert len(requests) == before and adopted_path.read_bytes() == b"old payload"

        SubElement(adopted, "VariableChangeIndicator").text = "release"
        ns = "{urn:ketarin:rewrite}"
        adopted.set(ns + "changeIndicatorName", "release")
        adopted.set(ns + "changeIndicatorValue", "")
        item = SubElement(adopted.find("Variables"), "item")
        SubElement(SubElement(item, "key"), "string").text = "release"
        release = SubElement(SubElement(SubElement(item, "value"), "UrlVariable"), "TextualContent")
        release.text = ""
        adopted_job.write(adopted_config)
        unchanged = run(args, capture_output=True, text=True, timeout=15)
        assert unchanged.returncode == 0 and "'release' is unchanged" in unchanged.stdout, unchanged
        assert len(requests) == before and adopted_path.read_bytes() == b"old payload"
        release.text = "2"
        adopted_job.write(adopted_config)
        changed = run(args, capture_output=True, text=True, timeout=15)
        assert changed.returncode == 0 and len(requests) == before + 1, changed
        assert adopted_path.read_bytes() == b"new payload"
        blank_indicator = root / "empty-indicator.xml"
        blank_indicator.write_text("""<Jobs><ApplicationJob><Name>Empty indicator</Name>
            <CheckForUpdatesOnly>true</CheckForUpdatesOnly><VariableChangeIndicator>flag</VariableChangeIndicator>
            <Variables><item><key><string>flag</string></key><value><UrlVariable>
            <VariableType>Textual</VariableType><TextualContent />
            </UrlVariable></value></item></Variables></ApplicationJob></Jobs>""")
        check_blank = ["dotnet", str(dll), "check", str(blank_indicator), "Empty indicator"]
        first = run(check_blank, capture_output=True, text=True, timeout=15)
        assert first.returncode == 0 and "Recorded the first value" in first.stdout, first
        assert parse(blank_indicator).find("ApplicationJob").attrib[ns + "changeIndicatorValue"] == ""
        equal = run(check_blank, capture_output=True, text=True, timeout=15)
        assert equal.returncode == 0 and "No change found in 'flag'" in equal.stdout, equal
        baseline = parse(blank_indicator)
        baseline.find(".//TextualContent").text = " "
        baseline.write(blank_indicator)
        changed = run(check_blank, capture_output=True, text=True, timeout=15)
        assert changed.returncode == 0 and "'flag' changed" in changed.stdout, changed
        assert parse(blank_indicator).find("ApplicationJob").attrib[ns + "changeIndicatorValue"] == " "
        missing = parse(blank_indicator)
        definition = missing.find(".//UrlVariable")
        definition.find("VariableType").text = "StartEnd"
        SubElement(definition, "Url").text = f"http://127.0.0.1:{server.server_port}/missing-marker"
        SubElement(definition, "StartText").text = "not in response"
        SubElement(definition, "EndText").text = "also not in response"
        missing.write(blank_indicator)
        unresolved = run(check_blank, capture_output=True, text=True, timeout=15)
        assert unresolved.returncode == 0 and "no download URL or comparable indicator" in unresolved.stdout, unresolved
        assert parse(blank_indicator).find("ApplicationJob").attrib[ns + "changeIndicatorValue"] == " "
        unconditional_config = root / "unconditional.xml"
        unconditional_path = root / "unconditional.exe"
        adopted.remove(adopted.find("VariableChangeIndicator"))
        adopted.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/Unconditional"
        adopted.find("TargetPath").text = str(unconditional_path)
        adopted_job.write(unconditional_config)
        args = ["dotnet", str(dll), "update-profile", str(unconditional_config)]
        first = run(args, capture_output=True, text=True, timeout=15)
        assert first.returncode == 0 and unconditional_path.read_bytes() == b"new payload", first
        stamp = unconditional_path.stat().st_mtime_ns
        unchanged = run(args, capture_output=True, text=True, timeout=15)
        assert unchanged.returncode == 0 and "unchanged metadata with HTTP 200" in unchanged.stdout, unchanged
        assert unconditional_path.stat().st_mtime_ns == stamp

        for name in ("Empty", "EmptyUnknown"):
            config = root / f"{name}.xml"
            moved.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/{name}"
            migrated_job.write(config)
            empty = run(["dotnet", str(dll), "download", str(config), "Verified", str(target)],
                        capture_output=True, text=True, timeout=15)
            assert empty.returncode == 1 and "source package is empty" in empty.stderr, empty
            assert target.read_bytes() == b"new payload"
            if name == "Empty":
                check = ["dotnet", str(dll), "check", str(config), "Verified"]
                checked = run(check, capture_output=True, text=True, timeout=15)
                assert checked.returncode == 1 and "source package is empty" in checked.stderr, checked
                ignore = SubElement(moved, "IgnoreFileInformation")
                ignore.text = "true"
                migrated_job.write(config)
                checked = run(check, capture_output=True, text=True, timeout=15)
                assert checked.returncode == 1 and "source package is empty" in checked.stderr, checked
                moved.remove(ignore)
        html_config = root / "html.xml"
        pre_hook = SubElement(moved, "ExecutePreCommand")
        pre_hook.text = "echo hook>html-hook.txt"
        for name in ("HtmlError", "HtmlUnknown", "MislabeledPackage"):
            moved.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/{name}"
            migrated_job.write(html_config)
            payload = root / f"{name}.bin"
            payload.write_bytes(b"saved")
            result = run(["dotnet", str(dll), "download", str(html_config), "Verified", str(payload), "--run-hooks"],
                         capture_output=True, text=True, timeout=15)
            if name == "MislabeledPackage":
                assert result.returncode == 0 and payload.read_bytes() == b"x" * 500_000, result
                assert (root / "html-hook.txt").exists()
            else:
                assert result.returncode == 1 and "HTML page instead of a package" in result.stderr, result
                assert payload.read_bytes() == b"saved" and not (root / "html-hook.txt").exists()
                checked = run(["dotnet", str(dll), "check", str(html_config), "Verified"],
                              capture_output=True, text=True, timeout=15)
                assert checked.returncode == 1 and "HTML page instead of a package" in checked.stderr, checked
        moved.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/HtmlError"
        settings = SubElement(migrated_job.getroot(), "DownloadSettings")
        SubElement(settings, "AvoidDownloadingNonBinaryFiles").text = "false"
        migrated_job.write(html_config)
        allowed = run(["dotnet", str(dll), "download", str(html_config), "Verified", str(root / "allowed.bin")],
                      capture_output=True, text=True, timeout=15)
        assert allowed.returncode == 0 and (root / "allowed.bin").read_bytes() == b"x" * 12, allowed
        print("PASS: legacy file adoption, missing downloads, renamed targets, ETag, checksum skip/force, and empty package protection.")
        revision_config = root / "revisions.xml"
        target = root / "retained.bin"
        archive = target.with_name(target.name + ".ketarin-revisions")
        fixture = Element("Jobs")
        record = SubElement(fixture, "ApplicationJob")
        for field, value in {"Name": "Retained", "FixedDownloadUrl": f"http://127.0.0.1:{server.server_port}/Retained",
                             "TargetPath": str(target), "NumberOfRevisions": "3", "DeletePreviousFile": "true"}.items():
            SubElement(record, field).text = value
        ElementTree(fixture).write(revision_config)
        manual = ["dotnet", str(dll), "download", str(revision_config), "Retained", str(target)]
        for previous in (b"one", b"two", b"three"):
            target.write_bytes(previous)
            result = run(manual, capture_output=True, text=True, timeout=15)
            assert result.returncode == 0, result
        assert target.read_bytes() == b"new payload"
        assert {path.read_bytes() for path in archive.glob("*.revision")} == {b"two", b"three"}
        SubElement(record, "HashType").text = "Sha256"
        SubElement(record, "HashVariable").text = "digest"
        item = SubElement(SubElement(record, "Variables"), "item")
        SubElement(SubElement(item, "key"), "string").text = "digest"
        variable = SubElement(SubElement(item, "value"), "UrlVariable")
        SubElement(variable, "TextualContent").text = sha256(b"different content").hexdigest()
        ElementTree(fixture).write(revision_config)
        mismatch = run(manual, capture_output=True, text=True, timeout=15)
        assert mismatch.returncode == 1 and "checksum mismatch" in mismatch.stderr, mismatch
        assert target.read_bytes() == b"new payload" and {path.read_bytes() for path in archive.glob("*.revision")} == {b"two", b"three"}
        for field in ("HashType", "HashVariable", "Variables"):
            record.remove(record.find(field))
        record.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/RetryEmpty"
        ElementTree(fixture).write(revision_config)
        state = Path(str(target) + ".ketarin-state.json")
        before_state = revision_config.read_bytes()
        assert not state.exists()
        empty_retry = run(manual, capture_output=True, text=True, timeout=15)
        assert empty_retry.returncode == 1 and Origin.retry_empty == 2 and "source package is empty" in empty_retry.stderr, empty_retry
        assert not state.exists() and revision_config.read_bytes() == before_state and target.read_bytes() == b"new payload"
        assert {path.read_bytes() for path in archive.glob("*.revision")} == {b"two", b"three"}
        record.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/Empty"
        ElementTree(fixture).write(revision_config)
        result = run(manual, capture_output=True, text=True, timeout=15)
        assert result.returncode == 1 and target.read_bytes() == b"new payload", result
        assert {path.read_bytes() for path in archive.glob("*.revision")} == {b"two", b"three"}
        record.find("NumberOfRevisions").text = "0"
        record.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/Retained"
        ElementTree(fixture).write(revision_config)
        target.write_bytes(b"replace at zero")
        result = run(manual, capture_output=True, text=True, timeout=15)
        assert result.returncode == 0 and {path.read_bytes() for path in archive.glob("*.revision")} == {b"two", b"three"}, result
        record.find("NumberOfRevisions").text = "3"
        record.find("FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/Retained"
        SubElement(record, "PreviousLocation").text = str(target)
        other = root / "retained-next.bin"
        record.find("TargetPath").text = str(other)
        ElementTree(fixture).write(revision_config)
        result = run(["dotnet", str(dll), f"/database={revision_config}", "/silent", "/force"],
                     capture_output=True, text=True, timeout=15)
        assert result.returncode == 0 and other.read_bytes() == target.read_bytes() == b"new payload", result
        print("PASS: fixed-name revision retention, failed-download preservation, and retention across versioned filenames.")

        tag_config = root / "tag-comparison.xml"
        tag_path = root / "same-size.bin"
        tag_config.write_text(f"""<Jobs><ApplicationJob><Name>Tag fixture</Name>
          <FixedDownloadUrl>http://127.0.0.1:{server.server_port}/TagCompare</FixedDownloadUrl>
          <TargetPath>{tag_path}</TargetPath></ApplicationJob></Jobs>""", encoding="utf-8")
        tag_update = ["dotnet", str(dll), "update-profile", str(tag_config)]
        Origin.tag = '"old"'
        created = run(tag_update, capture_output=True, text=True, timeout=15)
        assert created.returncode == 0 and tag_path.read_bytes() == b"old payload", created
        # Metadata is retained after the user manually deletes a downloaded file.
        tag_path.unlink()
        redownloaded = run(tag_update, capture_output=True, text=True, timeout=15)
        assert redownloaded.returncode == 0 and tag_path.read_bytes() == b"old payload", redownloaded
        Origin.tag, Origin.tag_payload = '"next"', b"new payload"
        check = run(["dotnet", str(dll), "check", str(tag_config), "Tag fixture"],
                    capture_output=True, text=True, timeout=15)
        assert check.returncode == 0 and "remote ETag changed" in check.stdout, check
        updated = run(tag_update, capture_output=True, text=True, timeout=15)
        assert updated.returncode == 0 and tag_path.read_bytes() == b"new payload", updated
        Origin.tag_payload = b"yet another"
        forced = run(["dotnet", str(dll), f"/database={tag_config}", "/silent", "/force"],
                     capture_output=True, text=True, timeout=15)
        assert forced.returncode == 0 and tag_path.read_bytes() == b"yet another", forced
        Origin.tag = '"new"'
        # Folder destinations already have a metadata probe. A reused ETag
        # must not conceal a size change that the probe has discovered.
        folder_config = root / "tag-folder.xml"
        folder_output = root / "tag-folder"
        folder_output.mkdir()
        folder_config.write_text(f"""<Jobs><ApplicationJob><Name>Reused ETag</Name>
          <FixedDownloadUrl>http://127.0.0.1:{server.server_port}/TagCompare</FixedDownloadUrl>
          <TargetPath>{folder_output}/</TargetPath></ApplicationJob></Jobs>""", encoding="utf-8")
        folder_update = ["dotnet", str(dll), "update-profile", str(folder_config)]
        Origin.tag_payload = b"old payload"
        first_folder = run(folder_update, capture_output=True, text=True, timeout=15)
        assert first_folder.returncode == 0, first_folder
        Origin.tag_payload = b"larger changed payload"
        size_check = run(["dotnet", str(dll), "check", str(folder_config), "Reused ETag"], capture_output=True, text=True, timeout=15)
        assert size_check.returncode == 0 and "Remote file size differs" in size_check.stdout, size_check
        second_folder = run(folder_update, capture_output=True, text=True, timeout=15)
        assert second_folder.returncode == 0 and (folder_output / "TagCompare").read_bytes() == Origin.tag_payload, second_folder
        print("PASS: same-size and same-date ETag changes, reused ETag size change, forced download, checksum mismatch, and retry to zero bytes.")

        def upgrade_profile(config):
            return run(["dotnet", str(dll), f"/database={config}", "/silent", "/force"],
                       capture_output=True, text=True, timeout=15)

        def imported_job(config, previous, output, *, shared_field=None, route="Migrated",
                         date="2025-01-01T00:00:00Z", revisions=1):
            profile = Element("Jobs")
            job = SubElement(profile, "ApplicationJob", Guid="03bcec6d-7f7f-48d8-9000-62097d2a3a09")
            for field, value in {
                "Name": "Migrated", "FixedDownloadUrl": f"http://127.0.0.1:{server.server_port}/{route}",
                "TargetPath": str(output), "PreviousLocation": str(previous), "DeletePreviousFile": "true",
                "NumberOfRevisions": str(revisions), "LastFileSize": str(previous.stat().st_size), "LastFileDate": date,
            }.items():
                SubElement(job, field).text = value
            if shared_field:
                sibling = SubElement(profile, "ApplicationJob")
                SubElement(sibling, "Name").text = "Disabled sibling"
                SubElement(sibling, "Enabled").text = "false"
                SubElement(sibling, shared_field).text = str(previous)
            ElementTree(profile).write(config)

        saved_at = 1735689600
        for scenario in ("verified", "modified", "shared", "borrowed-target", "foreign-state", "failed-transfer"):
            config = root / f"migrated-{scenario}.xml"
            previous = root / f"legacy-{scenario}.exe"
            output = root / f"updated-{scenario}.exe"
            previous.write_bytes(b"old fixture")
            mtime = saved_at + 1 if scenario == "modified" else saved_at
            utime(previous, (mtime, mtime))
            shared_field = {"shared": "PreviousLocation", "borrowed-target": "TargetPath"}.get(scenario)
            imported_job(config, previous, output, shared_field=shared_field,
                         route="Empty" if scenario == "failed-transfer" else "Migrated")
            if scenario == "foreign-state":
                state = previous.with_name(previous.name + ".ketarin-state.json")
                state.write_text('{"JobId":"8e4565cc-c7de-453e-98cf-89c841b3720a","FileHash":"foreign"}')
            result = upgrade_profile(config)
            if scenario == "failed-transfer":
                assert result.returncode == 1 and not output.exists() and previous.read_bytes() == b"old fixture", result
                continue
            assert result.returncode == 0 and output.read_bytes() == b"new payload", result
            if scenario in ("verified", "modified"):
                assert not previous.exists() and "Removed previous download" in result.stdout, result
            else:
                assert previous.read_bytes() == b"old fixture", result
                if scenario == "foreign-state":
                    assert state.exists()

        config = root / "legacy-revisions.xml"
        output = root / "package.exe"
        output.write_bytes(b"current legacy")
        utime(output, (saved_at, saved_at))
        imported_job(config, output, output, revisions=4)
        names = {"package.1.exe": b"newest legacy", "package.2.exe": b"older legacy",
                 "package.3.exe": b"beyond retention", "package.01.exe": b"unrelated numbered file",
                 "package.4.exe": b"newer unrelated file"}
        for name, payload in names.items():
            path = root / name
            path.write_bytes(payload)
            mtime = saved_at + 1 if name == "package.4.exe" else saved_at - 1
            utime(path, (mtime, mtime))
        result = upgrade_profile(config)
        assert result.returncode == 0 and output.read_bytes() == b"new payload", result
        archive = output.with_name(output.name + ".ketarin-revisions")
        copies = sorted(archive.glob("*.revision"), reverse=True)
        assert [path.read_bytes() for path in copies] == [b"current legacy", b"newest legacy", b"older legacy"], result
        assert all((root / name).read_bytes() == payload for name, payload in names.items())
        result = upgrade_profile(config)
        assert result.returncode == 0 and "Imported legacy revision" not in result.stdout, result
        copies = sorted(archive.glob("*.revision"), reverse=True)
        assert [path.read_bytes() for path in copies] == [b"new payload", b"current legacy", b"newest legacy"], result
        print("PASS: migrated previous-file cleanup and numbered revision import preserve unrelated files.")
        verify_checksum_parity(root, server)
    finally:
        server.shutdown()




