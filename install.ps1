param(
    [Parameter(Mandatory = $true)][string]$Worktree,
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'

$csproj = Join-Path $Worktree 'src\OperatorSK\App\WorkbenchOperator.csproj'
if (-not (Test-Path $csproj)) { throw "Desktop head not found: $csproj" }
$user = "$csproj.user"
$src = Join-Path $PSScriptRoot 'src'
$marker = 'fulcrum-sim-tools'

if ($Uninstall) {
    if (Test-Path $user) {
        if ((Get-Content -Raw $user) -notmatch $marker) { throw "$user was not written by $marker; left alone" }
        Remove-Item $user
        "removed $user"
    } else { "nothing installed at $user" }
    return
}

if ((Test-Path $user) -and ((Get-Content -Raw $user) -notmatch $marker)) {
    throw "$user exists and was not written by $marker; merge by hand"
}

# Optional seams that only some branches have; each one found defines a constant.
$defines = @()
$hudSrc = Join-Path $Worktree 'src\OperatorSK'
if (Get-ChildItem $hudSrc -Recurse -Filter *.cs | Select-String -List -SimpleMatch 'interface ISpeakerControl') { $defines += 'SIM_SPEAKER' }
if ((Get-ChildItem $hudSrc -Recurse -Filter *.cs | Select-String -List -SimpleMatch 'Func<Fulcrum.Operator.Whep.IWhepPeer?>? WhepPeerFactory') -and
    (Get-ChildItem $hudSrc -Recurse -Filter *.cs | Select-String -List -SimpleMatch 'public const string OverrideFolder = "arle-demo"')) { $defines += 'SIM_ROBOT_CAMERAS' }
$defineXml = if ($defines) { "  <PropertyGroup><DefineConstants>`$(DefineConstants);$($defines -join ';')</DefineConstants></PropertyGroup>`n" } else { '' }

$xml = @"
<Project>
  <!-- ${marker}: local-only simulator chrome, desktop head only. Remove with install.ps1 -Uninstall. -->
$defineXml  <ItemGroup>
    <Compile Include="$src\**\*.cs" Link="SimTools\%(RecursiveDir)%(Filename)%(Extension)" />
  </ItemGroup>
</Project>
"@
[System.IO.File]::WriteAllText($user, $xml)
"wrote $user"

$status = git -C $Worktree status --short --untracked-files=all -- $user
if ($status) { Write-Warning "git sees the file: $status" } else { "git status: not tracked or untracked (ignored)" }
