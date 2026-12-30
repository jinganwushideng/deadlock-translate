$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\scripts\Game-SearchPaths.ps1')
. (Join-Path $PSScriptRoot '..\scripts\Install-Safety.ps1')
function NoLinks([string]$p){Assert-DltNoLinks $p}
function Assert([bool]$x,[string]$m){if(-not $x){throw $m};Write-Output ('PASS '+$m)}
$root=Join-Path $env:TEMP ('dlt-ysb-compat-'+[guid]::NewGuid())
$cit=Join-Path $root 'game\citadel'
$gi=Join-Path $cit 'gameinfo.gi';$vpk=Join-Path $cit 'yisuobang\pak01_dir.vpk'
New-Item (Join-Path $cit 'yisuobang') -ItemType Directory -Force|Out-Null
function Make([string]$order,[bool]$crlf){
    $text="GameInfo { FileSystem { SearchPaths {`n Mod citadel Write citadel Mod core Write core`n$order`n Game citadel`n Game core`n } } }"
    if($crlf){$text=$text.Replace("`n","`r`n")}
    $bytes=[Text.UTF8Encoding]::new($false).GetBytes($text)
    if($crlf){$bytes=[byte[]](@(239,187,191)+$bytes)}
    [IO.File]::WriteAllBytes($gi,$bytes)
    [IO.File]::WriteAllBytes($vpk,@(1,2,3))
    return ,$bytes
}
try{
    $ysb=" Game citadel/yisuobang // YSB chat"
    $addons=" Game citadel/addons"
    $b=Make "$ysb`n$addons" $false
    Assert ((Get-DltYsbChatState $root).status -eq 'ysb-first') 'detect active YSB'
    Assert (-not (Get-DltInstallPathsPlan $b $root).Changed) 'no choice preserves current order'
    $p=Get-DltInstallPathsPlan $b $root 'tongpin'
    Assert ($p.Changed -and $p.ChatOrderChanged -and -not $p.AddedAddon) 'reorder and track ownership'
    Assert ((Get-DltHash $gi) -eq (Get-DltBytesHash $b)) 'preview is read only'
    $save=Join-Path $root 'before.bak'
    Write-DltAtomic $gi $p.Bytes -ExpectedHash (Get-DltBytesHash $b) -Backup $save
    Assert ((Get-DltHash $save) -eq (Get-DltBytesHash $b)) 'byte exact backup'
    Assert ((Get-DltYsbChatState $root).status -eq 'addons-first') 'Tongpin first'
    Assert (-not (Get-DltInstallPathsPlan $p.Bytes $root 'tongpin').Changed) 'idempotent'
    $reverse=Get-DltInstallPathsPlan $p.Bytes $root 'ysb'
    Assert ($reverse.ChatOrderChanged -and (Get-DltBytesHash $reverse.Bytes) -eq (Get-DltBytesHash $b)) 'explicit YSB priority'
    $b=Make "$addons`n$ysb" $true
    Assert (-not (Get-DltInstallPathsPlan $b $root 'tongpin').Changed) 'CRLF unchanged'
    $r=Get-DltInstallPathsPlan $b $root 'ysb'
    Assert ($r.ChatOrderChanged -and ([Text.Encoding]::UTF8.GetString($r.Bytes)).Contains("$ysb`r`n$addons`r`n") -and $r.Bytes[0] -eq 239) 'preserve BOM and CRLF'
    $b=Make "$ysb`n$addons" $false
    Remove-Item -LiteralPath $vpk
    Assert (-not (Get-DltYsbChatState $root).enabled -and -not (Get-DltInstallPathsPlan $b $root 'tongpin').Changed) 'missing package'
    foreach($case in @("$ysb`n$ysb`n$addons","/*`n$ysb`n*/`n$addons"," Game citadel/yisuobang [`$WIN32]`n$addons","$ysb`n$addons`n$addons")){
        $b=Make $case $false
        Assert (-not (Get-DltInstallPathsPlan $b $root 'tongpin').Changed) 'ambiguous or inactive paths are preserved'
    }
    $b=Make "$ysb" $true
    $p=Get-DltInstallPathsPlan $b $root 'ysb'
    Assert ($p.AddedAddon -and $p.ChatOrderChanged -and ([Text.Encoding]::UTF8.GetString($p.Bytes)).Contains("$ysb`r`n            Game citadel/addons")) 'new addons and chat order in one plan'
    [IO.File]::AppendAllText($gi,"`n// external change")
    $rejected=$false
    try{Write-DltAtomic $gi $p.Bytes -ExpectedHash (Get-DltBytesHash $b)}catch{$rejected=(Get-DltFault $_).code -eq 'file-changed'}
    Assert ($rejected -and [IO.File]::ReadAllText($gi).EndsWith('// external change')) 'preserve concurrent edit'
}finally{
    if((Split-Path $root -Parent) -eq [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') -and (Split-Path $root -Leaf) -match '^dlt-ysb-compat-[\da-f-]+$'){Remove-Item -LiteralPath $root -Recurse -Force}
}
