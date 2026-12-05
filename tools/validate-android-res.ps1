# =============================================================================
#  SMSATBOX · Android 资源静态校验
#
#  这台机器没有 Android SDK / JDK / Gradle，无法真正 aapt2 编译，
#  因此用脚本做「编译前能查的部分」：
#    1. XML 良构（所有 res/**/*.xml）
#    2. 资源引用存在性：@color/x、@drawable/x、@style/x、@string/x、
#       @dimen/x、@attr/x、?attr/x
#    3. 布局 id 与 Kotlin 里 viewBinding 用到的 id 是否对得上（粗查）
#    4. values 与 values-night 的同名 color 是否成对
#    5. Kotlin 里 R.xxx.yyy 引用的资源是否存在
#
#  用法： pwsh -File tools/validate-android-res.ps1
# =============================================================================

[CmdletBinding()]
param(
    [string]$AndroidRoot = ''
)

$ErrorActionPreference = 'Stop'

# 参数默认值里不能用 $PSScriptRoot（PS 5.1 下为空），改到正文里解析
if ([string]::IsNullOrWhiteSpace($AndroidRoot)) {
    $repoRoot = Split-Path $PSScriptRoot -Parent
    $AndroidRoot = Join-Path $repoRoot 'legacy\android'
}
$AndroidRoot = (Resolve-Path $AndroidRoot).Path

$script:errors   = New-Object System.Collections.ArrayList
$script:warnings = New-Object System.Collections.ArrayList

function Add-Error([string]$msg) { [void]$script:errors.Add($msg) }
function Add-Warn([string]$msg)  { [void]$script:warnings.Add($msg) }

# ---------------------------------------------------------------- 收集资源
$ResRoot = Join-Path $AndroidRoot 'app/src/main/res'
$JavaRoot = Join-Path $AndroidRoot 'app/src/main/java'
if (-not (Test-Path $ResRoot)) { throw "找不到资源目录：$ResRoot" }

$defined = @{
    color    = New-Object 'System.Collections.Generic.HashSet[string]'
    string   = New-Object 'System.Collections.Generic.HashSet[string]'
    dimen    = New-Object 'System.Collections.Generic.HashSet[string]'
    style    = New-Object 'System.Collections.Generic.HashSet[string]'
    drawable = New-Object 'System.Collections.Generic.HashSet[string]'
    layout   = New-Object 'System.Collections.Generic.HashSet[string]'
    menu     = New-Object 'System.Collections.Generic.HashSet[string]'
    id       = New-Object 'System.Collections.Generic.HashSet[string]'
    attr     = New-Object 'System.Collections.Generic.HashSet[string]'
    xml      = New-Object 'System.Collections.Generic.HashSet[string]'
    mipmap   = New-Object 'System.Collections.Generic.HashSet[string]'
    bool     = New-Object 'System.Collections.Generic.HashSet[string]'
    integer  = New-Object 'System.Collections.Generic.HashSet[string]'
}
# 记录每个 color 出现在哪些限定目录，用于深浅色成对检查
$colorDirs = @{}

$nightOf   = @{}   # color name -> 是否出现在 values-night
$lightOf   = @{}

$allXml = Get-ChildItem $ResRoot -Recurse -File -Filter '*.xml'

# ---- 1) XML 良构 -----------------------------------------------------------
$parsed = @{}
foreach ($f in $allXml) {
    try {
        $doc = New-Object System.Xml.XmlDocument
        $doc.PreserveWhitespace = $true
        $doc.Load($f.FullName)
        $parsed[$f.FullName] = $doc
    } catch {
        Add-Error "XML 不是良构：$($f.FullName)`n        $($_.Exception.Message)"
    }
}

