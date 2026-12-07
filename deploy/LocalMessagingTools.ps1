function Invoke-Tool([string]$command, [string[]]$arguments, [int]$seconds = 10, [hashtable]$environment = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command $command -CommandType Application | Select-Object -First 1).Source)
    $info.WorkingDirectory = $root
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in $arguments) { $info.ArgumentList.Add($argument) }
    foreach ($key in $environment.Keys) { $info.Environment[$key] = $environment[$key] }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit($seconds * 1000) -or
            ![Threading.Tasks.Task]::WaitAll(@($stdout, $stderr), 1000)) {
            if (!$process.HasExited) { $process.Kill($true) }
            throw "$command exceeded its $seconds-second time limit."
        }
        [pscustomobject]@{ Code = $process.ExitCode; Output = $stdout.Result.Trim(); ErrorText = $stderr.Result }
    }
    finally { $process.Dispose() }
}

function Require-Tool([string]$command, [string[]]$arguments, [string]$failure, [int]$seconds = 10) {
    $result = Invoke-Tool $command $arguments $seconds
    if ($result.Code -ne 0) { throw $failure }
    $result.Output
}
