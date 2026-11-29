param([string]$BaseUrl = "http://localhost:5080")

$ErrorActionPreference = "Stop"

function Check([string]$Name, [string]$Method, [string]$Path, [int]$Expected)
{
    try
    {
        $response = Invoke-WebRequest -Uri "$BaseUrl$Path" -Method $Method -SkipHttpErrorCheck
        $status = [int]$response.StatusCode
    }
    catch
    {
        throw "$Name request failed: $($_.Exception.Message)"
    }

    if ($status -ne $Expected)
    {
        throw "$Name: expected HTTP $Expected, got HTTP $status"
    }

    Write-Host "PASS $Name : HTTP $status"
}

Write-Host "ACC-08 demo requires: Development, Access__DevelopmentSources=true"

Check "Student reads own attempt" "Get" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1" 200
Check "Student of another course denied" "Get" "/api/acc08-demo/student-b/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Former student denied" "Get" "/api/acc08-demo/former-student-a/attempts/20000000-0000-0000-0000-0000000000c1" 403
Check "Teacher reads own course attempts" "Get" "/api/acc08-demo/teacher-a/attempts/20000000-0000-0000-0000-0000000000a1/course" 200
Check "Teacher of another course denied" "Get" "/api/acc08-demo/teacher-b/attempts/20000000-0000-0000-0000-0000000000a1/course" 403
Check "Assistant with delegated review allowed" "Get" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a1/review" 200
Check "Assistant submit action denied" "Post" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a1/submit" 403
Check "Unknown persona denied" "Get" "/api/acc08-demo/unknown/attempts/20000000-0000-0000-0000-0000000000a1" 401
