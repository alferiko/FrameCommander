param([Parameter(Mandatory)][string]$Target)
$ErrorActionPreference = 'Stop'
# One offline document. The application and manual share artwork, audio, animation and credits.
$manual = (ConvertFrom-Markdown -LiteralPath (Join-Path $PSScriptRoot 'README.md')).Html

$theme = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ui/theme.css') -Raw
$style = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ui/about.css') -Raw
$banner = @"
<div class="art">
  <img id="aboutBanner" alt="Хедкраб в гарнитуре Steam Frame · Frame Commander" draggable="false" src="ui/about.png">
</div>
"@
$pattern = '<p><img src="ui/about.png" alt="Frame Commander" /></p>'
$media = ''
if ($manual.Contains($pattern)) {
    $manual = $manual.Replace($pattern, $banner)
    if ((Test-Path -LiteralPath (Join-Path $Target 'ui/triage.mp3') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $Target 'ui/cube-data.js') -PathType Leaf)) {
        $player = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ui/about.js') -Raw
        # Only the model viewer is shared with the standalone Russian manual.
        $strings = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Languages/ru.json') -Raw | ConvertFrom-Json -AsHashtable
        $viewer = [ordered]@{}
        foreach ($key in $strings.Keys) {
            if ($key.StartsWith('about.')) { $viewer[$key] = $strings[$key] }
        }
        $labels = ConvertTo-Json -InputObject $viewer -Compress -EscapeHandling EscapeHtml
        $media = @"
<audio id="themeSong" preload="none" src="ui/triage.mp3"></audio>
<script src="ui/cube-data.js"></script>
<canvas id="orbit" hidden aria-hidden="true"></canvas>
<script>
const labels = $labels
function tr(key) { return labels[key] ?? key }
$player
</script>
"@
    }
}
$page = @"
<!doctype html>
<html lang="ru"><head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' 'self' file:; style-src 'unsafe-inline'; img-src 'self' file:; media-src 'self' file:; base-uri 'none'; form-action 'none'">
<title>Frame Commander · Руководство</title>
<style>
$theme
$style
body{margin:0;background:radial-gradient(ellipse at top,#314863,#101825 82%) fixed;color:#c5d3e2;font:var(--ui-font);font-size:16px;line-height:1.55}
main{box-sizing:border-box;position:relative;z-index:1;max-width:min(900px,76vw);margin:3vw auto;background:#1b2532ec;box-shadow:0 12px 64px #0005;border-top:3px solid var(--blue);padding:0 4vw 3vw;overflow-wrap:anywhere}
.art{margin:0 -4vw 2em}
.art img{display:block;width:100%;height:auto}
h1,h2,h3,h4,strong,summary{color:#f3f7ff}
h1{font-size:clamp(23px,3vw,34px);line-height:1.22;font-weight:450}
h2{font-size:24px;margin-top:1.9em;border-bottom:1px solid #ffffff20;padding-bottom:.35em}
h3{margin-top:1.8em;font-weight:600;color:#8fd7ff}
a{color:var(--light);text-underline-offset:.18em}a:hover{color:white}
li{margin:.4em 0}ol,ul{padding-left:1.5em}
code,pre{font:14px/1.6 Consolas,monospace;background:#0f1926;color:#eef8fc}
pre{padding:1em;overflow:auto}code{padding:.1em .3em}
summary{padding:10px 15px;background:#31465a;border-radius:3px;cursor:pointer;width:fit-content}
summary:hover,summary:focus-visible{background:#356e99}
details{margin-top:1.5em}details ul{font-size:15px}
#orbit{z-index:0}
body:has(#orbit:not([hidden])) main{background:#1b2532d9}
@media(max-width:800px){main{max-width:96vw}#orbit{z-index:2;opacity:.78}}
</style></head>
<body><main>$manual</main>
$media
</body></html>
"@
[IO.File]::WriteAllText((Join-Path $Target 'README.html'),$page,[Text.UTF8Encoding]::new($false))
