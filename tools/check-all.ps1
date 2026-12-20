# فحص البرنامج كاملاً بضغطة واحدة: البناء، وكل الاختبارات التلقائية، والفحص الآلي لكل الشاشات وأزرارها،
# ثم تقرير عربي واحد (HTML) فيه النتيجة وصور الشاشات. لا يلمس قاعدة البيانات الحقيقية ولا إعدادات الجهاز:
# كل اختبار ينشئ قاعدة مؤقتة ويحذفها.
#   check-all.bat                      (من جذر المستودع)
#   powershell -ExecutionPolicy Bypass -File tools\check-all.ps1 [-Server <اسم>] [-SkipUi] [-NoOpen]
param(
    [string]$Server = '',   # الخادم الذي تُنشأ عليه قواعد الاختبار؛ الافتراضي "." ثم LocalDB إن لم يتصل
    [switch]$SkipUi,        # بلا الفحص الآلي للشاشات (أسرع بنحو عشر دقائق)
    [switch]$NoOpen         # لا يفتح التقرير في المتصفح
)
$ErrorActionPreference = 'Stop'

# dotnet يكتب الفشل في مخرج الأخطاء، وفي PowerShell 5.1 مع 'Stop' يوقف ذلك السكربت كله قبل التقرير.
# لذلك تُشغَّل أوامره بـ 'Continue'، ويُقرأ النجاح من رمز الخروج.
function Invoke-Logged([string]$log, [scriptblock]$command) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $command *> $log } finally { $ErrorActionPreference = $old }
}
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$stamp = Get-Date -Format 'yyyy-MM-dd_HH-mm'
$out = Join-Path $root "artifacts\test-report\$stamp"
New-Item -ItemType Directory -Force $out | Out-Null
$started = Get-Date

function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color }
function Html($s) { [System.Net.WebUtility]::HtmlEncode([string]$s) }

# ---- 1. الخادم ----
function Test-Server($name) {
    try {
        $cn = New-Object System.Data.SqlClient.SqlConnection "Data Source=$name;Initial Catalog=master;Integrated Security=True;Connect Timeout=60"
        $cn.Open(); $cn.Close(); return $true
    } catch { return $false }
}
if (-not $Server) {
    $Server = if ($env:ALRAED_TEST_SERVER) { $env:ALRAED_TEST_SERVER } else { '.' }
    if (-not (Test-Server $Server)) { $Server = '(localdb)\MSSQLLocalDB' }
}
Say "الخادم: $Server" Cyan
$serverOk = Test-Server $Server
if (-not $serverOk) { Say "تعذّر الاتصال بالخادم $Server" Red }
$env:ALRAED_TEST_SERVER = $Server

# ---- 2. البناء ----
Say 'البناء...' Cyan
$buildLog = Join-Path $out 'build.log'
Invoke-Logged $buildLog { & dotnet build (Join-Path $root 'src\AlRaedSales.slnx') -nologo }
$buildOk = $LASTEXITCODE -eq 0
$buildErrors = @(Get-Content $buildLog | Where-Object { $_ -match ': error ' } | Sort-Object -Unique)
Say ($(if ($buildOk) { 'البناء: نجح' } else { "البناء: فشل ($($buildErrors.Count) خطأ)" })) ($(if ($buildOk) { 'Green' } else { 'Red' }))

