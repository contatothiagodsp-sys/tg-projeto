[CmdletBinding()]
param(
    [string]$LogDir = "medidas",
    [int]$ExpectedRounds = 3
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
$inv = [Globalization.CultureInfo]::InvariantCulture

function Parse-Kv([string]$text) {
    $h = @{}
    foreach ($m in [regex]::Matches($text, '([A-Za-z0-9_]+)=([^\s]+)')) {
        $h[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    return $h
}

function To-Number([string]$s) {
    if ([string]::IsNullOrWhiteSpace($s)) { return $null }
    $v = 0.0
    if ([double]::TryParse($s, [Globalization.NumberStyles]::Float, $inv, [ref]$v)) { return $v }
    return $null
}

function Format-Num($value, [string]$fmt = '0.##') {
    if ($null -eq $value) { return '?' }
    if ($value -is [string]) { return $value }
    return ([double]$value).ToString($fmt, $inv)
}

function Get-Median($values) {
    $arr = @($values | Where-Object { $null -ne $_ } | Sort-Object)
    if ($arr.Count -eq 0) { return $null }
    $mid = [int]($arr.Count / 2)
    if ($arr.Count % 2 -eq 1) { return [double]$arr[$mid] }
    return ([double]$arr[$mid - 1] + [double]$arr[$mid]) / 2.0
}

function Get-Dispersion($values) {
    $arr = @($values | Where-Object { $null -ne $_ } | Sort-Object)
    if ($arr.Count -eq 0) { return $null }
    return ([double]$arr[$arr.Count - 1] - [double]$arr[0])
}

function Get-Mode($values) {
    $arr = @($values | Where-Object { $null -ne $_ })
    if ($arr.Count -eq 0) { return $null }
    $keys = @($arr | ForEach-Object { Format-Num $_ })
    $groups = @($keys | Group-Object | Sort-Object Count -Descending)
    if ($groups.Count -gt 0 -and $groups[0].Count -gt 1) { return $groups[0].Name }
    return 'sem_moda'
}

if (-not (Test-Path -LiteralPath $LogDir)) {
    throw "Pasta de logs não encontrada: $LogDir"
}

$records = @()
foreach ($file in @(Get-ChildItem -LiteralPath $LogDir -Recurse -File -Filter *.log | Sort-Object FullName)) {
    $meta = @{}
    $samples = @{}
    $cpu = $null
    $pintura = $null
    foreach ($raw in @(Get-Content -LiteralPath $file.FullName -Encoding UTF8)) {
        $line = $raw.Trim().TrimStart([char]0xFEFF)
        if ($line -match '^RODADA\s+(.+)$') { $meta = Parse-Kv $Matches[1] }
        elseif ($line -match '^AMOSTRA\s+(.+)$') {
            $kv = Parse-Kv $Matches[1]
            if ($kv['t']) { $samples[$kv['t']] = $kv }
        }
        elseif ($line -match '^CPU\s+(.+)$') { $cpu = Parse-Kv $Matches[1] }
        elseif ($line -match '^PINTURA\s+(.+)$') { $pintura = Parse-Kv $Matches[1] }
    }
    if (-not $meta['rotulo']) { continue }
    $rodada = 0
    if (-not [int]::TryParse([string]$meta['rodada'], [ref]$rodada)) { continue }
    if ($rodada -le 0) { continue }
    $records += [pscustomobject]@{
        Rotulo = [string]$meta['rotulo']
        Rodada = $rodada
        Sha = [string]$meta['sha']
        Samples = $samples
        Cpu = $cpu
        Pintura = $pintura
        Arquivo = $file.Name
    }
}

if ($records.Count -eq 0) {
    Write-Host "RESUMO status=sem_logs pasta=$LogDir"
    exit 0
}

$rotulos = @($records | Select-Object -ExpandProperty Rotulo -Unique | Sort-Object)
foreach ($rotulo in $rotulos) {
    $regs = @($records | Where-Object { $_.Rotulo -eq $rotulo } | Sort-Object Rodada)
    $observed = @($regs | Select-Object -ExpandProperty Rodada -Unique).Count
    $rodadasVistas = @($regs | Select-Object -ExpandProperty Rodada -Unique)
    $ausentes = @()
    for ($r = 1; $r -le $ExpectedRounds; $r++) {
        if ($rodadasVistas -notcontains $r) { $ausentes += $r }
    }

    $shas = @($regs | ForEach-Object { $_.Sha } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique)
    $semSha = @($regs | Where-Object { [string]::IsNullOrWhiteSpace($_.Sha) }).Count
    $shaStatus = 'ok'
    if ($semSha -gt 0) { $shaStatus = 'ausente' }
    elseif ($shas.Count -gt 1) { $shaStatus = 'divergente' }
    $shaText = if ($shas.Count -ge 1) { $shas -join ',' } else { 'ausente' }
    Write-Host "SHA rotulo=$rotulo sha=$shaText sha_status=$shaStatus n_esperado=$ExpectedRounds n_observado=$observed rodadas_ausentes=$(if ($ausentes.Count) { $ausentes -join ',' } else { 'nenhuma' })"
    foreach ($reg in $regs) {
        $shaReg = if ([string]::IsNullOrWhiteSpace($reg.Sha)) { 'ausente' } else { $reg.Sha }
        Write-Host "LOG rotulo=$rotulo rodada=$($reg.Rodada) sha=$shaReg arquivo=$($reg.Arquivo)"
    }

    $windowStats = @{}
    $totalMissingSamples = 0
    foreach ($t in @('55s', '90s')) {
        $valsApp = @()
        $valsAg = @()
        $valsTotal = @()
        $valsAgCount = @()
        $valid = 0
        $missing = 0
        $active = 0
        foreach ($reg in $regs) {
            $s = $null
            if ($reg.Samples.ContainsKey($t)) { $s = $reg.Samples[$t] }
            if ($null -ne $s -and $s['status'] -ne 'ausente' -and -not [string]::IsNullOrWhiteSpace($s['app_privada_mb'])) {
                $valid++
                $app = To-Number $s['app_privada_mb']
                if ($null -eq $app) { $app = 0 }
                $ag = To-Number $s['agente_privada_mb']
                if ($null -eq $ag) { $ag = 0 }
                $cnt = To-Number $s['agentes']
                if ($null -eq $cnt) { $cnt = 0 }
                $valsApp += $app
                $valsAg += $ag
                $valsTotal += ($app + $ag)
                $valsAgCount += $cnt
                if ($s['agente_ativo'] -eq 'sim' -or $cnt -gt 0) { $active++ }
            }
            else {
                $missing++
            }
        }
        $totalMissingSamples += $missing

        $appMed = Get-Median $valsApp
        $appDisp = Get-Dispersion $valsApp
        $appModa = Get-Mode $valsApp
        $agMed = Get-Median $valsAg
        $agDisp = Get-Dispersion $valsAg
        $agModa = Get-Mode $valsAg
        $agCountModa = Get-Mode $valsAgCount
        $totMed = Get-Median $valsTotal
        $totDisp = Get-Dispersion $valsTotal
        $totModa = Get-Mode $valsTotal

        $agentState = 'sem_amostra'
        $mode = 'sem_amostra'
        if ($valid -gt 0) {
            if ($active -eq 0) { $agentState = 'nao'; $mode = 'sem_agente' }
            elseif ($active -eq $valid) { $agentState = 'sim'; $mode = 'com_agente' }
            else { $agentState = 'parcial'; $mode = 'misto' }
        }

        Write-Host ("AMOSTRAS rotulo=$rotulo t=$t n_esperado=$ExpectedRounds n_observado=$valid amostras_ausentes=$missing " +
            "app_mediana=$(Format-Num $appMed) app_dispersao=$(Format-Num $appDisp) app_moda=$(if ($null -eq $appModa) { '?' } else { $appModa }) " +
            "agente_mediana=$(Format-Num $agMed) agente_dispersao=$(Format-Num $agDisp) agente_moda=$(if ($null -eq $agModa) { '?' } else { $agModa }) agentes_moda=$(if ($null -eq $agCountModa) { '?' } else { $agCountModa }) " +
            "memoria_total_mediana=$(Format-Num $totMed) memoria_total_dispersao=$(Format-Num $totDisp) memoria_total_moda=$(if ($null -eq $totModa) { '?' } else { $totModa }) " +
            "agente_rodadas_ativos=$active agente_ativo=$agentState modo_execucao=$mode")

        $windowStats[$t] = @{
            AppMed = $appMed
            AgMed = $agMed
            TotalMed = $totMed
            Mode = $mode
            AgentState = $agentState
        }
    }

    $cpuApp = @()
    $cpuAg = @()
    $cpuSoma = @()
    $cpuMissing = 0
    foreach ($reg in $regs) {
        if ($null -ne $reg.Cpu -and -not [string]::IsNullOrWhiteSpace($reg.Cpu['app_pct']) -and -not [string]::IsNullOrWhiteSpace($reg.Cpu['soma_pct'])) {
            $cpuApp += To-Number $reg.Cpu['app_pct']
            $cpuAg += To-Number $reg.Cpu['agente_pct']
            $cpuSoma += To-Number $reg.Cpu['soma_pct']
        }
        else {
            $cpuMissing++
        }
    }
    $mode90 = $windowStats['90s'].Mode
    Write-Host ("CPU_RESUMO rotulo=$rotulo n_esperado=$ExpectedRounds n_observado=$($regs.Count - $cpuMissing) cpu_ausente=$cpuMissing " +
        "app_mediana=$(Format-Num (Get-Median $cpuApp)) agente_mediana=$(Format-Num (Get-Median $cpuAg)) soma_mediana=$(Format-Num (Get-Median $cpuSoma)) " +
        "soma_dispersao=$(Format-Num (Get-Dispersion $cpuSoma)) soma_moda=$(if ($null -eq (Get-Mode $cpuSoma)) { '?' } else { Get-Mode $cpuSoma }) modo_execucao=$mode90")

    $pint = @()
    foreach ($reg in $regs) {
        if ($null -ne $reg.Pintura -and $reg.Pintura['status'] -ne 'ausente' -and -not [string]::IsNullOrWhiteSpace($reg.Pintura['ms'])) {
            $v = To-Number $reg.Pintura['ms']
            if ($null -ne $v) { $pint += $v }
        }
    }
    Write-Host "PINTURA_RESUMO rotulo=$rotulo n_esperado=$ExpectedRounds n_observado=$($pint.Count) mediana_ms=$(Format-Num (Get-Median $pint) '0') dispersao_ms=$(Format-Num (Get-Dispersion $pint) '0') moda_ms=$(if ($null -eq (Get-Mode $pint)) { '?' } else { Get-Mode $pint })"

    $motivos = @()
    if ($ausentes.Count -gt 0) { $motivos += "rodadas_ausentes=$($ausentes -join ',')" }
    if ($totalMissingSamples -gt 0) { $motivos += "amostras_ausentes=$totalMissingSamples" }
    if ($shaStatus -ne 'ok') { $motivos += "sha=$shaStatus" }
    if ($cpuMissing -gt 0) { $motivos += "cpu_ausente=$cpuMissing" }
    $complete = ($motivos.Count -eq 0) -and ($regs.Count -ge $ExpectedRounds)
    if (-not $complete) {
        if ($motivos.Count -eq 0) { $motivos += "rodadas_observadas=$($regs.Count)" }
        Write-Host "META $rotulo status=inconclusivo n_esperado=$ExpectedRounds n_observado=$observed motivo=$($motivos -join ' ')"
        continue
    }

    $pintMed = Get-Median $pint
    $pintText = if ($null -eq $pintMed) { '?' } else { (Format-Num $pintMed '0') + 'ms' }
    $okPint = if ($null -eq $pintMed) { 'sem registro' } elseif ($pintMed -lt 1500) { 'cumpre' } else { 'acima' }
    foreach ($t in @('55s', '90s')) {
        $st = $windowStats[$t]
        $total = if ($null -eq $st.TotalMed) { 0 } else { $st.TotalMed }
        $okMem = if ($total -le 80) { 'cumpre' } else { 'acima' }
        Write-Host ("META $rotulo t=$t status=avaliado n_esperado=$ExpectedRounds n_observado=$observed " +
            "memoria_total=$(Format-Num $total '0')MB (meta 80 MB: $okMem) app=$(Format-Num $st.AppMed '0')MB agente=$(Format-Num $st.AgMed '0')MB " +
            "primeira_pintura=$pintText (meta 1500 ms: $okPint) modo_execucao=$($st.Mode) agente_ativo=$($st.AgentState)")
    }
}
