# Windows PowerShell 5.1 STA, after CI has built AppShelf.exe. No launch, profile, DB or network.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}

$root = Split-Path -Parent $PSScriptRoot
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'AppShelf.exe'))
$headType = $assembly.GetType('AppShelf.ReminderSyncEnvelope', $true)
$codec = $assembly.GetType('AppShelf.ReminderHistoryCorrectionWireV1', $true)
$bind = $codec.GetMethod('ForAcceptedHead', [Reflection.BindingFlags]'Static,NonPublic')
if ($null -eq $bind) { throw 'Correction codec is not part of the candidate build.' }

$space = '12345678-1234-4123-8123-123456789abc'
$occurrence = 'occ-5b433dd5d8ba6418a460d8ddafcb9486801bfd585662b16f8e1591c58356b4b6'
$skipped = '{"id":"' + $occurrence + '","seriesId":"series-7","originalSlot":"2026-12-17T08:00:00","state":"skipped","effectiveLocal":null,"changedLocal":"2026-12-17T09:10:00"}'
$reordered = '{"changedLocal":"2026-12-17T09:10:00","effectiveLocal":null,"state":"skipped","originalSlot":"2026-12-17T08:00:00","seriesId":"series-7","id":"' + $occurrence + '"}'
$completed = '{"id":"' + $occurrence + '","seriesId":"series-7","originalSlot":"2026-12-17T08:00:00","state":"completed","effectiveLocal":"2026-12-18T16:11:00","baseCounter":"17","baseDevice":"device-a","changedLocal":"2026-12-18T17:03:00"}'
$aHash = '2e5b974af2f0fd19bed8d1be6df18e072bd5636904128636c56513ef643433c5'
$bHash = '0d70f2a60db331f129f5e0740d8f3b4ffa33663c02fb0924db3e516758727091'
$aBody = '{"schema":1,"spaceId":"' + $space + '","occurrenceId":"' + $occurrence + '","op":"cancel_result","head":{"counter":"17","device":"device-a","payloadSha256":"' + $aHash + '"}}'
$bBody = '{"schema":1,"spaceId":"' + $space + '","occurrenceId":"' + $occurrence + '","op":"cancel_result","head":{"counter":"18","device":"device-b","payloadSha256":"' + $bHash + '"}}'

$script:assertions = 0
function Assert-True([bool]$condition, [string]$label) {
    if (-not $condition) { throw "Failed: $label" }
    $script:assertions++
}
function Assert-Rejected([scriptblock]$action, [string]$label) {
    try { $null = & $action }
    catch {
        for ($err = $_.Exception; $null -ne $err; $err = $err.InnerException) {
            if ($err -is [IO.InvalidDataException] -or $err -is [Text.EncoderFallbackException] -or
                $err -is [System.Xml.XmlException] -or $err -is [System.Runtime.Serialization.SerializationException]) {
                $script:assertions++
                return
            }
        }
        throw
    }
    throw "Accepted invalid input: $label"
}
function Expected(
    [AllowNull()][object]$payload, [long]$counter = 17, [string]$device = 'device-a',
    [string]$collection = 'reminder_occurrences', [string]$spaceId = $space, [int]$schema = 1
) {
    $head = [Activator]::CreateInstance($headType, $true)
    $headType.GetField('Collection').SetValue($head, $collection)
    $headType.GetField('RecordId').SetValue($head, $occurrence)
    $headType.GetField('Counter').SetValue($head, $counter)
    $headType.GetField('DeviceId').SetValue($head, $device)
    $headType.GetField('Payload').SetValue($head, $payload)
    $headType.GetField('SchemaVersion').SetValue($head, $schema)
    $bind.Invoke($null, [object[]]@($spaceId, $head))
}