# ---- 2) 资源定义 -----------------------------------------------------------
foreach ($f in $allXml) {
    $doc = $parsed[$f.FullName]
    if (-not $doc) { continue }
    $dirName = Split-Path (Split-Path $f.FullName -Parent) -Leaf

    switch -Regex ($dirName) {
        '^(values|values-night|values-v\d+|values-night-v\d+)' {
            foreach ($node in $doc.DocumentElement.ChildNodes) {
                if ($node.NodeType -ne 'Element') { continue }
                $name = $node.GetAttribute('name')
                if (-not $name) { continue }
                # 注意：必须用 LocalName 判断标签名。
                # $node.Name 在 PowerShell 的 XML 适配器里是大小写不敏感的，
                # 会解析成 name="..." 这个属性值，而不是元素标签名。
                switch ($node.LocalName) {
                    'color'   {
                        [void]$defined.color.Add($name)
                        if (-not $colorDirs[$name]) { $colorDirs[$name] = @() }
                        $colorDirs[$name] += $dirName
                    }
                    'string'  { [void]$defined.string.Add($name) }
                    'dimen'   { [void]$defined.dimen.Add($name) }
                    'style'   { [void]$defined.style.Add($name) }
                    'bool'    { [void]$defined.bool.Add($name) }
                    'integer' { [void]$defined.integer.Add($name) }
                    'attr'    { [void]$defined.attr.Add($name) }
                    'item'    {
                        # <item name="foo" type="color">3</item>
                        $type = $node.GetAttribute('type')
                        if ($type -and $defined.ContainsKey($type)) {
                            [void]$defined[$type].Add($name)
                        }
                    }
                }
            }
        }
        '^color$' {
            # color/ 目录下的每个文件都自动获得同名颜色资源（selector / shape 均可）
            [void]$defined.color.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name))
        }
        '^drawable' { [void]$defined.drawable.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name)) }
        '^layout'   { [void]$defined.layout.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name)) }
        '^menu'     { [void]$defined.menu.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name)) }
        '^xml'      { [void]$defined.xml.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name)) }
        '^mipmap'   { [void]$defined.mipmap.Add([System.IO.Path]::GetFileNameWithoutExtension($f.Name)) }
    }

    # 任何布局/菜单里的 @+id/xxx 都算定义了
    $ids = $doc.SelectNodes('//*[@*[local-name()="id"]]')
    foreach ($n in $ids) {
        $idVal = $n.GetAttribute('id', 'http://schemas.android.com/apk/res/android')
        if ($idVal -match '^@\+id/(.+)$') { [void]$defined.id.Add($Matches[1]) }
    }
    # style 的 <item name="android:id">@+id/xxx</item>
    foreach ($n in $doc.SelectNodes('//item')) {
        $v = $n.InnerText
        if ($v -match '@\+id/([A-Za-z0-9_]+)') { [void]$defined.id.Add($Matches[1]) }
    }
}

# ---- 3) 引用存在性 ---------------------------------------------------------
$builtinAttrs = @(
    'colorPrimary','colorOnPrimary','colorPrimaryContainer','colorOnPrimaryContainer',
    'colorSecondary','colorOnSecondary','colorSecondaryContainer','colorOnSecondaryContainer',
    'colorTertiary','colorOnTertiary','colorTertiaryContainer','colorOnTertiaryContainer',
    'colorError','colorOnError','colorErrorContainer','colorOnErrorContainer',
    'colorBackground','colorOnBackground','colorSurface','colorOnSurface',
    'colorSurfaceVariant','colorOnSurfaceVariant','colorSurfaceInverse','colorOnSurfaceInverse',
    'colorSurfaceDim','colorSurfaceBright','colorSurfaceContainerLowest','colorSurfaceContainerLow',
    'colorSurfaceContainer','colorSurfaceContainerHigh','colorSurfaceContainerHighest',
    'colorOutline','colorOutlineVariant','colorPrimaryInverse',
    'textColorPrimary','textColorSecondary','textAppearanceBodyLarge','textAppearanceLabelLarge',
    'selectableItemBackground','selectableItemBackgroundBorderless','colorAccent',
    'android:textColorPrimary','android:textColorSecondary'
)
# ?attr/ 里可能出现的、由 material 库提供的属性（编译期才有，静态校验时放行）
$mdcAttrAllow = @(
    'colorControlNormal','colorControlActivated','isLightTheme','colorSurfaceTint',
    'textAppearanceCaption',
    # appcompat / material 提供的通用属性
    'actionBarSize','textAppearanceLabelSmall','textAppearanceLabelMedium',
    'textAppearanceLabelLarge','textAppearanceBodyLarge','textAppearanceBodyMedium',
    'textAppearanceTitleMedium','textAppearanceHeadlineSmall','expandActivityOverflowButtonDrawable',
    'colorAccent','windowActionModeOverlay',
    'collapsingToolbarLayoutLargeSize','collapsingToolbarLayoutMediumSize'
)

# 由 material / appcompat / androidx 库提供的字符串资源（不在本仓库里）
$libStringAllow = @(
    'appbar_scrolling_view_behavior',
    'character_counter_pattern',
    'password_toggle_content_description',
    'mtrl_picker_save',
    'mtrl_picker_cancel',
    'search_menu_title',
    'bottom_sheet_behavior'
)

