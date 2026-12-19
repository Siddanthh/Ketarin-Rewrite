using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

internal static class PowerShellHookContext
{
    private static readonly string[] WritableFields =
        ["Name", "Category", "UserNotes", "Enabled", "TargetPath", "FixedDownloadUrl", "PreviousLocation",
            "WebsiteUrl", "HttpReferer", "UserAgent", "CheckForUpdatesOnly", "DeletePreviousFile",
            "IgnoreFileInformation", "ExclusiveDownload", "NumberOfRevisions", "VariableChangeIndicator",
            "HashType", "HashVariable", "ExecuteCommand", "ExecuteCommandType", "ExecutePreCommand", "ExecutePreCommandType",
            "LastFileSize", "LastFileDate", "LastUpdated", "DownloadDate", "SourceTemplate", "SourceType", "CanBeShared", "ShareApplication"];

    private static readonly XName NilAttribute = XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance");

    internal static XElement ReadNestedJobChanges(XElement before, XElement after) => new("Changes",
        WritableFields.Concat(["Variables", "SetupInstructions"])
            .Where(field => !XNode.DeepEquals(before.Element(field), after.Element(field)))
            .Select(field => after.Element(field) ?? new XElement(field, field switch
            {
                "ExecuteCommandType" or "ExecutePreCommandType" => nameof(Ketarin.ScriptType.Batch),
                "HashType" => nameof(Ketarin.HashType.None),
                "LastFileSize" => "0",
                "SourceType" => "FixedUrl",
                "CanBeShared" => "true",
                "ShareApplication" => "false",
                _ => null,
            })));

    internal static void StageNestedJobChanges(string directory, XElement changes)
    {
        var path = Path.Combine(directory, "powershell-job-result.json");
        var fields = changes.Elements().Where(field => WritableFields.Contains(field.Name.LocalName)).ToArray();
        if (fields.Length > 0)
        {
            var pending = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : [];
            foreach (var field in fields)
                pending[field.Name.LocalName] = field.Value;
            File.WriteAllText(path, JsonSerializer.Serialize(pending));
        }
        changes.Element("Variables")?.Save(Path.Combine(directory, "powershell-variables.xml"));
        changes.Element("SetupInstructions")?.Save(path + ".setup");
    }

    internal static void ApplySavedChanges(string directory, XElement job, Action<string> log, bool workspaceOnly)
    {
        if (job.Document is not { } workspace)
            return;
        var path = Path.Combine(directory, "powershell-job-result.json");
        var jobVariablesPath = Path.Combine(directory, "powershell-variables.xml");
        var globalsPath = Path.Combine(directory, "powershell-globals.xml");
        var changes = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
                ?? throw new InvalidDataException("PowerShell saved an invalid job result.")
            : [];
        var variables = File.Exists(jobVariablesPath) ? XElement.Load(jobVariablesPath) : null;
        var snapshot = variables is not null || File.Exists(globalsPath)
            ? XElement.Load(Path.Combine(directory, "job.xml"))
            : null;
        var originalVariables = snapshot?.Element("ApplicationJob")?.Element("Variables");
        if (File.Exists(globalsPath))
        {
            var original = snapshot!.Element("GlobalVariables")!;
            SharedVariables.ApplyScriptChanges(workspace, original, XElement.Load(globalsPath), workspaceOnly ? null : SharedVariables.CategoryName(snapshot.Element("ApplicationJob")!));
            log("Applied shared global variable changes saved by PowerShell hook.");
        }
        ScriptJobImports.Apply(path, workspace, log, hookLanguage: "PowerShell");
        ScriptJobImports.ApplyRefresh(path, workspace);
        if (workspaceOnly || job.Document is null || ScriptJobImports.ClearsWorkspace(path))
            return;
        if (File.Exists(path + ".delete"))
        {
            InstallLists.RemoveJobReferences(workspace, [job]);
            job.Remove();
            log("Removed the job as requested by its PowerShell hook.");
            return;
        }
        foreach (var field in WritableFields)
        {
            if (!changes.TryGetValue(field, out var value) || (string?)job.Element(field) == value)
                continue;
            if (field == "CanBeShared" && BackupFile.IsSharingDisabled(job))
                continue;
            if (field == "ShareApplication" && BackupFile.IsSharingDisabled(job))
                value = "false";
            if (field == "PreviousLocation")
                job.Element("PreviousRelativeLocation")?.Remove();
            if (field is "LastFileDate" or "LastUpdated" or "DownloadDate")
            {
                job.SetElementValue(field, value.Length == 0 ? null : value);
                job.Element(field)?.Attribute(NilAttribute)?.Remove();
                continue;
            }
            job.SetElementValue(field, value);
        }
        if (File.Exists(path + ".indicator"))
        {
            var indicator = XElement.Load(path + ".indicator");
            ChangeIndicator.Save(job, ((string)indicator.Attribute("name")!, (string)indicator.Attribute("value")!));
        }
        if (variables is not null && !XNode.DeepEquals(variables, originalVariables ?? new XElement("Variables")))
        {
            job.Element("Variables")?.Remove();
            job.Add(variables);
        }
        if (File.Exists(path + ".setup"))
        {
            job.Element("SetupInstructions")?.Remove();
            job.Add(XElement.Load(path + ".setup"));
        }
    }