$a = Expected $skipped
$b = Expected $completed 18 'device-b'
Assert-True ($a.Name -ceq 'correction-57795657b8d262d8f75447249c38d86583f09ef7372fbbec827c189b54c86d76.json') 'skipped Android key'
Assert-True ($b.Name -ceq 'correction-713519a157036d0ed4443a303030a967fbb14ba8e20c5598e3a8f1710fb694b5.json') 'completed Android key'
Assert-True ($a.ToBytes().Length -eq 295 -and $a.Matches($a.Name, [Text.Encoding]::ASCII.GetBytes($aBody))) 'skipped Android body'
Assert-True ($b.ToBytes().Length -eq 295 -and $b.Matches($b.Name, [Text.Encoding]::ASCII.GetBytes($bBody))) 'completed Android body'
$repeat = Expected $reordered
Assert-True ($repeat.Matches($a.Name, $a.ToBytes())) 'same accepted revision is idempotent with reordered v1 properties'
Assert-True (-not $b.Matches($a.Name, $a.ToBytes()) -and -not $b.Matches($b.Name, $a.ToBytes())) 'new accepted result ignores previous correction'
$revision = Expected $skipped 18
Assert-True (-not $revision.Matches($a.Name, $a.ToBytes())) 'same semantics but different revision has a distinct key'
$otherSpace = Expected $skipped -spaceId '22345678-1234-4123-8123-123456789abc'
Assert-True (-not $otherSpace.Matches($a.Name, $a.ToBytes())) 'space cannot be substituted'

$device = 'a"\/' + [char]10 + [char]0x00e9 + [char]0xD83C + [char]0xDF10
$unicode = Expected $skipped 17 $device
$uBody = $aBody.Replace('"device-a"', '"a\"\\/\u000a\u00e9\ud83c\udf10"')
Assert-True ([Text.Encoding]::UTF8.GetByteCount($device) -eq 11) 'Unicode device uses original UTF-8 key atom'
Assert-True ($unicode.Name -ceq 'correction-39923d6bcbc57ceffb1c58f8bac311d11dfc1a587551886cc346a08574e9a10a.json') 'Unicode Android key'
Assert-True ($unicode.ToBytes().Length -eq 317 -and $unicode.Matches($unicode.Name, [Text.Encoding]::ASCII.GetBytes($uBody))) 'Unicode Android body'
Assert-True (-not $unicode.Matches($unicode.Name, [Text.Encoding]::ASCII.GetBytes($uBody.Replace('\u000a', '\n')))) 'noncanonical Unicode escape'

foreach ($bad in @(
    $aBody.Replace('"schema":1', '"schema":1,"schema":1'),
    $aBody.Replace('"counter":"17"', '"counter":"17","counter":"17"'),
    $aBody.Replace('"schema":1,"spaceId":"' + $space + '"', '"spaceId":"' + $space + '","schema":1'),
    $aBody.Replace('"counter":"17"', '"counter":"017"'),
    $aBody.Replace('"op":"cancel_result"', '"op":"cancel_result","year":"2026"'),
    $aBody.Replace($aHash, $bHash),
    ($aBody + [char]10),
    ([string][char]0xFEFF + $aBody)
)) {
    Assert-True (-not $a.Matches($a.Name, [Text.Encoding]::UTF8.GetBytes($bad))) 'reject noncanonical or altered wire bytes'
}
Assert-True (-not $a.Matches($a.Name, [byte[]]@(0xC0, 0x80))) 'reject malformed UTF-8'
Assert-True (-not $a.Matches('../' + $a.Name, $a.ToBytes())) 'reject unrelated name'
$changedYear = Expected ($skipped.Replace('2026-12-17T09:10:00','2025-12-17T09:10:00'))
Assert-True (-not $changedYear.Matches($a.Name, $a.ToBytes()) -and
    -not $changedYear.Matches($changedYear.Name, $a.ToBytes())) 'changed accepted timestamp has distinct binding'
$cloned = $a.ToBytes()
$cloned[0] = 0
Assert-True ($a.Matches($a.Name, [Text.Encoding]::ASCII.GetBytes($aBody))) 'export must not expose mutable internal bytes'

