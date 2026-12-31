param([Parameter(Mandatory=$true)][string]$TestFolder)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$folder=(Resolve-Path -LiteralPath $TestFolder).Path
$exe=Join-Path $folder '桌面便签.exe'
$data=Join-Path $folder 'Data\notes.json'
if((Test-Path -LiteralPath (Join-Path $folder 'Data')) -or !(Test-Path -LiteralPath $exe)){throw 'Requires a new extracted test copy with no Data.'}
$root=[System.Windows.Automation.AutomationElement]::RootElement
$children=[System.Windows.Automation.TreeScope]::Children
$desc=[System.Windows.Automation.TreeScope]::Descendants
function Find-ReleaseControl([string]$name) {
    $controls = $root.FindAll($children,$processFilter)
    foreach($control in $controls) {
        if($control.Current.Name -eq $name){return $control}
        $result=$control.FindFirst($desc,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name))
        if($result){return $result}
    }
}
function Open-TestTray {
    $another=Start-Process -FilePath $exe -WorkingDirectory $folder -WindowStyle Hidden -PassThru
    if(!$another.WaitForExit(5000) -or $another.ExitCode -ne 0){throw 'Duplicate launch did not return normally.'}
    Start-Sleep -Milliseconds 350
    if($app.HasExited){throw 'Main instance stopped.'}
}
function Invoke-TestItem([string]$name){
    $control=Find-ReleaseControl $name
    if(!$control) {
        $all=$root.FindAll($children,$processFilter)
        foreach($item in $all){Write-Output ($item.Current.ClassName + ' ' + $item.Current.Name)}
        throw ("Cannot find '" + $name + "' in the isolated process.")
    }
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 530
}
$app=Start-Process -FilePath $exe -WorkingDirectory $folder -WindowStyle Hidden -PassThru
Write-Output ("Isolated process "+$app.Id)
$processFilter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,[int]$app.Id)
try {
    for($i=0;$i -lt 60 -and !$app.HasExited -and !(Test-Path -LiteralPath $data);$i++){ Start-Sleep -Milliseconds 100 }
    if($app.HasExited -or !(Test-Path -LiteralPath $data)){throw 'Clean launch failed'}
    $fresh=Get-Content -LiteralPath $data -Raw -Encoding utf8 | ConvertFrom-Json
    if($fresh.Notes.Count -ne 1 -or $fresh.Notes[0].Items.Count -ne 0 -or $fresh.History.Count -ne 0){throw 'Unexpected content'}
    Write-Output 'PASS fresh launch, one empty note'
    $edit=Find-ReleaseControl '添加事项'
    if(!$edit){throw 'No add control'}
    Open-TestTray
    Invoke-TestItem '新建便签'
    $after=Get-Content -LiteralPath $data -Raw -Encoding utf8 | ConvertFrom-Json
    if($after.Notes.Count -ne 2){throw 'Failed to add note'}
    Write-Output 'PASS single-instance and tray new note'
    $info=(Get-Item -LiteralPath $exe).VersionInfo
    if($info.ProductName -ne '查哥便签贴'){throw 'Product name mismatch'}
    Invoke-TestItem '演示模式 · 隐藏全部便签'
    if(!(Get-Content -LiteralPath $data -Raw -Encoding utf8 | ConvertFrom-Json).PrivateMode){throw 'Header button did not hide all'}
    if(Find-ReleaseControl '添加事项'){throw 'Header button left a note visible'}
    Open-TestTray
    Invoke-TestItem '结束演示，恢复便签'
    Write-Output 'PASS product name and header hide-all'
    Open-TestTray
    Invoke-TestItem '演示模式，隐藏全部'
    if(!(Get-Content -LiteralPath $data -Raw -Encoding utf8 | ConvertFrom-Json).PrivateMode){throw 'Privacy on failed'}
    if(Find-ReleaseControl '添加事项'){throw 'Notes still exposed'}
    Open-TestTray
    Invoke-TestItem '结束演示，恢复便签'
    if((Get-Content -LiteralPath $data -Raw -Encoding utf8 | ConvertFrom-Json).PrivateMode){throw 'Privacy off failed'}
    if(!(Find-ReleaseControl '添加事项')){throw 'No note after resume'}
    Write-Output 'PASS tray hide and resume'
    Open-TestTray
    Invoke-TestItem '退出查哥便签贴'
    if(!$app.WaitForExit(3500) -or $app.ExitCode -ne 0){throw 'Exit failed'}
    Write-Output 'PASS clean tray exit'
} finally {
    if(!$app.HasExited -and $app.StartInfo.FileName -eq $exe -and $app.Path -eq $exe){
        $app.Kill()
        [void]$app.WaitForExit(2000)
        Write-Output 'Isolated test copy stopped.'
    }
}