    internal static async Task AttachAsync(ProcessStartInfo info, XElement job, string directory,
        string script, bool readOutputCode, CancellationToken token, bool workspaceOnly, bool failureControl)
    {
        var snapshot = Path.Combine(directory, "job.xml");
        var wrapper = Path.Combine(directory, "context.ps1");
        var typeAssembly = Path.Combine(directory, "Ketarin.PowerShell.Types.dll");
        using (var source = typeof(PowerShellHookContext).Assembly.GetManifestResourceStream("Ketarin.PowerShell.Types.dll")
            ?? throw new InvalidDataException("Windows PowerShell compatibility types are missing from the build."))
        await using (var destination = File.Create(typeAssembly))
            await source.CopyToAsync(destination, token);
        await File.WriteAllTextAsync(snapshot, Ketarin.ApplicationJob.Snapshot(job, workspaceOnly).ToString(), token);
        await File.WriteAllTextAsync(wrapper, """
            if ($env:KETARIN_PS7_REQUIRED -eq '1' -and $PSVersionTable.PSVersion.Major -lt 7) {
                [Console]::Error.WriteLine('The detected pwsh.exe is not PowerShell 7 or newer.')
                exit 1
            }
            if ($PSVersionTable.PSVersion.Major -ge 7) {
                [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            }
            $null = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($env:KETARIN_PS_TYPES))
            $ketarinVariableFields = @('Name', 'VariableType', 'Url', 'Regex', 'RegexRightToLeft', 'RegexMatchIndex',
                'StartText', 'EndText', 'TextualContent', 'CachedContent', 'PostData')

            function Read-KetarinTemplateAnswer($prompt, $owner) {
                $value = $prompt.ValueRequest
                if (-not [Environment]::UserInteractive) {
                    if ($prompt.Prompt -eq 'Refresh') { return 'No' }
                    if ($null -ne $value.DefaultValue) { return $value.DefaultValue }
                    if ($value.Options.Count -gt 0) { return $value.Options[0] }
                    return $null
                }
                Add-Type -AssemblyName System.Windows.Forms
                if ($prompt.Prompt -eq 'Refresh') {
                    $message = "Refresh $($prompt.Count) existing job(s) from this template?"
                    $choice = if ($owner -is [Windows.Forms.IWin32Window]) {
                        [Windows.Forms.MessageBox]::Show($owner, $message, 'Ketarin templates', 'YesNoCancel', 'Question')
                    } else { [Windows.Forms.MessageBox]::Show($message, 'Ketarin templates', 'YesNoCancel', 'Question') }
                    if ($choice -ne 'Cancel') { return [string]$choice }
                    return $null
                }
                $form = [Windows.Forms.Form]::new()
                try {
                    $form.Text = "Template value for $($value.Name)"
                    $form.Width = 440; $form.Height = 145; $form.StartPosition = 'CenterScreen'
                    $form.MinimizeBox = $false; $form.MaximizeBox = $false
                    $input = [Windows.Forms.ComboBox]::new()
                    $input.Left = 14; $input.Top = 14; $input.Width = 385
                    $input.Items.AddRange([object[]]$value.Options)
                    if ($value.AllowCustomValue) { $input.Text = [string]$value.DefaultValue }
                    else {
                        $input.DropDownStyle = 'DropDownList'
                        $input.SelectedIndex = [Math]::Max(0, $input.Items.IndexOf([string]$value.DefaultValue))
                    }
                    $ok = [Windows.Forms.Button]::new()
                    $ok.Text = 'OK'; $ok.DialogResult = 'OK'; $ok.Left = 236; $ok.Top = 52
                    $cancel = [Windows.Forms.Button]::new()
                    $cancel.Text = 'Cancel'; $cancel.DialogResult = 'Cancel'; $cancel.Left = 322; $cancel.Top = 52
                    $form.Controls.AddRange([Windows.Forms.Control[]]@($input, $ok, $cancel))
                    $form.AcceptButton = $ok; $form.CancelButton = $cancel
                    $choice = if ($owner -is [Windows.Forms.IWin32Window]) {
                        $form.StartPosition = 'CenterParent'
                        $form.ShowDialog($owner)
                    } else { $form.ShowDialog() }
                    if ($choice -eq 'OK') { return $input.Text }
                    return $null
                } finally { $form.Dispose() }
            }

            function Invoke-KetarinOperation($request, $globals, $serialize, $fields, $prompt, $owner) {
                $request.Globals = & $serialize $globals $null 'GlobalVariables' $null $fields
                $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $env:KETARIN_VARIABLE_PIPE, [IO.Pipes.PipeDirection]::InOut)
                try {
                    $pipe.Connect(5000)
                    $utf8 = [Text.UTF8Encoding]::new($false)
                    $writer = [IO.StreamWriter]::new($pipe, $utf8, 1024, $true)
                    $writer.AutoFlush = $true
                    $reader = [IO.StreamReader]::new($pipe, $utf8)
                    $writer.WriteLine((ConvertTo-Json -Compress -Depth 8 -InputObject $request))
                    while ($true) {
                        $line = $reader.ReadLine()
                        if ($null -eq $line) { throw 'Ketarin closed the operation connection.' }
                        $reply = ConvertFrom-Json -InputObject $line
                        if ($reply.Error) { throw [InvalidOperationException]::new($reply.Error) }
                        if (-not $reply.Prompt) { return $reply }
                        $answer = & $prompt $reply $owner
                        if ($null -eq $answer) { $writer.WriteLine('null') }
                        else { $writer.WriteLine((ConvertTo-Json -Compress -InputObject $answer)) }
                    }
                } finally { $pipe.Dispose() }
            }

            function Add-KetarinResponseMetadata($request, [Net.WebResponse]$response) {
                if ($null -eq $response) { return }
                $request.HasResponse = $true
                $request.Size = $response.ContentLength
                if ($response.ResponseUri) { $request.ResponseUri = $response.ResponseUri.AbsoluteUri }
                if ($response.SupportsHeaders) {
                    $request.ContentDisposition = $response.Headers['Content-Disposition']
                    $modified = [datetimeoffset]::MinValue
                    if ([datetimeoffset]::TryParse($response.Headers['Last-Modified'], [Globalization.CultureInfo]::InvariantCulture,
                        [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$modified)) { $request.Modified = $modified.ToString('o') }
                }
            }

            function Expand-KetarinVariables($serialize, $fields, [string]$text, $local, $shared, [datetime]$fileDate, [string]$filename,
                [bool]$onlyCached, [bool]$skipGlobals, [bool]$globalCollection, [string]$onlyVariable, $contextCollection) {
                $localXml = & $serialize $local $null 'Variables' $null $fields
                $sharedXml = & $serialize $shared $null 'GlobalVariables' $null $fields
                if ($null -eq $contextCollection) { $contextCollection = $local }
                $ownedCollection = $contextCollection -is [Ketarin.ApplicationJob+UrlVariableCollection]
                $owner = if ($ownedCollection) { $contextCollection.Parent }
                $currentProperty = if ($null -ne $owner) { $owner.PSObject.Properties['KetarinCurrentJob'] }
                $payload = ConvertTo-Json -Compress -InputObject @{
                    Text = $text
                    Variables = $localXml
                    Globals = $sharedXml
                    FileDate = if ($fileDate -ne [datetime]::MinValue) { $fileDate.ToString('o') } else { $null }
                    Filename = $filename
                    OnlyCached = $onlyCached
                    SkipGlobals = $skipGlobals
                    GlobalCollection = $globalCollection
                    OnlyVariable = $onlyVariable
                    Job = if ($null -ne $owner) { $owner.GetXml() }
                        elseif ($ownedCollection -and -not $globalCollection) { '<ApplicationJob />' } else { $null }
                    File = if ($null -ne $owner) { [string]$owner.CurrentLocation } else { $null }
                    CurrentJob = $null -ne $currentProperty -and [bool]$currentProperty.Value
                }
                $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $env:KETARIN_VARIABLE_PIPE, [IO.Pipes.PipeDirection]::InOut)
                try {
                    $pipe.Connect(5000)
                    $utf8 = [Text.UTF8Encoding]::new($false)
                    $writer = [IO.StreamWriter]::new($pipe, $utf8, 1024, $true)
                    $writer.WriteLine($payload)
                    $writer.Flush()
                    $reader = [IO.StreamReader]::new($pipe, $utf8)
                    $line = $reader.ReadLine()
                    if ($null -eq $line) { throw 'Ketarin closed the variable expansion connection.' }
                    $reply = ConvertFrom-Json -InputObject $line
                    if ($reply.Error) { throw [InvalidOperationException]::new($reply.Error) }
                    foreach ($pair in @(@{ Collection = $local; Cache = $reply.Variables }, @{ Collection = $shared; Cache = $reply.Globals })) {
                        if ($null -eq $pair.Collection -or $null -eq $pair.Cache) { continue }
                        foreach ($item in $pair.Cache) {
                            $variable = $pair.Collection[$item.Name]
                            if ($null -ne $variable.PSObject.Properties['CachedContent']) {
                                $variable.CachedContent = $item.Value
                            }
                        }
                    }
                    foreach ($name in $reply.Fetched) {
                        $variable = $local[$name]
                        if ($null -eq $variable -and $null -ne $shared) { $variable = $shared[$name] }
                        if ($variable -is [Ketarin.UrlVariable]) { $variable.SetFetchState($true) }
                    }
                    return [string]$reply.Text
                } finally {
                    $pipe.Dispose()
                }
            }

            function Read-KetarinVariables($elements, $shared, $owner) {
                $values = if ($null -eq $shared) { [Ketarin.UrlVariable+GlobalUrlVariableCollection]::new() }
                    else { [Ketarin.ApplicationJob+UrlVariableCollection]::new($owner) }
                foreach ($element in $elements) {
                    $name = $element.SelectSingleNode('key/string')
                    $definition = $element.SelectSingleNode('value/UrlVariable')
                    if ($null -eq $name -or $null -eq $definition) { continue }
                    $variable = [Ketarin.UrlVariable]::new($name.InnerText, $values)
                    if (-not $definition.SelectSingleNode('VariableType') -and -not $definition.SelectSingleNode('Url').InnerText) {
                        $variable.VariableType = 'Textual'
                    }
                    foreach ($field in $definition.ChildNodes) {
                        if ($field.NodeType -ne 'Element' -or $field.LocalName -eq 'Parent') { continue }
                        $property = $variable.PSObject.Properties[$field.LocalName]
                        if ($field.LocalName -eq 'RegexRightToLeft') {
                            $rtl = $false
                            [void][bool]::TryParse($field.InnerText, [ref]$rtl)
                            $property.Value = $rtl
                        } elseif ($field.LocalName -eq 'VariableType') {
                            try { $variable.VariableType = $field.InnerText }
                            catch { }
                        } elseif ($null -ne $property) {
                            $property.Value = $field.InnerText
                        } else {
                            $variable.PSObject.Properties.Add([System.Management.Automation.PSNoteProperty]::new($field.LocalName, $field.InnerText))
                        }
                    }
                    $values[$name.InnerText] = $variable
                }
                return $values
            }

            function Register-KetarinVariableMethods($globals) {
                $expand = ${function:Expand-KetarinVariables}
                $serialize = ${function:Save-KetarinVariables}
                $fields = $ketarinVariableFields
                $expandField = {
                    param($variable, [string]$text, [datetime]$date)
                    if ($null -eq $variable.Parent) { return $text }
                    $isGlobal = $variable.Parent -is [Ketarin.UrlVariable+GlobalUrlVariableCollection]
                    $shared = if (-not $isGlobal) { $globals }
                    & $expand $serialize $fields $text $variable.Parent $shared $date '' $false $false $isGlobal
                }.GetNewClosure()
                $type = 'Ketarin.UrlVariable'
                # Windows PowerShell type data does not retain a script block's closure.
                $global:KetarinExpandVariableField = $expandField
                $global:KetarinReplaceVariable = {
                    param($variable, [string]$text, [datetime]$fileDate, [bool]$onlyCached)
                    if (-not $variable.Name -or (-not $onlyCached -and $variable.IsEmpty)) { return $text }
                    $isGlobal = $variable.Parent -is [Ketarin.UrlVariable+GlobalUrlVariableCollection]
                    $shared = if (-not $isGlobal) { $globals }
                    $variables = [System.Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
                    if ($null -ne $variable.Parent) {
                        foreach ($key in $variable.Parent.get_Keys()) { $variables[$key] = $variable.Parent[$key] }
                    }
                    $variables[$variable.Name] = $variable
                    & $expand $serialize $fields $text $variables $shared $fileDate '' $onlyCached $false $isGlobal $variable.Name $variable.Parent
                }.GetNewClosure()
                Update-TypeData -TypeName $type -MemberType ScriptProperty -MemberName ExpandedUrl -Value {
                    & $global:KetarinExpandVariableField $this $this.Url ([datetime]::MinValue)
                }
                Update-TypeData -TypeName $type -MemberType ScriptProperty -MemberName ExpandedRegex -Value {
                    & $global:KetarinExpandVariableField $this $this.Regex ([datetime]::MinValue)
                }
                Update-TypeData -TypeName $type -MemberType ScriptMethod -MemberName GetExpandedTextualContent -Value {
                    param([datetime]$fileDate)
                    & $global:KetarinExpandVariableField $this $this.TextualContent $fileDate
                }
                Update-TypeData -TypeName $type -MemberType ScriptMethod -MemberName ReplaceInString -Value {
                    param([string]$text, [datetime]$fileDate = [datetime]::MinValue, [bool]$onlyCached = $false)
                    & $global:KetarinReplaceVariable $this $text $fileDate $onlyCached
                }
                Update-TypeData -TypeName $type -MemberType ScriptMethod -MemberName CreateRegex -Value {
                    if ($this.VariableType -ne 'RegularExpression' -or -not $this.Regex) { return $null }
                    $options = [System.Text.RegularExpressions.RegexOptions]'Singleline, IgnoreCase'
                    if ($this.RegexRightToLeft) { $options = $options -bor [System.Text.RegularExpressions.RegexOptions]::RightToLeft }
                    $pattern = & $global:KetarinExpandVariableField $this $this.Regex ([datetime]::MinValue)
                    try { [regex]::new($pattern, $options, [TimeSpan]::FromSeconds(2)) }
                    catch [ArgumentException] { return $null }
                }
            }

            function Save-KetarinVariables($variables, $original, $section, $path, $fields) {
                $result = [xml]"<$section />"
                $originalByName = [System.Collections.Generic.Dictionary[string,System.Xml.XmlNode]]::new([StringComparer]::Ordinal)
                foreach ($candidate in $original) {
                    $name = $candidate.SelectSingleNode('key/string')
                    if ($null -ne $name) { $originalByName[$name.InnerText] = $candidate }
                }
                $keys = if ($null -ne $variables) { $variables.get_Keys() }
                foreach ($key in $keys) {
                    if ($key -isnot [string] -or [string]::IsNullOrWhiteSpace($key) -or $null -eq $variables[$key]) {
                        throw 'Expected a named Ketarin variable object.'
                    }
                    if ($originalByName.ContainsKey($key)) {
                        $item = $result.ImportNode($originalByName[$key], $true)
                    } else {
                        $item = $result.CreateElement('item')
                        $item.InnerXml = '<key><string /></key><value><UrlVariable /></value>'
                        $item.SelectSingleNode('key/string').InnerText = $key
                    }
                    $definition = $item.SelectSingleNode('value/UrlVariable')
                    $entry = $variables[$key]
                    foreach ($field in $fields) {
                        $property = $entry.PSObject.Properties[$field]
                        if ($null -eq $property) { continue }
                        $element = $definition.SelectSingleNode($field)
                        $value = [string]$property.Value
                        if ($field -eq 'VariableType' -and $null -eq $element -and $entry -is [Ketarin.UrlVariable] -and
                            $originalByName.ContainsKey($key)) {
                            $inferred = if ($entry.Url) { 'StartEnd' } else { 'Textual' }
                            if ($value -eq $inferred) { continue }
                        }
                        if ($field -eq 'RegexMatchIndex' -and $null -eq $element -and $value -eq '1') { continue }
                        if ($field -eq 'RegexRightToLeft' -and $property.Value -is [bool]) {
                            $value = $value.ToLowerInvariant()
                            $previousFlag = $false
                            if (($null -eq $element -and -not $property.Value) -or
                                ($null -ne $element -and [bool]::TryParse($element.InnerText, [ref]$previousFlag) -and
                                    $previousFlag -eq $property.Value)) { continue }
                        }
                        if ($null -eq $element) {
                            if ($null -eq $property.Value -or ($field -eq 'Name' -and $value -ceq $key)) { continue }
                            $element = $definition.AppendChild($result.CreateElement($field))
                        }
                        if ($element.InnerText -cne $value) { $element.InnerText = $value }
                    }
                    [void]$result.DocumentElement.AppendChild($item)
                }
                if ($path) { $result.Save($path) } else { return $result.OuterXml }
            }

            function Get-KetarinJobChanges($job, $original, $fields) {
                $changes = @{}
                foreach ($field in $fields) {
                    $value = if ($original['CanBeShared'] -eq 'False' -and $field -in @('CanBeShared', 'ShareApplication')) { 'False' }
                        else { [Ketarin.ApplicationJob]::FormatSavedValue($job.$field) }
                    if ($value -cne $original[$field]) { $changes[$field] = $value }
                }
                return $changes
            }

            function Export-KetarinJob($originalJob, $changes, [xml]$variables, [xml]$instructions) {
                $document = [xml]'<Jobs />'
                $job = $document.DocumentElement.AppendChild($document.ImportNode($originalJob, $true))
                foreach ($field in $changes.Keys) {
                    $element = $job.SelectSingleNode($field)
                    if ($field -in @('LastFileDate', 'LastUpdated', 'DownloadDate')) {
                        if ($changes[$field] -eq '') {
                            if ($null -ne $element) { [void]$job.RemoveChild($element) }
                            continue
                        }
                        if ($null -ne $element) { $element.RemoveAttribute('nil', 'http://www.w3.org/2001/XMLSchema-instance') }
                    }
                    if ($null -eq $element) { $element = $job.AppendChild($document.CreateElement($field)) }
                    $element.InnerText = $changes[$field]
                }
                if ($changes.ContainsKey('PreviousLocation') -and $job.SelectSingleNode('PreviousRelativeLocation')) {
                    [void]$job.RemoveChild($job.SelectSingleNode('PreviousRelativeLocation'))
                }
                $prior = $job.SelectSingleNode('Variables')
                if ($null -ne $prior) { [void]$job.RemoveChild($prior) }
                if ($null -ne $prior -or $variables.DocumentElement.HasChildNodes) {
                    [void]$job.AppendChild($document.ImportNode($variables.DocumentElement, $true))
                }
                $priorSetup = $job.SelectSingleNode('SetupInstructions')
                if ($null -ne $priorSetup) { [void]$job.RemoveChild($priorSetup) }
                if ($null -ne $priorSetup -or $instructions.DocumentElement.HasChildNodes) {
                    [void]$job.AppendChild($document.ImportNode($instructions.DocumentElement, $true))
                }
                return $document
            }

            function Export-KetarinInstructions($instructions) {
                $document = [xml]'<SetupInstructions />'
                foreach ($instruction in $instructions) {
                    [void]$document.DocumentElement.AppendChild($document.ImportNode($instruction.GetDefinition(), $true))
                }
                return $document
            }

            function Read-KetarinJobXml([string]$text) {
                $settings = [Xml.XmlReaderSettings]::new()
                $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
                $settings.XmlResolver = $null
                $reader = [Xml.XmlReader]::Create([IO.StringReader]::new($text), $settings)
                try {
                    $document = [Xml.XmlDocument]::new()
                    $document.Load($reader)
                    return $document
                } finally { $reader.Dispose() }
            }

            function Save-KetarinImportedJob([string]$result, [xml]$job) {
                $path = $result + '.imports'
                $staged = if ([IO.File]::Exists($path)) { [xml][IO.File]::ReadAllText($path) }
                    else { [xml]'<Jobs />' }
                $item = $staged.ImportNode($job.DocumentElement.FirstChild, $true)
                $id = [guid]$item.GetAttribute('Guid')
                $previous = $null
                foreach ($candidate in $staged.DocumentElement.ChildNodes) {
                    if ([guid]$candidate.GetAttribute('Guid') -eq $id) {
                        $previous = $candidate
                        break
                    }
                }
                if ($null -eq $previous) { [void]$staged.DocumentElement.AppendChild($item) }
                else { [void]$staged.DocumentElement.ReplaceChild($item, $previous) }
                $temporary = $path + '.tmp'
                try {
                    $staged.Save($temporary)
                    if ([IO.File]::Exists($path)) {
                        [IO.File]::Replace($temporary, $path, [System.Management.Automation.Language.NullString]::Value)
                    } else { [IO.File]::Move($temporary, $path) }
                } finally { [IO.File]::Delete($temporary) }
            }

            function Read-KetarinJobs([string]$xml, [bool]$writable, [bool]$save, $globalvars, $jobResult) {
                $document = Read-KetarinJobXml $xml
                if ($document.DocumentElement.get_Name() -cnotin @('Jobs', 'ApplicationJob') -or $document.DocumentElement.get_NamespaceURI()) {
                    throw 'Expected a Ketarin Jobs or ApplicationJob XML document.'
                }
                $jobs = @(foreach ($node in $document.SelectNodes('/ApplicationJob | /Jobs/ApplicationJob')) {
                    $job = New-KetarinJob $node $false $writable $globalvars $jobResult
                    if ($save) { $job.Save() }
                    $job
                })
                return ,([Ketarin.ApplicationJob[]]$jobs)
            }

            function New-KetarinJob($ketarinJob, [bool]$current, [bool]$writable, $globalvars, $jobResult, $app) {
                $ketarinFields = [ordered]@{}
                foreach ($field in $ketarinJob.ChildNodes) {
                    if ($field.NodeType -eq 'Element' -and -not $field.HasChildNodes) {
                        $ketarinFields[$field.LocalName] = ''
                    } elseif ($field.NodeType -eq 'Element' -and $null -eq $field.SelectSingleNode('*')) {
                        $ketarinFields[$field.LocalName] = $field.InnerText
                    }
                }
                $ketarinFlags = @{
                    Enabled = $true
                    CanBeShared = $true
                    ShareApplication = $false
                    CheckForUpdatesOnly = $false
                    IgnoreFileInformation = $false
                    DeletePreviousFile = $false
                    ExclusiveDownload = $false
                }
                foreach ($name in $ketarinFlags.Keys) {
                    $value = $false
                    if ([bool]::TryParse([string]$ketarinFields[$name], [ref]$value)) {
                        $ketarinFields[$name] = $value
                    } else {
                        $ketarinFields[$name] = $ketarinFlags[$name]
                    }
                }
                $ketarinFields.ShareApplication = $ketarinFields.ShareApplication -and $ketarinFields.CanBeShared
                foreach ($name in @('ExecuteCommandType', 'ExecutePreCommandType')) {
                    $type = [string]$ketarinFields[$name]
                    $ketarinFields[$name] = if ($type -in @('Batch', 'PowerShell', 'CS')) { [Ketarin.ScriptType]$type }
                        else { [Ketarin.ScriptType]::Batch }
                }
                $hashType = [string]$ketarinFields['HashType']
                $ketarinFields['HashType'] = if ($hashType -in [Enum]::GetNames([Ketarin.HashType])) { [Ketarin.HashType]$hashType }
                    else { [Ketarin.HashType]::None }
                $ketarinSize = 0L
                $ketarinRevisions = 0
                [void][long]::TryParse([string]$ketarinFields.LastFileSize, [ref]$ketarinSize)
                [void][int]::TryParse([string]$ketarinFields.NumberOfRevisions, [ref]$ketarinRevisions)
                $ketarinFields.LastFileSize = $ketarinSize
                foreach ($name in @('LastFileDate', 'LastUpdated', 'DownloadDate')) {
                    $ketarinFields[$name] = [Ketarin.ApplicationJob]::ReadMetadataDate([string]$ketarinFields[$name])
                }
                $ketarinFields.NumberOfRevisions = $ketarinRevisions
                $sourceType = [string]$ketarinFields.SourceType
                $ketarinFields.DownloadSourceType = if ($sourceType -in [Enum]::GetNames([Ketarin.ApplicationJob+SourceType])) {
                    [Ketarin.ApplicationJob+SourceType]$sourceType
                } else { [Ketarin.ApplicationJob+SourceType]::FixedUrl }
                $ketarinFields.SourceType = $ketarinFields.DownloadSourceType
                foreach ($computed in @('TargetIsFolder', 'CurrentLocation', 'FileExists', 'ExpandedWebsiteUrl')) {
                    $ketarinFields.Remove($computed)
                }
                $ketarinJobVariables = $ketarinJob.SelectNodes('Variables/item')
                if ($null -eq $app) { $app = [Ketarin.ApplicationJob]::CreateSnapshot() }
                $app.PSObject.Properties.Add([System.Management.Automation.PSNoteProperty]::new('KetarinCurrentJob', $current))
                $ketarinFields.Variables = Read-KetarinVariables $ketarinJobVariables $globalvars $app
                $writeVariables = ${function:Save-KetarinVariables}
                $writableFields = $env:KETARIN_PS_JOB_FIELDS.Split(',')
                $originalFields = @{}
                foreach ($name in $writableFields) {
                    if (-not $ketarinFields.Contains($name)) { $ketarinFields[$name] = '' }
                    $originalFields[$name] = [Ketarin.ApplicationJob]::FormatSavedValue($ketarinFields[$name])
                }
                $guid = [guid]::Empty
                [void][guid]::TryParse($ketarinJob.GetAttribute('Guid'), [ref]$guid)
                $app.Guid = $guid
                foreach ($instruction in $ketarinJob.SelectNodes('SetupInstructions/SetupInstruction')) {
                    $app.SetupInstructions.Add([Ketarin.SetupInstruction]::ReadXml($instruction, $app))
                }
                foreach ($field in $ketarinFields.Keys) {
                    if ($field -eq 'SourceType') {
                        $app.PSObject.Properties.Add([System.Management.Automation.PSAliasProperty]::new('SourceType', 'DownloadSourceType'))
                        continue
                    }
                    $property = $app.PSObject.Properties[$field]
                    if ($null -ne $property) {
                        $property.Value = $ketarinFields[$field]
                    } else {
                        $app.PSObject.Properties.Add([System.Management.Automation.PSNoteProperty]::new($field, $ketarinFields[$field]))
                    }
                }
                $variablePath = [IO.Path]::Combine([IO.Path]::GetDirectoryName($jobResult), 'powershell-variables.xml')
                $readChanges = ${function:Get-KetarinJobChanges}
                $exportJob = ${function:Export-KetarinJob}
                $stageImport = ${function:Save-KetarinImportedJob}
                $exportInstructions = ${function:Export-KetarinInstructions}
                $originalInstructions = (& $exportInstructions $app.SetupInstructions).OuterXml
                $saveJob = {
                    if (-not $writable) { throw 'This job was loaded for inspection.' }
                    if (-not $current) {
                        if ($this.Guid -eq [guid]::Empty) { $this.Guid = [guid]::NewGuid() }
                        & $stageImport $jobResult ([xml]$this.GetXml())
                        return
                    }
                    $changes = & $readChanges $this $originalFields $writableFields
                    [IO.File]::WriteAllText($jobResult, (ConvertTo-Json -Compress -InputObject $changes))
                    & $writeVariables $this.Variables $ketarinJobVariables 'Variables' $variablePath $ketarinVariableFields
                    $updatedInstructions = & $exportInstructions $this.SetupInstructions
                    if ($updatedInstructions.OuterXml -cne $originalInstructions) { $updatedInstructions.Save($jobResult + '.setup') }
                    else { [IO.File]::Delete($jobResult + '.setup') }
                }.GetNewClosure()
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptMethod]::new('Save', $saveJob))
                $invokeOperation = ${function:Invoke-KetarinOperation}
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptMethod]::new('Delete', ({
                    if ($current) { [IO.File]::WriteAllText($jobResult + '.delete', '') }
                    else {
                        $null = & $invokeOperation @{ Operation = 'DeleteJob'; Target = $this.Guid.ToString('D') } `
                            $globalvars $writeVariables $ketarinVariableFields
                    }
                }.GetNewClosure())))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptProperty]::new('TargetIsFolder', {
                    ([string]$this.TargetPath).EndsWith([string][IO.Path]::DirectorySeparatorChar)
                }))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptProperty]::new('CurrentLocation', ({
                    if ($current -and $env:KETARIN_FILE) { return $env:KETARIN_FILE }
                    if ($current -and [string]$this.PreviousLocation -ceq $originalFields['PreviousLocation']) {
                        return [string]$env:KETARIN_PS_PREVIOUS_FILE
                    }
                    return [string]$this.PreviousLocation
                }.GetNewClosure())))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptProperty]::new('FileExists', {
                    try { ([IO.FileInfo]::new([string]$this.CurrentLocation)).Length -gt 0 }
                    catch { $false }
                }))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptProperty]::new('ExpandedWebsiteUrl', {
                    $this.Variables.ReplaceAllInString([string]$this.WebsiteUrl)
                }))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptMethod]::new('GetXml', ({
                    $changes = & $readChanges $this $originalFields $writableFields
                    $variables = & $writeVariables $this.Variables $ketarinJobVariables 'Variables' $null $ketarinVariableFields
                    $instructions = & $exportInstructions $this.SetupInstructions
                    $xml = & $exportJob $ketarinJob $changes $variables $instructions
                    if ($this.Guid -ne [guid]::Empty) {
                        $xml.DocumentElement.FirstChild.SetAttribute('Guid', $this.Guid.ToString('D'))
                    }
                    return $xml.OuterXml
                }.GetNewClosure())))
                $app.PSObject.Members.Add([System.Management.Automation.PSScriptMethod]::new('GetXmlWithoutGlobalVariables', ({
                    $xml = [xml]$this.GetXml()
                    foreach ($field in $xml.SelectNodes('/Jobs/ApplicationJob/FixedDownloadUrl | /Jobs/ApplicationJob/Variables/item/value/UrlVariable/Url | /Jobs/ApplicationJob/Variables/item/value/UrlVariable/TextualContent')) {
                        $field.InnerText = $globalvars.ReplaceAllInString($field.InnerText, [datetime]::MinValue, '', $true)
                    }
                    return $xml.OuterXml
                }.GetNewClosure())))
                $metadata = ${function:Add-KetarinResponseMetadata}
                $readVariables = ${function:Read-KetarinVariables}
                foreach ($operation in @('GetTargetFile', 'RequiresDownload', 'ExecutePostUpdateCommands', 'Install', 'ExecuteSetupInstruction', 'MatchesSearchCriteria')) {
                    $method = {
                        $request = @{ Operation = $operation; Job = $this.GetXml(); File = [string]$this.CurrentLocation; CurrentJob = $current }
                        $operationPrompt = $null
                        switch ($operation) {
                            'ExecuteSetupInstruction' { $request.Target = $args[0].GetDefinition().OuterXml; break }
                            'GetTargetFile' {
                                if ($null -eq $args[0]) { throw [ArgumentNullException]::new('netResponse') }
                                & $metadata $request $args[0]
                                $request.Target = [string]$args[1]
                                break
                            }
                            'RequiresDownload' {
                                & $metadata $request $args[0]
                                $request.Target = [string]$args[1]
                                break
                            }
                            'Install' {
                                $worker = $args[0]
                                if ($null -ne $worker) {
                                    $request.PollCancellation = $true
                                    $request.Canceled = $worker.CancellationPending
                                    $operationPrompt = { if ($worker.CancellationPending) { 'Cancel' } }.GetNewClosure()
                                }
                                break
                            }
                            'MatchesSearchCriteria' {
                                $request.Subjects = [string[]]$args[0]
                                $request.CustomColumns = $args[1]
                                break
                            }
                        }
                        $reply = & $invokeOperation $request $globalvars $writeVariables $ketarinVariableFields $operationPrompt
                        if ($operation -eq 'GetTargetFile') { return $reply.Text }
                        if ($operation -in @('RequiresDownload', 'MatchesSearchCriteria')) { return [bool]$reply.Required }
                        if ($reply.Text) {
                            $changes = ([xml]$reply.Text).DocumentElement
                            foreach ($field in $writableFields) {
                                $changed = $changes.SelectSingleNode($field)
                                if ($null -ne $changed) {
                                    if ($field -in @('LastFileDate', 'LastUpdated', 'DownloadDate')) {
                                        $this.$field = [Ketarin.ApplicationJob]::ReadMetadataDate($changed.InnerText)
                                    }
                                    elseif ($this.$field -is [bool]) { $this.$field = [bool]::Parse($changed.InnerText) }
                                    else { $this.$field = [System.Management.Automation.LanguagePrimitives]::ConvertTo($changed.InnerText, $this.$field.GetType()) }
                                }
                            }
                            $changedVariables = $changes.SelectSingleNode('Variables')
                            if ($null -ne $changedVariables) {
                                $this.Variables = & $readVariables ($changedVariables.SelectNodes('item')) $globalvars $this
                            }
                            $changedSetup = $changes.SelectSingleNode('SetupInstructions')
                            if ($null -ne $changedSetup) {
                                $this.SetupInstructions.Clear()
                                foreach ($step in $changedSetup.SelectNodes('SetupInstruction')) {
                                    $this.SetupInstructions.Add([Ketarin.SetupInstruction]::ReadXml($step, $this))
                                }
                            }
                        }
                    }.GetNewClosure()
                    $app.PSObject.Members.Add([System.Management.Automation.PSScriptMethod]::new($operation, $method))
                }
                return $app
            }

            $ketarinContext = [xml][IO.File]::ReadAllText($env:KETARIN_JOB_XML)
            $ketarinJob = $ketarinContext.SelectSingleNode('/Jobs/ApplicationJob')
            $ketarinGlobalVariables = $ketarinContext.SelectNodes('/Jobs/GlobalVariables/item')
            $globalvars = Read-KetarinVariables $ketarinGlobalVariables $null
            [Ketarin.UrlVariable]::GlobalVariables = $globalvars
            Register-KetarinVariableMethods $globalvars
            $ketarinDirectory = [IO.Path]::GetDirectoryName($env:KETARIN_JOB_XML)
            $writeVariables = ${function:Save-KetarinVariables}
            [Ketarin.ApplicationJob+UrlVariableCollection]::Expand = {
                param($collection, [string]$value, [datetime]$date, [string]$filename, [bool]$onlyCached, [bool]$skipGlobals)
                $isGlobal = $collection -is [Ketarin.UrlVariable+GlobalUrlVariableCollection]
                $shared = if (-not $isGlobal) { [Ketarin.UrlVariable]::GlobalVariables }
                Expand-KetarinVariables $writeVariables $ketarinVariableFields $value $collection $shared $date $filename $onlyCached $skipGlobals $isGlobal
            }
            [Ketarin.UrlVariable]::FindPlaceholder = {
                param([string]$name, [string]$text)
                $reply = Invoke-KetarinOperation @{ Operation = 'FindPlaceholder'; Text = $text; OnlyVariable = $name } `
                    $globalvars $writeVariables $ketarinVariableFields
                return [bool]$reply.Required
            }
            [Ketarin.UrlVariable]::ReplacePlaceholder = {
                param([string]$text, [string]$name, [string]$content, $context)
                $request = @{ Operation = 'ReplacePlaceholder'; Text = $text; OnlyVariable = $name; Target = $content }
                if ($null -ne $context) { $request.Job = $context.GetXml(); $request.File = [string]$context.CurrentLocation }
                $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields
                return [string]$reply.Text
            }
            $jobResult = [IO.Path]::Combine($ketarinDirectory, 'powershell-job-result.json')
            $app = $null
            if ($env:KETARIN_WORKSPACE_HOOK -ne '1') {
                $app = New-KetarinJob $ketarinJob $true $true $globalvars $jobResult
            }
            [Ketarin.ApplicationJob]::ReadJobs = [Func[string,bool,bool,Ketarin.ApplicationJob[]]]{
                param([string]$xml, [bool]$writable, [bool]$save)
                Read-KetarinJobs $xml $writable $save $globalvars $jobResult
            }
            [Ketarin.ApplicationJob]::InitializeJob = [Action[Ketarin.ApplicationJob]]{
                param($newJob)
                $definition = [xml]'<ApplicationJob />'
                $null = New-KetarinJob $definition.DocumentElement $false $true $globalvars $jobResult $newJob
            }
            [Ketarin.ApplicationJob]::ImportTemplate = {
                param($owner, [string]$xml, [Ketarin.ApplicationJob[]]$jobs)
                $jobXml = @($jobs | Where-Object { $null -ne $_ } | ForEach-Object { $_.GetXml() })
                $reply = Invoke-KetarinOperation @{ Operation = 'ImportFromTemplateOrXml'; Text = $xml; Jobs = $jobXml } `
                    $globalvars $writeVariables $ketarinVariableFields ${function:Read-KetarinTemplateAnswer} $owner
                if ($reply.Text) { return ([Ketarin.ApplicationJob]::ImportFromXmlString($reply.Text, $true) | Select-Object -First 1) }
                return $null
            }
            [Ketarin.ApplicationJob]::ReadPad = {
                param([string]$path)
                $reply = Invoke-KetarinOperation @{ Operation = 'ImportFromPad'; Text = [IO.Path]::GetFullPath($path) } `
                    $globalvars $writeVariables $ketarinVariableFields
                return ([Ketarin.ApplicationJob]::ImportFromXmlString($reply.Text, $false) | Select-Object -First 1)
            }
            [Ketarin.SetupInstruction]::ExecuteStep = {
                param($step)
                $step.Application.ExecuteSetupInstruction($step)
            }
            [Ketarin.ApplicationJob]::ReadPadXml = {
                param([string]$xml)
                $reply = Invoke-KetarinOperation @{ Operation = 'ImportFromPadXml'; Text = $xml } $globalvars $writeVariables $ketarinVariableFields
                return ([Ketarin.ApplicationJob]::ImportFromXmlString($reply.Text, $false) | Select-Object -First 1)
            }
            [Ketarin.ApplicationJob]::ClearJobs = {
                $null = Invoke-KetarinOperation @{ Operation = 'DeleteAll' } $globalvars $writeVariables $ketarinVariableFields
            }
            [Ketarin.UrlVariable]::HydrateVariable = {
                param($target, $row)
                $reply = Invoke-KetarinOperation @{ Operation = 'HydrateVariable'; LegacyRow = $row } $globalvars $writeVariables $ketarinVariableFields
                $items = Read-KetarinVariables (([xml]$reply.Text).SelectNodes('/Variables/item')) $globalvars
                $target.ApplyHydratedFields($items[0])
            }
            [Ketarin.ApplicationJob]::HydrateJob = {
                param($target, $row)
                $reply = Invoke-KetarinOperation @{ Operation = 'HydrateJob'; LegacyRow = $row } $globalvars $writeVariables $ketarinVariableFields
                $source = [Ketarin.ApplicationJob]::LoadOneFromXml($reply.Text)
                if ([object]::ReferenceEquals($target, $app) -and $target.Guid -ne $source.Guid) {
                    throw 'A running workspace job keeps its GUID.'
                }
                $target.Guid = $source.Guid
                foreach ($field in ([xml]$reply.Text).DocumentElement.ChildNodes) {
                    $name = $field.LocalName
                    if ($name -eq 'SourceType') { $name = 'DownloadSourceType' }
                    $property = $target.PSObject.Properties[$name]
                    if ($null -ne $property) { $property.Value = $source.$name }
                    else { $target.PSObject.Properties.Add([System.Management.Automation.PSNoteProperty]::new($name, $source.$name)) }
                }
            }
            [Ketarin.ApplicationJob]::ExportJobs = {
                param($jobs, [bool]$template, [Text.Encoding]$encoding)
                $reply = Invoke-KetarinOperation @{ Operation = 'GetXml'; Jobs = @($jobs | ForEach-Object { $_.GetXml() });
                    IsTemplate = $template; Encoding = $encoding.WebName } $globalvars $writeVariables $ketarinVariableFields
                return $reply.Text
            }
            $globalsPath = [IO.Path]::Combine($ketarinDirectory, 'powershell-globals.xml')
            [Ketarin.UrlVariable+GlobalUrlVariableCollection]::SaveVariables = {
                param($values)
                & $writeVariables $values $ketarinGlobalVariables 'GlobalVariables' $globalsPath $ketarinVariableFields
            }
            [Ketarin.UrlVariable]::ReloadGlobals = {
                $entries = if ([IO.File]::Exists($globalsPath)) { ([xml][IO.File]::ReadAllText($globalsPath)).SelectNodes('/GlobalVariables/item') }
                    else { $ketarinGlobalVariables }
                $restored = Read-KetarinVariables $entries $null
                $globalvars.Clear()
                foreach ($key in $restored.get_Keys()) {
                    $restored[$key].Parent = $globalvars
                    $globalvars.Add($key, $restored[$key])
                }
            }
            if ($env:KETARIN_ERROR) {
                $apperror = [pscustomobject]@{
                    ApplicationJob = $app
                    RequestedUrl = $env:KETARIN_URL
                    Error = [InvalidOperationException]::new($env:KETARIN_ERROR)
                    Message = if ($env:KETARIN_URL) { "$($env:KETARIN_ERROR) ($($env:KETARIN_URL))" } else { $env:KETARIN_ERROR }
                }
            }

            $global:LASTEXITCODE = 0
            $ketarinLastOutput = $null
            $ketarinFailed = $false
            try {
                & $env:KETARIN_HOOK_PATH 2>&1 | ForEach-Object {
                    if ($_ -is [System.Management.Automation.ErrorRecord]) {
                        $ketarinFailed = $true
                        [Console]::Error.WriteLine($_.ToString())
                    } elseif ($null -ne $_) {
                        $ketarinLastOutput = $_
                        Write-Output -NoEnumerate $_
                    }
                }
                $ketarinPipelineSucceeded = $?
                if ($env:KETARIN_FAILURE_CONTROL -ne '1' -or $LASTEXITCODE -eq 0) {
                    $ketarinFailed = (-not $ketarinPipelineSucceeded) -or $ketarinFailed
                }
            } catch {
                [Console]::Error.WriteLine($_.ToString())
                if ($env:KETARIN_FAILURE_CONTROL -eq '1') { exit 254 }
                exit 1
            }
            if ($ketarinFailed) {
                if ($env:KETARIN_FAILURE_CONTROL -eq '1') { exit 254 }
                if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                exit 1
            }
            if ($env:KETARIN_FAILURE_CONTROL -eq '1') {
                if ($LASTEXITCODE -eq 1) { exit 1 }
                $ketarinCode = 0
                if ($LASTEXITCODE -eq 0 -and [int]::TryParse([string]$ketarinLastOutput, [ref]$ketarinCode) -and $ketarinCode -eq 1) {
                    exit 1
                }
                exit 0
            }
            if ($LASTEXITCODE -eq 0 -and $env:KETARIN_DOWNLOAD_CONTROL -eq '1') {
                $ketarinCode = 0
                if ([int]::TryParse([string]$ketarinLastOutput, [ref]$ketarinCode)) { exit $ketarinCode }
            }
            exit $LASTEXITCODE
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), token);
        info.Environment["KETARIN_JOB_XML"] = snapshot;
        info.Environment["KETARIN_PS_TYPES"] = typeAssembly;
        info.Environment["KETARIN_PS_PREVIOUS_FILE"] = workspaceOnly ? "" : BackupFile.PreviousPath(job) ?? "";
        info.Environment["KETARIN_HOOK_PATH"] = script;
        info.Environment["KETARIN_DOWNLOAD_CONTROL"] = readOutputCode ? "1" : "0";
        info.Environment["KETARIN_FAILURE_CONTROL"] = failureControl ? "1" : "0";
        info.Environment["KETARIN_WORKSPACE_HOOK"] = workspaceOnly ? "1" : "0";
        info.Environment["KETARIN_PS_JOB_FIELDS"] = string.Join(',', WritableFields);
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", wrapper })
            info.ArgumentList.Add(argument);
    }
}
