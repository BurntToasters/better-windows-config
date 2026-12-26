# A small window for HarnessTests, which needs an app that does not close when it is asked to. No app of this project
# does that on purpose. The process always ends by itself after -Seconds, so a broken test cannot leave it behind.
#   -Refuse          the window cancels every close.
#   -ModalSeconds N  a modal window opens on top and closes itself after N seconds. The main window is disabled meanwhile.
param([switch]$Refuse, [int]$ModalSeconds = 0, [int]$Seconds = 60)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

function New-Timer([int]$After, [scriptblock]$Do) {
    $timer = New-Object System.Windows.Forms.Timer
    $timer.Interval = $After * 1000
    $timer.Add_Tick($Do)
    $timer.Start()
    $timer
}

$form = New-Object System.Windows.Forms.Form
$form.Text = 'BWC harness window'
$form.Width = 420
$form.Height = 200
if ($Refuse) {
    $form.Add_FormClosing({ $_.Cancel = $true })
}

$life = New-Timer $Seconds { [Environment]::Exit(0) }
if ($ModalSeconds -gt 0) {
    $form.Add_Shown({
        $modal = New-Object System.Windows.Forms.Form
        $modal.Text = 'BWC harness modal window'
        $modal.Width = 300
        $modal.Height = 140
        $close = New-Timer $ModalSeconds { $modal.Dispose() }
        [void]$modal.ShowDialog($form)
        $close.Stop()
    })
}

[System.Windows.Forms.Application]::Run($form)
$life.Stop()
