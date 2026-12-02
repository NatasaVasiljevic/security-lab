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
        throw "${Name} request failed: $($_.Exception.Message)"
    }

    if ($status -ne $Expected)
    {
        throw "${Name}: expected HTTP $Expected, got HTTP $status"
    }

    Write-Host "PASS ${Name} : HTTP $status"
}

Write-Host "ACC-08 demo requires: Development, Access__DevelopmentSources=true"

Check "Student reads own attempt" "Get" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1" 200
Check "Classmate cannot read another student's attempt" "Get" "/api/acc08-demo/student-b/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Former student denied" "Get" "/api/acc08-demo/former-student-a/attempts/20000000-0000-0000-0000-0000000000c1" 403
Check "Teacher reads own course attempts" "Get" "/api/acc08-demo/teacher-a/attempts/20000000-0000-0000-0000-0000000000a3/course" 200
Check "Teacher of another course denied" "Get" "/api/acc08-demo/teacher-b/attempts/20000000-0000-0000-0000-0000000000a3/course" 403
Check "Assistant with delegated review allowed" "Get" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a3/review" 200
Check "Assistant submit action denied" "Post" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a1/submit" 403
Check "Unknown persona denied" "Get" "/api/acc08-demo/unknown/attempts/20000000-0000-0000-0000-0000000000a1" 401
Check "Student creates attempt" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000a1" 200
Check "Student cannot create attempt in archived course" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000c1" 403
Check "Student can read own historical attempt in archived course" "Get" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000d1" 200
Check "Teacher cannot create attempt" "Post" "/api/acc08-demo/teacher-a/attempts/create/10000000-0000-0000-0000-0000000000a1" 403
Check "Administrator without course membership denied" "Get" "/api/acc08-demo/administrator/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Blocked student denied despite active membership" "Get" "/api/acc08-demo/blocked-student-a/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Student reads own assignment" "Get" "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/own" 200
Check "Student cannot read another student's assignment" "Get" "/api/acc08-demo/student-b/assignments/10000000-0000-0000-0000-0000000000a1/own" 403
Check "Teacher manages assignment" "Put" "/api/acc08-demo/teacher-a/assignments/10000000-0000-0000-0000-0000000000a1/manage" 200
Check "Student cannot manage assignment" "Put" "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/manage" 403
$labId = "30000000-0000-0000-0000-000000000001"
Check "Student reads laboratory" "Get" "/api/acc08-demo/student-a/labs/$labId" 200
Check "Teacher manages laboratory draft" "Put" "/api/acc08-demo/teacher-a/labs/$labId/draft" 200
Check "Student cannot manage laboratory draft" "Put" "/api/acc08-demo/student-a/labs/$labId/draft" 403
Check "Teacher publishes laboratory" "Post" "/api/acc08-demo/teacher-a/labs/$labId/publish" 200
Check "Student cannot publish laboratory" "Post" "/api/acc08-demo/student-a/labs/$labId/publish" 403
Check "Teacher reads hidden laboratory criteria" "Get" "/api/acc08-demo/teacher-a/labs/$labId/criteria" 200
Check "Student cannot read hidden laboratory criteria" "Get" "/api/acc08-demo/student-a/labs/$labId/criteria" 403
