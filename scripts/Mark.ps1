param([Parameter(Mandatory = $true)][string]$Label)
# Sends a mark to FusionGateDiag running inside PvZ (read-only diagnostic).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Mark.ps1 WIN_VISIBLE
try {
    $uri = "http://127.0.0.1:18472/mark?" + [uri]::EscapeDataString($Label)
    Invoke-RestMethod -Method Post -Uri $uri -TimeoutSec 3 | Out-Null
    Write-Host "MARK: $Label"
} catch {
    Write-Host "FAILED: $($_.Exception.Message)"
    exit 1
}
