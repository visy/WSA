# Publish the local main branch without a forced update or global Git configuration changes.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $repository = 'visy/WSA'
    $url = "https://github.com/$repository.git"
    $view = gh repo view $repository --json nameWithOwner,viewerPermission,isEmpty
    if ($LASTEXITCODE) { throw 'GitHub CLI cannot reach or authenticate to visy/WSA.' }
    $info = $view | ConvertFrom-Json
    if ($info.nameWithOwner -ine $repository -or $info.viewerPermission -notin 'ADMIN','MAINTAIN','WRITE') {
        throw 'GitHub did not confirm write access to visy/WSA.'
    }
    $remote = git remote get-url --push origin
    if ($remote -ne $url) { throw 'Expected origin to point to https://github.com/visy/WSA.git.' }
    git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push --set-upstream origin refs/heads/main:refs/heads/main
    if ($LASTEXITCODE) { throw 'Git push failed. No force push was attempted.' }
    gh repo view $repository --json url,defaultBranchRef
}
finally { Pop-Location }
