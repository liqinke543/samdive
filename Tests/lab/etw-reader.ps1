# Real-time ETW adapter for provider 79174622-e1af-4203-93b5-4551813f1030 (Samdive-Startup).
# Session is started externally (logman -rt -ft 1) BEFORE activation and before this script runs.
# Adapter returns cumulative token snapshots for a given PID and UTC lower bound, excluding manifest records.
# Detail lines (numeric fields only, HResult as signed 32-bit hex, no message/stack/path) are appended once per event.

function ConvertTo-Hex32([int]$Value) {
    $u = [uint32]([int64]$Value -band [int64]4294967295)
    return ('{0:x8}' -f $u)
}

function New-EtwTraceReader {
    param(
        [Parameter(Mandatory=$true)][string]$EtlPath,
        [Parameter(Mandatory=$true)][string]$SnapDir,
        [Parameter(Mandatory=$true)][string]$DetailPath
    )
    if (!(Test-Path -LiteralPath $SnapDir -PathType Container)) {
        New-Item -ItemType Directory -Path $SnapDir -Force | Out-Null
    }
    $seen = @{}
    $readErrors = 0
    $maxDetails = 400
    $script:TraceReaderReadErrors = 0

    $reader = {
        param($ProcessId, $Since)
        $tokens = New-Object System.Collections.ArrayList
        if (!(Test-Path -LiteralPath $EtlPath -PathType Leaf)) { return @($tokens.ToArray()) }
        $snap = Join-Path $SnapDir ('snap-' + [guid]::NewGuid().ToString('N') + '.etl')
        $ok = $false
        $evs = @()
        for ($tryN = 0; $tryN -lt 2 -and !$ok; $tryN++) {
            try {
                $fs = [System.IO.File]::Open($EtlPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
                try {
                    $ms = New-Object System.IO.MemoryStream
                    try {
                        $fs.CopyTo($ms)
                        [System.IO.File]::WriteAllBytes($snap, $ms.ToArray())
                    } finally { $ms.Dispose() }
                } finally { $fs.Dispose() }
                $evs = @(Get-WinEvent -Path $snap -Oldest -ErrorAction Stop)
                $ok = $true
            } catch {
                Start-Sleep -Milliseconds 150
            } finally {
                if (Test-Path -LiteralPath $snap -PathType Leaf) {
                    Remove-Item -LiteralPath $snap -Force -ErrorAction SilentlyContinue
                }
            }
        }
        if (!$ok) { return @($tokens.ToArray()) }

        $sinceUtc = ([datetime]$Since).ToUniversalTime()
        $targetPid = [int]$ProcessId
        foreach ($ev in $evs) {
            try {
                if ([int]$ev.ProcessId -ne $targetPid) { continue }
                if ($null -eq $ev.TimeCreated) { continue }
                if ($ev.TimeCreated.ToUniversalTime() -lt $sinceUtc) { continue }
                $xml = [xml]$ev.ToXml()
                $nodes = @($xml.SelectNodes('//*[local-name()="EventData"]/*[local-name()="Data"]'))
                $map = @{}
                foreach ($n in $nodes) {
                    $nm = $n.GetAttribute('Name')
                    if ($nm) { $map[$nm] = [string]$n.InnerText }
                }
                if ($map.Count -eq 0) { continue }
                $keyVals = @()
                foreach ($k in @('step','sequence','hresult','innerHresult','controlsPresent','nonce')) {
                    if ($map.ContainsKey($k)) { $keyVals += ($k + '=' + $map[$k]) }
                }
                $eid = [int]$ev.Id
                $dedup = "$($ev.ProcessId)|$($ev.TimeCreated.ToUniversalTime().Ticks)|$eid|" + ($keyVals -join ';')
                $intVal = {
                    param($k)
                    $n = 0
                    if ($map.ContainsKey($k) -and [int]::TryParse($map[$k], [ref]$n)) { return $n }
                    foreach ($kk in $map.Keys) { if ([int]::TryParse($map[$kk], [ref]$n)) { return $n } }
                    return 0
                }

                if ($eid -eq 1) {
                    $step = & $intVal 'step'
                    [void]$tokens.Add("1/$step")
                } elseif ($eid -eq 2) {
                    [void]$tokens.Add('2')
                } elseif ($eid -eq 3) {
                    [void]$tokens.Add('3')
                } elseif ($eid -eq 5) {
                    $cp = & $intVal 'controlsPresent'
                    [void]$tokens.Add("5/$cp")
                } elseif ($eid -eq 6) {
                    $nonce = & $intVal 'nonce'
                    [void]$tokens.Add("6/$nonce")
                }

                if (!$seen.ContainsKey($dedup)) {
                    $seen[$dedup] = $true
                    if ($seen.Count -le $maxDetails) {
                        $d = [ordered]@{
                            pid = $targetPid
                            id = $eid
                            step = $(if ($eid -eq 1 -or $eid -eq 2 -or $eid -eq 4) { & $intVal 'step' } else { $null })
                            sequence = $(if ($eid -eq 4) { & $intVal 'sequence' } else { $null })
                            hresult_hex = $(if ($eid -eq 2 -or $eid -eq 4) { ConvertTo-Hex32 (& $intVal 'hresult') } else { $null })
                            inner_hresult_hex = $(if ($eid -eq 2) { ConvertTo-Hex32 (& $intVal 'innerHresult') } else { $null })
                            controls = $(if ($eid -eq 5) { & $intVal 'controlsPresent' } else { $null })
                            nonce = $(if ($eid -eq 6) { & $intVal 'nonce' } else { $null })
                        }
                        $line = ($d | ConvertTo-Json -Compress)
                        Add-Content -LiteralPath $DetailPath -Value $line -Encoding UTF8
                    }
                }
            } catch { }
        }
        return @($tokens.ToArray())
    }.GetNewClosure()

    return $reader
}
