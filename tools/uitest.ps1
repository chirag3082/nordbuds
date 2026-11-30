param([string]$OutDir)
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$A=[Windows.Automation.AutomationElement]; $cli="$PSScriptRoot\..\src\NordBuds.Cli\bin\Release\net8.0-windows\nordbuds.exe"
$id=(Get-Process NordBudsTray).Id
function Win { & $cli show | Out-Null; Start-Sleep -Milliseconds 400
  $A::RootElement.FindFirst('Children',(New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty,$id))) }
function Item($n,$t){ (Win).FindFirst('Descendants',(New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition($A::NameProperty,$n)),(New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty,$t))))) }
$R=[Windows.Automation.ControlType]::RadioButton; $C=[Windows.Automation.ControlType]::CheckBox; $B=[Windows.Automation.ControlType]::Button
function Pick($n){ (Item $n $R).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 1500; "[$n] " + ((& $cli status) -match 'Mode  |Equal' -join ' ') }
function Flip($n,$k){ (Item $n $C).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 2200; "[$n] " + ((& $cli status) -match $k -join ' ') }
foreach($n in 'Off','Transparency','Cancelling','Mild','Max','Smart'){ Pick $n }
'Bass' | % { }  # EQ radio and mode radio names are distinct
foreach($n in 'Clear vocals','Balanced'){ Pick $n }
Flip 'BassWave' 'BassWave '
Flip 'Game mode (low latency)' 'GameMode'
& "$PSScriptRoot\shot.ps1" -Out "$OutDir\b1.png"
Flip 'Game mode (low latency)' 'GameMode'
(Item 'Tap controls' $B).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
(Item 'Ring earbuds' $B).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 600
& "$PSScriptRoot\shot.ps1" -Out "$OutDir\b2.png"
Flip 'BassWave' 'BassWave '