$limit = Expected $skipped ([long]::MaxValue) ('x' * 7888)
Assert-True ($limit.ToBytes().Length -eq 8192 -and $limit.Matches($limit.Name, $limit.ToBytes())) 'exact document byte cap'
Assert-True (-not $limit.Matches($limit.Name, [byte[]]($limit.ToBytes() + @(32)))) 'reject overlimit document'
Assert-Rejected { Expected $skipped ([long]::MaxValue) ('x' * 7889) } 'overlimit ASCII author'
Assert-Rejected { Expected $skipped ([long]::MaxValue) ([string][char]0x00E9 * 1400) } 'bound counts escaped ASCII bytes'
Assert-Rejected { Expected $null } 'tombstone'
Assert-Rejected { Expected ($completed.Replace('"completed"', '"moved"')) } 'deliverable action'
Assert-Rejected { Expected ($completed.Replace('"2026-12-18T16:11:00"', 'null')) } 'completed without effective time'
Assert-Rejected { Expected ($completed.Replace('2026-12-17T08:00:00', '2025-12-17T08:00:00')) } 'wrong canonical slot identity'
Assert-Rejected { Expected ($skipped.Replace('"effectiveLocal":null', '"effectiveLocal":"2026-12-17T14:00:00"')) } 'invalid effective time on skipped'
Assert-Rejected { Expected $skipped -collection 'reminders' } 'wrong accepted collection'
Assert-Rejected { Expected $skipped -schema 2 } 'unknown authoritative schema'
Assert-Rejected { Expected $skipped -spaceId $space.ToUpperInvariant() } 'noncanonical space'
Assert-Rejected { Expected $skipped -spaceId '1-1-1-1-1' } 'short space'
Assert-Rejected { Expected $skipped 17 ('bad' + [char]0xD800) } 'unpaired high surrogate'
Assert-Rejected { Expected $skipped 17 ('bad' + [char]0xDC00) } 'unpaired low surrogate'
Assert-Rejected { Expected ($completed.Replace('"baseDevice":"device-a"', '"baseDevice":"\ud800"')) } 'unpaired surrogate decoded from v1 payload'

Write-Host "PASS Windows/Android history correction exact wire vectors and terminal guard ($script:assertions assertions)."

# Test-only model: exact accepted terminal head remains the scheduler input.
$objects = [Collections.Generic.Dictionary[string,byte[]]]::new([StringComparer]::Ordinal)
function Create-Only($expected) {
    if ($objects.ContainsKey($expected.Name)) {
        return $expected.Matches($expected.Name, $objects[$expected.Name])
    }
    $objects.Add($expected.Name, $expected.ToBytes())
    return $true
}
function View-Result($expected, [string]$state, [string]$bound, [string]$snapshotSpace,
    [bool]$pending = $false, [bool]$conflict = $false, [bool]$supportsCorrection = $true) {
    if ($supportsCorrection -and $bound -ceq $snapshotSpace -and -not $pending -and -not $conflict -and
        $objects.ContainsKey($expected.Name) -and $expected.Matches($expected.Name, $objects[$expected.Name])) {
        return 'cancelled'
    }
    return $state
}
$otherSpace = '22345678-1234-4123-8123-123456789abc'
Assert-True ((Create-Only $a) -and (Create-Only $repeat) -and $objects.Count -eq 1) 'two independent clients converge on one immutable object'
Assert-True ((View-Result $a 'skipped' $space $space) -ceq 'cancelled') 'fresh reader projects exact accepted skip as cancelled'
Assert-True ((View-Result $a 'skipped' $space $space $false $false $false) -ceq 'skipped') 'legacy reader retains original terminal'
Assert-True ((View-Result $b 'completed' $space $space) -ceq 'completed') 'genuine new terminal head supersedes stale correction'
Assert-True ((View-Result $a 'skipped' $otherSpace $space) -ceq 'skipped') 'profile rebind keeps old correction inert'
Assert-True ((View-Result $a 'skipped' $space $space $true) -ceq 'skipped') 'pending edits suppress overlay'
Assert-True ((View-Result $a 'skipped' $space $space $false $true) -ceq 'skipped') 'conflicts suppress overlay'
$objects[$a.Name] = $b.ToBytes()
Assert-True (-not (Create-Only $a) -and (View-Result $a 'skipped' $space $space) -ceq 'skipped' -and
    $b.Matches($b.Name,$objects[$a.Name])) 'foreign collision is inert and not overwritten'
Write-Host "PASS standalone immutable reminder history projection."