foreach ($f in $allXml) {
    $doc = $parsed[$f.FullName]
    if (-not $doc) { continue }
    $rel = $f.FullName.Replace("$AndroidRoot\", '')

    # 文本层面扫所有 @type/name 与 ?attr/name
    $raw = Get-Content $f.FullName -Raw

    foreach ($m in [regex]::Matches($raw, '@(?<type>color|drawable|style|string|dimen|layout|menu|xml|mipmap|attr|bool|integer)/(?<name>[A-Za-z0-9_.]+)')) {
        $t = $m.Groups['type'].Value
        $n = $m.Groups['name'].Value
        if ($n -like '*:*') { continue }
        # 包名前缀 com.smsatbox.app: 之类的跨包引用不校验
        if ($t -eq 'style' -and $n -match '^(Theme|Widget|TextAppearance|ShapeAppearance|ThemeOverlay|MaterialAlertDialog|Base)\.(Material|Design|AppCompat|M3)') {
            # material / appcompat 提供的样式，静态放行
            continue
        }
        # material / appcompat 提供的字符串资源，静态放行
        if ($t -eq 'string' -and $libStringAllow -contains $n) { continue }
        if ($affected = $defined[$t]) {
            if (-not $affected.Contains($n)) {
                Add-Error "引用了不存在的 @$t/$n    ← $rel"
            }
        }
    }

    foreach ($m in [regex]::Matches($raw, '\?attr/(?<name>[A-Za-z0-9_.]+)')) {
        $n = $m.Groups['name'].Value
        if ($n -like 'android:*') { continue }
        if ($defined.attr.Contains($n)) { continue }
        if ($builtinAttrs -contains $n) { continue }
        if ($mdcAttrAllow -contains $n) { continue }
        Add-Warn "?attr/$n 未在本项目定义（可能在 material 库中提供，需编译确认）  ← $rel"
    }
}

# ---- 4) values / values-night 颜色成对 -------------------------------------
foreach ($name in $defined.color) {
    $dirs = $colorDirs[$name]
    if (-not $dirs) { continue }   # 来自 color/ 目录的 selector
    $hasLight = $dirs -contains 'values'
    $hasNight = $dirs -contains 'values-night'
    if ($hasNight -and -not $hasLight) {
        Add-Warn "颜色 @color/$name 只在 values-night 定义，浅色下会解析失败"
    }
    # 只在 values 定义是「允许」的（部分颜色在深色下可继承），但给出提示
}

# ---- 5) Kotlin 里的 R.xxx.yyy ---------------------------------------------
$ktFiles = Get-ChildItem $JavaRoot -Recurse -File -Filter '*.kt'
foreach ($f in $ktFiles) {
    $raw = Get-Content $f.FullName -Raw
    $rel = $f.FullName.Replace("$AndroidRoot\", '')
    foreach ($m in [regex]::Matches($raw, '\bR\.(?<type>color|drawable|style|string|dimen|layout|menu|xml|mipmap|id|bool|integer)\.(?<name>[A-Za-z0-9_]+)')) {
        $t = $m.Groups['type'].Value
        $n = $m.Groups['name'].Value
        $set = $defined[$t]
        if ($set -and -not $set.Contains($n)) {
            Add-Error "Kotlin 引用了不存在的 R.$t.$n    ← $rel"
        }
    }
}

# ---- 6) viewBinding：布局里定义、Kotlin 里使用的 id ------------------------
# 简化检查：找出 Kotlin 中 binding.xxx 的属性名，确认某个布局里有驼峰化后同名的 id
$allIds = @{}
foreach ($id in $defined.id) {
    $camel = ($id -split '_' | ForEach-Object {
        if ($_.Length -gt 0) { $_.Substring(0,1).ToUpper() + $_.Substring(1) } else { '' }
    }) -join ''
    # viewBinding 会把下划线 id 转成驼峰
    $allIds[$camel] = $id
    $allIds[$id] = $id
}

$bindingUses = @{}
foreach ($f in $ktFiles) {
    $raw = Get-Content $f.FullName -Raw
    $rel = $f.FullName.Replace("$AndroidRoot\", '')
    foreach ($m in [regex]::Matches($raw, '\bbinding\.(?<prop>[a-z][A-Za-z0-9]*)\b')) {
        $p = $m.Groups['prop'].Value
        if (-not $bindingUses.ContainsKey($p)) { $bindingUses[$p] = @() }
        if ($bindingUses[$p] -notcontains $rel) { $bindingUses[$p] += $rel }
    }
}

$bindingSkip = @('root','apply','inflate','getRoot','launch','isInitialized')
foreach ($p in $bindingUses.Keys) {
    if ($bindingSkip -contains $p) { continue }
    if (-not $allIds.ContainsKey($p)) {
        Add-Warn "binding.$p 找不到对应 id（viewBinding 属性名）  ← $($bindingUses[$p] -join ', ')"
    }
}

# ---- 7) Kotlin 粗粒度结构检查（括号配对 / 字符串未闭合） ------------------
# 这不是完整解析器，只用来抓「明显漏写一个大括号」这类灾难性错误。
# ⚠ 必须用 ReadAllText(..., UTF8) 读文件：
#   Get-Content 在中文 Windows 上默认按 ANSI(GBK) 解码，
#   会把 UTF-8 中文串切成乱码，进而让「去字符串」正则失配、误报括号错。
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($f in $ktFiles) {
    $src = [System.IO.File]::ReadAllText($f.FullName, $utf8)
    $rel = $f.FullName.Replace("$AndroidRoot\", '')

    # 顺序很重要：先去掉块注释 → 再原始字符串 → 再普通字符串 → 再字符 → 最后行注释
    $clean = [regex]::Replace($src, '/\*[\s\S]*?\*/', '')
    $clean = [regex]::Replace($clean, '"""(?s).*?"""', '""')
    $clean = [regex]::Replace($clean, '"(?:\\.|[^"\\\n])*"', '""')
    $clean = [regex]::Replace($clean, "'(?:\\.|[^'\\\n])*'", "''")
    $clean = [regex]::Replace($clean, '//[^\n]*', '')

    $open  = ([regex]::Matches($clean, '\{')).Count
    $close = ([regex]::Matches($clean, '\}')).Count
    if ($open -ne $close) {
        Add-Error "Kotlin 花括号不配对：{ = $open，} = $close    ← $rel"
    }
    $po = ([regex]::Matches($clean, '\(')).Count
    $pc = ([regex]::Matches($clean, '\)')).Count
    if ($po -ne $pc) {
        Add-Error "Kotlin 圆括号不配对：( = $po，) = $pc    ← $rel"
    }
}

# ---- 8) Kotlin 引用类型存在性（import 的 com.smsatbox 类） ----------------
# viewBinding 生成的 *Binding、BuildConfig、R 都是编译期产物，不参与检查
$generatedAllow = @('R','BuildConfig')
$declaredClasses = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($f in $ktFiles) {
    $src = [System.IO.File]::ReadAllText($f.FullName, $utf8)
    foreach ($m in [regex]::Matches($src, '(?m)^\s*(?:open\s+|abstract\s+|sealed\s+|data\s+|enum\s+|inner\s+|annotation\s+)*(?:class|object|interface)\s+([A-Za-z0-9_]+)')) {
        [void]$declaredClasses.Add($m.Groups[1].Value)
    }
}
foreach ($f in $ktFiles) {
    $src = [System.IO.File]::ReadAllText($f.FullName, $utf8)
    $rel = $f.FullName.Replace("$AndroidRoot\", '')
    foreach ($m in [regex]::Matches($src, '(?m)^import\s+com\.smsatbox\.app(?:\.\w+)*\.([A-Z][A-Za-z0-9_]*)')) {
        $cls = $m.Groups[1].Value
        if ($generatedAllow -contains $cls) { continue }
        if ($cls -match 'Binding$') { continue }     # viewBinding 生成类
        if (-not $declaredClasses.Contains($cls)) {
            Add-Warn "import 了未声明的类 com.smsatbox.app…$cls    ← $rel"
        }
    }
}

# ---- 输出 ------------------------------------------------------------------
Write-Host ''
Write-Host '════════════════════════════════════════════════════════════' -ForegroundColor Cyan
Write-Host ' Android 资源静态校验' -ForegroundColor Cyan
Write-Host '════════════════════════════════════════════════════════════' -ForegroundColor Cyan
Write-Host ("  资源目录 : $ResRoot")
Write-Host ("  XML 文件 : $($allXml.Count)")
Write-Host ("  Kotlin   : $($ktFiles.Count)")
Write-Host ("  color    : $($defined.color.Count)   string: $($defined.string.Count)   dimen: $($defined.dimen.Count)   style: $($defined.style.Count)")
Write-Host ''

if ($script:warnings.Count -gt 0) {
    Write-Host "── 警告 $($script:warnings.Count) 条 ──" -ForegroundColor Yellow
    $script:warnings | Sort-Object -Unique | ForEach-Object { Write-Host "  ! $_" -ForegroundColor Yellow }
    Write-Host ''
}

if ($script:errors.Count -gt 0) {
    Write-Host "── 错误 $($script:errors.Count) 条 ──" -ForegroundColor Red
    $script:errors | Sort-Object -Unique | ForEach-Object { Write-Host "  X $_" -ForegroundColor Red }
    Write-Host ''
    exit 1
}

Write-Host '  ✓ 未发现资源引用错误' -ForegroundColor Green
exit 0
