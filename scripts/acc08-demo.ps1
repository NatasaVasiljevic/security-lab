param([string]$BaseUrl = "http://localhost:5080")

$ErrorActionPreference = "Stop"

function Check(
    [string]$Name,
    [string]$Method,
    [string]$Path,
    [int]$Expected,
    [string]$ExpectedAction,
    [string]$ExpectedResourceType
)
{
    try
    {
        $response = Invoke-WebRequest -Uri "$BaseUrl$Path" -Method $Method -SkipHttpErrorCheck -TimeoutSec 10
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

    $content = $response.Content
    if ($content -is [byte[]])
    {
        $content = [System.Text.Encoding]::UTF8.GetString($content)
    }
    $body = ConvertFrom-Json -InputObject $content
    if ($status -eq 200)
    {
        if ($Path -notmatch '/(?<resourceId>[0-9a-f-]{36})(?:/|$)' -or
            $body.outcome -cne 'Allow' -or
            -not $ExpectedAction -or $body.action -cne $ExpectedAction -or
            -not $ExpectedResourceType -or $body.resource.type -cne $ExpectedResourceType -or
            $body.resource.id -cne $Matches['resourceId'])
        {
            throw "${Name}: invalid Allow response"
        }
    }
    else
    {
        $correlation = @($response.Headers['X-Correlation-ID'])
        $unexpectedFields = $body.PSObject.Properties.Name |
            Where-Object { $_ -notin 'type', 'title', 'status', 'correlationId' }
        if ($body.type -ne 'about:blank' -or $body.status -ne $status -or
            $correlation.Count -ne 1 -or -not $body.correlationId -or
            $body.correlationId -ne $correlation[0] -or $unexpectedFields)
        {
            throw "${Name}: invalid public denial or missing correlation"
        }
    }

    Write-Host "PASS ${Name} : HTTP $status"
}

Write-Host "ACC-08 demo uses synthetic resources: Development, Access__DevelopmentSources=true, CourseworkAttempts__Enabled=false"

Check "Student reads own attempt" "Get" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1" 200 "attempt.read" "attempt"
Check "Classmate cannot read another student's attempt" "Get" "/api/acc08-demo/student-b/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Former student denied" "Get" "/api/acc08-demo/former-student-a/attempts/20000000-0000-0000-0000-0000000000c1" 403
Check "Teacher reads own course attempts" "Get" "/api/acc08-demo/teacher-a/attempts/20000000-0000-0000-0000-0000000000a3/course" 200 "attempt.read.course" "attempt"
Check "Teacher of another course denied" "Get" "/api/acc08-demo/teacher-b/attempts/20000000-0000-0000-0000-0000000000a3/course" 403
Check "Assistant with delegated review allowed" "Get" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a3/review" 200 "attempt.review" "attempt"
Check "Assistant cannot review a submitted attempt" "Get" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a2/review" 403
Check "Owner submits an in-progress attempt" "Post" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a1/submit" 200 "attempt.submit" "attempt"
Check "Owner cannot resubmit a submitted attempt" "Post" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000a2/submit" 403
Check "Assistant submit action denied" "Post" "/api/acc08-demo/assistant-a/attempts/20000000-0000-0000-0000-0000000000a1/submit" 403
Check "Unknown persona denied" "Get" "/api/acc08-demo/unknown/attempts/20000000-0000-0000-0000-0000000000a1" 401
Check "Student creates attempt" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000a1" 200 "attempt.create" "assignment"
Check "Student cannot create attempt on an expired assignment" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000a2" 403
Check "Student cannot create attempt without assignment attributes" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000a3" 403
Check "Student cannot create attempt in archived course" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000c1" 403
Check "Student can read own historical attempt in archived course" "Get" "/api/acc08-demo/student-a/attempts/20000000-0000-0000-0000-0000000000d1" 200 "attempt.read" "attempt"
Check "Student starts using an individual extension" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e1" 200 "attempt.create" "assignment"
Check "Classmate cannot use another student's extension" "Post" "/api/acc08-demo/student-b/attempts/create/10000000-0000-0000-0000-0000000000e1" 403
Check "Assignment explicitly allows late start" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e2" 200 "attempt.create" "assignment"
Check "Attempt limit denies start" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e3" 403
Check "Archived assignment denies start" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e4" 403
Check "Archived laboratory denies start" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e5" 403
Check "Unavailable attempt count denies start" "Post" "/api/acc08-demo/student-a/attempts/create/10000000-0000-0000-0000-0000000000e6" 403
Check "Teacher cannot create attempt" "Post" "/api/acc08-demo/teacher-a/attempts/create/10000000-0000-0000-0000-0000000000a1" 403
Check "Administrator without course membership denied" "Get" "/api/acc08-demo/administrator/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Blocked student denied despite active membership" "Get" "/api/acc08-demo/blocked-student-a/attempts/20000000-0000-0000-0000-0000000000a1" 403
Check "Student reads own assignment" "Get" "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/own" 200 "assignment.read.own" "assignment"
Check "Student cannot read another student's assignment" "Get" "/api/acc08-demo/student-b/assignments/10000000-0000-0000-0000-0000000000a1/own" 403
Check "Teacher manages assignment" "Put" "/api/acc08-demo/teacher-a/assignments/10000000-0000-0000-0000-0000000000a1/manage" 200 "assignment.manage" "assignment"
Check "Teacher cannot manage an assignment in an archived course" "Put" "/api/acc08-demo/teacher-a/assignments/10000000-0000-0000-0000-0000000000c1/manage" 403
Check "Student cannot manage assignment" "Put" "/api/acc08-demo/student-a/assignments/10000000-0000-0000-0000-0000000000a1/manage" 403
$labId = "30000000-0000-0000-0000-000000000001"
Check "Student reads laboratory" "Get" "/api/acc08-demo/student-a/labs/$labId" 200 "lab.read" "laboratory"
Check "Teacher reads own course laboratory" "Get" "/api/acc08-demo/teacher-a/labs/$labId" 200 "lab.read" "laboratory"
Check "Teacher of another course cannot read laboratory" "Get" "/api/acc08-demo/teacher-b/labs/$labId" 403
Check "Teacher manages laboratory draft" "Put" "/api/acc08-demo/teacher-a/labs/$labId/draft" 200 "lab.draft.manage" "laboratory"
Check "Student cannot manage laboratory draft" "Put" "/api/acc08-demo/student-a/labs/$labId/draft" 403
Check "Teacher publishes laboratory" "Post" "/api/acc08-demo/teacher-a/labs/$labId/publish" 200 "lab.revision.publish" "laboratory"
Check "Student cannot publish laboratory" "Post" "/api/acc08-demo/student-a/labs/$labId/publish" 403
Check "Teacher reads hidden laboratory criteria" "Get" "/api/acc08-demo/teacher-a/labs/$labId/criteria" 200 "lab.criteria.hidden.read" "laboratory"
Check "Student cannot read hidden laboratory criteria" "Get" "/api/acc08-demo/student-a/labs/$labId/criteria" 403
