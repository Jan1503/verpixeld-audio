<#
  Builds the verpixeld audio board for linux-arm64 and puts it on the panel over SSH (key login).
    .\deploy.ps1                       # build, copy, restart the service
    .\deploy.ps1 -Setup                # the first time: also systemd service, backlight rule, kiosk
    .\deploy.ps1 -PanelHost 192.168.10.67 -User panel
  The panel keeps its settings in ~/.config/verpixeld-audio/settings.json; a deploy does not touch them.
#>
param(
    [string]$PanelHost = "192.168.10.67",
    [string]$User = "panel",
    [switch]$Setup
)
# Native tools write progress to stderr; Windows PowerShell 5.1 would turn that into errors with "Stop".
$ErrorActionPreference = "Continue"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here "bin\publish\linux-arm64"
$target = "$User@$PanelHost"

Write-Host "Building linux-arm64 ..."
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish (Join-Path $here "verpixeld-audio.csproj") -c Release -r linux-arm64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=none -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Copy-Item (Join-Path $here "deploy\kiosk.sh") $out
Copy-Item (Join-Path $here "deploy\setup.sh") $out
Copy-Item -Recurse (Join-Path $here "reterminal") $out

Write-Host "Copying to $target ..."
ssh -o BatchMode=yes $target "rm -rf ~/verpixeld-audio.new && mkdir -p ~/verpixeld-audio.new"
if ($LASTEXITCODE -ne 0) { throw "ssh failed" }
scp -q -r "$out\*" "${target}:verpixeld-audio.new/"
if ($LASTEXITCODE -ne 0) { throw "scp failed" }

# Swap the folders with the service stopped; the old one stays as verpixeld-audio.old.
$swap = @'
set -e
chmod +x ~/verpixeld-audio.new/verpixeld-audio ~/verpixeld-audio.new/*.sh
sed -i 's/\r$//' ~/verpixeld-audio.new/*.sh
sudo -n systemctl stop verpixeld-audio 2>/dev/null || true
rm -rf ~/verpixeld-audio.old
[ -d ~/verpixeld-audio ] && mv ~/verpixeld-audio ~/verpixeld-audio.old
mv ~/verpixeld-audio.new ~/verpixeld-audio
'@
if ($Setup) { $swap += "`nsudo -n sh ~/verpixeld-audio/setup.sh $User" }
# The service can take a few seconds on the slow card; "activating" is no failure yet.
$swap += "`nsudo -n systemctl restart verpixeld-audio`nfor i in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15; do curl -s -m 1 http://localhost:5000/status >/dev/null && break; sleep 1; done`nsystemctl is-active verpixeld-audio`ncurl -s -m 3 http://localhost:5000/status; echo"
$swap = $swap -replace "`r", ""
# Passed as base64: piping text to ssh in Windows PowerShell 5.1 prepends a byte-order mark.
$b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($swap))
ssh -o BatchMode=yes $target "echo $b64 | base64 -d | sh"
if ($LASTEXITCODE -ne 0) { throw "install failed" }
Write-Host "Done. Panel page: http://${PanelHost}:5000/"