# ---- 3. الاختبارات التلقائية ----
$tests = @(); $testsRan = $false
if ($buildOk -and $serverOk) {
    Say 'الاختبارات التلقائية (بضع دقائق)...' Cyan
    Invoke-Logged (Join-Path $out 'tests.log') { & dotnet test (Join-Path $root 'src\AlRaedSales.Tests') --no-build -nologo --logger 'trx;LogFileName=tests.trx' --results-directory $out }
    $trx = Join-Path $out 'tests.trx'
    if (Test-Path $trx) {
        $testsRan = $true
        [xml]$x = Get-Content $trx -Raw -Encoding UTF8
        $ns = @{ t = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010' }
        foreach ($r in (Select-Xml -Xml $x -XPath '//t:UnitTestResult' -Namespace $ns)) {
            $n = $r.Node
            $msg = $n.SelectSingleNode('.//*[local-name()="Message"]')
            $tests += [pscustomobject]@{ Name = $n.testName; Outcome = $n.outcome; Message = $(if ($msg) { $msg.InnerText } else { '' }) }
        }
    }
    $failedTests = @($tests | Where-Object Outcome -ne 'Passed')
    Say "الاختبارات: نجح $(@($tests | Where-Object Outcome -eq 'Passed').Count) من $($tests.Count)" ($(if ($failedTests.Count -eq 0 -and $testsRan) { 'Green' } else { 'Red' }))
}

# ---- 4. الفحص الآلي للشاشات ----
$ui = $null
if ($buildOk -and $serverOk -and -not $SkipUi) {
    Say 'الفحص الآلي للشاشات على سطح مكتب مخفي (نحو عشر دقائق)...' Cyan
    Invoke-Logged (Join-Path $out 'ui-smoke.log') { & dotnet run --project (Join-Path $root 'src\AlRaedSales.UiSmoke') --no-build }
    $uiExit = $LASTEXITCODE
    $smokeDir = Get-ChildItem (Join-Path $root 'src\AlRaedSales.UiSmoke\bin') -Recurse -Directory -Filter 'ui-smoke' | Select-Object -First 1
    $ui = [pscustomobject]@{ Ok = $uiExit -eq 0; Shots = @(); Failures = @(); Buttons = @(); Flows = @(); Design = @(); Look = @() }
    if ($smokeDir) {
        Copy-Item $smokeDir.FullName (Join-Path $out 'screens') -Recurse
        $rep = Join-Path $smokeDir.FullName 'report.json'
        if (Test-Path $rep) {
            $j = Get-Content $rep -Raw -Encoding UTF8 | ConvertFrom-Json
            $ui.Shots = @($j.Shots); $ui.Failures = @($j.Failures)
        }
        $csv = Join-Path $smokeDir.FullName 'buttons.csv'
        if (Test-Path $csv) { $ui.Buttons = @(Import-Csv $csv -Encoding UTF8) }
        $csv = Join-Path $smokeDir.FullName 'workflows.csv'
        if (Test-Path $csv) { $ui.Flows = @(Import-Csv $csv -Encoding UTF8) }
        $csv = Join-Path $smokeDir.FullName 'design.csv'
        if (Test-Path $csv) { $ui.Design = @(Import-Csv $csv -Encoding UTF8) }
        $csv = Join-Path $smokeDir.FullName 'look.csv'
        if (Test-Path $csv) { $ui.Look = @(Import-Csv $csv -Encoding UTF8) }
    }
    if ($ui.Failures.Count -eq 0 -and -not $ui.Ok) { $ui.Failures = @([pscustomobject]@{ Screen = 'ui-smoke'; Kind = 'exit'; Message = (Get-Content (Join-Path $out 'ui-smoke.log') -Tail 5) -join ' ' }) }
    Say "الشاشات: $($ui.Shots.Count) شاشة، $(@($ui.Buttons | Where-Object ok -eq 'yes').Count) من $($ui.Buttons.Count) زر سليم، $($ui.Failures.Count) خلل" ($(if ($ui.Ok) { 'Green' } else { 'Red' }))
    Say "سيناريوهات العمل: $(@($ui.Flows | Where-Object ok -eq 'yes').Count) من $($ui.Flows.Count) خطوة سليمة" ($(if (@($ui.Flows | Where-Object ok -ne 'yes').Count -eq 0) { 'Green' } else { 'Red' }))
    Say "ملاحظات التصميم (نص لا يتسع لمكانه): $($ui.Design.Count)" ($(if ($ui.Design.Count -eq 0) { 'Green' } else { 'Yellow' }))
    Say "الأيقونات والنصوص والألوان: $($ui.Look.Count) ملاحظة" ($(if ($ui.Look.Count -eq 0) { 'Green' } else { 'Yellow' }))
}

# ---- 5. التقرير ----
$areas = [ordered]@{
    'WorkCycleTests' = 'دورات العمل الكاملة (مخزن، بيع، شراء، مرتجعات، سندات، تعديل وإلغاء، تطابق)'
    'PostingTests' = 'محرك الترحيل'; 'DocumentRuleTests' = 'قواعد المستندات'; 'ConcurrencyTests' = 'العمل المتزامن'
    'BatchTests' = 'الدفعات والصلاحية'; 'InstallmentEdgeTests' = 'الأقساط'; 'AccountTransferTests' = 'التحويل بين الحسابات'
    'ReturnAndReportTests' = 'المرتجعات والتقارير'; 'StatementReportTests' = 'كشف الحساب'; 'ReportAdditionsTests' = 'التقارير'
    'CashBoxSalesDataTests' = 'الصناديق والمبيعات'; 'CashierAndPermissionTests' = 'الكاشير والصلاحيات'; 'PermissionTests' = 'الصلاحيات'
    'SignInTests' = 'تسجيل الدخول'; 'FirstAdminTests' = 'المدير الأول'; 'PasswordHasherTests' = 'كلمات المرور'
    'ProductTests' = 'المواد'; 'ProductMathTests' = 'حساب المواد والوحدات'; 'ReferencedDeleteTests' = 'منع حذف المرتبط'
    'BackupTests' = 'النسخ الاحتياطي والاستعادة'; 'SeedTests' = 'البيانات الأولية'; 'ModelTests' = 'بنية قاعدة البيانات'
    'LicensingTests' = 'التجربة والتفعيل'; 'LocalSettingsTests' = 'إعداد الاتصال'; 'UiSourceTests' = 'قواعد الواجهة'
    'UiPreferencesTests' = 'تفضيلات المظهر'; 'ThemePaletteTests' = 'ألوان المظهر'; 'NumberInputTests' = 'إدخال الأرقام'
    'AppCultureTests' = 'الأرقام والتواريخ'; 'CalcTests' = 'الحسابات والتقريب'; 'QuickAccessTests' = 'الوصول السريع'
    'Page7ExampleTests' = 'أمثلة وثيقة التحليل ص7'; 'Page14ExampleTests' = 'أمثلة وثيقة التحليل ص14'
    'PhaseOneCriterionTests' = 'معايير المرحلة الأولى'; 'LedgerSourceTests' = 'مصادر القيود'; 'AdditionsTests' = 'الإضافات'
    'ReviewFixTests' = 'إصلاحات المراجعة'; 'UserContextTests' = 'جلسة المستخدم'
}
# A theory's name carries its arguments, which may hold dots (0.1): the class is read from the part before them.
function Method($testName) { ($testName -replace '\(.*$', '').Split('.')[-1] }
function Args($testName) { if ($testName -match '(\(.*\))$') { ' ' + $matches[1] } else { '' } }
function Area($testName) {
    $parts = ($testName -replace '\(.*$', '').Split('.')
    $cls = if ($parts.Count -ge 2) { $parts[$parts.Count - 2] } else { $testName }
    if ($areas.Contains($cls)) { $areas[$cls] } else { $cls }
}

$passed = @($tests | Where-Object Outcome -eq 'Passed').Count
$failedTests = @($tests | Where-Object Outcome -ne 'Passed')
$allOk = $buildOk -and $serverOk -and $testsRan -and $failedTests.Count -eq 0 -and ($SkipUi -or ($ui -and $ui.Ok))
$minutes = [math]::Round(((Get-Date) - $started).TotalMinutes, 1)

$sb = New-Object System.Text.StringBuilder
function Add($s) { [void]$sb.AppendLine($s) }
function Card($title, $value, $ok) {
    $cls = if ($ok -eq $null) { 'n' } elseif ($ok) { 'ok' } else { 'bad' }
    Add "<div class='card $cls'><div class='v'>$(Html $value)</div><div class='t'>$(Html $title)</div></div>"
}
Add @"
<!DOCTYPE html><html lang='ar' dir='rtl'><head><meta charset='utf-8'><title>تقرير فحص نظام الرائد $stamp</title>
<style>
body{font-family:'Segoe UI',Tahoma,sans-serif;margin:0;background:#f5f6fa;color:#1d2433}
header{background:#2F5BD3;color:#fff;padding:22px 32px}h1{margin:0;font-size:24px}header p{margin:6px 0 0;opacity:.9}
main{padding:24px 32px;max-width:1200px}h2{font-size:19px;margin:28px 0 12px}
.verdict{font-size:20px;font-weight:700;padding:14px 18px;border-radius:8px;margin-bottom:18px}
.verdict.ok{background:#e3f6e8;color:#17692f}.verdict.bad{background:#fdecea;color:#a42020}
.cards{display:flex;flex-wrap:wrap;gap:12px}.card{background:#fff;border-radius:8px;padding:14px 18px;min-width:170px;border-top:4px solid #9aa3b2}
.card.ok{border-color:#2e9e4f}.card.bad{border-color:#d64545}.card .v{font-size:24px;font-weight:700;direction:ltr;text-align:right}.card .t{color:#5b6472;margin-top:4px}
table{border-collapse:collapse;width:100%;background:#fff;border-radius:8px;overflow:hidden;font-size:14px}
th,td{padding:7px 10px;border-bottom:1px solid #e4e7ee;text-align:right;vertical-align:top}th{background:#eef1f8}
td.ltr{direction:ltr;text-align:left;font-family:Consolas,monospace;font-size:12.5px}.yes{color:#17692f;font-weight:700}.no{color:#a42020;font-weight:700}
details{background:#fff;border-radius:8px;margin:8px 0;padding:8px 14px}summary{cursor:pointer;font-weight:600}
.gallery{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:12px}
.gallery a{display:block;background:#fff;border-radius:8px;padding:6px;text-decoration:none;color:#1d2433;font-size:12.5px;direction:ltr}
.gallery img{width:100%;border-radius:4px;border:1px solid #e4e7ee}
.muted{color:#5b6472}
</style></head><body>
<header><h1>تقرير فحص نظام الرائد للمبيعات</h1><p>$(Get-Date -Format 'yyyy/MM/dd HH:mm') · الخادم: $(Html $Server) · المدة: $minutes دقيقة</p></header><main>
"@
Add "<div class='verdict $(if ($allOk) { 'ok' } else { 'bad' })'>$(if ($allOk) { 'النتيجة: كل الفحوصات نجحت' } else { 'النتيجة: يوجد خلل، التفاصيل أدناه' })</div>"
Add "<div class='cards'>"
Card 'الاتصال بالخادم' $(if ($serverOk) { 'متصل' } else { 'فشل' }) $serverOk
Card 'بناء المشروع' $(if ($buildOk) { 'نجح' } else { "$($buildErrors.Count) خطأ" }) $buildOk
if ($testsRan) { Card 'الاختبارات التلقائية' "$passed / $($tests.Count)" ($failedTests.Count -eq 0) } else { Card 'الاختبارات التلقائية' 'لم تعمل' $false }
if ($ui) {
    Card 'الشاشات المفحوصة' $ui.Shots.Count $ui.Ok
    Card 'الأزرار والعمليات' "$(@($ui.Buttons | Where-Object ok -eq 'yes').Count) / $($ui.Buttons.Count)" (@($ui.Buttons | Where-Object ok -ne 'yes').Count -eq 0)
    Card 'سيناريوهات العمل' "$(@($ui.Flows | Where-Object ok -eq 'yes').Count) / $($ui.Flows.Count)" (@($ui.Flows | Where-Object ok -ne 'yes').Count -eq 0)
    Card 'خلل في الشاشات' $ui.Failures.Count ($ui.Failures.Count -eq 0)
    Card 'ملاحظات التصميم' $ui.Design.Count $(if ($ui.Design.Count -eq 0) { $true } else { $null })
    Card 'الأيقونات والنصوص والألوان' $ui.Look.Count $(if ($ui.Look.Count -eq 0) { $true } else { $null })
} elseif ($SkipUi) { Card 'فحص الشاشات' 'تُرك (-SkipUi)' $null }
Add '</div>'

if (-not $buildOk) {
    Add '<h2>أخطاء البناء</h2><table><tr><th>الخطأ</th></tr>'
    foreach ($e in $buildErrors) { Add "<tr><td class='ltr'>$(Html $e)</td></tr>" }
    Add '</table>'
}
if ($failedTests.Count -gt 0) {
    Add "<h2>الاختبارات التي فشلت ($($failedTests.Count))</h2><table><tr><th>المجال</th><th>الاختبار</th><th>السبب</th></tr>"
    foreach ($t in $failedTests) { Add "<tr><td>$(Html (Area $t.Name))</td><td class='ltr'>$(Html $t.Name)</td><td class='ltr'>$(Html $t.Message)</td></tr>" }
    Add '</table>'
}
if ($ui -and $ui.Failures.Count -gt 0) {
    Add "<h2>الخلل في الشاشات ($($ui.Failures.Count))</h2><table><tr><th>الشاشة</th><th>النوع</th><th>التفاصيل</th></tr>"
    foreach ($f in $ui.Failures) { Add "<tr><td class='ltr'>$(Html $f.Screen)</td><td>$(Html $f.Kind)</td><td class='ltr'>$(Html $f.Message)</td></tr>" }
    Add '</table>'
}

if ($testsRan) {
    Add '<h2>الاختبارات التلقائية حسب المجال</h2><p class="muted">كل اختبار تكامل يعمل على قاعدة مؤقتة خاصة به ويحذفها، ويتحقق من الأرقام (المخزون والأرصدة والقيود) بعد كل خطوة.</p>'
    foreach ($g in ($tests | Group-Object { Area $_.Name } | Sort-Object Name)) {
        $bad = @($g.Group | Where-Object Outcome -ne 'Passed').Count
        Add "<details><summary>$(Html $g.Name) — <span class='$(if ($bad) { 'no' } else { 'yes' })'>$($g.Count - $bad) / $($g.Count)</span></summary><table>"
        foreach ($t in $g.Group) {
            $short = ((Method $t.Name) -replace '_', ' ') + (Args $t.Name)
            Add "<tr><td class='ltr'>$(Html $short)</td><td class='$(if ($t.Outcome -eq 'Passed') { 'yes' } else { 'no' })'>$(if ($t.Outcome -eq 'Passed') { 'نجح' } else { 'فشل' })</td></tr>"
        }
        Add '</table></details>'
    }
}

if ($ui -and $ui.Buttons.Count -gt 0) {
    Add '<h2>الأزرار والعمليات المجرّبة في الشاشات</h2><p class="muted">ضغط الفحص كل زر ثم تحقق من نتيجته الفعلية (مستند أُضيف، رصيد تغيّر، ملف طُبع...).</p>'
    foreach ($g in ($ui.Buttons | Group-Object screen)) {
        $bad = @($g.Group | Where-Object ok -ne 'yes').Count
        Add "<details><summary><span dir='ltr'>$(Html $g.Name)</span> — <span class='$(if ($bad) { 'no' } else { 'yes' })'>$($g.Count - $bad) / $($g.Count)</span></summary><table><tr><th>الزر / العملية</th><th>النتيجة</th><th>ملاحظة</th></tr>"
        foreach ($b in $g.Group) { Add "<tr><td>$(Html $b.button)</td><td class='$(if ($b.ok -eq 'yes') { 'yes' } else { 'no' })'>$(if ($b.ok -eq 'yes') { 'سليم' } else { 'خلل' })</td><td>$(Html $b.note)</td></tr>" }
        Add '</table></details>'
    }
}

if ($ui -and $ui.Flows.Count -gt 0) {
    Add '<h2>سيناريوهات العمل</h2><p class="muted">كل سيناريو يُنفَّذ في الشاشات الحقيقية من أوله إلى آخره، وتُفحص نتيجته حيث يبحث عنها المستخدم: شاشة أخرى، أو الطباعة، أو الأرصدة.</p>'
    foreach ($g in ($ui.Flows | Group-Object flow)) {
        $bad = @($g.Group | Where-Object ok -ne 'yes').Count
        Add "<details open><summary>$(Html $g.Name) — <span class='$(if ($bad) { 'no' } else { 'yes' })'>$($g.Count - $bad) / $($g.Count)</span></summary><table><tr><th>الخطوة</th><th>النتيجة</th><th>ملاحظة</th></tr>"
        foreach ($s in $g.Group) { Add "<tr><td>$(Html $s.step)</td><td class='$(if ($s.ok -eq 'yes') { 'yes' } else { 'no' })'>$(if ($s.ok -eq 'yes') { 'سليم' } else { 'خلل' })</td><td>$(Html $s.note)</td></tr>" }
        Add '</table></details>'
    }
}

if ($ui) {
    Add "<h2>ملاحظات التصميم ($($ui.Design.Count))</h2><p class='muted'>نص ظاهر لا يتسع لمكانه فيُقص أو يُختصر بـ «…». العرض بالنقاط: ما يحتاجه النص وما أُعطي له. النص الذي يظهر بالتمرير لا يُحسب.</p>"
    if ($ui.Design.Count -eq 0) { Add "<p class='yes'>لا يوجد نص مقصوص في أي شاشة.</p>" }
    else {
        Add "<table><tr><th>الشاشة</th><th>المكان</th><th>النص</th><th>يحتاج</th><th>المتاح</th></tr>"
        foreach ($d in ($ui.Design | Sort-Object kind, screen)) { Add "<tr><td class='ltr'>$(Html $d.screen)</td><td>$(Html $d.kind)</td><td>$(Html $d.text)</td><td>$(Html $d.needed)</td><td>$(Html $d.shown)</td></tr>" }
        Add '</table>'
    }
    Add "<h2>الأيقونات والنصوص والألوان ($($ui.Look.Count))</h2><p class='muted'>أيقونة غير موجودة (خلل)، وزر بلا نص ولا تلميح، ونص إنكليزي أو اسم مفتاح أو {0} غير معبأ، ونص لونه قريب من خلفيته: الحد 4.5:1 للنص العادي و3:1 للكبير أو العريض (WCAG 2.1).</p>"
    if ($ui.Look.Count -eq 0) { Add "<p class='yes'>لا ملاحظات على الأيقونات والنصوص والألوان.</p>" }
    else {
        Add "<table><tr><th>الشاشة</th><th>المكان</th><th>الملاحظة</th><th>التفصيل</th></tr>"
        foreach ($d in ($ui.Look | Sort-Object problem, screen)) { Add "<tr><td class='ltr'>$(Html $d.screen)</td><td>$(Html $d.area)</td><td>$(Html $d.problem)</td><td>$(Html $d.detail)</td></tr>" }
        Add '</table>'
    }
}

if ($ui -and (Test-Path (Join-Path $out 'screens'))) {
    foreach ($mode in @(@('light', 'صور الشاشات - الوضع الفاتح'), @('dark', 'صور الشاشات - الوضع الداكن'))) {
        $dir = Join-Path $out "screens\$($mode[0])"
        if (-not (Test-Path $dir)) { continue }
        Add "<details><summary>$($mode[1]) ($(@(Get-ChildItem $dir -Filter *.png).Count))</summary><div class='gallery'>"
        foreach ($png in (Get-ChildItem $dir -Filter *.png | Sort-Object Name)) {
            $rel = "screens/$($mode[0])/$($png.Name)"
            Add "<a href='$rel' target='_blank'><img loading='lazy' src='$rel'>$(Html $png.BaseName)</a>"
        }
        Add '</div></details>'
    }
}
Add "<h2>ملفات السجل</h2><p class='muted' dir='ltr' style='text-align:right'>build.log · tests.log · tests.trx$(if ($ui) { ' · ui-smoke.log' })</p></main></body></html>"

$report = Join-Path $out 'report.html'
[IO.File]::WriteAllText($report, $sb.ToString(), (New-Object Text.UTF8Encoding $true))
Say ''
Say "التقرير: $report" Cyan
Say $(if ($allOk) { 'النتيجة: كل الفحوصات نجحت' } else { 'النتيجة: يوجد خلل، راجع التقرير' }) $(if ($allOk) { 'Green' } else { 'Red' })
if (-not $NoOpen) { Start-Process $report }
exit $(if ($allOk) { 0 } else { 1 })
